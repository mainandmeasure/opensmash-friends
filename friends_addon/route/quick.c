/* SPDX-License-Identifier: GPL-3.0-or-later
 * The quick menu's controller: Start held opens it (companion\QuickMenu.cs says what is in it, route\hud.c draws it).
 * (part of menu.c, which includes it)
 *
 * It is read where the game reads its controllers, in SDL, and not in the game: what the menu takes never becomes anybody's
 * input, so in an online fight every PC sees the same thing, a player who lets go of the controller. A short press of Start
 * reaches the game when it is let go (so a hold never pauses); with another button it goes through at once. Without the
 * companion everything goes through as it is. */

enum { Q_BUTTONS = 26, Q_AXES = 6, Q_PADS = 8, Q_EVENTS = 32 };
enum { Q_SOUTH = 1, Q_EAST = 2, Q_START = 1 << 6, Q_UP = 1 << 11, Q_DOWN = 1 << 12, Q_LEFT = 1 << 13, Q_RIGHT = 1 << 14 };
enum { QE_UP = 1, QE_DOWN, QE_LEFT, QE_RIGHT, QE_YES, QE_BACK };
enum { Q_HOLD_MS = 2000, Q_TAP_MS = 80, Q_IDLE_MS = 15000, Q_AGAIN_MS = 380, Q_NEXT_MS = 130, Q_FAR = 18000, Q_NEAR = 9000, Q_STICK_MS = 600, Q_GAP_MS = 20 };

typedef struct QuickShared {
    char mark[4];               /* "OSQ1" */
    volatile LONG there_at;     /* the companion's tick: with none for 3 seconds nothing is taken */
    volatile LONG labels;       /* the companion's: controllers.ini has layout = labels, A is where the letter is */
    volatile LONG close;        /* the companion's: a number that changes closes the menu */
    volatile LONG held_since;   /* ours: Start is held since then (0: it is not) */
    volatile LONG open;         /* ours: how often it was opened; odd while it is */
    volatile LONG events;       /* ours: how many there were; the last ones are in event[] */
    volatile LONG hold_ms;
    volatile LONG event[Q_EVENTS];
} QuickShared;

typedef struct QuickRaw { uint32_t buttons; int axis[Q_AXES]; } QuickRaw;
typedef struct QuickPad { void *pad; int state; uint32_t at, eat, sticks; } QuickPad;   /* eat: held as the menu closed, not the game's until let go; sticks: since when they are not either */
enum { QS_IDLE, QS_HELD, QS_THROUGH, QS_TAP };
static struct {
    QuickShared *shared;
    QuickPad pad[Q_PADS], *owner;
    uint32_t was, moved, again;   /* the owner's buttons of the last look; its last event; when a held direction counts again */
    LONG close;
    int rest;                     /* a direction held since before it opened chooses nothing */
} quick;

static void quick_event(int what, uint32_t now) {
    QuickShared *s = quick.shared;
    s->event[(uint32_t)s->events % Q_EVENTS] = what;
    MemoryBarrier();
    InterlockedIncrement(&s->events);
    quick.moved = now;
}
static int quick_far(const QuickRaw *r) { return r->axis[0] > Q_NEAR || r->axis[0] < -Q_NEAR || r->axis[1] > Q_NEAR || r->axis[1] < -Q_NEAR; }
static void quick_shut(QuickPad *p, const QuickRaw *raw, uint32_t now) {
    if (quick.shared->open & 1) InterlockedIncrement(&quick.shared->open);
    if (p) { p->state = QS_IDLE; p->eat = raw->buttons; p->sticks = quick_far(raw) ? now | 1 : 0; }
    quick.owner = NULL;
}

