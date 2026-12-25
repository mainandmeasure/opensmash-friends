/* SPDX-License-Identifier: GPL-3.0-or-later
 * Walks the game's own menus to Local Wireless, and there to the room, by pressing player 1's buttons.
 *
 * A native mod for OpenSmash's own mod switch (SSBU_MODS=<this folder>, runtime/hle_native_mods.c, tools/dev/native_mod_test.c).
 * It changes nothing of the netcode, the simulation or the files: it adds buttons to what the game reads from player 1's
 * controller while the menus are up, and both callbacks are turned off before a fight can start (the runtime's wrappers stay
 * where they are and call the game's own code directly). Without OSF_ROUTE, or in a game version whose code is not the one
 * below, it installs nothing and the player walks the menus as always.
 *
 * OSF_ROUTE: menus  to Local Wireless; the room is the player's choice
 *            host   ... and a room of one's own is opened
 *            join   ... and the one room there is entered, when it is this private lobby's host's
 *            watch  only looks and logs: no button is added or left out (for tests)
 *            near   nothing of the above: only the places for the voice, and which Battle Arena it is (a public game).
 *                   With OSF_TITLE the title screen is walked past as above, and nothing after it
 * It is taken out of the environment before anything else, so a game that starts itself again (settings) walks nothing.
 *
 * No button is pressed blindly. Each press needs the screen it is meant for, read from the game's own state in that very
 * reading of the controller and unchanged for a moment; what the press did is read again before the next one. A screen that is
 * not known gets no press. The title screen says only its name, so a dialog over it would not be seen: it gets ZR, which takes
 * it on like A does but is not the button that answers dialogs. Every kind of press has a limit, and all of it together five minutes. The player's B button ends it, from the first reading on. From the main menu on,
 * the player's other buttons wait until it has ended; at the end, however it came, they are the player's again.
 *
 * Beside that (near_run, at the end) it tells how far apart two fighters are, for the voice of a friend who flies away. */
#include <math.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <windows.h>

#include "friends.h"

/* Game 13.0.5 */
#define PAD_SET 0x71036674c0ull     /* (controller, buttons, left x, left y, right x, right y): what was read, kept; its slot at +8 */
#define ROOM_SCAN 0x710016ec20ull   /* (the local network): asks nn::ldn::Scan; [+0x70]: the rooms found, their count at +0x8390 */
#define ROOMS 0x1790                /* the first of them: nn::ldn::NetworkInfo, 0x480 bytes each, its first player's address at +0x68 */
#define ROOM_HOST 0x68
#define SCENE_ROOT 0x710523cd78ull  /* (runtime/gpu_news.c scene_now) */
#define DASH_ROOT 0x710532a9d0ull   /* [[it]+0x308]+0x80: the Dashboard (ZR). +8 what it does now, +0x98 2 closed 3 open, +0x1e0 its row */
#define LIST_ROOT 0x7105333648ull   /* [it]+0x80: the Rooms List. +0x68 what it does now, +0xd8 2 list 3 "Create a Room" 4 joining, +0x1b8 its row */
#define DASH_CLOSED 0x7101af97f0ull
#define DASH_OPEN 0x7101af9c60ull
#define LIST_LIST 0x7101bdc040ull
#define LIST_CREATE 0x7101bdd1d0ull
#define LOCAL_WIRELESS 3            /* (rows from 1: Back to Top Menu, Collection, Local Wireless, News, Options, Help) */
#define HOST_ADDRESS 0x0a0d0002u    /* 10.13.0.2: a private lobby's relay gives its lowest address to the first who joins, the host's own game */
/* How the code at each of them begins. All must be so: another version's menus would be read wrongly. */
static const struct { uint64_t at; uint32_t code[4]; } CODE[] = {
    {PAD_SET, {0xa9bf7bfd, 0x910003fd, 0x1e220044, 0x90007068}}, {ROOM_SCAN, {0xd10503ff, 0xf90073fc, 0xa90f67fa, 0xa9105ff8}},
    {DASH_CLOSED, {0xd10283ff, 0xfd0033e8, 0xf90037f7, 0xa90757f6}}, {DASH_OPEN, {0xd100c3ff, 0xa9014ff4, 0xa9027bfd, 0x910083fd}},
    {LIST_LIST, {0xd10683ff, 0xfd009be8, 0xa9146ffc, 0xa91567fa}}, {LIST_CREATE, {0xd100c3ff, 0xa9014ff4, 0xa9027bfd, 0x910083fd}},
};

