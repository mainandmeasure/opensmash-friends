/* SPDX-License-Identifier: GPL-3.0-or-later
 * Pictures of the companion's in the game's own picture: the slide-in panels, and what is shown beside the fighters in a match.
 * (part of menu.c, which includes it)
 *
 * The game draws its menus and its match display with panes: first each says its numbers (CALC: matrix, colours, into the frame's
 * buffer), then each is drawn (SHOW). After the last plain picture pane of a frame, the same pane says other numbers and is drawn
 * again, once for each picture of ours, and is put back as it was: the game's own drawing, in its own frame, no window over it.
 *
 * Picture pane: +0x50 size, +0x58 what it is (1 seen, 0x10 its matrix is to be made anew), +0x59 alpha, +0x5a its alpha as it is shown, +0x60 what more it has, +0x70 its matrix (3 rows of 4), +0xa8 texture
 * places, +0xd8 material, +0xe0 the colours of its corners. Material: +8 black, +0xc white, +0x14 how many textures (2 bits),
 * +0x18 the textures (16 bytes each, the texture at +8), +0x38 a shader of its own. */

#define TEXTURE 0x7103794430ull    /* (texture, its RGBA, across, down, sRGB): made from these bytes; the end of JPEG's work */

#define CALC 0x710005efe0ull       /* (pane, drawing, numbers, 0): says its numbers */
#define SHOW 0x71000604b0ull       /* (picture pane, drawing, commands): draws it */
#define MAP 0x710007a0e0ull        /* (buffer, which): the frame's buffer can be written; UNMAP: no more */
#define UNMAP 0x710007a160ull
static const struct { uint64_t at; uint32_t code[4]; } HUD_CODE[] = {
    {TEXTURE, {0xa9ba6ffc, 0xa90167fa, 0xa9025ff8, 0xa90357f6}}, {CALC, {0xd101c3ff, 0xa90267fa, 0xa9035ff8, 0xa90457f6}},
    {MAP, {0xf81e0ff3, 0xa9017bfd, 0x910043fd, 0xb9402c08}}, {UNMAP, {0xf81e0ff3, 0xa9017bfd, 0x910043fd, 0xb9802c08}},
    {SHOW, {0xd10103ff, 0xa90157f6, 0xa9024ff4, 0xa9037bfd}},
};

enum { HUD_IMAGES = 24, HUD_SPRITES = 64, HUD_WIDE = 512, HUD_HIGH = 160, HUD_ROOM = 0x800 };
typedef struct HudSprite {
    float from[2], to[2];      /* its middle: across from the screen's middle, up from it, of 1920 x 1080 */
    float size[2];
    uint32_t at, ms;           /* GetTickCount: when it begins to move, and for how long */
    uint32_t shown, gone;      /* from when to when it is there at all; 0 0: always */
    uint32_t colour;           /* 0xAABBGGRR, times the image's own */
    int32_t image;             /* -1: a plain area of that colour */
    float alpha_from, alpha_to;
} HudSprite;
typedef struct HudImage { volatile LONG turn; int32_t wide, high, spare; uint8_t rgba[HUD_WIDE * HUD_HIGH * 4]; } HudImage;
typedef struct Hud {
    char mark[4];
    volatile LONG turn;        /* odd while the companion writes the sprites */
    volatile LONG count;
    volatile LONG there_at;    /* the companion's tick: with none for 3 seconds nothing is drawn */
    volatile LONG drawn_at;    /* ours: the last frame that had them */
    LONG spare[11];
    HudSprite sprite[HUD_SPRITES];
    HudImage image[HUD_IMAGES];
} Hud;
static Hud *hud;
static struct { LONG turn; int now; uint32_t since; uint64_t made[2][2]; int whole[2]; } hud_made[HUD_IMAGES];   /* two each: the one before stays while it may still be drawn */
static uint64_t hud_white[2];
static HookOrig texture_o, show_o;
static int show_id;
static volatile LONG show_on;
static __declspec(thread) const void *hud_pixels;
static __declspec(thread) int hud_wide, hud_high;

/* the smallest whole JPEG: 1 x 1. What it shows does not matter: its bytes are exchanged for ours on their way */
static const uint8_t HUD_JPEG[] = {
#include "hud_jpeg.h"
};

