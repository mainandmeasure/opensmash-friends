/* SPDX-License-Identifier: GPL-3.0-or-later
 * The friends' drop-down's controller: the - button opens it in the game's menus (companion\DropMenu.cs says when, and what is in
 * it; route\hud.c draws it). (part of menu.c, which includes it)
 *
 * It is read where the game keeps what its controllers said, so a keyboard is as good as any controller. While it is open the game
 * gets nothing of that one controller. It never opens in a match: there nothing is read at all. */

enum { D_EVENTS = 32, D_PADS = 8, D_AGAIN_MS = 380, D_NEXT_MS = 130, D_IDLE_MS = 120000, D_FAR = 18000, D_NEAR = 9000 };
enum { DB_A = 1, DB_B = 2, DB_X = 4, DB_L = 1 << 6, DB_R = 1 << 7, DB_ZL = 1 << 8, DB_PLUS = 1 << 10, DB_MINUS = 1 << 11, DB_LEFT = 1 << 12, DB_UP = 1 << 13, DB_RIGHT = 1 << 14, DB_DOWN = 1 << 15,
       DB_WAYS = DB_LEFT | DB_UP | DB_RIGHT | DB_DOWN, DB_STICKS = 0xff << 16, DB_RSTICK = 0xf << 20 };
enum { DE_UP = 1, DE_DOWN, DE_LEFT, DE_RIGHT, DE_YES, DE_BACK, DE_PREV, DE_NEXT, DE_MORE, DE_POP };

enum { DP_MINUS, DP_INBOX, DP_INVITE, DP_ARENA, DP_FRIENDS, DP_MENU };

typedef struct DropShared {
    char mark[4];               /* "OSD1" */
    volatile LONG there_at;     /* the companion's tick: with none for 3 seconds nothing is taken */
    volatile LONG may;          /* the companion's: - opens it now */
    volatile LONG close;        /* the companion's: a number that changes closes it */
    volatile LONG pass;         /* the companion's: it stays open and waits: the game's keyboard is there */
    volatile LONG open;         /* ours: how often it was opened; odd while it is */
    volatile LONG events;       /* ours: how many there were; the last ones are in event[] */
    volatile LONG top;          /* ours: the tick at which the main menu's first screen was there last */
    volatile LONG sound;        /* the companion's: the game's own sound with that number is played */
    volatile LONG page;         /* ours: what it was opened for (DP_), written before `open` */
    volatile LONG zl;           /* the companion's: ZL opens it too, at the friends to invite */
    volatile LONG panel;        /* ours: the game's right panel is open, over its tiles */
    volatile LONG mouse, position, click, wheel;
    volatile LONG event[D_EVENTS];
    char scene[32];             /* ours: the game's own name of what is on the screen */
    volatile LONG vote;         /* the companion's: a rematch is asked for, - answers it */
    volatile LONG tv_full;      /* the companion's: full-screen TV watch mode (D-pad layout/swap, right stick pop-out, B back) */
} DropShared;

static struct {
    DropShared *shared;
    struct { uint64_t pad; uint32_t was, eat, sticks; int rstick, rstick_eat; } pad[D_PADS];   /* eat: held as it closed, not the game's until let go */
    uint64_t owner, last;       /* last: the controller that pressed A last */
    volatile LONG ask;          /* something of the game's own opens it (DP_), 0: nothing */
    uint32_t was, moved, again, ask_at;
    LONG close;
    int rest;
} drop;
static SRWLOCK drop_lock = SRWLOCK_INIT;

static void drop_event(int what, uint32_t now) {
    DropShared *s = drop.shared;
    s->event[(uint32_t)s->events % D_EVENTS] = what;
    MemoryBarrier();
    InterlockedIncrement(&s->events);
    drop.moved = now;
}
static int drop_there(uint32_t now) { DropShared *s = drop.shared; return s && s->there_at && (int32_t)(now - (uint32_t)s->there_at) < 3000; }
static int drop_wanted(void) { return drop_there((uint32_t)GetTickCount64()) && (drop.shared->may || drop.shared->tv_full || drop.ask || drop.owner || drop.shared->open & 1); }
/* a button of the game's own menus opens it there; 0: the companion is not there, and the game does what it always did */
static int drop_ask(int page, uint32_t now) {
    if (!drop_there(now) || !drop.shared->may) return 0;
    drop.ask_at = now;
    InterlockedExchange(&drop.ask, page);
    return 1;
}
static int drop_far(int x, int y, int far_) { return x > far_ || x < -far_ || y > far_ || y < -far_; }

