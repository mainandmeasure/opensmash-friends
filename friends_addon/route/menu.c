/* SPDX-License-Identifier: GPL-3.0-or-later
 * The friends in Smash's own menus. A native mod for OpenSmash's own mod switch (as route\route.c, built beside it).
 *
 * Smash's menus are Lua scripts that the game brings with it. Before each of them this runs menu.lua (our own, from this folder),
 * which gives "Shared Content" in the Online menu to the friends and shows their pages on the game's own Options screen. Nothing of
 * the game's files is changed or copied: a mod file would put its player into other lobbies.
 *
 * What the pages say comes from the companion through shared memory; what was pressed goes back the same way. The game never waits
 * for it. Every address is checked by the code found there, and with anything else in the game nothing is hooked at all. */
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <windows.h>

typedef struct Ctx { uint64_t x[32]; } Ctx;   /* (the beginning of it: hook.h) */
typedef void (*HookFn)(Ctx *c, void *user);
typedef void (*HookOrig)(Ctx *c);
typedef struct HookApi {
    uint32_t size, version;
    int (*install)(uint64_t address, HookFn replacement, void *user, HookOrig *orig);
    int (*install_name)(const char *name, HookFn replacement, void *user, HookOrig *orig);
    int (*remove)(int id);
    int (*enable)(int id);
    long long (*calls)(int id);
    uint64_t (*address)(const char *name);
    void (*call)(Ctx *c, uint64_t address);
    void (*log)(const char *text);
    const char *(*error)(void);
} HookApi;

/* Game 13.0.5 */
#define RUN 0x710372d730ull        /* (lua_State, script, its size, its name, flag): a menu script's start */
#define REQUIRE2 0x7103375640ull   /* UiScriptPlayer.require2, as Lua calls it: (lua_State) */
#define LABEL 0x71037a4450ull      /* (messages, label): its text, UTF-16 */
#define OPTIONS 0x7102367240ull    /* the Options scenes' start; [[x1+0xa8]+0x54]: which screen */
#define JPEG 0x710377b8b0ull       /* (shared pointer, JPEG, its size, sRGB): a picture */
#define PICTURE 0x7103779480ull    /* (pane, what holds the shared pointer at +8): shows it there */
#define DRAW 0x710379e300ull       /* (picture pane, ...): it is drawn */
#define PUSH 0x71038f4b20ull       /* lua_pushstring */
static const struct { uint64_t at; uint32_t code[4]; } CODE[] = {
    {RUN, {0xa9bd57fc, 0xa9014ff4, 0xa9027bfd, 0x910083fd}},      {REQUIRE2, {0xb0008661, 0x9104d821, 0x17fffe66, 0}},
    {LABEL, {0xa9bd57f6, 0xa9014ff4, 0xa9027bfd, 0x910083fd}},    {OPTIONS, {0xd10143ff, 0xa9015ff8, 0xa90257f6, 0xa9034ff4}},
    {JPEG, {0xd10383ff, 0xf9004bf9, 0xa90a5ff8, 0xa90b57f6}},     {PICTURE, {0xf81d0ff5, 0xa9014ff4, 0xa9027bfd, 0x910083fd}},
    {PUSH, {0xa9bc5ff8, 0xa90157f6, 0xa9024ff4, 0xa9037bfd}},     {DRAW, {0xa9bc5ff8, 0xa90157f6, 0xa9024ff4, 0xa9037bfd}},
};

/* Shared with the companion (companion\NativeMenu.cs): Local\osf_page_<process> */
enum { EVENTS = 32, EVENT = 1024, PAGE = 48 * 1024 };
typedef struct Shared {
    char mark[4];
    volatile LONG page_turn;   /* odd while the companion writes */
    volatile LONG page_size;
    volatile LONG pressed;     /* events written so far */
    volatile LONG open_at;     /* a tick, said again each frame while a page of ours is on the screen */
    volatile LONG there_at;    /* the companion's own tick */
    volatile LONG scene;       /* 0 another, 1 the main menu, 2 a page of ours */
    LONG spare[9];
    char event[EVENTS][EVENT];
    char page[PAGE];
} Shared;

