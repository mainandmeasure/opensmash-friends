/* The menu walk (route\route.c) against a made-up game: its screens, rows, rooms and controller lie at the addresses the walk
 * reads, and answer the buttons as the game's menus do. No game runs; the clock is the test's own.
 *   clang-cl /winsysroot <OpenSmash>\deps\msvc test_route.c -fuse-ld=lld && test_route.exe      (tests\test_route.cmd) */
#include <windows.h>
static ULONGLONG clock_now;
#define GetTickCount64() clock_now
#include "../route/route.c"
#undef GetTickCount64

static void nothing(Ctx *c) { (void)c; }
void friends_start(const HookApi *a) { (void)a; }   /* (tests\test_friends.c has that part) */
static int bad, removes, remove_says = 1, hooks_ok = 1;
static char logged[8000];
static HookFn pad_fn, scan_fn;
/* the made-up game */
static struct Game { char scene[32]; int dash, row, list, lrow, dialog, eat, ldn, remembered; uint64_t got; int presses, blind; } g;
static uint64_t pad, local;
static int host_way;

static void Check(int ok, const char *what) { printf("%s %s\n", ok ? "PASS" : "FAIL", what); if (!ok) { bad++; printf("     log: %s", logged); } }
static void put(uint64_t a, uint64_t v, int n) { memcpy((void *)(uintptr_t)a, &v, n); }
static void room(uint64_t a) { if (!VirtualAlloc((void *)(uintptr_t)(a & ~0xffffull), 0x20000, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE) && GetLastError() != ERROR_INVALID_ADDRESS) { printf("no memory at %llx\n", (unsigned long long)a); exit(9); } }
#define HEAP 0x6000000000ull

static void show(void) {   /* the game's state, where the walk reads it */
    put(SCENE_ROOT, HEAP, 8); put(HEAP + 0x20, HEAP + 0x100, 8); put(HEAP + 0x100 + 0x60, HEAP + 0x200, 8);
    strcpy((char *)(uintptr_t)(HEAP + 0x210), g.scene);
    put(DASH_ROOT, HEAP + 0x1000, 8); put(HEAP + 0x1308, HEAP + 0x2000, 8); put(HEAP + 0x2080, HEAP + 0x3000, 8);
    put(HEAP + 0x3008, g.dialog ? 0x7101000000ull : g.dash ? DASH_OPEN : DASH_CLOSED, 8); put(HEAP + 0x3098, g.dialog ? 9 : g.dash ? 3 : 2, 4); put(HEAP + 0x31e0, g.row, 4);
    put(LIST_ROOT, HEAP + 0x4000, 8); put(HEAP + 0x4080, HEAP + 0x5000, 8);
    put(HEAP + 0x5068, g.dialog ? 0x7101000000ull : g.list == 3 ? LIST_CREATE : LIST_LIST, 8); put(HEAP + 0x50d8, g.dialog ? 9 : g.list, 4); put(HEAP + 0x51b8, g.lrow, 4);
}

static void play(uint64_t b) {   /* what the game does with a reading */
    g.got = b;
    if (!b) return;
    g.presses++;
    if (g.dialog) { if (b & 1) g.blind++; return; }
    if (g.eat) { g.eat--; return; }   /* (a press the game did not take) */
    if (!strcmp(g.scene, "TitleScene")) { if (b & (A | ZR)) { strcpy(g.scene, "MainMenuScene"); g.dash = 0; } }
    else if (!strcmp(g.scene, "MainMenuScene")) {
        if (!g.dash) { if (b & ZR) g.dash = 1; else if (b & 1) g.blind++; }   /* (an A here would open Smash) */
        else if (b & DOWN) g.row = g.row % 6 + 1; else if (b & UP) g.row = (g.row + 4) % 6 + 1;
        else if (b & A) { if (g.row == 3) { strcpy(g.scene, "LocalTopScene"); g.list = 2; g.lrow = 0; } else g.blind++; }
    }
    else if (!strcmp(g.scene, "LocalTopScene")) {
        if (g.list == 2) { if (b & DOWN) g.lrow = 1; else if (b & UP) g.lrow = 0; else if (b & A) { if (host_way != (g.lrow == 0)) g.blind++; g.list = g.lrow ? 4 : 3; if (g.lrow) g.ldn = 5; } }
        else if (g.list == 3 && (b & A)) { g.list = 0; g.ldn = 3; }
    }
    else if (b & 1) g.blind++;
}