enum { A = 1, B = 2, ZR = 1 << 9, UP = 1 << 13, DOWN = 1 << 15 };
enum { LDN_CREATED = 3, LDN_JOINED = 5 };
enum { MENUS, HOST, JOIN, WATCH, PLAYED };
/* What a press is for, each with its own limit. */
enum { TITLE, OPEN, MOVE, ENTER, ROOM, KINDS };
static const int LIMIT[KINDS] = {90, 6, 30, 4, 6};
static const char *const KIND[KINDS] = {"the title screen", "the Dashboard", "a row", "Local Wireless", "the room"};
#define ALL_MS 300000u       /* the whole of it, from the first reading on (a first start prepares its shaders) */
#define MENU_MS 60000u       /* from there to the Rooms List */
#define HOST_MS 60000u       /* there, to an open room */
#define JOIN_MS 120000u      /* there, to the host's room (it may still be on its way) */
#define FRESH_MS 6000u       /* a scan older than this says nothing */

/* All that a press is decided by. */
typedef struct Seen { char scene[32]; int dash, dash_row, list, list_row; } Seen;
/* The rooms of the last scan. same: how many scans in a row found this one room of the host's. */
typedef struct Rooms { int known, count, host, same; unsigned char id[32]; ULONGLONG at; } Rooms;

static const HookApi *api;
static HookOrig pad_orig, scan_orig;
static int pad_id, scan_id, way, walking, pressed[KINDS];
static int crossed;          /* another scan began before one had ended: none of them says anything, whichever ends last */
static int scanning;         /* scans that have begun and not ended: the game may be writing its list of rooms right now */
static unsigned tries;       /* goes up when the rooms found so far no longer count: a scan begun before that is not taken either */
static uint64_t ldn_state;
static volatile LONG over, on;   /* (over: from then on both callbacks only pass on) */
static SRWLOCK lock = SRWLOCK_INIT;   /* the two callbacks can come from two of the game's threads */
static ULONGLONG begun, scene_since, seen_since, read_at, press_at, odd_since;
static Seen seen;
static Rooms rooms;

static void say(const char *what, const char *more) {
    char text[240];
    snprintf(text, sizeof text, "friends route: %s%s", what, more);
    api->log(text);
}

static int peek(uint64_t a, void *out, size_t n) {   /* (a stale pointer is a failed read, not a fault) */
    SIZE_T got = 0;
    return a && ReadProcessMemory(GetCurrentProcess(), (void *)(uintptr_t)a, out, n, &got) && got == n;
}

/* Once, whoever comes first: the buttons are the player's again whatever the runtime answers. */
static void end(const char *why) {
    if (InterlockedExchange(&over, 1)) return;
    int pad = !pad_id || api->remove(pad_id), scan = !scan_id || api->remove(scan_id);
    say(why, pad && scan ? "; the callbacks are off" : "; a callback could not be turned off and only passes on");
}

/* The game's screen now. A part that is not laid out as in 13.0.5 is -1, and gets no press. */
static void look(ULONGLONG now) {
    Seen s;
    uint64_t q = 0, x = 0, p = 0, does = 0;
    uint32_t state = 0, row = 0;
    memset(&s, 0, sizeof s);
    if (!peek(SCENE_ROOT, &q, 8) || !peek(q + 0x20, &x, 8) || !peek(x + 0x60, &p, 8) || !peek(p + 0x10, s.scene, 31)) s.scene[0] = 0;
    s.scene[31] = 0;
    memset(s.scene + strlen(s.scene), 0, sizeof s.scene - strlen(s.scene));
    s.dash = s.dash_row = s.list = s.list_row = -1;
    if (!strcmp(s.scene, "MainMenuScene") && peek(DASH_ROOT, &q, 8) && peek(q + 0x308, &x, 8) && peek(x + 0x80, &p, 8)
        && peek(p + 8, &does, 8) && peek(p + 0x98, &state, 4) && peek(p + 0x1e0, &row, 4) && row >= 1 && row <= 6) {
        if (state == 2 && does == DASH_CLOSED) s.dash = 0;
        if (state == 3 && does == DASH_OPEN) { s.dash = 1; s.dash_row = (int)row; }
    }
    if (!strcmp(s.scene, "LocalTopScene") && peek(LIST_ROOT, &q, 8) && peek(q + 0x80, &p, 8)
        && peek(p + 0x68, &does, 8) && peek(p + 0xd8, &state, 4) && peek(p + 0x1b8, &row, 4) && row <= 64) {
        if (state == 2 && does == LIST_LIST) { s.list = 2; s.list_row = (int)row; }
        if (state == 3 && does == LIST_CREATE) s.list = 3;
        if (state == 4) s.list = 4;
    }
    if (strcmp(s.scene, seen.scene)) { scene_since = now; if (s.scene[0]) say("scene ", s.scene); }
    if (memcmp(&s, &seen, sizeof s)) { seen = s; seen_since = now; }
}