static const HookApi *api;
static Shared *shared;
static HookOrig run_o, require_o, label_o, options_o, draw_o;
static char *script;
static size_t script_size;
static char folder[MAX_PATH];

static int peek(uint64_t a, void *out, size_t n) {   /* (a stale pointer is a failed read, not a fault) */
    SIZE_T got = 0;
    return a && ReadProcessMemory(GetCurrentProcess(), (void *)(uintptr_t)a, out, n, &got) && got == n;
}

/* ---- Lua: the values it keeps are 16 bytes, kind at +8 */

static uint64_t top(uint64_t L) { return *(uint64_t *)(L + 0x10); }
static uint64_t arg_at(uint64_t L, int i) { uint64_t a = **(uint64_t **)(L + 0x20) + 16 * (uint64_t)i; return a < top(L) ? a : 0; }
static const char *text_arg(uint64_t L, int i) {
    uint64_t a = arg_at(L, i);
    return a && (*(int *)(a + 8) & 15) == 4 ? (const char *)(*(uint64_t *)a + 0x18) : "";
}
static uint64_t object_arg(uint64_t L, int i) {
    uint64_t a = arg_at(L, i);
    int kind = a ? *(int *)(a + 8) & 15 : 0;
    return kind == 7 ? *(uint64_t *)a + 0x28 : kind == 2 ? *(uint64_t *)a : 0;
}

/* a chunk of ours in this Lua state; its stack may move meanwhile, so its height is kept and not its address */
static void chunk(Ctx *c, uint64_t L, const char *text, size_t size, const char *name) {
    uint64_t keep[31], height = top(L) - *(uint64_t *)(L + 0x38);
    memcpy(keep, c->x, sizeof keep);
    c->x[0] = L; c->x[1] = (uint64_t)text; c->x[2] = size; c->x[3] = (uint64_t)name; c->x[4] = 0;
    run_o(c);
    if ((int)c->x[0]) {
        uint64_t v = top(L) - 16;
        char m[500];
        snprintf(m, sizeof m, "friends menu: %s: %s", name, (*(int *)(v + 8) & 15) == 4 ? (char *)(*(uint64_t *)v + 0x18) : "failed");
        api->log(m);
    }
    *(uint64_t *)(L + 0x10) = *(uint64_t *)(L + 0x38) + height;
    memcpy(c->x, keep, sizeof keep);
}

#ifdef OSF_DEV
static void dev_read(void) {
    FILE *f = fopen(getenv("OSF_LUA"), "rb");
    if (!f) return;
    free(script);
    script = malloc(1 << 20);
    script_size = fread(script, 1, (1 << 20) - 1, f);
    script[script_size] = 0;
    fclose(f);
}
#endif

static __declspec(thread) int inside;
static void run(Ctx *c, void *user) {
    if (inside) { run_o(c); return; }
    uint64_t L = c->x[0];
    inside++;
#ifdef OSF_DEV
    dev_read();
#endif
    chunk(c, L, script, script_size, "menu.lua");
    inside--;
    run_o(c);
    uint64_t r = c->x[0];
    inside++;
    chunk(c, L, "if osf then osf.after() end", 27, "after");
    inside--;
    c->x[0] = r;
    (void)user;
}

/* ---- words of ours for the places that only take a label of the game's: "osf:<n>" */