static void pad_game(Ctx *c) { play(c->x[1]); }
static int fails_meanwhile;   /* (a join's press comes while the game still scans) */
static DWORD first_thread; static HANDLE inside, go_on;   /* (3: the other scan, in its own thread, ends last) */
static int scanning_then; static HANDLE other; static void scan(void);
static DWORD WINAPI scan_too(void *u) { (void)u; scan(); return 0; }
static int during;           /* (1: the list changes and the controller is read while the game still scans; 2: another scan meanwhile) */
static uint64_t read1(uint64_t own);
static void found(int n, uint32_t host, int id);
static void scan(void);
static void scan_game(Ctx *c) {
    (void)c;
    scanning_then = scanning;
    if (GetCurrentThreadId() != first_thread) { SetEvent(inside); WaitForSingleObject(go_on, 5000); return; }
    if (during == 3) { during = 0; other = CreateThread(NULL, 0, scan_too, NULL, 0, NULL); WaitForSingleObject(inside, 5000); }
    if (during == 1) { if (host_way) g.list = 2; else found(1, HOST_ADDRESS + 1, 9); for (int i = 0; i < 100; i++) read1(0); }
    if (during == 2) { during = 0; scan(); during = 2; }
    if (fails_meanwhile) { tries++; memset(&rooms, 0, sizeof rooms); }
}
static int t_install(uint64_t a, HookFn f, void *u, HookOrig *o) { (void)u; if (!hooks_ok) return 0; if (a == PAD_SET) { pad_fn = f; *o = pad_game; return 2; } scan_fn = f; *o = scan_game; return 1; }
static int t_remove(int id) { (void)id; removes++; return remove_says; }
static uint64_t t_address(const char *n) { (void)n; return 0x7100001000ull; }
static void t_call(Ctx *c, uint64_t a) { (void)a; c->x[0] = (uint64_t)g.ldn; c->x[7] = 77; }
static void t_log(const char *t) { strncat(logged, t, sizeof logged - strlen(logged) - 2); strcat(logged, "\n"); }
static const char *t_error(void) { return "no"; }
static HookApi t = {sizeof(HookApi), 1, t_install, NULL, t_remove, NULL, NULL, t_address, t_call, t_log, t_error};

static void begin(const char *w, const char *scene_) {
    memset(&g, 0, sizeof g); strcpy(g.scene, scene_); g.row = 1; g.ldn = 1; host_way = !strcmp(w, "host");
    over = on = 0; pad_id = scan_id = walking = 0; memset(pressed, 0, sizeof pressed); begun = scene_since = seen_since = read_at = press_at = odd_since = 0; fails_meanwhile = during = scanning = 0;
    memset(&seen, 0, sizeof seen); memset(&rooms, 0, sizeof rooms); logged[0] = 0; removes = 0; remove_says = hooks_ok = 1; pad_fn = scan_fn = NULL;
    put(local + 0x70, HEAP + 0x10000, 8); memset((void *)(uintptr_t)(HEAP + 0x10000), 0, 0x9000);
    SetEnvironmentVariableA("OSF_ROUTE", w[0] ? w : NULL); SetEnvironmentVariableA("SSBU_MODS", "x");
    mod_init(&t);
}