static void texture(Ctx *c, void *user) {
    if (hud_pixels) { c->x[1] = (uint64_t)hud_pixels; c->x[2] = (uint64_t)hud_wide; c->x[3] = (uint64_t)hud_high; }
    texture_o(c);
    (void)user;
}

static int hud_make(Ctx *c, uint64_t *made, const void *rgba, int wide, int high) {
    uint64_t keep[31], a = 0, b = 0;
    memcpy(keep, c->x, sizeof keep);
    hud_pixels = rgba; hud_wide = wide; hud_high = high;
    c->x[0] = (uint64_t)made; c->x[1] = (uint64_t)HUD_JPEG; c->x[2] = sizeof HUD_JPEG; c->x[3] = 1;   /* (its colours are a screen's) */
    api->call(c, JPEG);
    hud_pixels = NULL;
    memcpy(c->x, keep, sizeof keep);
    return made[0] && peek(made[0] + 8, &a, 8) && peek(a, &b, 8) && b;
}
static uint64_t hud_texture(const uint64_t *made) { uint64_t a = 0, b = 0; return made[0] && peek(made[0] + 8, &a, 8) && peek(a, &b, 8) ? b : 0; }

/* a pane that can be drawn once more as ours */
static int hud_plain(uint64_t p, uint64_t *slot) {
    uint64_t kind = 0, m = 0, own = 1, places = 0;
    uint32_t more = 1, textures = 0;
    uint16_t sets = 0;
    return peek(p, &kind, 8) && kind == 0x7105240748ull && peek(p + 0x60, &more, 4) && !more && peek(p + 0xa8, &places, 8) && !places
        && peek(p + 0xd8, &m, 8) && peek(m, &kind, 8) && kind == 0x7104f3f7a8ull && peek(m + 0x38, &own, 8) && !own
        && peek(m + 0x14, &textures, 4) && (textures & 3) == 1 && peek(m + 0x18, slot, 8) && *slot && (sets = 1);
}

static float hud_ease(float t) { t = t < 0 ? 0 : t > 1 ? 1 : t; return 1 - (1 - t) * (1 - t) * (1 - t); }

/* how far the game itself has ever filled a frame's buffer (it fills some in several parts): ours goes to the end of it, behind that */
static HookOrig unmap_o;
static int unmap_id;
static struct { uint64_t buffer, size, end; } hud_filled[64];
static __declspec(thread) int hud_own;
static void unmap(Ctx *c, void *user) {
    uint64_t cb = c->x[0], end = 0;
    if (!hud_own && peek(cb + 0x40, &end, 8) && !(*(uint8_t *)cb & 1)) {
        int i = 0, k = (int)(cb >> 4 & 63);
        while (i < 64 && hud_filled[(k + i) & 63].buffer && hud_filled[(k + i) & 63].buffer != cb) i++;
        k = i < 64 ? (k + i) & 63 : k;
        if (hud_filled[k].buffer != cb || hud_filled[k].size != *(uint64_t *)(cb + 0x18)) { hud_filled[k].end = 0; hud_filled[k].size = *(uint64_t *)(cb + 0x18); }
        hud_filled[k].buffer = cb;
        if (end > hud_filled[k].end) hud_filled[k].end = end;
    }
    unmap_o(c);
    (void)user;
}
static uint64_t hud_end(uint64_t cb) {
    for (int i = 0, k = (int)(cb >> 4 & 63); i < 64; i++) if (hud_filled[(k + i) & 63].buffer == cb) return hud_filled[(k + i) & 63].end;
    return ~0ull;
}