static void drop_step(uint64_t *x, int fight, uint32_t now) {   /* x: the controller, its buttons, its sticks (left across, left up, right, right) */
    DropShared *s = drop.shared;
    uint32_t b = (uint32_t)x[1], ways;
    int across = (int32_t)x[2], up = (int32_t)x[3], k = 0;
    while (k < D_PADS && drop.pad[k].pad && drop.pad[k].pad != x[0]) k++;
    if (k == D_PADS) return;
    if (!drop.pad[k].pad) { drop.pad[k].pad = x[0]; drop.pad[k].was = ~0u; }   /* (what is held as it is seen for the first time opens nothing) */
    uint32_t fresh = b & ~drop.pad[k].was;
    drop.pad[k].was = b;
    if (drop.owner == x[0]) {
        if (!drop_there(now) || fight || s->close != drop.close || (!s->pass && now - drop.moved > D_IDLE_MS) || !(s->open & 1)) {
            if (s->open & 1) InterlockedIncrement(&s->open);
            drop.owner = 0; drop.pad[k].eat = b; drop.pad[k].sticks = drop_far(across, up, D_NEAR) ? now | 1 : 0;
        } else if (s->pass) { drop.moved = now; drop.was = ~0u; drop.rest = 1; }   /* (the keyboard reads the controller itself; the menu behind it gets nothing) */
        else {
            int ax = across < 0 ? -across : across, ay = up < 0 ? -up : up;
            uint32_t v = b & (DB_A | DB_B | DB_X | DB_L | DB_R | DB_PLUS | DB_MINUS | DB_WAYS);
            if (!(v & DB_WAYS) && drop_far(across, up, drop.was & DB_WAYS ? D_NEAR : D_FAR)) v |= ax > ay ? across < 0 ? DB_LEFT : DB_RIGHT : up < 0 ? DB_DOWN : DB_UP;
            if (drop.rest) { if (v & DB_WAYS || drop_far(across, up, D_NEAR)) v &= ~(uint32_t)DB_WAYS; else drop.rest = 0; }
            fresh = v & ~drop.was; ways = v & DB_WAYS;
            int again = ways && !(fresh & ways) && (int32_t)(now - drop.again) >= 0;
            if (fresh & ways) drop.again = now + D_AGAIN_MS; else if (again) drop.again = now + D_NEXT_MS;
            uint32_t go = again ? ways : fresh & ways;
            drop.was = v;
            if (fresh & (DB_MINUS | DB_PLUS)) InterlockedIncrement(&s->open);   /* (closed: the next reading lets go of it) */
            else if (fresh & DB_B) drop_event(DE_BACK, now);
            else if (fresh & DB_A) drop_event(DE_YES, now);
            else if (fresh & DB_X) drop_event(DE_MORE, now);
            else if (fresh & DB_L) drop_event(DE_PREV, now);
            else if (fresh & DB_R) drop_event(DE_NEXT, now);
            else if (go) drop_event(go & DB_UP ? DE_UP : go & DB_DOWN ? DE_DOWN : go & DB_LEFT ? DE_LEFT : DE_RIGHT, now);
        }
        x[1] = x[2] = x[3] = x[4] = x[5] = 0;
        return;
    }
    drop.pad[k].eat &= b;
    x[1] &= ~(uint64_t)drop.pad[k].eat;
    if (drop.pad[k].sticks && (!drop_far(across, up, D_NEAR) || now - drop.pad[k].sticks > 600)) drop.pad[k].sticks = 0;
    if (drop.pad[k].sticks) { x[1] &= ~(uint64_t)DB_STICKS; x[2] = x[3] = 0; }
    if (!fight && !drop.owner && s->tv_full && drop_there(now)) {
        const uint32_t tv_mask = DB_LEFT | DB_RIGHT | DB_UP | DB_B;
        int rx = (int32_t)x[4], ry = (int32_t)x[5];
        int rfar = drop_far(rx, ry, drop.pad[k].rstick ? D_NEAR : D_FAR);
        int rfresh = rfar && !drop.pad[k].rstick;
        drop.pad[k].rstick = rfar;
        drop.pad[k].rstick_eat = drop_far(rx, ry, D_NEAR) ? 1 : 0;
        if (fresh & DB_B) drop_event(DE_BACK, now);
        else if (fresh & DB_LEFT) drop_event(DE_LEFT, now);
        else if (fresh & DB_RIGHT) drop_event(DE_RIGHT, now);
        else if (fresh & DB_UP) drop_event(DE_UP, now);
        else if (rfresh) drop_event(DE_POP, now);
        drop.pad[k].eat |= (b & (tv_mask | DB_RSTICK));
        x[1] &= ~(uint64_t)(tv_mask | DB_RSTICK);
        x[4] = x[5] = 0;
    } else {
        drop.pad[k].rstick = 0;
        if (drop.pad[k].rstick_eat) {
            if (!drop_far((int32_t)x[4], (int32_t)x[5], D_NEAR)) drop.pad[k].rstick_eat = 0;
            else { x[1] &= ~(uint64_t)DB_RSTICK; x[4] = x[5] = 0; }
        }
    }
    if (fresh & DB_A) drop.last = x[0];
    int page = -1;
    if (!fight && !drop.owner && s->may && s->zl && s->vote && (!drop.last || x[0] == drop.last)) page = DP_MINUS;
    else if (drop.ask) {   /* (the one who pressed has it; is that controller gone, the next one) */
        LONG pending = drop.ask;
        if (now - drop.ask_at > 1500 || fight || (!s->mouse && (pending == DP_MENU || pending == DP_INVITE))) InterlockedExchange(&drop.ask, 0);
        else if (x[0] == drop.last || now - drop.ask_at > 300) page = InterlockedExchange(&drop.ask, 0);
    } else if (fresh & DB_MINUS && !(b & (DB_L | DB_R))) page = DP_MINUS;
    else if (fresh & DB_ZL && s->zl) page = DP_INVITE;
    if (!drop.owner && page >= 0 && s->may && !fight && drop_there(now)) {
        s->page = page;
        drop.owner = x[0]; drop.was = ~0u; drop.rest = 1; drop.moved = now; drop.close = s->close;
        MemoryBarrier();
        if (!(s->open & 1)) InterlockedIncrement(&s->open);
        x[1] = x[2] = x[3] = x[4] = x[5] = 0;
    }
}

