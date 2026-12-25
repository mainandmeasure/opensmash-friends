/* SPDX-License-Identifier: GPL-3.0-or-later
 * Friends in Smash's own menus: the game's friends list, and the search for friends' Battle Arenas.
 *
 * Part of osf_route.dll (route.c starts it). It changes no file and no netcode. What it knows comes from the companion, through
 * the shared memory Local\osf_list_<process>; without it, or in a game version whose code is not the one below, the game is as
 * always: 0 friends. The text, lines of UTF-8:
 *   f <id> <0 offline, 1 online, 2 plays online> <name>       id: 16 hex digits, the companion's own number for a friend
 *   a <id> <gathering>               an arena that this friend shares, on this very lobby server and lobby code
 *
 * The friend search is request 51 of the game server, which answers with nothing, for it knows no friends. It is sent as request 52
 * instead, the list of open arenas with room that Advanced Search uses, and the answer is cut down to the arenas in that text before
 * the game reads it. So the server still says which arenas are open, and joining is the game's own: passwords, room and lobby codes
 * count as ever. */
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <windows.h>

#include "friends.h"

/* Game 13.0.5 */
#define FRIENDS_TICK 0x71022dc3d0ull   /* looks at the notices of the friends service: 1 load the list again, 2 one friend */
#define FRIENDS_LOAD 0x7103756bf0ull   /* (the manager): GetFriendList for 300, the valid ones kept by account number */
#define FRIENDS_ROOT 0x710593b5f0ull   /* [[it]]: the manager; its user id first */
#define ASK_FRIENDS 0x71002503c0ull    /* request 51 (service, call, parameters, results) */
#define ASK_ARENAS 0x71002505c0ull     /* request 52, the same way */
#define PUT_CRITERIA 0x7100255f00ull   /* 52's parameters into the message (message, criteria) */
#define READ_FRIENDS 0x7100253ae0ull   /* 51's answer (message, call): a list of {account number, session} */
#define READ_ARENAS 0x7100253bb0ull    /* 52's answer: a list of sessions */
#define PUT_BYTES 0x71001d0460ull      /* (message, bytes, how many) */
static const struct { uint64_t at; uint32_t code[4]; } CODE[] = {
    {FRIENDS_TICK, {0xa9ba6ffc, 0xa90167fa, 0xa9025ff8, 0xa90357f6}}, {FRIENDS_LOAD, {0xd10243ff, 0xa9036ffc, 0xa90467fa, 0xa9055ff8}},
    {ASK_FRIENDS, {0xd10343ff, 0xa9095ff8, 0xa90a57f6, 0xa90b4ff4}}, {ASK_ARENAS, {0xd10343ff, 0xa9095ff8, 0xa90a57f6, 0xa90b4ff4}},
    {PUT_CRITERIA, {0xd10183ff, 0xa9025ff8, 0xa90357f6, 0xa9044ff4}}, {READ_FRIENDS, {0xd10143ff, 0xf90013f5, 0xa9034ff4, 0xa9047bfd}},
    {READ_ARENAS, {0xd10143ff, 0xf90013f5, 0xa9034ff4, 0xa9047bfd}},
};
/* nn::friends::Friend, 0x200 bytes: its own small functions read these */
#define FRIEND_SIZE 0x200
#define F_ID 0x10
#define F_NAME 0x18
#define F_STATUS 0x58
#define F_VALID 0x128
#define NAME_MAX 33   /* (with the 0 at the end) */

#define FRIENDS 299   /* (the search takes no more) */
#define ANSWER_MAX (1u << 20)
#define STALE_MS 30000

typedef struct Known { uint64_t id; uint32_t status, arena; char name[NAME_MAX]; } Known;