enum { WORDS = 64, LETTERS = 400 };
static wchar_t word[WORDS][LETTERS];
static int words;
static const char *say_as_label(const char *text) {
    static char name[16];
    wchar_t w[LETTERS];
    if (!MultiByteToWideChar(CP_UTF8, 0, text, -1, w, LETTERS)) w[LETTERS - 1] = 0;
    int i = 0;
    while (i < WORDS && wcscmp(word[i], w)) i++;
    if (i == WORDS) { i = words++ % WORDS; memcpy(word[i], w, sizeof w); }
    snprintf(name, sizeof name, "osf:%d", i);
    return name;
}
/* labels of the game's that say something else now: set by menu.lua */
static struct { char label[64]; wchar_t text[200]; } other[48];
static int others;
static void label(Ctx *c, void *user) {
    const char *l = (const char *)c->x[1];
    if (l && !strncmp(l, "osf:", 4)) { c->x[0] = (uint64_t)word[(unsigned)atoi(l + 4) % WORDS]; return; }
    if (l && l[0]) for (int i = 0; i < others; i++) if (!strcmp(other[i].label, l)) { c->x[0] = (uint64_t)other[i].text; return; }
    label_o(c);
    (void)user;
}

/* ---- pictures: small JPEG files of the companion's, read by a thread of their own and kept while the game runs */

enum { PICTURES = 160 };
static struct { char path[300]; FILETIME of; void *data; DWORD size; uint64_t made[2], holder[2]; uint32_t at; volatile LONG state; } picture[PICTURES];   /* 1 asked 2 read 3 made 4 none */
static volatile LONG pictures;
static HANDLE wanted;
static DWORD WINAPI reader(void *user) {
    for (;;) {
        WaitForSingleObject(wanted, INFINITE);
        for (int i = 0; i < pictures; i++) {
            if (picture[i].state != 1) continue;
            wchar_t w[300];
            MultiByteToWideChar(CP_UTF8, 0, picture[i].path, -1, w, 300);
            HANDLE f = CreateFileW(w, GENERIC_READ, 7, NULL, OPEN_EXISTING, 0, NULL);
            DWORD size = f == INVALID_HANDLE_VALUE ? 0 : GetFileSize(f, NULL), got = 0;
            void *data = size > 100 && size < 400000 ? malloc(size) : NULL;
            int ok = data && ReadFile(f, data, size, &got, NULL) && got == size && !memcmp(data, "\xff\xd8\xff", 3);
            if (f != INVALID_HANDLE_VALUE) CloseHandle(f);
            if (!ok) free(data); else { picture[i].data = data; picture[i].size = size; }
            InterlockedExchange(&picture[i].state, ok ? 2 : 4);
        }
    }
    (void)user;
}
/* "" shown, "wait" not read yet, "none" */
static const char *show_picture(Ctx *c, uint64_t pane, const char *path) {
    int i = 0;
    if (!pane || !path[0] || strlen(path) >= sizeof picture[0].path) return "none";
    while (i < pictures && strcmp(picture[i].path, path)) i++;
    if (i == pictures) {
        if (i == PICTURES) return "none";
        strcpy(picture[i].path, path);
        picture[i].state = 1;
        InterlockedIncrement(&pictures);
        SetEvent(wanted);
    }
    LONG state = picture[i].state;
    if (state == 4) {   /* (asked again at the next page: it can be there by then) */
        if ((uint32_t)GetTickCount64() - picture[i].at > 2000) { picture[i].at = (uint32_t)GetTickCount64(); picture[i].state = 1; SetEvent(wanted); return "wait"; }
        return "none";
    }
    if (state == 1) return "wait";
    uint64_t keep[31];
    memcpy(keep, c->x, sizeof keep);
    if (state == 2) {
        c->x[0] = (uint64_t)picture[i].made; c->x[1] = (uint64_t)picture[i].data; c->x[2] = picture[i].size; c->x[3] = 1;
        api->call(c, JPEG);
        picture[i].holder[1] = (uint64_t)picture[i].made;
        picture[i].state = 3;   /* (the file's bytes stay: the game may still read them) */
    }
    c->x[0] = pane; c->x[1] = (uint64_t)picture[i].holder;
    api->call(c, PICTURE);
    memcpy(c->x, keep, sizeof keep);
    return "";
}

