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
/* a graphics queue: made (it, the device, ...), given work, waited for, ended (it, the device) */
#define Q_MAKE 0x7100037d50ull
#define Q_SUBMIT 0x7100037e60ull
#define Q_FINISH 0x7100037ed0ull
#define Q_END 0x7100037de0ull

#define CALC 0x710005efe0ull       /* (pane, drawing, numbers, 0): says its numbers */
#define SHOW 0x71000604b0ull       /* (picture pane, drawing, commands): draws it */
#define PAD_SET 0x71036674c0ull    /* (controller, buttons, sticks): what was read, kept */
static const uint32_t PAD_CODE[4] = {0xa9bf7bfd, 0x910003fd, 0x1e220044, 0x90007068};
#define MAP 0x710007a0e0ull        /* (buffer, which): the frame's buffer can be written; UNMAP: no more */
#define UNMAP 0x710007a160ull
#define PANE_NAME 0xb0
#define FRAME_END 0x71038701e0ull  /* a frame is whole */
static const struct { uint64_t at; uint32_t code[4]; } HUD_CODE[] = {
    {FRAME_END, {0xf81b0ff9, 0xa9015ff8, 0xa90257f6, 0xa9034ff4}},
    {TEXTURE, {0xa9ba6ffc, 0xa90167fa, 0xa9025ff8, 0xa90357f6}}, {CALC, {0xd101c3ff, 0xa90267fa, 0xa9035ff8, 0xa90457f6}},
    {MAP, {0xf81e0ff3, 0xa9017bfd, 0x910043fd, 0xb9402c08}}, {UNMAP, {0xf81e0ff3, 0xa9017bfd, 0x910043fd, 0xb9802c08}},
    {SHOW, {0xd10103ff, 0xa90157f6, 0xa9024ff4, 0xa9037bfd}},
    {Q_MAKE, {0xd10183ff, 0xa9044ff4, 0xa9057bfd, 0x910143fd}},
    {Q_SUBMIT, {0xa9be4ff4, 0xa9017bfd, 0x910043fd, 0x90029368}},
    {Q_FINISH, {0x90029368, 0xf9439508, 0xf9400400, 0xf9400101}},
    {Q_END, {0xf81d0ff5, 0xa9014ff4, 0xa9027bfd, 0x910083fd}},
};