static const HookApi *api;
static SRWLOCK lock = SRWLOCK_INIT;
static Known known[FRIENDS];
static int count;
static volatile LONG version, loaded;      /* (of the list: what the file says, what the game has) */
/* OSL1: the companion writes turn (odd while it does), at (GetTickCount64), size and text; loads: how often the game took the list */
typedef struct List { char mark[4]; volatile LONG turn; uint32_t at, size; volatile LONG loads; char text[65516]; } List;
static List *shared;
static HookOrig list_orig, update_orig, tick_orig, ask_orig, criteria_orig, read_orig;
static __declspec(thread) int asking;      /* this thread is sending the friend search as request 52 */
static uint64_t calls[8];                  /* the calls whose answer is to be cut down */

static void say(const char *a, const char *b) { char t[200]; snprintf(t, sizeof t, "[friends list] %s%s", a, b); api->log(t); }

static int peek(uint64_t a, void *to, size_t n) {
    SIZE_T got = 0;
    return a >= 0x10000 && ReadProcessMemory(GetCurrentProcess(), (void *)(uintptr_t)a, to, n, &got) && got == n;
}

/* ---- the companion's text */

static void cut_name(char *to, const char *from) {
    size_t n = strcspn(from, "\r\n");
    if (n >= NAME_MAX) for (n = NAME_MAX - 1; n && ((unsigned char)from[n] & 0xC0) == 0x80; n--) { }
    memset(to, 0, NAME_MAX);
    memcpy(to, from, n);
}

/* how many friends: an old text has everybody offline, and no arenas */
static int read_text(char *text, int old, Known *to) {
    int n = 0;
    for (char *l = text; l && *l; l = strchr(l, '\n'), l = l ? l + 1 : l) {
        unsigned long long id; unsigned v; int at = 0;
        if (l[0] == 'f' && sscanf(l, "f %16llx %u %n", &id, &v, &at) == 2 && at && id && v <= 2 && n < FRIENDS) {
            Known *k = &to[n++];
            memset(k, 0, sizeof *k);
            k->id = id;
            k->status = old ? 0 : v;
            cut_name(k->name, l + at);
        } else if (l[0] == 'a' && !old && sscanf(l, "a %16llx %u", &id, &v) == 2 && v)
            for (int i = 0; i < n; i++) if (to[i].id == id) to[i].arena = v;
    }
    return n;
}

static DWORD WINAPI watch(void *arg) {
    static Known now[FRIENDS];
    static char text[sizeof shared->text + 1];
    (void)arg;
    for (;; Sleep(500)) {
        LONG turn = shared->turn;
        uint32_t size = shared->size, age = (uint32_t)GetTickCount64() - shared->at;
        if (!turn || (turn & 1) || size > sizeof shared->text) continue;
        memcpy(text, shared->text, size);
        MemoryBarrier();
        if (shared->turn != turn) continue;
        text[size] = 0;
        int n = read_text(text, age > STALE_MS && age < 0u - STALE_MS, now);
        AcquireSRWLockExclusive(&lock);
        int same = n == count;
        for (int i = 0; same && i < n; i++) same = now[i].id == known[i].id && now[i].status == known[i].status && !strcmp(now[i].name, known[i].name);
        memcpy(known, now, sizeof *known * (size_t)n);   /* (an arena alone is no reason to load the list again) */
        count = n;
        ReleaseSRWLockExclusive(&lock);
        if (!same) InterlockedIncrement(&version);
    }
}

/* ---- the friends service */

static void put_friend(uint64_t at, const uint64_t uid[2], const Known *k) {
    unsigned char *f = (unsigned char *)(uintptr_t)at;
    memset(f, 0, FRIEND_SIZE);
    memcpy(f, uid, 16);
    memcpy(f + F_ID, &k->id, 8);
    memcpy(f + F_NAME, k->name, NAME_MAX);
    memcpy(f + F_STATUS, &k->status, 4);
    f[F_VALID] = 1;
}