static void found(int n, uint32_t host, int id) {   /* a scan's answer */
    put(HEAP + 0x10000 + 0x8390, n, 4);
    for (int i = 0; i < n; i++) { put(HEAP + 0x10000 + ROOMS + i * 0x480 + ROOM_HOST, host + i, 4); put(HEAP + 0x10000 + ROOMS + i * 0x480, id + i, 4); }
}

static uint64_t read1(uint64_t own) {   /* one reading, 16 ms on; what the game got */
    Ctx c; memset(&c, 0, sizeof c); c.x[0] = pad; c.x[1] = own; c.x[2] = 11; c.x[7] = 7;
    clock_now += 16; show();
    if (pad_fn && !(over && remove_says)) pad_fn(&c, NULL); else play(own);
    if (c.x[7] != 7) bad++, printf("FAIL the game's registers are put back\n");
    return g.got;
}
static void scan(void) { Ctx c; memset(&c, 0, sizeof c); c.x[0] = local; if (scan_fn && !(over && remove_says)) scan_fn(&c, NULL); }
static void run(double s) { for (int i = 0; i < s * 1000 / 16 && !over; i++) { read1(0); if (i % 90 == 0) scan(); } }
#define SAID(x) (strstr(logged, x) != NULL)
static char *env(const char *n) { static char b[64]; return GetEnvironmentVariableA(n, b, sizeof b) ? b : NULL; }


