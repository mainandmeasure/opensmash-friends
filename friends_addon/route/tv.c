/* SPDX-License-Identifier: GPL-3.0-or-later
 * The big screen of an arena: moving pictures of the companion's (companion\Tv.cs), drawn by hud.c behind everything else of ours.
 * (part of hud.c, which includes it)
 *
 * The companion writes each picture into the one of two places that is not the newest, and then says which is. Here only the newest is
 * taken, copied first: nobody waits for the other. A texture is made anew for each (hud_make, which knows no other way); the one that
 * is seen stays until the next is whole, and three more places are between it and the one that is freed: the graphics card is done with
 * that by then. What a picture costs is measured, and pictures are made as seldom as that needs.
 * With the TV off, or a match on, only one number is read here. */

enum { TV_WIDE = 640, TV_HIGH = 360, TV_STILL_WIDE = 768, TV_STILL_HIGH = 432, TV_STILLS = 2, TV_SPRITES = 8, TV_KEPT = 4, TV_IMAGE = 1000 };
enum { TV_LEAST_MS = 33, TV_MOST_MS = 500, TV_SHARE = 12 };   /* one picture may take a twelfth of the time until the next */
typedef struct TvSprite {      /* as a HudSprite, but its size moves too, and it can swing over its place and back */
    float from[4], to[4];      /* its middle, and its size */
    uint32_t at, ms, swing, colour;
    int32_t image;             /* -1 plain, 0 the moving picture, 1.. the still ones */
    float alpha_from, alpha_to;
} TvSprite;
typedef struct TvFrame { volatile LONG turn; int32_t wide, high, spare; uint8_t rgba[TV_WIDE * TV_HIGH * 4]; } TvFrame;
typedef struct TvStill { volatile LONG turn; int32_t wide, high, spare; uint8_t rgba[TV_STILL_WIDE * TV_STILL_HIGH * 4]; } TvStill;
typedef struct Tv {
    char mark[4];
    volatile LONG on;          /* the companion's: there is something to draw */
    volatile LONG there_at;    /* its tick */
    volatile LONG turn, count; /* of the sprites */
    volatile LONG newest;      /* 1 + which of the two frames is, 0: none */
    volatile LONG taken;       /* ours: how many pictures were made */
    volatile LONG cost_us;     /* ours: what one costs (the mean) */
    volatile LONG every_ms;    /* ours: how often one is wanted at the most */
    volatile LONG drawn_at;    /* ours */
    LONG spare[6];
    TvSprite sprite[TV_SPRITES];
    TvFrame frame[2];
    TvStill still[TV_STILLS];
} Tv;
static Tv *tv;
static struct { uint64_t made[TV_KEPT][2]; int now, whole; LONG turn; int place; uint32_t at; float cost; } tv_film;
static struct { uint64_t made[2][2]; int now, whole; LONG turn; uint32_t since; } tv_stills[TV_STILLS];

static int tv_on(LONG phase) { return tv && tv->on && !phase && (int32_t)((uint32_t)GetTickCount64() - (uint32_t)tv->there_at) < 3000; }

static float tv_swing(float t) { t = (t < 0 ? 0 : t > 1 ? 1 : t) - 1; return 1 + 2.4f * t * t * t + 1.4f * t * t; }   /* a little too far, and back */

/* the TV as sprites of this moment, into the places that end at `end`; how many */
static int tv_sprites(HudSprite *end, LONG phase, uint32_t now) {
    static TvSprite s[TV_SPRITES];
    LONG count = 0;
    if (!tv_on(phase)) return 0;
    for (int i = 0; ; i++) {
        LONG turn = tv->turn;
        MemoryBarrier();
        count = tv->count;
        if (count <= 0 || count > TV_SPRITES) return 0;
        memcpy(s, tv->sprite, sizeof *s * count);
        MemoryBarrier();
        if (!(turn & 1) && tv->turn == turn) break;
        if (i == 3) return 0;
    }
    for (int i = 0; i < count; i++) {
        HudSprite *o = end - count + i;
        const TvSprite *v = &s[i];
        float t = v->ms ? (float)(int32_t)(now - v->at) / (float)v->ms : 1, at = v->swing ? tv_swing(t) : hud_ease(t), a = hud_ease(t);
        memset(o, 0, sizeof *o);
        for (int k = 0; k < 2; k++) {
            o->from[k] = o->to[k] = v->from[k] + (v->to[k] - v->from[k]) * at;
            o->size[k] = v->from[2 + k] + (v->to[2 + k] - v->from[2 + k]) * at;
            if (!(o->size[k] >= 1)) o->size[k] = 1;
        }
        o->colour = v->colour;
        o->image = v->image < 0 ? -1 : TV_IMAGE + v->image;
        o->alpha_from = o->alpha_to = v->alpha_from + (v->alpha_to - v->alpha_from) * a;
    }
    tv->drawn_at = (LONG)(now | 1);
    return count;
}