/* GetFriendList(int *found, Friend *to, const Uid &user, int offset, int room, const FriendFilter &) */
static void get_list(Ctx *c, void *user) {
    (void)user;
    uint64_t found = c->x[0], to = c->x[1], uid[2];
    int offset = (int)c->x[3], room = (int)c->x[4], n = 0;
    if (!peek(c->x[2], uid, sizeof uid) || offset < 0) { list_orig(c); return; }
    AcquireSRWLockShared(&lock);
    for (int i = offset; i < count && n < room; i++, n++) put_friend(to + (uint64_t)n * FRIEND_SIZE, uid, &known[i]);
    ReleaseSRWLockShared(&lock);
    *(int32_t *)(uintptr_t)found = n;
    c->x[0] = 0;
    InterlockedIncrement(&shared->loads);
    char t[32]; snprintf(t, sizeof t, "%d", n); say("the game loaded its list: ", t);
}

/* UpdateFriendInfo(Friend *to, const Uid &user, const NetworkServiceAccountId *ids, int count) */
static void update(Ctx *c, void *user) {
    (void)user;
    uint64_t to = c->x[0], ids = c->x[2], uid[2], id;
    int n = (int)c->x[3], done = 0;
    if (n < 1 || n > FRIENDS || !peek(c->x[1], uid, sizeof uid)) { update_orig(c); return; }
    AcquireSRWLockShared(&lock);
    for (int i = 0; i < n && peek(ids + 8ull * (unsigned)i, &id, 8); i++)
        for (int k = 0; k < count; k++) if (known[k].id == id) { put_friend(to + (uint64_t)i * FRIEND_SIZE, uid, &known[k]); done++; break; }
    ReleaseSRWLockShared(&lock);
    if (done == n) c->x[0] = 0; else update_orig(c);
}

/* What a notice of type 1 does, in the same place: the list changed, so it is loaded again. */
static void tick(Ctx *c, void *user) {
    (void)user;
    LONG now = version;
    uint64_t p, manager, uid[2];
    if (now != loaded && peek(FRIENDS_ROOT, &p, 8) && peek(p, &manager, 8) && peek(manager, uid, sizeof uid) && (uid[0] || uid[1])) {
        uint64_t kept[31];
        memcpy(kept, c->x, sizeof kept);
        c->x[0] = manager;
        api->call(c, FRIENDS_LOAD);
        memcpy(c->x, kept, sizeof kept);
        loaded = now;
    }
    tick_orig(c);
}

/* ---- friends' arenas */

static int arenas(void) {
    int n = 0;
    AcquireSRWLockShared(&lock);
    for (int i = 0; i < count; i++) n += known[i].arena != 0;
    ReleaseSRWLockShared(&lock);
    return n;
}

static void ask_friends(Ctx *c, void *user) {
    (void)user;
    if (!arenas()) { ask_orig(c); return; }   /* (nobody shares one: the server's empty answer is right) */
    uint64_t call = c->x[1];
    AcquireSRWLockExclusive(&lock);
    int free = 0;
    for (int i = 0; i < 8; i++) { if (calls[i] == call) { free = i; break; } if (!calls[i]) free = i; }
    calls[free] = call;
    ReleaseSRWLockExclusive(&lock);
    asking = 1;
    api->call(c, ASK_ARENAS);
    asking = 0;
    say("the friend search was sent as the list of open arenas", "");
}

/* everything: no attributes, no wishes, no room kept free */
static void put_criteria(Ctx *c, void *user) {
    (void)user;
    if (!asking) { criteria_orig(c); return; }
    static const unsigned char ANY[] = {0, 25, 0, 0, 0,   /* structure: version, length */
        0, 0, 0, 0,  1, 0, 0,  1, 0, 0,  1, 0, 0,  1, 0, 0,   /* no attributes; mode, fewest, most, system: "" */
        0, 0, 0,  0, 0, 0, 0,  1, 0};                       /* three switches, how to choose, 1 place free */
    c->x[1] = (uint64_t)(uintptr_t)ANY;
    c->x[2] = sizeof ANY;
    api->call(c, PUT_BYTES);
}

/* A structure of the answer: version, length, contents. 0: it does not fit */
static size_t part(const unsigned char *d, size_t left, uint32_t *length) {
    if (left < 5) return 0;
    memcpy(length, d + 1, 4);
    return *length <= left - 5 ? 5 + (size_t)*length : 0;
}