/* what the game gets of that controller now */
static QuickRaw quick_step(QuickPad *p, QuickRaw raw, uint32_t now) {
    static const QuickRaw none = {0};
    QuickShared *s = quick.shared;
    int there = (int32_t)(now - (uint32_t)s->there_at) < 3000 && s->there_at;
    if (quick.owner != p) {
        p->eat &= raw.buttons;
        raw.buttons &= ~p->eat;
        if (p->sticks && (!quick_far(&raw) || now - p->sticks > Q_STICK_MS)) p->sticks = 0;
        if (p->sticks) raw.axis[0] = raw.axis[1] = 0;
    }
    int start = !!(raw.buttons & Q_START), others = !!(raw.buttons & ~(uint32_t)Q_START);
    QuickRaw out = raw;
    if (quick.owner == p) {
        uint32_t b = raw.buttons & (Q_SOUTH | Q_EAST | Q_START | Q_UP | Q_DOWN | Q_LEFT | Q_RIGHT);
        int x = raw.axis[0], y = raw.axis[1], ax = x < 0 ? -x : x, ay = y < 0 ? -y : y;
        int far_ = quick.was & (Q_UP | Q_DOWN | Q_LEFT | Q_RIGHT) ? Q_NEAR : Q_FAR;
        if (!(b & (Q_UP | Q_DOWN | Q_LEFT | Q_RIGHT)) && (ax > far_ || ay > far_)) b |= ax > ay ? x < 0 ? Q_LEFT : Q_RIGHT : y < 0 ? Q_UP : Q_DOWN;
        if (quick.rest) { if (quick_far(&raw) || b & (Q_UP | Q_DOWN | Q_LEFT | Q_RIGHT)) b &= ~(uint32_t)(Q_UP | Q_DOWN | Q_LEFT | Q_RIGHT); else quick.rest = 0; }
        uint32_t fresh = b & ~quick.was, ways = b & (Q_UP | Q_DOWN | Q_LEFT | Q_RIGHT);
        int again = ways && !(fresh & ways) && (int32_t)(now - quick.again) >= 0;
        if (fresh & ways) quick.again = now + Q_AGAIN_MS; else if (again) quick.again = now + Q_NEXT_MS;
        uint32_t go = again ? ways : fresh & ways;
        quick.was = b;
        if (!there || s->close != quick.close || now - quick.moved > Q_IDLE_MS) quick_shut(p, &raw, now);
        else if (fresh & (Q_START | (s->labels ? Q_EAST : Q_SOUTH))) { quick_event(QE_BACK, now); quick_shut(p, &raw, now); }
        else if (fresh & (s->labels ? Q_SOUTH : Q_EAST)) quick_event(QE_YES, now);
        else if (go) quick_event(go & Q_UP ? QE_UP : go & Q_DOWN ? QE_DOWN : go & Q_LEFT ? QE_LEFT : QE_RIGHT, now);
        return none;
    }
    switch (p->state) {
    case QS_THROUGH:
        if (!start) p->state = QS_IDLE;
        break;
    case QS_TAP:
        if (now - p->at < (start ? (uint32_t)Q_GAP_MS : Q_TAP_MS)) { out.buttons |= Q_START; break; }
        p->state = QS_IDLE;   /* fall through */
    case QS_IDLE:
        if (!start) break;
        if (!there || others || quick.owner || s->held_since) { p->state = QS_THROUGH; break; }
        p->state = QS_HELD; p->at = now;
        InterlockedExchange(&s->held_since, (LONG)(now | 1));
        out.buttons &= ~(uint32_t)Q_START;
        break;
    case QS_HELD:
        if (start && !others && there && now - p->at < Q_HOLD_MS) { out.buttons &= ~(uint32_t)Q_START; break; }
        InterlockedExchange(&s->held_since, 0);
        if (!start) { p->state = QS_TAP; p->at = now; out.buttons |= Q_START; }
        else if (others || !there) p->state = QS_THROUGH;
        else {
            quick.owner = p; quick.was = Q_START; quick.rest = 1; quick.moved = now; quick.close = s->close;
            InterlockedIncrement(&s->open);
            return none;
        }
    }
    return out;
}

/* ---- SDL: each of its functions is a jump to an address in a table of its own, and ours stands there now */
typedef unsigned char (__cdecl *QuickButton)(void *pad, int button);
typedef short (__cdecl *QuickAxis)(void *pad, int axis);
static QuickButton quick_button_o;
static QuickAxis quick_axis_o;
static __declspec(thread) void *quick_now;     /* the controller that is being read: the game asks for all of it, from button 0 on */
static __declspec(thread) QuickRaw quick_out;
static SRWLOCK quick_lock = SRWLOCK_INIT;

static unsigned char __cdecl quick_button(void *pad, int button) {
    if (button == 0 && pad) {
        QuickRaw raw = {0};
        QuickPad *p = NULL;
        for (int i = 0; i < Q_BUTTONS; i++) if (quick_button_o(pad, i)) raw.buttons |= 1u << i;
        for (int i = 0; i < Q_AXES; i++) raw.axis[i] = quick_axis_o(pad, i);
        AcquireSRWLockExclusive(&quick_lock);
        for (int i = 0; i < Q_PADS && !p; i++) if (quick.pad[i].pad == pad) p = &quick.pad[i];
        for (int i = 0; i < Q_PADS && !p; i++) if (!quick.pad[i].pad) { p = &quick.pad[i]; p->pad = pad; }
        quick_out = p ? quick_step(p, raw, (uint32_t)GetTickCount64()) : raw;
        ReleaseSRWLockExclusive(&quick_lock);
        quick_now = pad;
    }
    return pad && pad == quick_now && button >= 0 && button < Q_BUTTONS ? (unsigned char)(quick_out.buttons >> button & 1) : quick_button_o(pad, button);
}
static short __cdecl quick_axis(void *pad, int axis) { return pad && pad == quick_now && axis >= 0 && axis < Q_AXES ? (short)quick_out.axis[axis] : quick_axis_o(pad, axis); }