/* what the game itself calls the scene that is on the screen (OpenSmash finds its main menu the same way); "" between two */
#define SCENE_ROOT 0x710523cd78ull
static void drop_scene(void) {
    uint64_t q = 0, x = 0, p = 0;
    char name[32] = "";
    if (!drop.shared) return;
    if (!peek(SCENE_ROOT, &q, 8) || !peek(q + 0x20, &x, 8) || !peek(x + 0x60, &p, 8) || !peek(p + 0x10, name, 31)) name[0] = 0;
    for (int i = 0; i < 31 && name[i]; i++) if (name[i] < 32 || name[i] > 126) name[i] = 0;
    name[31] = 0;
    if (strcmp(name, drop.shared->scene)) {
        memcpy(drop.shared->scene, name, 32);
#ifdef OSF_DEV
        char line[80]; snprintf(line, sizeof line, "friends menu: scene \"%s\"", name); api->log(line);
#endif
    }
    if (drop.owner && !drop.shared->pass && (int32_t)((uint32_t)GetTickCount64() - drop.moved) > D_IDLE_MS + 1000) {   /* (its controller is gone) */
        AcquireSRWLockExclusive(&drop_lock);
        if (drop.shared->open & 1) InterlockedIncrement(&drop.shared->open);
        drop.owner = 0; memset(drop.pad, 0, sizeof drop.pad);
        ReleaseSRWLockExclusive(&drop_lock);
    }
}

/* the game's own sounds, played by its own menu */
static const char *drop_sound(void) {
    static const char *S[] = {"", "se_system_cursor", "se_system_fixed", "se_system_cancel", "se_system_page_change"};
    LONG n = drop.shared ? InterlockedExchange(&drop.shared->sound, 0) : 0;
    return n > 0 && n < 5 ? S[n] : "";
}

static void drop_start(void) {
    char name[64];
    snprintf(name, sizeof name, "Local\\osf_drop_%lu", GetCurrentProcessId());
    HANDLE map = CreateFileMappingA(INVALID_HANDLE_VALUE, NULL, PAGE_READWRITE, 0, sizeof(DropShared), name);
    DropShared *s = map ? MapViewOfFile(map, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(DropShared)) : NULL;
    if (s) { drop.shared = s; memcpy(s->mark, "OSD1", 4); }
}