static int state(Ctx *c) {   /* nn::ldn::GetState; the game's registers are put back */
    uint64_t keep[32];
    memcpy(keep, c, sizeof keep);
    api->call(c, ldn_state);
    int s = (int)c->x[0];
    memcpy(c, keep, sizeof keep);
    return s;
}

static int is(const char *scene) { return !strcmp(seen.scene, scene); }

/* The button, when the screen has been as it is for ms, and the last press was that long ago; 0 not yet. The screen is read
 * once more right here: one that changed since it was last looked at gets nothing. */
static uint64_t press(int kind, uint64_t button, unsigned ms, ULONGLONG now) {
    char w[96];
    if (now - seen_since < ms || now - press_at < ms) return 0;
    look(now);
    if (seen_since == now) return 0;
    if (pressed[kind] >= LIMIT[kind]) { snprintf(w, sizeof w, "%s did not come after %d presses: stopped", KIND[kind], pressed[kind]); end(w); return 0; }
    pressed[kind]++;
    press_at = now;
    return button;   /* (for one reading: held longer, a menu moves more than one row) */
}

/* One reading of player 1's controller: the button to add. ldn: -1 not asked. */
static uint64_t walk(int ldn, ULONGLONG now) {
    char w[120];
    if (is("MeleeScene")) { end("a fight: stopped"); return 0; }
    if (!walking) {   /* up to the main menu only the title screen gets a press; all else there is the game's or the player's */
        if (is("MainMenuScene") && way == PLAYED) { end("past the title screen: done"); return 0; }
        if (is("MainMenuScene")) walking = 1;
        else return is("TitleScene") ? press(TITLE, ZR, 1000, now) : 0;
    }
    if (is("MainMenuScene")) {
        if (now - scene_since > MENU_MS) { end("the menus did not go on: stopped"); return 0; }
        if (seen.dash == 0) return press(OPEN, ZR, 1500, now);
        if (seen.dash == 1 && seen.dash_row != LOCAL_WIRELESS) return press(MOVE, seen.dash_row < LOCAL_WIRELESS ? DOWN : UP, 300, now);
        if (seen.dash == 1) return press(ENTER, A, 400, now);
        return 0;
    }
    if (way != MENUS && ldn == (way == HOST ? LDN_CREATED : LDN_JOINED)) { end("done"); return 0; }
    if (is("LocalTopScene")) {
        if (way == MENUS) { if (seen.list == 2) end("done"); else if (now - scene_since > MENU_MS) end("the Rooms List did not come: stopped"); return 0; }
        if (now - scene_since > (way == HOST ? HOST_MS : JOIN_MS)) { end(way == HOST ? "no room was opened: stopped" : "the host's room did not come: stopped"); return 0; }
        if (scanning) return 0;   /* (during a scan the list may already be another one) */
        if (way == HOST) {
            if (seen.list == 2) return seen.list_row ? press(MOVE, UP, 400, now) : press(ROOM, A, 1500, now);
            return seen.list == 3 ? press(ROOM, A, 1200, now) : 0;
        }
        if (seen.list != 2 || !rooms.known || now - rooms.at > FRESH_MS) { odd_since = 0; return 0; }
        if (rooms.count > 1 || (rooms.count == 1 && !rooms.host)) {   /* (which one is meant is not certain) */
            if (!odd_since) odd_since = now;
            if (now - odd_since > 3000) { snprintf(w, sizeof w, "%d rooms, not the host's alone: the player picks", rooms.count); end(w); }
            return 0;
        }
        odd_since = 0;
        if (rooms.count != 1 || rooms.same < 2) return 0;
        if (seen.list_row != 1) return press(MOVE, seen.list_row < 1 ? DOWN : UP, 400, now);
        uint64_t b = press(ROOM, A, 600, now);
        if (b) { memset(&rooms, 0, sizeof rooms); tries++; }   /* (another try needs the room to be found again) */
        return b;
    }
    if (seen.scene[0] && now - seen_since > 1000) { snprintf(w, sizeof w, "%s is not on the way: stopped", seen.scene); end(w); }
    if (!seen.scene[0] && now - seen_since > MENU_MS) end("no screen: stopped");
    return 0;
}