int main(void) {
    int before; first_thread = GetCurrentThreadId(); inside = CreateEventA(NULL, 0, 0, NULL); go_on = CreateEventA(NULL, 0, 0, NULL);
    clock_now = 100000; pad = HEAP + 0x20000; local = HEAP + 0x20100;
    room(HEAP); room(HEAP + 0x20000); room(PAD_SET); room(ROOM_SCAN); room(SCENE_ROOT); room(DASH_ROOT); room(LIST_ROOT);
    for (int i = 0; i < 6; i++) { room(CODE[i].at); memcpy((void *)(uintptr_t)CODE[i].at, CODE[i].code, 16); }

    begin("host", "SystemStartupScene"); run(20);
    Check(!g.presses && !over, "before the title screen nothing is pressed");
    strcpy(g.scene, "TitleScene"); run(40);
    Check(g.ldn == 3 && over && SAID("done") && !g.blind, "host: from the title screen to an open room");
    Check(removes == 2 && read1(0x41) == 0x41, "then nothing is walked and the controller is the player's");

    begin("join", "TitleScene"); found(1, HOST_ADDRESS, 5); run(60);
    Check(g.ldn == 5 && SAID("done") && !g.blind, "join: into the host's room");
    begin("menus", "TitleScene"); found(1, HOST_ADDRESS, 5); run(60);
    Check(g.ldn == 1 && g.list == 2 && SAID("done") && !strcmp(g.scene, "LocalTopScene"), "menus: to the Rooms List, and no room is entered");
    begin("watch", "TitleScene"); run(20);
    Check(!g.presses && read1(0x41) == 0x41 && read1(B) == B && !over, "watch: nothing is added or left out");

    /* a game that goes to the Battle Arenas: only the title screen is walked past */
    room(ARENA_ID); room(ARENA_LEFT);
    SetEnvironmentVariableA("OSF_TITLE", "1"); begin("near", "MovieScene"); run(5); Check(pad_fn && !g.presses && !over, "to the arenas: the title's film gets no press");
    strcpy(g.scene, "TitleScene"); run(40); Check(over && !strcmp(g.scene, "MainMenuScene") && SAID("past the title") && !g.blind, "to the arenas: past the title screen");
    before = g.presses; for (int i = 0; i < 500; i++) read1(0); Check(g.presses == before && read1(0x41) == 0x41 && !env("OSF_TITLE"), "and there the controller is the player's");
    begin("near", "TitleScene"); run(20); Check(!pad_fn && !g.presses, "the launcher's PLAY: nothing is pressed");

    /* cancelling */
    begin("join", "SystemLoadSaveScene"); read1(B);
    Check(over && SAID("B button") && !g.blind, "B at the very first reading ends it");
    begin("join", "TitleScene"); read1(0); read1(B); strcpy(g.scene, "TitleScene"); before = g.presses; run(10); for (int i = 0; i < 500; i++) read1(0);
    Check(over && g.presses == before, "B on the title screen ends it, and no press comes after");
    for (int stage = 0; stage < 4; stage++) {
        begin("join", "TitleScene"); found(stage == 3, HOST_ADDRESS, 5);
        for (int i = 0; i < 3000 && !(stage == 0 ? !strcmp(g.scene, "MainMenuScene") : stage == 1 ? g.dash : stage == 2 ? g.list == 2 : g.lrow == 1); i++) { read1(0); if (i % 90 == 0) scan(); }
        uint64_t got = read1(B | 1); before = g.presses; for (int i = 0; i < 1000; i++) read1(0);
        static const char *const N[] = {"B in the main menu", "B in the Dashboard", "B in the Rooms List", "B on the room"};
        Check(over && got == (B | 1) && g.presses == before, N[stage]);
    }

    /* screens that are not expected */
    begin("host", "TitleScene"); run(2); g.dialog = 1; g.presses = 0; run(70);
    Check(!g.presses && over && SAID("stopped"), "a dialog in the main menu: no press, and it ends by itself");
    begin("host", "TitleScene"); g.dialog = 1; run(200);
    Check(g.presses && !g.blind && !strcmp(g.scene, "TitleScene"), "a dialog over the title screen, which is not seen: nothing pressed there answers it");
    for (int w = 0, bad_ones = 0; w < 2; w++) {   /* a dialog that comes up in any one reading of the whole walk */
        for (int at = 1; at < 1200; at++) {
            begin(w ? "join" : "host", "TitleScene"); found(1, HOST_ADDRESS, 5);
            for (int i = 0; i < at + 400 && !over; i++) { if (i == at) g.dialog = 1; read1(0); if (i % 90 == 0) scan(); }
            bad_ones += g.blind;
        }
        if (w) Check(!bad_ones, "a dialog that comes up between two looks at the screen, at any moment of the walk: never answered");
    }
    begin("join", "TitleScene"); found(1, HOST_ADDRESS, 5); while (g.list != 2) read1(0); g.dialog = 1; g.presses = 0; run(130);
    Check(!g.presses && over, "a dialog over the Rooms List: no press, and it ends by itself");
    begin("menus", "TitleScene"); found(1, HOST_ADDRESS, 5); while (strcmp(g.scene, "LocalTopScene")) read1(0); g.dialog = 1; g.presses = 0; run(130);
    Check(!g.presses && over && SAID("Rooms List did not come") && read1(0x41) == 0x41, "menus, and a dialog where the Rooms List should be: it ends by itself, the controller is the player's");
    begin("host", "TitleScene"); run(2); strcpy(g.scene, "ShopScene"); g.presses = 0; run(5);
    Check(!g.presses && over && SAID("not on the way"), "a screen that is not on the way ends it");
    begin("host", "MovieScene"); run(5); Check(!g.presses && !over, "one before the main menu (the title's film) gets no press and is waited for");
    run(400); Check(over && SAID("main menu did not come"), "but not for ever");
    begin("join", "MovieScene"); found(0, 0, 0); ULONGLONG from = clock_now; run(280); strcpy(g.scene, "TitleScene"); run(100);
    Check(over && walking && SAID("five minutes") && clock_now - from < 301000, "five minutes are all there is, also when the menus came late");
    begin("host", "TitleScene"); run(3); strcpy(g.scene, "MeleeScene"); run(1); Check(over && SAID("a fight"), "a fight ends it");
    begin("host", "TitleScene"); run(2); put(DASH_ROOT, 0, 8);
    { ULONGLONG until = clock_now + 65000; g.presses = 0; while (clock_now < until && !over) { Ctx c; memset(&c, 0, sizeof c); c.x[0] = pad; clock_now += 16; show(); put(DASH_ROOT, 0, 8); pad_fn(&c, NULL); } }
    Check(!g.presses && over, "a menu that cannot be read gets no press");

    /* lost presses, a row the Dashboard remembers */
    begin("host", "TitleScene"); g.eat = 3; run(40); Check(g.ldn == 3 && !g.blind, "presses the game did not take are made again, each on its own screen");
    for (int r = 1; r <= 6; r++) { begin("host", "TitleScene"); g.row = r; run(40); if (g.ldn != 3 || g.blind) { Check(0, "a remembered row"); break; } if (r == 6) Check(1, "whatever row the Dashboard remembers, Local Wireless is found"); }
    begin("host", "TitleScene"); run(2); g.eat = 1000; g.presses = 0; run(100); Check(over && g.presses <= 12, "a menu that takes no press gets a few, not one after the other for ever");

    /* rooms */
    begin("join", "TitleScene"); found(2, HOST_ADDRESS, 5); run(60); Check(g.ldn == 1 && !g.blind && over && SAID("the player picks"), "two rooms: the player picks");
    begin("join", "TitleScene"); found(1, HOST_ADDRESS + 1, 5); run(60); Check(g.ldn == 1 && over && SAID("the player picks"), "one room, but not the host's: the player picks");
    begin("join", "TitleScene"); found(0, 0, 0); run(30); Check(g.ldn == 1 && !over, "no room yet: it waits"); found(1, HOST_ADDRESS, 5); run(20); Check(g.ldn == 5, "and goes when the host's comes");
    begin("join", "TitleScene"); found(0, 0, 0); run(200); Check(over && SAID("did not come"), "but not for ever");
    begin("join", "TitleScene"); found(1, HOST_ADDRESS, 5); scan(); scan(); scan(); clock_now += 7000; g.presses = 0;
    while (g.list != 2 && !over) read1(0); for (int i = 0; i < 600; i++) read1(0);
    Check(g.lrow == 0 && g.ldn == 1, "a room found long ago is not taken for one that is there now");
    begin("join", "TitleScene"); found(1, HOST_ADDRESS, 5); while (g.list != 2) read1(0); scan(); for (int i = 0; i < 200; i++) read1(0); Check(g.lrow == 0, "one scan is not enough");
    begin("join", "TitleScene"); found(1, HOST_ADDRESS, 5); while (g.list != 2) read1(0); scan(); for (int i = 0; i < 940; i++) read1(0); scan();
    Check(rooms.same == 1, "one scan long ago and one now are not two"); for (int i = 0; i < 100; i++) read1(0); Check(g.lrow == 0 && g.ldn == 1, "so nothing is entered yet");
    scan(); run(5); Check(g.ldn == 5, "the next one makes it two");
    for (int row = 0; row < 2; row++) {
        begin("join", "TitleScene"); found(1, HOST_ADDRESS, 5); while (g.list != 2) read1(0); scan(); scan();
        if (row) while (g.lrow != 1) read1(0);
        g.presses = 0; during = 1; scan(); during = 0; for (int i = 0; i < 100; i++) read1(0);
        Check(!g.presses && g.lrow == row && g.list == 2 && g.ldn == 1, row ? "on the host's room, and the list changes during the next scan: it is not entered" : "nor gone to");
    }
    begin("join", "TitleScene"); found(1, HOST_ADDRESS, 5); while (g.list != 2) read1(0); scan(); scan(); during = 2; scan(); during = 0;
    Check(!rooms.known && !scanning, "two scans at once say nothing"); scan(); scan(); run(5); Check(g.ldn == 5, "the next two do");
    begin("join", "TitleScene"); found(1, HOST_ADDRESS, 5); while (g.list != 2) read1(0); scan(); scan(); during = 3; scan(); int none_yet = !rooms.known && scanning == 1;
    SetEvent(go_on); WaitForSingleObject(other, 5000); CloseHandle(other); Check(none_yet && !rooms.known && !scanning && !crossed, "nor when the one that began last ends last");
    scan(); for (int i = 0; i < 200; i++) read1(0); int waits = g.lrow == 0 && g.list == 2; scan(); run(5); Check(waits && g.ldn == 5, "and one scan after them is not enough, two are");
    for (int row = 0; row < 2; row++) {
        begin("host", "TitleScene"); while (g.list != 2) read1(0); g.lrow = row; g.presses = 0; during = 1; scan(); during = 0; int still = !g.presses && g.list == 2 && g.lrow == row; run(5);
        Check(still && g.ldn == 3 && !g.blind, row ? "nor from another row; after the scan it goes on" : "host: nothing is pressed in the list while a scan runs");
    }
    begin("join", "TitleScene"); found(1, HOST_ADDRESS, 5); while (g.list != 2) read1(0); scan(); fails_meanwhile = 1; scan(); fails_meanwhile = 0;
    Check(!rooms.known, "a scan begun before a join was tried says nothing after it");
    begin("join", "TitleScene"); found(1, HOST_ADDRESS, 5); while (g.list != 2) read1(0); scan(); for (int i = 0; i < 200; i++) read1(0);
    put(local + 0x70, 0, 8); scan(); put(local + 0x70, HEAP + 0x10000, 8); Check(!rooms.known, "a scan that cannot be read clears what was found before");
    found(1, HOST_ADDRESS, 6); scan(); found(1, HOST_ADDRESS, 7); scan(); Check(rooms.same == 1, "another room from the same address counts anew");
    begin("join", "TitleScene"); found(1, HOST_ADDRESS, 5); while (g.lrow != 1) { read1(0); scan(); } for (;;) { read1(0); if (g.list == 4) break; scan(); }
    int cleared = !rooms.known; g.ldn = 1; g.list = 2; for (int i = 0; i < 300; i++) read1(0); Check(cleared && g.list == 2, "a join that failed: the room must be found again before another try");
    scan(); scan(); run(5); Check(g.ldn == 5, "and then it is tried again");

    /* once is once, and no hook is left half on */
    begin("host", "TitleScene"); Check(env("OSF_ROUTE") && !strcmp(env("OSF_ROUTE"), "near"), "a restart from the settings has friends in the menus, and walks nothing");
    begin("", "TitleScene"); Check(!pad_fn && !scan_fn && env("SSBU_MODS"), "without OSF_ROUTE nothing is hooked, and another's mods folder stays");
    begin("A~MainMenuScene,ZR", "TitleScene"); Check(!pad_fn && !env("OSF_ROUTE"), "not understood: nothing is hooked, the environment is clean");
    int none = 1; for (int i = 0; i < 6; i++) { uint32_t *code = (uint32_t *)(uintptr_t)CODE[i].at + 3; *code ^= 1; begin("host", "TitleScene"); none &= !pad_fn && !scan_fn && !env("OSF_ROUTE") && SAID("another game version"); *code ^= 1; }
    Check(none, "other code at any one of the six places: nothing is hooked, the environment is clean");
    t.version = 2; begin("host", "TitleScene"); Check(!pad_fn && !env("OSF_ROUTE"), "another mod interface: nothing is hooked"); t.version = 1;
    t.size = 24; begin("host", "TitleScene"); Check(!pad_fn && !env("OSF_ROUTE"), "a shorter one too"); t.size = sizeof t;
    begin("host", "TitleScene"); hooks_ok = 0; SetEnvironmentVariableA("OSF_ROUTE", "host"); over = on = 0; pad_id = scan_id = 0; mod_init(&t); Check(!on && over && env("OSF_ROUTE") && !strcmp(env("OSF_ROUTE"), "near"), "a hook that cannot be placed: nothing is walked");
    begin("host", "TitleScene"); run(1); end("one"); end("two"); Check(removes == 2 && !SAID("two"), "ending twice is ending once");
    begin("host", "TitleScene"); run(3); remove_says = 0; end("x"); found(1, HOST_ADDRESS, 9); scanning_then = -1; scan();
    Check(SAID("only passes on") && scanning_then == 0 && read1(0x49) == 0x49 && !rooms.count, "a callback that cannot be turned off is said, and passes everything on unchanged");

    /* proximity voice: two made-up fighters */
    {
        uint8_t *m = VirtualAlloc(NULL, 0x40000, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
        uint64_t b = (uint64_t)(uintptr_t)m, mgr = b + 0x100, impl = b + 0x200, table = b + 0x400, pos = b + 0x500;
        #define P8(at, v) (*(uint64_t *)(uintptr_t)(at) = (v))
        uint32_t *code = (uint32_t *)(uintptr_t)pos;
        fighters = b; P8(b, mgr); P8(mgr, impl); P8(table + 0x60, pos); code[0] = 0x9100c000; code[1] = 0xd65f03c0;   /* add x0, x0, #0x30; ret */
        Spatial snap;
        Check(sizeof(Near) == 128 && offsetof(Near, frame.over) == 118 && offsetof(Near, frame.left) == 120 && offsetof(Near, frame.code) == 112 && offsetof(Near, frame.opened) == 108 && offsetof(Near, frame) == 8 && offsetof(Spatial, xy) == 8 && offsetof(Near, frame.zone) == 80 && offsetof(Near, frame.stocks) == 96 && offsetof(Near, frame.arena) == 104, "OSN3 shared layout");
        near_sample(&snap); Check(!snap.present, "distance: no fight, nothing said");
        m[0x200 + 0xd2] = 1;
        for (int i = 0; i < 2; i++) {
            uint64_t e = b + 0x1000 + 0x8000 * i, o = b + 0x700 + 0x100 * i, boma = b + 0x900 + 0x100 * i, posture = b + 0xb00 + 0x100 * i;
            P8(impl + 0x20 + 8 * (i ? 5 : 0), e); P8(e + 0x4150, 1); P8(e + 0x4160, o); P8(o + 0x20, boma); P8(boma + 0x38, posture); P8(posture, table);
            ((float *)(uintptr_t)(posture + 0x30))[0] = i ? 30.0f : -90.0f; ((float *)(uintptr_t)(posture + 0x30))[1] = i ? 160.0f : 0.0f;
        }
        near_sample(&snap);
        Check(snap.present == 33 && snap.positioned == 33 && snap.xy[0][0] == -90 && snap.xy[5][0] == 30 && snap.xy[5][1] == 160, "sparse fighter slots and signed positions");
        P8(b + 0x900 + 0x40, b + 0x36000); P8(b + 0x1000 + 0xf8, b + 0x37000);
        m[0x36098] = 0xb5; m[0x370d8] = 2; near_sample(&snap);
        Check(snap.dead == 1 && !snap.out, "stock lost, waiting to respawn");
        m[0x36098] = 0xd6; m[0x36099] = 1; near_sample(&snap);
        Check(snap.dead == 1 && !snap.out, "silence continues through the standby frames before rebirth");
        m[0x36099] = 0; m[0x36098] = 0xb6; near_sample(&snap); Check(!snap.dead && !snap.out, "respawn");
        m[0x370d8] = 0; near_sample(&snap); Check(snap.out == 1, "final stock");
        P8(b + 0x1000 + 0x8000 + 0x4160, 0); near_sample(&snap); Check(snap.positioned == 1, "missing body has no position"); P8(b + 0x1000 + 0x8000 + 0x4160, b + 0x800);
        code[0] = 0xf9400000; near_sample(&snap); Check(!snap.positioned, "a place kept in another way is not guessed"); code[0] = 0x9100c000;
        P8(impl + 0x20 + 8, b + 0x1000); near_sample(&snap); Check(snap.present == 35, "a third fighter is tracked"); P8(impl + 0x20 + 8, 0);
        m[0x370d8] = 2; near_sample(&snap); Check(snap.stocks[0] == 2 && snap.stocks[5] == 255 && snap.zone[0] == 0, "stocks as they are; what is not known is said so");
        near_sample(&snap); Check(!snap.over, "during a fight nothing is over");
        m[0x200 + 0xd2] = 0; m[0x370d8] = 0; near_sample(&snap); Check(!snap.present && snap.over == 33 && snap.left[0] == 0 && snap.left[1] == 255, "after it: who is still there, and with how many stocks");
        P8(impl + 0x20, 0); near_sample(&snap); Check(!snap.over, "they are gone"); P8(impl + 0x20, b + 0x1000); near_sample(&snap); Check(!snap.over, "others are not the last fight's");
        m[0x200 + 0xd2] = 1; m[0x370d8] = 2;
        P8(b, 0x10); near_sample(&snap); Check(!snap.present, "a stale pointer is a failed read, not a fault");
        fighters = 0; VirtualFree(m, 0, MEM_RELEASE);
    }
    {   /* which Battle Arena: who opened it, who joins it, who leaves it */
        static uint32_t call[0x20], other[0x20], params[8], gid; static HookOrig origs[2] = {nothing, nothing};
        uint64_t mine = (uint64_t)(uintptr_t)call, theirs = (uint64_t)(uintptr_t)other;
        Ctx j = {0}, a = {0}, l = {0};
        id_orig = left_orig = join_orig = nothing; arena = joining = 0; join_call = 0;
        params[3] = gid = 65536; j.x[1] = mine; j.x[2] = (uint64_t)(uintptr_t)params; l.x[2] = (uint64_t)(uintptr_t)&gid; a.x[0] = mine - 0x140;
        char answer[6] = {0}; Spatial info; uint64_t given[6] = {0}; given[DISPLAY_TEXT / 8] = (uint64_t)(uintptr_t)answer;
        l.x[1] = mine; l.x[3] = (uint64_t)(uintptr_t)given;
        arena_id(&l, NULL); Check(arena == 65536 && opened == arena, "arena: who opened one is in it");
        snprintf(answer, sizeof answer, "%05u", gid);
        call[5] = 1; near_sample(&info); Check(!info.code[0], "room code waits for success");
        call[5] = 2; near_sample(&info); Check(!strcmp(info.code, answer), "room code from the completed call");
        arena_id(&l, NULL); near_sample(&info); Check(!info.code[0], "old result is not a new code");
        arena_left(&l, NULL); near_sample(&info); Check(!arena && !info.code[0], "arena: left");
        arena_join(&j, NULL); Check(!arena && joining == 65536, "arena: asked to join, not in it yet");
        call[5] = 1; arena_answer(&a, &origs[0]); Check(!arena && joining, "arena: no answer yet");
        other[5] = 2; a.x[0] = theirs - 0x140; arena_answer(&a, &origs[1]); Check(!arena && joining, "arena: another request's answer is not taken");
        a.x[0] = mine - 0x140; call[5] = 3; arena_answer(&a, &origs[1]); Check(!arena && !joining, "arena: refused (full, a wrong password): in none");
        arena_join(&j, NULL); call[5] = 2; arena_answer(&a, &origs[1]); Check(arena == 65536 && !opened && !joining, "arena: let in");
        arena_answer(&a, &origs[0]); gid = 65537; arena_left(&l, NULL); Check(arena == 65536, "arena: another one's end changes nothing");
        gid = 65536; arena_left(&l, NULL); Check(!arena, "arena: who joined leaves it too");
        arena_join(&j, NULL); arena_left(&l, NULL); arena_answer(&a, &origs[0]); Check(!arena, "arena: given up while joining");
    }
    printf(bad ? "%d FAILED\n" : "ALL PASS\n", bad);
    return bad != 0;
}