enum { HUD_IMAGES = 71, HUD_SPRITES = 64, HUD_WIDE = 768, HUD_HIGH = 240, HUD_ROOM = 0x800 };
typedef struct HudSprite {
    float from[2], to[2];      /* its middle: across from the screen's middle, up from it, of 1920 x 1080 */
    float size[2];
    uint32_t at, ms;           /* GetTickCount: when it begins to move, and for how long */
    uint32_t shown, gone;      /* from when to when it is there at all; 0 0: always */
    uint32_t colour;           /* 0xAABBGGRR, times the image's own */
    int32_t image;             /* -1: a plain area of that colour */
    float alpha_from, alpha_to;
} HudSprite;
typedef struct HudImage { volatile LONG turn; int32_t wide, high, other;   /* 1: of another thing than the one before in this place */ uint8_t rgba[HUD_WIDE * HUD_HIGH * 4]; } HudImage;
typedef struct Hud {
    char mark[4];
    volatile LONG turn;        /* odd while the companion writes the sprites */
    volatile LONG count;
    volatile LONG there_at;    /* the companion's tick: with none for 3 seconds nothing is drawn */
    volatile LONG drawn_at;    /* ours: the last frame that had them */
    volatile LONG phase;       /* ours: 1 fighters are there and it is not GO yet, 2 the fight, 3 it is over, 0 none */
    volatile LONG phase_at;
    volatile LONG asks;        /* the companion's: a button is waited for (its bit, as the game has it) */
    volatile LONG presses;     /* ours: how often it was pressed, and since when it is held (0: it is not) */
    volatile LONG held_since;
    volatile LONG held_at;     /* ours: the last time its controller said so */
    LONG spare[3];
    volatile LONG page_at;     /* ours: the last time a page of the game's own lay over its screen (Message in an arena, a question) */
    LONG list;                 /* tests: one frame's panes into the log */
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

/* TEXTURE makes a graphics queue for each picture and ends it again. Its making is slow here: the game stood still for 0.2 s with
 * every picture. So the first one stays, and the later pictures use it. Only our own pictures: hud_pixels is this thread's. */
static __declspec(align(64)) uint8_t hud_queue[0x2040];   /* (the game's own clears 0x2028 for it) */
static int hud_queued;
static HookOrig q_o[4];
static void queue(Ctx *c, void *user) {
    int what = (int)(intptr_t)user;
    if (hud_pixels) {
        if (what == 3) return;
        c->x[0] = (uint64_t)hud_queue;
        if (what == 0 && hud_queued) return;
        if (what == 0) hud_queued = 1;
    }
    q_o[what](c);
}

static int hud_make(Ctx *c, uint64_t *made, const void *rgba, int wide, int high) {
    uint64_t keep[31], a = 0, b = 0;
    memcpy(keep, c->x, sizeof keep);
    hud_pixels = rgba; hud_wide = wide; hud_high = high;
    c->x[0] = (uint64_t)made; c->x[1] = (uint64_t)HUD_JPEG; c->x[2] = sizeof HUD_JPEG; c->x[3] = 1;   /* (its colours are a screen's) */
#ifdef OSF_DEV
    LARGE_INTEGER t0, t1, hz; QueryPerformanceFrequency(&hz); QueryPerformanceCounter(&t0);
#endif
    api->call(c, JPEG);
#ifdef OSF_DEV
    { char line[80]; QueryPerformanceCounter(&t1); snprintf(line, sizeof line, "hud image %dx%d took %.2f ms", wide, high, (t1.QuadPart - t0.QuadPart) * 1000.0 / hz.QuadPart); api->log(line); }
#endif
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

#include "tv.c"   /* the big screen of an arena */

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
    static HudSprite all[TV_SPRITES + HUD_SPRITES], *const s = all + TV_SPRITES;   /* (the TV's are before them: behind) */
    static uint8_t pixels[HUD_WIDE * HUD_HIGH * 4];
    LONG count = 0;
    int drawn = 0;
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
    const int page = hud->page_at && (int32_t)(now - (uint32_t)hud->page_at) < 1000;   /* (a page or question of the game's own: the TV waits behind it) */
    const int tvs = tv_sprites(s, hud->phase || page, now);
    const uint64_t most = (uint64_t)(HUD_SPRITES + tvs) * HUD_ROOM;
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
    *(uint64_t *)(cb + 0x40) = ((size > most && size - most > end ? size - most : end) + 0xff) & ~0xffull;
    *(uint64_t *)(p + 0x28) = p + 0x20;               /* (without the panes that are in it) */
    int made = 0;                                     /* one picture a frame at the most, and in the menus a few: the game waits for the graphics card at each */
    const int some = hud->phase ? 1 : 4;
    if (!hud_white[0]) { static const uint32_t one[16] = {~0u, ~0u, ~0u, ~0u, ~0u, ~0u, ~0u, ~0u, ~0u, ~0u, ~0u, ~0u, ~0u, ~0u, ~0u, ~0u}; hud_make(c, hud_white, one, 4, 4); }
    for (int i = -tvs; i < count; i++) {
        const HudSprite *v = &s[i];
        if ((v->gone && (int32_t)(now - v->gone) >= 0) || (v->shown && (int32_t)(now - v->shown) < 0)) continue;
        uint64_t t = hud_texture(hud_white);
        if (i < 0 && v->image >= 0) t = tv_texture(v->image);
        else if (v->image >= 0) {
            if (v->image >= HUD_IMAGES) continue;
            HudImage *im = &hud->image[v->image];
            LONG turn = im->turn;
            int k = hud_made[v->image].now;
            if (made < some && !(turn & 1) && turn && turn != hud_made[v->image].turn && (!hud_made[v->image].since || now - hud_made[v->image].since > 400)
                && im->wide > 0 && im->wide <= HUD_WIDE && im->high > 0 && im->high <= HUD_HIGH) {
                /* (a copy first: the companion may begin the next one meanwhile. Only a whole one takes the place of the one before) */
                int wide = im->wide, high = im->high;
                hud_made[v->image].since = now | 1; made++;
                if (wide > 0 && wide <= HUD_WIDE && high > 0 && high <= HUD_HIGH) memcpy(pixels, im->rgba, (size_t)wide * high * 4);
                MemoryBarrier();
                if (im->turn == turn) {
                    hud_made[v->image].whole[k ^ 1] = hud_make(c, hud_made[v->image].made[k ^ 1], pixels, wide, high);
                    if (hud_made[v->image].whole[k ^ 1]) { hud_made[v->image].now = k ^= 1; hud_made[v->image].turn = turn; }   /* (else once more, a little later) */
                }
            }
            t = hud_made[v->image].whole[k] && (!im->other || hud_made[v->image].turn == turn) ? hud_texture(hud_made[v->image].made[k]) : 0;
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
        drawn++;
    }
    if (tvs && !made) tv_make(c, now);
    c->x[0] = cb;
    hud_own = 1; unmap_o(c); hud_own = 0;
    memcpy((void *)(uintptr_t)p, keep, sizeof keep);
    memcpy((void *)(uintptr_t)m, stuff, sizeof stuff);
    *(uint64_t *)(slot + 8) = was;
    memcpy((void *)(uintptr_t)(args[1] + 0x10), view, 64);
    if (drawn) InterlockedExchange(&hud->drawn_at, (LONG)(now | 1));
}

/* A frame's last pane is known from the frames before it. (A pane that comes again does not say that the next has begun: some are
 * drawn twice in one.) The end of a frame is said on another thread than its panes are drawn on: on a busy computer it comes in the
 * midst of them, or two frames' panes come between two ends. So one odd frame does not choose another pane, and ours are drawn as
 * often as the chosen one's turn comes. */
static volatile LONG hud_frame;
static HookOrig frame_o;
static int frame_id;
static SRWLOCK hud_turn = SRWLOCK_INIT;   /* the end of a frame is said on another thread than its panes are drawn on */
static uint64_t hud_last, hud_host;
static int hud_lasts, hud_hosts;   /* which time in its frame that was */
static uint64_t hud_next;          /* another pane was the last one: how often in a row */
static int hud_nexts, hud_streak, hud_seen, hud_unseen;   /* seen: the chosen one was drawn in this frame; unseen: frames without it */
static struct { uint64_t pane; LONG frame; int times; } hud_panes[1024];   /* how often each was drawn in this frame, also with others between */
static volatile LONG hud_began;     /* the frame at which the buffers were begun to be watched (anew) */
static volatile LONG hud_busy;
static int hud_times(uint64_t pane) {
    for (int i = 0, k = (int)((pane >> 4 ^ pane >> 13) & 1023); i < 1024; i++, k = (k + 1) & 1023) {
        if (hud_panes[k].frame != hud_frame) { hud_panes[k].pane = pane; hud_panes[k].frame = hud_frame; return hud_panes[k].times = 1; }
        if (hud_panes[k].pane == pane) return ++hud_panes[k].times;
    }
    return 0;
}
/* (signed: the companion's clock can be a moment ahead of this one, which is not three seconds of silence) */
static int hud_there(void) { return (int32_t)((uint32_t)GetTickCount64() - (uint32_t)hud->there_at) < 3000; }
static int hud_wanted(void) { return hud && (hud->count > 0 || tv_on(hud->phase)) && hud_there(); }
#ifdef OSF_DEV
#define HUD_COUNT(i) InterlockedIncrement(&hud->spare[i])
static LONG hud_listed;
static void hud_list(const uint64_t a[4], uint64_t cb, int plain) {   /* list: one frame's panes into the log */
    static uint64_t was;
    char name[25] = "", line[200];
    if (hud->list == 1) { hud->list = 2; hud_listed = hud_frame + 1; }
    if (hud->list != 2 || hud_frame < hud_listed) return;
    if (hud_frame > hud_listed) { hud->list = 0; return; }
    float v[16] = {0};
    for (int o = 0xb0; o < 0xd8; o += 4) if (peek(a[0] + o, name, 24) && name[0] > 32 && name[1] > 32 && name[2] > 32) break;
    peek(a[1] + 0x10, v, 64);
    snprintf(line, sizeof line, "hud %lu %s%s pane %llx %.24s draw %llx cmd %llx cb %llx view %.5f %.5f %.2f %.2f", GetCurrentThreadId(), plain ? "plain" : "other", a[0] == hud_host ? " HOST" : "", (unsigned long long)a[0], name, (unsigned long long)a[1], (unsigned long long)a[2], (unsigned long long)cb, v[0], v[5], v[3], v[7]);
    api->log(line);
    was = cb; (void)was;
}
#else
#define HUD_COUNT(i) (void)0
#define hud_list(a, cb, plain) (void)0
#endif
static void show(Ctx *c, void *user) {
    const uint64_t args[4] = {c->x[0], c->x[1], c->x[2], c->x[3]};
    uint64_t slot = 0, cb = 0, size = 0;
    show_o(c);
    (void)user;
    uint64_t name;
    if (hud && hud_there() && peek(args[0] + PANE_NAME, &name, 8) && (name == 0x5f706f705f636970ull || (name == 0x6d5f656c63726963ull && !hud->phase && (InterlockedExchange(&press_.question, (LONG)((uint32_t)GetTickCount64() | 1)), 1)))) InterlockedExchange(&hud->page_at, (LONG)((uint32_t)GetTickCount64() | 1));   /* pic_pop_...: the dark behind it; circle_m...: a question (Leave the arena?) */
    if (!hud_wanted() || !peek(args[1] + 0xc8, &cb, 8) || !peek(cb + 0x18, &size, 8)) return;
    int plain = hud_plain(args[0], &slot);
    hud_list(args, cb, plain);
    if (!plain) { HUD_COUNT(0); return; }
    if (*(uint8_t *)cb & 3 || hud_end(cb) > size || size - hud_end(cb) < 2 * HUD_ROOM) { HUD_COUNT(1); return; }   /* (no room for ours in this layout) */
    HUD_COUNT(2);
    AcquireSRWLockExclusive(&hud_turn);
    hud_lasts = hud_times(args[0]); hud_last = args[0];
    if (args[0] == hud_host) hud_seen = 1;
    int now = args[0] == hud_host && hud_hosts > 0 && hud_lasts % hud_hosts == 0 && hud_frame - hud_began >= 6;   /* (first how far the game fills each buffer) */
    ReleaseSRWLockExclusive(&hud_turn);
    if (now && !InterlockedExchange(&hud_busy, 1)) {
        uint64_t keep[32 + 64];   /* the game goes on as if only its own pane had been drawn */
        memcpy(keep, c, sizeof keep);
        hud_draw(c, args, slot);
        memcpy(c, keep, sizeof keep);
        InterlockedExchange(&hud_busy, 0);
    }
}

static void frame(Ctx *c, void *user) {   /* the game's own end of a frame */
#ifdef OSF_DEV
    if (hud->list) { char line[60]; snprintf(line, sizeof line, "hud %lu FRAME %ld", GetCurrentThreadId(), hud_frame); api->log(line); }
#endif
    AcquireSRWLockExclusive(&hud_turn);
    if (hud_last) {   /* (a frame without panes says nothing) */
        hud_unseen = hud_seen ? 0 : hud_unseen + 1;
        if (hud_last == hud_host && hud_lasts == hud_hosts) hud_streak = 0;
        else {
            hud_streak = hud_last == hud_next && hud_lasts == hud_nexts ? hud_streak + 1 : 1;
            hud_next = hud_last; hud_nexts = hud_lasts;
            if (hud_streak >= 3 || hud_unseen >= 2 || !hud_host) { hud_host = hud_last; hud_hosts = hud_lasts; hud_streak = hud_unseen = 0; }
        }
    }
    hud_last = 0; hud_seen = 0; hud_frame++;
    ReleaseSRWLockExclusive(&hud_turn);
    frame_o(c);
    loud_frame(c);
    (void)user;
}

/* A match: the fighters are made some seconds before GO (FighterManager: fighters at +0x20, "ready, go" was at +0xd2) */
static int hud_phase(int was) {
    static uint64_t fighters;
    uint64_t manager = 0, impl = 0, entry[8] = {0}, count = 0;
    uint8_t go = 0;
    int there = 0;
    if (!fighters && !(fighters = api->address("_ZN3lib9SingletonIN3app14FighterManagerEE9instance_E"))) return 0;
    if (!peek(fighters, &manager, 8) || !peek(manager, &impl, 8) || !peek(impl + 0xd2, &go, 1) || !peek(impl + 0x20, entry, sizeof entry)) return 0;
    for (int i = 0; i < 8; i++) there += entry[i] && peek(entry[i] + 0x4150, &count, 8) && count && count <= 8;
    return there < 2 ? 0 : go ? 2 : was >= 2 ? 3 : 1;
}

/* The walk into the arena (menu.lua, osf.walk): it knows the screen from the game's own layouts, and asks for one button at a time.
 * While it walks, player 1's other buttons wait; B ends it. */
static volatile LONG walk_press, walk_from, walk_at, walk_ended;
static int walk_since(LONG at) { int32_t ms = (int32_t)((uint32_t)GetTickCount64() - (uint32_t)at); return ms < 0 ? 0 : ms; }
static int walk_holds(void) { return walk_at && walk_since(walk_at) < 400; }
static void walk_pad(Ctx *c) {
    uint32_t slot = 1;
    if (!walk_holds() || !peek(c->x[0] + 8, &slot, 4) || slot) return;
    if (c->x[1] & 2) { InterlockedExchange(&walk_ended, 1); InterlockedExchange(&walk_at, 0); InterlockedExchange(&walk_press, 0); return; }
    c->x[1] = walk_press && walk_since(walk_from) < 60 ? (uint64_t)walk_press : 0;   /* (a few readings: held longer, a menu moves more than one row) */
    c->x[2] = c->x[3] = c->x[4] = c->x[5] = 0;
}

static HookOrig hud_pad_o;
static int hud_pad_id;
static void hud_pad(Ctx *c, void *user) {   /* (only while something is asked, before GO, when the game does nothing with it) */
    static uint64_t from;
    walk_pad(c);
    if (drop.shared && !walk_holds()) {
        AcquireSRWLockExclusive(&drop_lock);
        drop_step(c->x, hud && hud->phase, (uint32_t)GetTickCount64());
        if (press_.want) press_step(c->x, !drop.last || drop.last == c->x[0], !hud || hud->phase || drop.owner, (uint32_t)GetTickCount64());
        ReleaseSRWLockExclusive(&drop_lock);
    }
    LONG bit = hud ? hud->asks : 0;
    if (bit && c->x[1] & (uint32_t)bit) {
        if (hud->held_since ? from == c->x[0] : hud->phase == 1) InterlockedExchange(&hud->held_at, (LONG)(uint32_t)GetTickCount64());
        /* (as it is in this very moment: what the watch last saw can be from before GO) */
        if (!hud->held_since && hud->phase == 1 && hud_phase(1) == 1) { from = c->x[0]; InterlockedExchange(&hud->held_since, (LONG)((uint32_t)GetTickCount64() | 1)); InterlockedIncrement(&hud->presses); }
    } else if (hud && hud->held_since && from == c->x[0]) InterlockedExchange(&hud->held_since, 0);
    hud_pad_o(c);
    (void)user;
}

/* the drawing of panes is only listened to while something is to be shown */
#include "mouse.c"
static DWORD WINAPI hud_watch(void *user) {
    LONG padding = 0;
    int none = 0;
    for (;; Sleep(50)) {
        int phase = hud_phase(hud->phase);
        drop_scene();
        mouse_watch();
        if (drop.shared) press_look(&shared->page_turn, &shared->page_size, shared->page, drop.shared->scene, (uint32_t)GetTickCount64());
        none = phase ? 0 : none + 1;
        if (none && none < 4) phase = hud->phase;   /* (one look that failed is not the end of a match) */
        if (phase != hud->phase) { hud->phase_at = (LONG)((uint32_t)GetTickCount64() | 1); InterlockedExchange(&hud->phase, phase); }
        if (hud->held_since && (int32_t)((uint32_t)GetTickCount64() - (uint32_t)hud->held_at) > 200) hud->held_since = 0;   /* (its controller is gone) */
        LONG asks = hud->asks && hud_there();
        if (hud_pad_id && (asks | (walk_holds() || press_.want || drop_wanted() ? 1L << 30 : 0)) != padding) { padding = asks | (walk_holds() || press_.want || drop_wanted() ? 1L << 30 : 0); if (!asks) hud->held_since = 0; if (padding) api->enable(hud_pad_id); else api->remove(hud_pad_id); }
        LONG want = hud_wanted() || press_.want || loud_wanted() || (hud->page_at && hud_there() && (int32_t)((uint32_t)GetTickCount64() - (uint32_t)hud->page_at) < 1000);   /* (nothing is drawn over a page of the game's own: its end has to be seen) */
        if (InterlockedExchange(&show_on, want) != want) { if (want) { memset(hud_filled, 0, sizeof hud_filled); hud_began = hud_frame; api->enable(unmap_id); api->enable(frame_id); api->enable(show_id); } else { api->remove(show_id); api->remove(frame_id); api->remove(unmap_id); } }
    }
    (void)user;
    return 0;
}

static void hud_start(void) {
    char name[64];
    uint32_t code[4];
    int fits = 1;
    for (int i = 0; i < (int)(sizeof HUD_CODE / sizeof *HUD_CODE); i++) { fits &= peek(HUD_CODE[i].at, code, 16) && !memcmp(code, HUD_CODE[i].code, 16); }
    snprintf(name, sizeof name, "Local\\osf_hud_%lu", GetCurrentProcessId());
    HANDLE map = fits ? CreateFileMappingA(INVALID_HANDLE_VALUE, NULL, PAGE_READWRITE, 0, sizeof(Hud), name) : NULL;   /* (stays open: with its last handle the name goes) */
    if (!(hud = map ? MapViewOfFile(map, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(Hud)) : NULL)) { api->log("friends menu: no pictures over the match"); return; }
    int queues[4], kept = 1;
    static const uint64_t Q[4] = {Q_MAKE, Q_SUBMIT, Q_FINISH, Q_END};
    for (int i = 0; i < 4; i++) kept &= (queues[i] = api->install(Q[i], queue, (void *)(intptr_t)i, &q_o[i])) != 0;
    if (!kept) for (int i = 0; i < 4; i++) if (queues[i]) api->remove(queues[i]);   /* (all of them or none: then a picture is slow) */
    int texture_id = api->install(TEXTURE, texture, NULL, &texture_o);
    unmap_id = api->install(UNMAP, unmap, NULL, &unmap_o);
    frame_id = api->install(FRAME_END, frame, NULL, &frame_o);
    show_id = api->install(SHOW, show, NULL, &show_o);
    if (show_id) api->remove(show_id);
    if (frame_id) api->remove(frame_id);
    if (unmap_id) api->remove(unmap_id);
    if (!texture_id || !unmap_id || !frame_id || !show_id) { if (texture_id) api->remove(texture_id); api->log("friends menu: no pictures over the match"); return; }
    tv_start();
    hud_pad_id = peek(PAD_SET, code, 16) && !memcmp(code, PAD_CODE, 16) ? api->install(PAD_SET, hud_pad, NULL, &hud_pad_o) : 0;
    if (hud_pad_id) api->remove(hud_pad_id);
    memcpy(hud->mark, hud_pad_id ? "OSH1" : "OSH2", 4);   /* (2: no button can be read) */
    CloseHandle(CreateThread(NULL, 0, hud_watch, NULL, 0, NULL));
}