static void pad_set(Ctx *c, void *user) {
    (void)user;
    uint32_t slot = 1;
    if (on && !over && peek(c->x[0] + 8, &slot, 4) && slot == 0) {
        AcquireSRWLockExclusive(&lock);
        int ask = walking && way != WATCH && strcmp(seen.scene, "MainMenuScene");
        ReleaseSRWLockExclusive(&lock);
        int ldn = ask ? state(c) : -1;   /* (not under the lock: it is the game's code) */
        AcquireSRWLockExclusive(&lock);
        if (!over) {
            ULONGLONG now = GetTickCount64();   /* (under the lock: no reading's time is before one that was counted already) */
            if (!begun) begun = scene_since = seen_since = now;
            if (now - read_at >= 30) { read_at = now; look(now); }
            if (now - begun > ALL_MS) end(walking ? "five minutes: stopped" : "the main menu did not come in five minutes: stopped");
            else if (way == WATCH) { if (is("MeleeScene")) end("a fight: stopped"); }
            else if (c->x[1] & B) end("the player's B button: stopped");
            else {
                uint64_t add = walk(ldn, now);
                if (!over) {
                    if (walking) c->x[1] = c->x[2] = c->x[3] = c->x[4] = c->x[5] = 0;
                    c->x[1] |= add;
                }
            }
        }
        ReleaseSRWLockExclusive(&lock);
    }
    pad_orig(c);
}

static void room_scan(Ctx *c, void *user) {
    (void)user;
    if (over) { scan_orig(c); return; }   /* (a callback that could not be turned off: it only passes on) */
    uint64_t local = c->x[0], p = 0;
    uint32_t n = 0, host = 0;
    unsigned char id[32];
    AcquireSRWLockExclusive(&lock);
    if (scanning++) { memset(&rooms, 0, sizeof rooms); crossed = 1; }
    unsigned mine = tries;
    ReleaseSRWLockExclusive(&lock);
    scan_orig(c);
    int ok = !over && peek(local + 0x70, &p, 8) && peek(p + 0x8390, &n, 4) && n <= 24;
    if (ok && n) ok = peek(p + ROOMS + ROOM_HOST, &host, 4) && peek(p + ROOMS, id, sizeof id);
    AcquireSRWLockExclusive(&lock);
    if (crossed) ok = 0;
    if (!--scanning) crossed = 0;
    if (over) { ReleaseSRWLockExclusive(&lock); return; }
    ULONGLONG now = GetTickCount64();
    if (mine != tries) ok = 0;
    if (!ok || now - rooms.at > FRESH_MS) memset(&rooms, 0, sizeof rooms);   /* (what was found before is not taken for now) */
    if (ok) {
        int same = n == 1 && host == HOST_ADDRESS && rooms.known && rooms.count == 1 && rooms.host && !memcmp(id, rooms.id, sizeof id) ? rooms.same + 1 : n == 1 && host == HOST_ADDRESS;
        if (!rooms.known || rooms.count != (int)n) { char w[64]; snprintf(w, sizeof w, "%u%s", n, n == 1 ? host == HOST_ADDRESS ? ", the host's" : ", not the host's" : ""); say("rooms: ", w); }
        rooms.known = 1;
        rooms.count = (int)n;
        rooms.host = n == 1 && host == HOST_ADDRESS;
        rooms.same = same;
        if (n) memcpy(rooms.id, id, sizeof id);
        rooms.at = now;
    }
    ReleaseSRWLockExclusive(&lock);
}