/* The menu shows an arena under Friends' Arenas only when its host is in the friends list, and it knows the host by the account number
 * in the arena's own data, which only the lobby knows. The companion has already said whose arena this is, so in the copy for the menu
 * that number becomes the friend's. d: a session's contents after the gathering: game mode, list of attributes, open, system, data; the
 * data is Pia's (20 bytes, with the length of the rest at 12 and 16), then 31, the host's number and name. 0: it is not that. */
#define DATA_VERSION 31
static size_t host_at(const unsigned char *d, size_t n) {
    uint32_t attributes, data, one, more;
    uint16_t made;
    if (n < 8) return 0;
    memcpy(&attributes, d + 4, 4);
    if (attributes > 64 || n < 17 + 4 * (size_t)attributes) return 0;
    size_t at = 13 + 4 * (size_t)attributes;
    memcpy(&data, d + at, 4);
    at += 4;
    if (data < 30 || data > n - at) return 0;
    memcpy(&one, d + at + 12, 4); memcpy(&more, d + at + 16, 4); memcpy(&made, d + at + 20, 2);
    return one >= 10 && (uint64_t)one + more + 20 == data && made == DATA_VERSION ? at + 22 : 0;
}

/* The answer to 52, and the same as an answer to 51 with the friends' arenas only: how long that is, 0 when it is not understood */
static int cut_arenas;   /* how many arenas those are: friends in the same one count once */
static size_t cut_answer(const unsigned char *d, size_t n, const Known *who, int whos, unsigned char *to, size_t room, int *kept) {
    uint32_t sessions, length;
    size_t at = 4, end = 4;
    *kept = cut_arenas = 0;
    if (n < 4 || room < 4) return 0;
    memcpy(&sessions, d, 4);
    for (uint32_t i = 0; i < sessions; i++) {
        size_t from = at, k = part(d + at, n - at, &length);
        if (k && !length) { at += k; k = part(d + at, n - at, &length); }   /* (an empty base comes first) */
        if (!k || length < 4) return 0;
        uint32_t gathering;
        memcpy(&gathering, d + at + 5, 4);
        at += k;
        if (!(k = part(d + at, n - at, &length))) return 0;
        size_t contents = at + 5, host = host_at(d + contents, length);
        at += k;
        int before = *kept;
        for (int w = 0; w < whos; w++) {
            if (who[w].arena != gathering) continue;   /* (two friends in one arena: an entry for each) */
            uint32_t whole = (uint32_t)(8 + at - from);
            if (room - end < 5 + (size_t)whole) return 0;
            to[end] = 0; memcpy(to + end + 1, &whole, 4); memcpy(to + end + 5, &who[w].id, 8); memcpy(to + end + 13, d + from, at - from);
            if (host) memcpy(to + end + 13 + (contents - from) + host, &who[w].id, 8);
            end += 5 + (size_t)whole;
            ++*kept;
        }
        cut_arenas += *kept != before;
    }
    memcpy(to, kept, 4);
    return end;
}