/* The size of a text pane's letters, 1 its own: each new text is written in its size times what is at +0x250 (across, down), and
 * only then squeezed to its width. The space between its lines is at +0x22c (a tile's own: -48). The next text that is set has it. */
static void font(uint64_t pane, float size) {
    uint64_t p = 0, kind = 0;
    float now[2], space;
    if (!pane || !peek(pane + 8, &p, 8) || !peek(p + 0x10, &p, 8) || !peek(p, &kind, 8) || kind != 0x7105241320ull || !peek(p + 0x250, now, 8) || !peek(p + 0x22c, &space, 4)) return;
    if (!(now[0] > 0.1f && now[0] < 4 && now[1] > 0.1f && now[1] < 4 && size > 0.1f && size < 2 && space <= 0 && space >= -48)) return;
    now[0] = now[1] = size;
    space = -44 * size;
    memcpy((void *)(uintptr_t)(p + 0x250), now, 8);
    memcpy((void *)(uintptr_t)(p + 0x22c), &space, 4);
}

/* The tiles tint their icons (dark until chosen), and their animation says so each frame. A photograph keeps its own colours:
 * they are said last, when the pane is drawn. A picture pane's material is at +0xd8, its black and white are at +8 and +12 there. */
static struct { volatile uint64_t pane; volatile uint32_t until; } tinted[12];
static int draw_id;           /* on only while a page of ours is there */
static volatile LONG draw_on;
static void tint(uint64_t pane) {
    uint64_t p = 0, m = 0, kind = 0;
    uint32_t now = (uint32_t)GetTickCount64();
    int free_ = -1;
    if (draw_id && !InterlockedExchange(&draw_on, 1)) api->enable(draw_id);
    if (!pane || !peek(pane + 8, &p, 8) || !peek(p, &p, 8) || !peek(p, &kind, 8) || kind != 0x7105240748ull || !peek(p + 0xd8, &m, 8)
        || !peek(m, &kind, 8) || kind != 0x7104f3f7a8ull) return;
    for (int i = 0; i < 12; i++) {
        if (tinted[i].pane == p) { tinted[i].until = now + 300; return; }
        if (free_ < 0 && (int32_t)(tinted[i].until - now) < 0) free_ = i;
    }
    if (free_ >= 0) { tinted[free_].until = now + 300; tinted[free_].pane = p; }
}

#include "hud.c"
#include "quick.c"

static void draw(Ctx *c, void *user) {
    for (int i = 0; i < 12; i++) if (tinted[i].pane == c->x[0]) {
        static const uint32_t colours[2] = {0, 0xffffffffu};
        uint64_t m = 0;
        if ((int32_t)(tinted[i].until - (uint32_t)GetTickCount64()) > 0 && peek(c->x[0] + 0xd8, &m, 8)) memcpy((void *)(uintptr_t)(m + 8), colours, 8);
        break;
    }
    draw_o(c);
    (void)user;
}

/* ---- the console's own keyboard on the screen */

static const char *keyboard(Ctx *c, const char *title, const char *before) {
    static uint8_t ask[0x600];
    static wchar_t held[512];
    static char typed[2048];
    uint64_t keep[31], out[2] = {(uint64_t)typed, sizeof typed}, show = api->address("_ZN2nn5swkbd12ShowKeyboardEPNS0_6StringERKNS0_15ShowKeyboardArgE");
    if (!show) return "";
    memset(ask, 0, sizeof ask);
    typed[0] = 0;
    MultiByteToWideChar(CP_UTF8, 0, title, -1, (wchar_t *)(ask + 0x24), 64);
    MultiByteToWideChar(CP_UTF8, 0, title, -1, (wchar_t *)(ask + 0x1A8), 128);
    int n = MultiByteToWideChar(CP_UTF8, 0, before, -1, held, 512);
    *(uint32_t *)(ask + 0x3AC) = 200;
    *(uint32_t *)(ask + 0x3B0) = 1;
    ask[0x3BD] = 1;
    if (n > 1) { *(uint32_t *)(ask + 0x3C4) = (uint32_t)n - 1; *(uint64_t *)(ask + 0x4D0) = (uint64_t)held; }
    memcpy(keep, c->x, sizeof keep);
    c->x[0] = (uint64_t)out; c->x[1] = (uint64_t)ask;
    api->call(c, show);
    int ok = !(uint32_t)c->x[0];
    memcpy(c->x, keep, sizeof keep);
    return ok ? typed : "";
}