/* OSN3: a read-only snapshot for the companion. No guest state is modified. zone: where a fighter is lost (left, right, top,
 * bottom: the fight's camera manager, runtime/host.c camtrace), all 0 when not known. stocks: 255 not known.
 * arena: the Battle Arena this game is in, 0 none (arena_id, arena_left).
 * Slot indices and stock counters follow hle_rb_core.c ms_info and ms_sample.
 * Position and status layout: smash-rs app/module_accessors.rs and modules/status.rs. */
typedef struct Spatial {
    uint32_t at;
    uint8_t present, positioned, dead, out;
    float xy[8][2];
    float zone[4];
    uint8_t stocks[8];
    uint32_t arena, opened;   /* trailing extension: only the creator asks for the ID */
    char code[6];
    uint8_t over, spare;      /* the fight is over, and these fighters are still there: with the stocks that they were left with */
    uint8_t left[8];
} Spatial;
typedef struct Near { char mark[4]; volatile LONG sequence; Spatial frame; } Near;
static Near *near_out;
static volatile LONG arena, joining, opened;
static uint64_t join_call;
static HookOrig id_orig, left_orig, join_orig, answer_orig[2];
#define CAMERA_ROOT 0x71052b8f00ull
#define ARENA_ID 0x7100251f10ull    /* request 55 (service, call, &gathering, results): asked for the arena this game is in */
#define ARENA_LEFT 0x710024b6c0ull  /* EndParticipation (service, call, &gathering, ...) */
#define ARENA_JOIN 0x710024e600ull  /* request 39 (service, call, parameters: gathering at +0xc, results): this player goes into an arena */
#define CALL_STATE 0x14             /* in a call: 1 on its way, 2 done, 3 refused */
static const uint64_t JOIN_ANSWER[2] = {0x71000debf0ull, 0x71000df790ull};
static const uint32_t ANSWER_CODE[4] = {0xf81b0ffc, 0xa9015ff8, 0xa90257f6, 0xa9034ff4};
static const uint32_t JOIN_CODE[4] = {0x91050000, 0x14000003, 0, 0};
static const uint32_t ID_CODE[4] = {0xd10343ff, 0xa9095ff8, 0xa90a57f6, 0xa90b4ff4}, LEFT_CODE[4] = {0xd103c3ff, 0xf90053f9, 0xa90b5ff8, 0xa90c57f6};
#include "arena_code.h"
static void arena_id(Ctx *c, void *user) {
    uint32_t gathering;
    (void)user;
    if (peek(c->x[2], &gathering, 4) && gathering) {
        InterlockedExchange(&opened, (LONG)gathering); InterlockedExchange(&arena, (LONG)gathering);
        display_begin(gathering, c->x[1], c->x[3]);
    }
    id_orig(c);
}
static void arena_left(Ctx *c, void *user) {
    uint32_t gathering;
    (void)user;
    if (peek(c->x[2], &gathering, 4)) {
        InterlockedCompareExchange(&joining, 0, (LONG)gathering);
        InterlockedCompareExchange(&arena, 0, (LONG)gathering);
        InterlockedCompareExchange(&opened, 0, (LONG)gathering);
    }
    left_orig(c);
}
/* Who joins an arena never asks for its number (only who opened it does): it is in what they ask to join. It counts when the
 * server has said yes: a full arena or a wrong password is none. The game looks at the answer in one of two functions (one
 * for a player alone, one for a group) and clears it at once, so it is read there. */
static void arena_join(Ctx *c, void *user) {
    uint32_t gathering = 0;
    (void)user;
    if (!peek(c->x[2] + 0xc, &gathering, 4)) gathering = 0;
    join_call = c->x[1];
    InterlockedExchange(&joining, (LONG)gathering);
    join_orig(c);
}
static void arena_answer(Ctx *c, void *user) {
    uint32_t state = 0;
    LONG gathering = joining;
    if (gathering && c->x[0] + 0x140 == join_call && peek(join_call + CALL_STATE, &state, 4) && (state == 2 || state == 3)
        && InterlockedCompareExchange(&joining, 0, gathering) == gathering && state == 2) InterlockedExchange(&arena, gathering);
    (*(HookOrig *)user)(c);
}
static uint64_t fighters;