static void osf_shown(int kept);
/* The game's message: +0x08 broken, +0x10 its bytes {+0x10 where, +0x18 end, +0x28 begin}, +0x18 read so far */
static void read_arenas(Ctx *c, void *user) {
    (void)user;
    uint64_t message = c->x[0], call = c->x[1], bytes, at, where, end, begin;
    int ours = 0;
    AcquireSRWLockExclusive(&lock);
    for (int i = 0; i < 8; i++) if (call && calls[i] == call) { calls[i] = 0; ours = 1; }
    ReleaseSRWLockExclusive(&lock);
    if (!ours) { read_orig(c); return; }
    unsigned char *to = malloc(ANSWER_MAX);
    Known *who = malloc(sizeof known);
    size_t n = 0;
    int whos = 0, kept = 0;
    if (to && who && peek(message + 0x10, &bytes, 8) && peek(message + 0x18, &at, 8) && peek(bytes + 0x10, &where, 8) && peek(bytes + 0x18, &end, 8)
        && peek(bytes + 0x28, &begin, 8) && at <= end && end - at < ANSWER_MAX) {
        AcquireSRWLockShared(&lock);
        for (int i = 0; i < count; i++) if (known[i].arena) who[whos++] = known[i];
        ReleaseSRWLockShared(&lock);
        n = cut_answer((const unsigned char *)(uintptr_t)(where + begin + at), (size_t)(end - at), who, whos, to, ANSWER_MAX, &kept);
    }
    if (!n) { memset(to ? to : (unsigned char *)&kept, 0, 4); n = 4; kept = 0; say("the list of arenas was not understood: none is shown", ""); if (!to) { free(who); return; } }
    /* (the reader copies what it takes: the bytes are only lent) */
    uint64_t *b = (uint64_t *)(uintptr_t)bytes, *m = (uint64_t *)(uintptr_t)message;
    b[2] = (uint64_t)(uintptr_t)to; b[3] = n; b[5] = 0; m[3] = 0;
    api->call(c, READ_FRIENDS);
    b[2] = where; b[3] = end; b[5] = begin; m[3] = end;
    free(to);
    free(who);
    osf_shown(kept ? cut_arenas : 0);
    char t[40]; snprintf(t, sizeof t, "%d", kept); say("friends' arenas shown: ", t);
}

/* for the walk to a friend's arena (menu.c): how many arenas the friends share now, how many the last answer showed, and how many
 * answers there were */
static volatile LONG shown, answers;
__declspec(dllexport) void osf_arenas(long *now, long *last, long *times) { *now = arenas(); *last = shown; *times = answers; }

static void osf_shown(int kept) { InterlockedExchange(&shown, kept); InterlockedIncrement(&answers); }

static int same_code(uint64_t a, const uint32_t code[4]) { uint32_t now[4]; return peek(a, now, sizeof now) && !memcmp(now, code, sizeof now); }

void friends_start(const HookApi *a) {
    char name[40];
    api = a;
    for (size_t i = 0; i < sizeof CODE / sizeof *CODE; i++) if (!same_code(CODE[i].at, CODE[i].code)) { say("another game version: no friends in the game's menus", ""); return; }
    const struct { uint64_t at; const char *name; HookFn fn; HookOrig *orig; } HOOKS[] = {
        {0, "_ZN2nn7friends13GetFriendListEPiPNS0_6FriendERKNS_7account3UidEiiRKNS0_12FriendFilterE", get_list, &list_orig},
        {0, "_ZN2nn7friends16UpdateFriendInfoEPNS0_6FriendERKNS_7account3UidEPKNS3_23NetworkServiceAccountIdEi", update, &update_orig},
        {FRIENDS_TICK, 0, tick, &tick_orig}, {ASK_FRIENDS, 0, ask_friends, &ask_orig}, {PUT_CRITERIA, 0, put_criteria, &criteria_orig},
        {READ_ARENAS, 0, read_arenas, &read_orig},
    };
    snprintf(name, sizeof name, "Local\\osf_list_%lu", GetCurrentProcessId());
    HANDLE m = CreateFileMappingA(INVALID_HANDLE_VALUE, NULL, PAGE_READWRITE, 0, sizeof(List), name);
    if (!m || GetLastError() == ERROR_ALREADY_EXISTS || !(shared = MapViewOfFile(m, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(List)))) return;
    int ids[6] = {0};
    for (int i = 0; i < 6; i++) {
        ids[i] = HOOKS[i].name ? api->install_name(HOOKS[i].name, HOOKS[i].fn, NULL, HOOKS[i].orig) : api->install(HOOKS[i].at, HOOKS[i].fn, NULL, HOOKS[i].orig);
        if (ids[i] > 0) continue;
        say("no hook, so none at all: ", api->error());
        while (i-- > 0) api->remove(ids[i]);
        return;
    }
    memcpy(shared->mark, "OSL1", 4);   /* (last: the companion writes only where the game listens) */
    HANDLE t = CreateThread(NULL, 0, watch, NULL, 0, NULL);
    if (t) CloseHandle(t);
    say("on", "");
}