/* The arena's name, when the walk creates it: the game asks for it with the console's keyboard. Asked once, answered once. */
static HookOrig show_keys_o;
static volatile LONG name_it;
static char arena_name[80];
static void show_keys(Ctx *c, void *user) {
    uint64_t out = c->x[0], ask = c->x[1], to[2] = {0, 0};
    uint32_t most = 0;
    uint8_t utf8 = 0;
    (void)user;
    if (!InterlockedExchange(&name_it, 0) || !walk_holds() || !peek(out, to, 16) || !peek(ask + 0x3AC, &most, 4) || !peek(ask + 0x3BD, &utf8, 1) || !to[0]) { show_keys_o(c); return; }
    wchar_t w[80] = L"";
    MultiByteToWideChar(CP_UTF8, 0, arena_name, -1, w, 60);
    size_t n = wcslen(w);
    if (most && most < 80 && n > most) n = most;
    if (n && w[n - 1] >= 0xD800 && w[n - 1] < 0xDC00) n--;   /* (no half letter) */
    if (n < 80 && n && (utf8 ? 3 * n + 1 : 2 * n + 2) <= to[1]) {
        w[n] = 0;
        if (utf8) WideCharToMultiByte(CP_UTF8, 0, w, -1, (char *)to[0], (int)to[1], NULL, NULL);
        else memcpy((void *)to[0], w, 2 * n + 2);
        c->x[0] = 0;
        api->log("friends menu: the arena has its name");
        return;
    }
    show_keys_o(c);
}

/* the buttons the walk may ask for, and what it has to know: "<ms> <ended by the player> <friends' arenas now> <shown> <answers>" */
static const char *walk(const char *button) {
    static const struct { const char *name; LONG bit; } B[] = {{"A", 1}, {"B", 2}, {"X", 4}, {"PLUS", 1 << 10}, {"RIGHT", 1 << 14}, {"DOWN", 1 << 15}};
    static char out[96];
    static void (*about)(long *, long *, long *);
    long now = 0, last = 0, times = 0;
    if (!about) { HMODULE r = GetModuleHandleA("osf_route.dll"); if (r) about = (void (*)(long *, long *, long *))(void *)GetProcAddress(r, "osf_arenas"); }
    if (about) about(&now, &last, &times);
    if (button[0]) {
        if (!walk_ended && hud_pad_id > 0) InterlockedExchange(&walk_at, (LONG)((uint32_t)GetTickCount64() | 1));
        for (int i = 0; i < (int)(sizeof B / sizeof *B); i++) if (!strcmp(button, B[i].name)) { if (B[i].bit == 1 << 10) InterlockedExchange(&name_it, 1); InterlockedExchange(&walk_from, (LONG)(uint32_t)GetTickCount64()); InterlockedExchange(&walk_press, B[i].bit); }
    }
    snprintf(out, sizeof out, "%llu %d %ld %ld %ld", (unsigned long long)GetTickCount64(), walk_ended || hud_pad_id <= 0, now, last, times);
    return out;
}

/* ---- what menu.lua asks: UiScriptPlayer.require2("osf", what, a, b) */