/* A fighter's place, from its PostureModule: where its pos() says it is kept, when that is no more than "this + a number". */
static int place(uint64_t entry, float at[2], int *dead) {
    uint64_t object = 0, boma = 0, posture = 0, table = 0, pos = 0, count = 0;
    uint32_t code[2];
    uint8_t which = 0;
    if (!peek(entry + 0x4150, &count, 8) || !count || count > 8 || !peek(entry + 0x5918, &which, 1) || which >= count) return 0;
    if (!peek(entry + 0x4160 + 8 * (uint64_t)which, &object, 8) || !peek(object + 0x20, &boma, 8) || !peek(boma + 0x38, &posture, 8)) return 0;
    /* 13.0.5 StatusModule, DEAD (one frame) and STANDBY until REBIRTH. Read only; never call guest code on this thread. */
    uint64_t status = 0;
    int32_t kind = -1;
    if (peek(boma + 0x40, &status, 8) && status && peek(status + 0x98, &kind, 4)) *dead = kind == 0xb5 || kind == 0x1d6;
    if (!peek(posture, &table, 8) || !peek(table + 0x60, &pos, 8) || !peek(pos, code, 8)) return 0;
    if ((code[0] & 0xffc003ff) != 0x91000000 || code[1] != 0xd65f03c0) return 0;   /* add x0, x0, #n; ret */
    if (!peek(posture + ((code[0] >> 10) & 0xfff), at, 8)) return 0;
    return at[0] > -5000 && at[0] < 5000 && at[1] > -5000 && at[1] < 5000;
}

/* The last stock is lost in the frame that ends the fight: it is seen only after it. */
static int stocks_of(uint64_t entry) {
    uint64_t info = 0;
    uint32_t stocks = 100;
    return peek(entry + 0xf8, &info, 8) && info && peek(info + 0xd8, &stocks, 4) && stocks < 100 ? (int)stocks : 255;
}

static void near_sample(Spatial *s) {
    static uint8_t fought;   /* who was in it */
    uint64_t manager = 0, impl = 0, entry[8];
    uint8_t fight = 0;
    memset(s, 0, sizeof *s);
    memset(s->stocks, 255, sizeof s->stocks);
    s->arena = (uint32_t)arena;
    s->opened = (uint32_t)opened;
    if (s->opened) display_sample(s);
    if (!peek(fighters, &manager, 8) || !peek(manager, &impl, 8) ||
        !peek(impl + 0xd2, &fight, 1) || !peek(impl + 0x20, entry, sizeof entry)) { fought = 0; return; }
    if (!fight) {
        uint8_t there = 0;
        for (int i = 0; i < 8; i++) if (entry[i]) there |= (uint8_t)(1u << i);
        if (fought && there == fought) { s->over = there; for (int i = 0; i < 8; i++) s->left[i] = (uint8_t)(entry[i] ? stocks_of(entry[i]) : 255); }
        else fought = 0;
        return;
    }
    fought = 0;
    for (int i = 0; i < 8; i++) if (entry[i]) {
        int dead = 0;
        int stocks = stocks_of(entry[i]);
        fought |= (uint8_t)(1u << i);
        s->present |= (uint8_t)(1u << i);
        if (place(entry[i], s->xy[i], &dead)) s->positioned |= (uint8_t)(1u << i);
        if (dead) s->dead |= (uint8_t)(1u << i);
        if (!stocks) s->out |= (uint8_t)(1u << i);
        s->stocks[i] = (uint8_t)stocks;
    }
    uint64_t camera = 0, at = 0;
    float z[4];
    if (peek(CAMERA_ROOT, &camera, 8) && peek(camera, &at, 8) && peek(at + 0xc30, z, sizeof z)
        && z[0] > -5000 && z[1] < 5000 && z[2] < 5000 && z[3] > -5000 && z[1] - z[0] > 100 && z[2] - z[3] > 100) memcpy(s->zone, z, sizeof z);
}

static DWORD WINAPI near_run(void *unused) {
    (void)unused;
    for (;;) {
        Spatial frame;
        near_sample(&frame);
        frame.at = (uint32_t)GetTickCount64();
        InterlockedIncrement(&near_out->sequence);
        near_out->frame = frame;
        InterlockedIncrement(&near_out->sequence);
        Sleep(50);
    }
}