static void hud_draw(Ctx *c, const uint64_t args[4], uint64_t slot) {
    static HudSprite s[HUD_SPRITES];
    LONG count = 0;
    uint32_t now = (uint32_t)GetTickCount64();
    for (int i = 0; ; i++) {   /* (a whole list, or none in this frame) */
        LONG turn = hud->turn;
        MemoryBarrier();
        count = hud->count;
        if (count < 0 || count > HUD_SPRITES) return;
        memcpy(s, hud->sprite, sizeof *s * count);
        MemoryBarrier();
        if (!(turn & 1) && hud->turn == turn) break;
        if (i == 3) return;
    }
    uint64_t p = args[0], m = *(uint64_t *)(p + 0xd8), was = *(uint64_t *)(slot + 8);
    uint64_t cb = *(uint64_t *)(args[1] + 0xc8), size = *(uint64_t *)(cb + 0x18), end = hud_end(cb);
    if (*(uint8_t *)cb & 3 || end > size || size - end < HUD_ROOM) return;
    static const float flat[16] = {1 / 960.f, 0, 0, 0, 0, 1 / 540.f, 0, 0, 0, 0, -1 / 300.f, 0, 0, 0, 0, 1};   /* the whole screen, whatever this layout has */
    uint8_t keep[0x100], stuff[0x60], view[64];
    uint64_t numbers[16] = {0};                       /* what CALC is told: only that all is as bright as it says */
    float *bright = (float *)&numbers[3];
    *bright = 1;
    memcpy(keep, (void *)(uintptr_t)p, sizeof keep);
    memcpy(stuff, (void *)(uintptr_t)m, sizeof stuff);
    memcpy(view, (void *)(uintptr_t)(args[1] + 0x10), 64);
    memcpy((void *)(uintptr_t)(args[1] + 0x10), flat, 64);
    c->x[0] = cb; c->x[1] = *(uint32_t *)(cb + 0x30);
    api->call(c, MAP);
    *(uint64_t *)(cb + 0x40) = ((size > HUD_SPRITES * HUD_ROOM && size - HUD_SPRITES * HUD_ROOM > end ? size - HUD_SPRITES * HUD_ROOM : end) + 0xff) & ~0xffull;
    *(uint64_t *)(p + 0x28) = p + 0x20;               /* (without the panes that are in it) */
    if (!hud_white[0]) { static const uint32_t one[16] = {~0u, ~0u, ~0u, ~0u, ~0u, ~0u, ~0u, ~0u, ~0u, ~0u, ~0u, ~0u, ~0u, ~0u, ~0u, ~0u}; hud_make(c, hud_white, one, 4, 4); }
    for (int i = 0; i < count; i++) {
        const HudSprite *v = &s[i];
        if ((v->gone && (int32_t)(now - v->gone) >= 0) || (v->shown && (int32_t)(now - v->shown) < 0)) continue;
        uint64_t t = hud_texture(hud_white);
        if (v->image >= 0) {
            if (v->image >= HUD_IMAGES) continue;
            HudImage *im = &hud->image[v->image];
            LONG turn = im->turn;
            int k = hud_made[v->image].now;
            if (!(turn & 1) && turn && turn != hud_made[v->image].turn && (!hud_made[v->image].turn || now - hud_made[v->image].since > 400)
                && im->wide > 0 && im->wide <= HUD_WIDE && im->high > 0 && im->high <= HUD_HIGH) {
                k ^= 1;
                hud_made[v->image].whole[k] = hud_make(c, hud_made[v->image].made[k], im->rgba, im->wide, im->high);
                hud_made[v->image].now = k; hud_made[v->image].since = now;
                if (im->turn == turn) hud_made[v->image].turn = turn;
            }
            t = hud_made[v->image].whole[k] ? hud_texture(hud_made[v->image].made[k]) : 0;
        }
        if (!t) continue;
        float at = v->ms ? hud_ease((float)(int32_t)(now - v->at) / (float)v->ms) : 1, x = v->from[0] + (v->to[0] - v->from[0]) * at, y = v->from[1] + (v->to[1] - v->from[1]) * at;
        float a = v->alpha_from + (v->alpha_to - v->alpha_from) * at;
        float matrix[12] = {1, 0, 0, x, 0, 1, 0, y, 0, 0, 1, 0};
        uint32_t white = v->colour | 0xff000000u;
        a = (a < 0 ? 0 : a > 1 ? 1 : a) * (float)(v->colour >> 24);
        if (a < 1) continue;
        memcpy((void *)(uintptr_t)(p + 0x50), v->size, 8);
        *(uint8_t *)(p + 0x58) = (keep[0x58] | 1) & ~0x70;   /* seen, and its matrix is right as it is */
        *(uint8_t *)(p + 0x59) = *(uint8_t *)(p + 0x5a) = (uint8_t)a;
        memcpy((void *)(uintptr_t)(p + 0x70), matrix, 48);
        memset((void *)(uintptr_t)(p + 0xe0), 0xff, 16);
        *(uint32_t *)(m + 8) = 0; *(uint32_t *)(m + 12) = white;
        *(uint64_t *)(slot + 8) = t;
        if (size - *(uint64_t *)(cb + 0x40) < HUD_ROOM) break;
        c->x[0] = p; c->x[1] = args[1]; c->x[2] = (uint64_t)numbers; c->x[3] = 0;
        api->call(c, CALC);
        c->x[0] = p; c->x[1] = args[1]; c->x[2] = args[2];
        show_o(c);
    }
    c->x[0] = cb;
    hud_own = 1; unmap_o(c); hud_own = 0;
    memcpy((void *)(uintptr_t)p, keep, sizeof keep);
    memcpy((void *)(uintptr_t)m, stuff, sizeof stuff);
    *(uint64_t *)(slot + 8) = was;
    memcpy((void *)(uintptr_t)(args[1] + 0x10), view, 64);
    InterlockedExchange(&hud->drawn_at, (LONG)(now | 1));
}