static struct { char name[24], value[256]; } kept[32];   /* (each scene has a Lua state of its own) */
static char *kept_at(const char *name, int make) {
    for (int i = 0; i < 32; i++) {
        if (!strcmp(kept[i].name, name)) return kept[i].value;
        if (!kept[i].name[0]) { if (make) snprintf(kept[i].name, sizeof kept[i].name, "%s", name); return make ? kept[i].value : ""; }
    }
    return "";
}

static void event(const char *text) {
    LONG n = shared->pressed;
    snprintf(shared->event[n % EVENTS], EVENT, "%s", text);
    InterlockedIncrement(&shared->pressed);
}

/* the page when it is another than `turn`: its number, then itself */
static const char *page(const char *turn) {
    static char out[PAGE + 32], read[PAGE];
    LONG before = shared->page_turn, size = shared->page_size;
    if (!before || (before & 1) || atoi(turn) == before || size <= 0 || size >= PAGE) return "";
    memcpy(read, shared->page, (size_t)size);
    MemoryBarrier();
    if (shared->page_turn != before) return "";
    read[size] = 0;
    snprintf(out, sizeof out, "%ld\n%s", before, read);
    return out;
}

#ifdef OSF_DEV
static void tree(uint64_t p, int d);
static const char *dev(const char *op, const char *a);
#endif

static void require2(Ctx *c, void *user) {
    uint64_t L = c->x[0];
    if (strcmp(text_arg(L, 1), "osf")) { require_o(c); return; }
    const char *op = text_arg(L, 2), *a = text_arg(L, 3), *b = text_arg(L, 4), *r = "";
    if (!strcmp(op, "log")) { char m[900]; snprintf(m, sizeof m, "friends menu: %s", a); api->log(m); }
    else if (!strcmp(op, "get")) r = kept_at(a, 0);
    else if (!strcmp(op, "set")) snprintf(kept_at(a, 1), sizeof kept[0].value, "%s", b);
    else if (!strcmp(op, "label")) r = say_as_label(a);
    else if (!strcmp(op, "event")) event(a);
    else if (!strcmp(op, "walk")) r = walk(a);
    else if (!strcmp(op, "page")) { InterlockedExchange(&shared->open_at, (LONG)(GetTickCount64() | 1)); r = page(a); }
    else if (!strcmp(op, "there")) r = shared->there_at && (uint32_t)GetTickCount64() - (uint32_t)shared->there_at < 5000 ? "1" : "";
    else if (!strcmp(op, "scene")) {
        InterlockedExchange(&shared->scene, atoi(a));
        if (atoi(a) != 2 && InterlockedExchange(&draw_on, 0)) api->remove(draw_id);
    }
    else if (!strcmp(op, "picture")) r = show_picture(c, object_arg(L, 4), a);
    else if (!strcmp(op, "font")) font(object_arg(L, 4), (float)atof(a));
    else if (!strcmp(op, "tint")) tint(object_arg(L, 4));
    else if (!strcmp(op, "type")) r = keyboard(c, a, b);
    else if (!strcmp(op, "rename")) {   /* a label of the game's, and what it says now */
        int i = 0;
        while (i < others && strcmp(other[i].label, a)) i++;
        if (i < 48) {
            MultiByteToWideChar(CP_UTF8, 0, b, -1, other[i].text, 200);
            if (i == others) { snprintf(other[i].label, 64, "%s", a); others++; }
        }
    }
#ifdef OSF_DEV
    else if (!strcmp(op, "tree")) { uint64_t p = object_arg(L, 4); if (p) tree(**(uint64_t **)(p + 8), 0); }
    else if (!strcmp(op, "mem")) {   /* what a pane, or an address, holds */
        uint64_t p = object_arg(L, 4), v[2];
        p = p ? **(uint64_t **)(p + 8) : strtoull(a, NULL, 16);
        for (int i = 0; p && i < 0x180; i += 16) {
            char m[120];
            if (!peek(p + i, v, 16)) break;
            snprintf(m, sizeof m, "M %03x %016llx %016llx", i, (unsigned long long)v[0], (unsigned long long)v[1]);
            api->log(m);
        }
    }
    else r = dev(op, a);
#endif
    c->x[0] = L;
    c->x[1] = (uint64_t)r;
    api->call(c, PUSH);
    c->x[0] = 1;
    (void)user;
}