static void near_start(void) {
    char name[40];
    HANDLE t, m;
    fighters = api->address("_ZN3lib9SingletonIN3app14FighterManagerEE9instance_E");
    if (!fighters) return;
    snprintf(name, sizeof name, "Local\\osf_near_%lu", GetCurrentProcessId());
    m = CreateFileMappingA(INVALID_HANDLE_VALUE, NULL, PAGE_READWRITE, 0, sizeof(Near), name);
    if (!m || GetLastError() == ERROR_ALREADY_EXISTS || !(near_out = MapViewOfFile(m, FILE_MAP_WRITE, 0, 0, sizeof(Near)))) return;
    memcpy(near_out->mark, "OSN3", 4);
    t = CreateThread(NULL, 0, near_run, NULL, 0, NULL);
    if (t) CloseHandle(t);
}

static int same_code(uint64_t a, const uint32_t code[4]) { uint32_t now[4]; return peek(a, now, sizeof now) && !memcmp(now, code, sizeof now); }

__declspec(dllexport) void mod_init(const HookApi *a) {
    static const char *const WAYS[] = {"menus", "host", "join", "watch", "near"};
    char text[16] = "";
    DWORD n = GetEnvironmentVariableA("OSF_ROUTE", text, sizeof text);
    SetEnvironmentVariableA("OSF_ROUTE", NULL);   /* (first of all, also when it is no use: once is once) */
    int title = GetEnvironmentVariableA("OSF_TITLE", NULL, 0) != 0;
    SetEnvironmentVariableA("OSF_TITLE", NULL);
    if (!n) return;
    char mods[1100] = "";
    if (GetEnvironmentVariableA("SSBU_MODS", mods, sizeof mods) >= sizeof mods) mods[0] = 0;
    SetEnvironmentVariableA("SSBU_MODS", NULL);   /* (set together with it: the game's own next start is a plain one) */
    if (a->version != 1 || a->size < sizeof(HookApi)) return;
    api = a;
    way = -1;
    for (int i = 0; n < sizeof text && i < 5; i++) if (!strcmp(text, WAYS[i])) way = i;
    if (way < 0) { say("not understood: the menus are the player's", ""); return; }
    ldn_state = api->address("_ZN2nn3ldn8GetStateEv");
    int same = ldn_state != 0;
    for (size_t i = 0; i < sizeof CODE / sizeof *CODE; i++) same = same && same_code(CODE[i].at, CODE[i].code);
    if (!same) { say("another game version: the menus are the player's", ""); return; }
    near_start();
    if (mods[0]) { SetEnvironmentVariableA("SSBU_MODS", mods); SetEnvironmentVariableA("OSF_ROUTE", "near"); }   /* (its settings menu starts it again: friends in the menus there too, and nothing is walked) */
    if (way == PLAYED) {   /* (a game that the launcher's PLAY started: nothing is pressed, no menu is looked at) */
        if (near_out && same_code(ARENA_ID, ID_CODE) && same_code(ARENA_LEFT, LEFT_CODE)) {
            int id = api->install(ARENA_LEFT, arena_left, NULL, &left_orig);
            if (id && !api->install(ARENA_ID, arena_id, NULL, &id_orig)) api->remove(id);
            else if (id && same_code(ARENA_JOIN, JOIN_CODE) && same_code(JOIN_ANSWER[0], ANSWER_CODE) && same_code(JOIN_ANSWER[1], ANSWER_CODE)
                     && api->install(JOIN_ANSWER[0], arena_answer, &answer_orig[0], &answer_orig[0])
                     && api->install(JOIN_ANSWER[1], arena_answer, &answer_orig[1], &answer_orig[1])) api->install(ARENA_JOIN, arena_join, NULL, &join_orig);
        }
        friends_start(api);
        if (title && (pad_id = api->install(PAD_SET, pad_set, NULL, &pad_orig)) != 0) InterlockedExchange(&on, 1);
        else InterlockedExchange(&over, 1);
        say("on: ", text);
        return;
    }
    scan_id = api->install(ROOM_SCAN, room_scan, NULL, &scan_orig);
    pad_id = scan_id ? api->install(PAD_SET, pad_set, NULL, &pad_orig) : 0;
    if (!pad_id) { say("no hook: ", api->error()); end("nothing is walked"); return; }
    InterlockedExchange(&on, 1);
    say("on: ", text);
}