/* Which pane is the last one of a frame is known from the frame before; a pane that is drawn again begins the next frame. */
static uint64_t hud_seen[1024], hud_last, hud_host;
static int hud_seens, hud_done;
static int hud_wanted(void) { return hud && hud->count > 0 && (uint32_t)GetTickCount64() - (uint32_t)hud->there_at < 3000; }
static void show(Ctx *c, void *user) {
    const uint64_t args[4] = {c->x[0], c->x[1], c->x[2], c->x[3]};
    uint64_t slot = 0;
    show_o(c);
    (void)user;
    if (!hud_wanted() || !hud_plain(args[0], &slot)) return;
    unsigned at = (unsigned)(args[0] >> 4) * 2654435761u >> 22;
    while (hud_seen[at] && hud_seen[at] != args[0]) at = (at + 1) & 1023;
    if (hud_seen[at] || hud_seens > 800) { memset(hud_seen, 0, sizeof hud_seen); hud_seens = 0; hud_host = hud_last; hud_done = 0; at = (unsigned)(args[0] >> 4) * 2654435761u >> 22; }
    hud_seen[at] = hud_last = args[0]; hud_seens++;
    if (args[0] == hud_host && !hud_done) { hud_done = 1; hud_draw(c, args, slot); }
}

/* the drawing of panes is only listened to while something is to be shown */
static DWORD WINAPI hud_watch(void *user) {
    for (;; Sleep(100)) {
        LONG want = hud_wanted();
        if (InterlockedExchange(&show_on, want) != want) { if (want) { api->enable(unmap_id); api->enable(show_id); } else { api->remove(show_id); api->remove(unmap_id); } }
    }
    (void)user;
    return 0;
}

static void hud_start(void) {
    char name[64];
    int fits = 1;
    for (int i = 0; i < (int)(sizeof HUD_CODE / sizeof *HUD_CODE); i++) { uint32_t code[4]; fits &= peek(HUD_CODE[i].at, code, 16) && !memcmp(code, HUD_CODE[i].code, 16); }
    show_id = fits && api->install(TEXTURE, texture, NULL, &texture_o) && (unmap_id = api->install(UNMAP, unmap, NULL, &unmap_o)) ? api->install(SHOW, show, NULL, &show_o) : 0;
    if (!show_id) { api->log("friends menu: no pictures over the match"); return; }
    api->remove(show_id); api->remove(unmap_id);
    snprintf(name, sizeof name, "Local\\osf_hud_%lu", GetCurrentProcessId());
    HANDLE map = CreateFileMappingA(INVALID_HANDLE_VALUE, NULL, PAGE_READWRITE, 0, sizeof(Hud), name);
    Hud *h = map ? MapViewOfFile(map, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(Hud)) : NULL;
    if (!h) return;
    memcpy(h->mark, "OSH1", 4);
    hud = h;
    CloseHandle(CreateThread(NULL, 0, hud_watch, NULL, 0, NULL));
}