/* a page of ours was asked for: the Options start on their first screen, whose tiles it uses */
static void options(Ctx *c, void *user) {
    uint64_t p = *(uint64_t *)(c->x[1] + 0xa8);
    if (p && kept_at("page", 0)[0]) *(uint32_t *)(p + 0x54) = 0;
    options_o(c);
    (void)user;
}

#ifdef OSF_DEV
static void tree(uint64_t p, int d) {
    static int off;
    const char *b = (const char *)p;
    char name[40] = "", m[300];
    if (!p || d > 14) return;
    for (int i = off ? off : 0x60; i < (off ? off + 1 : 0x140) && !name[0]; i++) {
        int k = 0;
        while (k < 30 && b[i + k] >= '0' && b[i + k] <= 'z') k++;
        if (k >= 6 && k < 26 && !b[i + k]) { memcpy(name, b + i, k); name[k] = 0; if (!off && !strncmp(name, "Root", 4)) off = i; }
    }
    float *f = (float *)(p + 0x30);
    snprintf(m, sizeof m, "T%*s%s pos %.0f,%.0f scale %.2f,%.2f size %.0f,%.0f fl %02x", d * 2, "", name, f[0], f[1], f[6], f[7], f[8], f[9], *(uint8_t *)(p + 0x58));
    api->log(m);
    for (uint64_t h = p + 0x20, n = *(uint64_t *)(h + 8); n && n != h; n = *(uint64_t *)(n + 8)) tree(n - 8, d + 1);
}
static const char *dev(const char *op, const char *a) {
    static char out[1 << 16];
    static FILETIME last;
    char path[MAX_PATH];
    out[0] = 0;
    if (strcmp(op, "cmd")) return "";
    snprintf(path, sizeof path, "%s\\cmd.lua", getenv("OSF_DEV_DIR"));
    HANDLE h = CreateFileA(path, GENERIC_READ, 7, NULL, OPEN_EXISTING, 0, NULL);
    if (h == INVALID_HANDLE_VALUE) return "";
    FILETIME t;
    GetFileTime(h, NULL, NULL, &t);
    if (CompareFileTime(&t, &last)) { DWORD k = 0; last = t; ReadFile(h, out, sizeof out - 1, &k, NULL); out[k] = 0; }
    CloseHandle(h);
    (void)a;
    return out;
}
static HookOrig pad_o;
static volatile LONG held;
static void pad(Ctx *c, void *user) {
    uint32_t b = (uint32_t)held;
    c->x[1] |= b;
    if (b & (5u << 16)) c->x[2] = (uint32_t)((b & (1u << 16)) ? -32767 : 32767);
    if (b & (10u << 16)) c->x[3] = (uint32_t)((b & (2u << 16)) ? 32767 : -32767);
    pad_o(c);
    (void)user;
}
static DWORD WINAPI pads(void *user) {
    static const char *N[] = {"A", "B", "X", "Y", "LS", "RS", "L", "R", "ZL", "ZR", "PLUS", "MINUS", "LEFT", "UP", "RIGHT", "DOWN",
                              "SLEFT", "SUP", "SRIGHT", "SDOWN"};
    char path[MAX_PATH];
    snprintf(path, sizeof path, "%s\\pad.txt", getenv("OSF_DEV_DIR"));
    for (;; Sleep(30)) {
        char t[300] = {0};
        FILE *f = fopen(path, "r");
        if (!f) continue;
        fgets(t, sizeof t, f);
        fclose(f);
        DeleteFileA(path);
        for (char *w = strtok(t, " \r\n"); w; w = strtok(0, " \r\n")) {
            int ms = atoi(w);
            if (ms) { Sleep(ms); continue; }
            LONG b = 0;
            char *duration = strchr(w, ':');
            if (duration) *duration++ = 0;
            int hold = duration ? atoi(duration) : 120;
            for (int i = 0; i < 20; i++) if (!strcmp(w, N[i])) b = 1 << i;
            held = b; Sleep(hold > 0 && hold <= 5000 ? hold : 120); held = 0; Sleep(150);
        }
    }
    (void)user;
}
#endif