static uint64_t tv_texture(int image) {
    image -= TV_IMAGE;
    if (image == 0) return tv_film.whole ? hud_texture(tv_film.made[tv_film.now]) : 0;
    if (image < 1 || image > TV_STILLS) return 0;
    return tv_stills[image - 1].whole ? hud_texture(tv_stills[image - 1].made[tv_stills[image - 1].now]) : 0;
}

/* the next picture, when there is one and its time has come. After the drawing: it is seen from the next frame on */
static void tv_make(Ctx *c, uint32_t now) {
    static uint8_t pixels[TV_STILL_WIDE * TV_STILL_HIGH * 4];
    for (int i = 0; i < TV_STILLS; i++) {
        TvStill *p = &tv->still[i];
        LONG turn = p->turn;
        int wide = p->wide, high = p->high, k = tv_stills[i].now ^ 1;
        if (!turn || turn & 1 || turn == tv_stills[i].turn || (tv_stills[i].since && now - tv_stills[i].since < 400)) continue;
        if (wide <= 0 || wide > TV_STILL_WIDE || high <= 0 || high > TV_STILL_HIGH) continue;
        tv_stills[i].since = now | 1;
        memcpy(pixels, p->rgba, (size_t)wide * high * 4);
        MemoryBarrier();
        if (p->turn != turn) return;
        if (hud_make(c, tv_stills[i].made[k], pixels, wide, high)) { tv_stills[i].now = k; tv_stills[i].whole = 1; tv_stills[i].turn = turn; }
        return;
    }
    int place = (int)tv->newest - 1;
    if (place < 0 || place > 1) return;
    TvFrame *f = &tv->frame[place];
    LONG turn = f->turn;
    MemoryBarrier();
    int wide = f->wide, high = f->high, k = (tv_film.now + 1) % TV_KEPT;
    if (turn & 1 || (tv_film.whole && place == tv_film.place && turn == tv_film.turn) || wide <= 0 || wide > TV_WIDE || high <= 0 || high > TV_HIGH) return;
    uint32_t every = (uint32_t)(tv_film.cost * TV_SHARE / 1000);
    every = every < TV_LEAST_MS ? TV_LEAST_MS : every > TV_MOST_MS ? TV_MOST_MS : every;
    tv->every_ms = (LONG)every;
    if (tv_film.at && now - tv_film.at + 8 < every) return;   /* (+ 8: the frames of the game are not in step with it) */
    memcpy(pixels, f->rgba, (size_t)wide * high * 4);
    MemoryBarrier();
    if (f->turn != turn) return;   /* (it was written meanwhile: there is a newer one) */
    LARGE_INTEGER a, b, hz;
    QueryPerformanceFrequency(&hz);
    QueryPerformanceCounter(&a);
    int whole = hud_make(c, tv_film.made[k], pixels, wide, high);
    QueryPerformanceCounter(&b);
    float us = (float)((double)(b.QuadPart - a.QuadPart) * 1e6 / (double)hz.QuadPart);
    if (us > 200000) us = 200000;   /* (the first of all makes the queue) */
    tv_film.cost += (us - tv_film.cost) * .1f;
    tv_film.at = now | 1;
    tv->cost_us = (LONG)tv_film.cost;
    if (!whole) return;
    tv_film.now = k; tv_film.whole = 1; tv_film.turn = turn; tv_film.place = place;
    InterlockedIncrement(&tv->taken);
}

static void tv_start(void) {
    char name[64];
    snprintf(name, sizeof name, "Local\\osf_tv_%lu", GetCurrentProcessId());
    HANDLE map = CreateFileMappingA(INVALID_HANDLE_VALUE, NULL, PAGE_READWRITE, 0, sizeof(Tv), name);   /* (its pages cost nothing until they are written) */
    Tv *t = map ? MapViewOfFile(map, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(Tv)) : NULL;
    if (!t) { if (map) CloseHandle(map); return; }
    t->every_ms = TV_LEAST_MS;
    MemoryBarrier();
    memcpy(t->mark, "OST1", 4);
    tv = t;
}