/* where that function's address stands; NULL: it does not look like that */
static void *volatile *quick_table(HMODULE sdl, const char *name) {
    unsigned char *f = (unsigned char *)(void *)GetProcAddress(sdl, name), code[7];
    int32_t far_;
    if (!f || !peek((uint64_t)f, code, 7) || code[0] != 0x48 || code[1] != 0xff || code[2] != 0x25) return NULL;
    memcpy(&far_, code + 3, 4);
    MEMORY_BASIC_INFORMATION m;
    void *at = f + 7 + far_;
    if (!VirtualQuery(at, &m, sizeof m) || m.AllocationBase != (void *)sdl || !(m.Protect & (PAGE_READWRITE | PAGE_WRITECOPY))) return NULL;
    return at;
}

static DWORD WINAPI quick_watch(void *user) {
    HMODULE sdl;
    int (__cdecl *version)(void);
    (void)user;
    while (!(sdl = GetModuleHandleA("SDL3.dll"))) Sleep(200);
    if ((version = (int (__cdecl *)(void))(void *)GetProcAddress(sdl, "SDL_GetVersion"))) version();   /* (its table is filled by the first call of any) */
    void *volatile *b = quick_table(sdl, "SDL_GetGamepadButton"), *volatile *a = quick_table(sdl, "SDL_GetGamepadAxis");
    if (!version || !a || !b || !*a || !*b) { api->log("friends menu: no quick menu with this SDL"); return 0; }
    quick_axis_o = (QuickAxis)*a; quick_button_o = (QuickButton)*b;
    MemoryBarrier();
    InterlockedExchangePointer(a, (void *)quick_axis);
    InterlockedExchangePointer(b, (void *)quick_button);
    memcpy(quick.shared->mark, "OSQ1", 4);
    api->log("friends menu: hold Start for the quick menu");
    /* a controller that was pulled out says nothing more: what it held is let go */
    for (LONG was = 0;; Sleep(500)) {
        LONG held = quick.shared->held_since;
        AcquireSRWLockExclusive(&quick_lock);
        uint32_t now = (uint32_t)GetTickCount64();
        if (held && held == was && now - (uint32_t)held > Q_HOLD_MS + 1000) { quick.shared->held_since = 0; memset(quick.pad, 0, sizeof quick.pad); quick.owner = NULL; }
        if (quick.owner && now - quick.moved > Q_IDLE_MS + 1000) { quick_shut(NULL, NULL, now); memset(quick.pad, 0, sizeof quick.pad); }
        ReleaseSRWLockExclusive(&quick_lock);
        was = held;
    }
}

static void quick_start(void) {
    char name[64];
    snprintf(name, sizeof name, "Local\\osf_quick_%lu", GetCurrentProcessId());
    HANDLE map = CreateFileMappingA(INVALID_HANDLE_VALUE, NULL, PAGE_READWRITE, 0, sizeof(QuickShared), name);
    if (!(quick.shared = map ? MapViewOfFile(map, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(QuickShared)) : NULL)) return;
    quick.shared->hold_ms = Q_HOLD_MS;
    CloseHandle(CreateThread(NULL, 0, quick_watch, NULL, 0, NULL));
}

#ifdef OSF_DEV
/* start.txt: "S 2100 0 50 D 60 ...": a controller of the tests' own: S Start, A, B, U D L R, 0 nothing; and for how many ms */
static DWORD WINAPI quick_try(void *user) {
    char path[MAX_PATH], text[400];
    (void)user;
    snprintf(path, sizeof path, "%s\\start.txt", getenv("OSF_DEV_DIR"));
    for (;; Sleep(100)) {
        FILE *f = fopen(path, "rb");
        if (!f) continue;
        text[fread(text, 1, sizeof text - 1, f)] = 0;
        fclose(f); DeleteFileA(path);
        memcpy(quick.shared->mark, "OSQ1", 4);
        for (char *t = strtok(text, " \r\n"); t; t = strtok(NULL, " \r\n")) {
            static const char KEY[] = "SABUDLR0"; static const uint32_t BIT[] = {Q_START, Q_EAST, Q_SOUTH, Q_UP, Q_DOWN, Q_LEFT, Q_RIGHT, 0};
            const char *k = strchr(KEY, *t), *ms = strtok(NULL, " \r\n");
            QuickRaw r = {k ? BIT[k - KEY] : 0};
            for (uint32_t from = GetTickCount(); ms && GetTickCount() - from < (uint32_t)atoi(ms); Sleep(4)) { AcquireSRWLockExclusive(&quick_lock); quick_step(&quick.pad[Q_PADS - 1], r, GetTickCount()); ReleaseSRWLockExclusive(&quick_lock); }
        }
    }
}
#endif