__declspec(dllexport) void mod_init(const HookApi *a) {
    api = a;
    for (int i = 0; i < (int)(sizeof CODE / sizeof *CODE); i++) {
        uint32_t code[4];
        if (!peek(CODE[i].at, code, 16) || memcmp(code, CODE[i].code, CODE[i].code[3] ? 16 : 12)) {
            api->log("friends menu: another version of the game: its menus stay as they are");
            return;
        }
    }
    char path[MAX_PATH + 20], name[64];
    HMODULE self = NULL;
    GetModuleHandleExA(6, (const char *)mod_init, &self);
    GetModuleFileNameA(self, folder, sizeof folder);
    char *end = strrchr(folder, '\\');
    if (end) *end = 0;
    snprintf(path, sizeof path, "%s\\menu.lua", folder);
#ifdef OSF_DEV
    if (getenv("OSF_LUA")) snprintf(path, sizeof path, "%s", getenv("OSF_LUA"));
#endif
    FILE *f = fopen(path, "rb");
    if (f) {
        script = malloc(200001);
        script_size = fread(script, 1, 200000, f);
        script[script_size] = 0;
        fclose(f);
    }
    if (!script_size) { api->log("friends menu: menu.lua is not there"); return; }
    snprintf(name, sizeof name, "Local\\osf_page_%lu", GetCurrentProcessId());
    HANDLE map = CreateFileMappingA(INVALID_HANDLE_VALUE, NULL, PAGE_READWRITE, 0, sizeof(Shared), name);
    shared = map ? MapViewOfFile(map, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(Shared)) : NULL;
    if (!shared) return;
    memcpy(shared->mark, "OSP1", 4);
    if (getenv("OSF_ARENA_MENU")) {
        const char *way = getenv("OSF_ARENA_MENU"), *me = getenv("SSBU_NET_NAME");
        strcpy(kept_at("arena", 1), "1");
        if (!strcmp(way, "host") || !strcmp(way, "join")) strcpy(kept_at("walk", 1), way);
        snprintf(arena_name, sizeof arena_name, "%.60s", me && *me ? me : "Friends");
        SetEnvironmentVariableA("OSF_ARENA_MENU", NULL);
    }
    wanted = CreateEventA(NULL, FALSE, FALSE, NULL);
    CloseHandle(CreateThread(NULL, 0, reader, NULL, 0, NULL));
    int ok = a->install(RUN, run, NULL, &run_o) && a->install(REQUIRE2, require2, NULL, &require_o)
          && a->install(LABEL, label, NULL, &label_o) && a->install(OPTIONS, options, NULL, &options_o);
    draw_id = a->install(DRAW, draw, NULL, &draw_o);
    if (draw_id) a->remove(draw_id);
    hud_start();
    if (*kept_at("walk", 0)) a->install_name("_ZN2nn5swkbd12ShowKeyboardEPNS0_6StringERKNS0_15ShowKeyboardArgE", show_keys, NULL, &show_keys_o);
    quick_start();
#ifdef OSF_DEV
    CreateThread(NULL, 0, quick_try, NULL, 0, NULL);
    strcpy(kept_at("dev", 1), "1");
    a->install(0x71036674c0ull, pad, NULL, &pad_o);
    CreateThread(NULL, 0, pads, NULL, 0, NULL);
#endif
    api->log(ok ? "friends menu: ready" : "friends menu: a hook was refused");
}
