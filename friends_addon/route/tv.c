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
    volatile LONG loud_at;     /* the companion's tick for the next two: with none for 3 seconds the game is as loud as it wants to be */
    volatile LONG music, game; /* the companion's: how much of its music, and of all of it, in hundredths */
    volatile LONG loud_set;    /* ours: how often it was set */
    volatile LONG second;      /* the companion's: as newest, of the second film (two channels at once) */
    LONG spare;
    TvSprite sprite[TV_SPRITES];
    TvFrame frame[2];
    TvStill still[TV_STILLS];
    TvFrame frame2[2];         /* the second film's: image TV_STILLS + 1 */
} Tv;
static Tv *tv;
typedef struct TvFilm { uint64_t made[TV_KEPT][2]; int now, whole; LONG turn; int place; uint32_t at; float cost; } TvFilm;
static TvFilm tv_film, tv_film2;
static struct { uint64_t made[2][2]; int now, whole; LONG turn; uint32_t since; } tv_stills[TV_STILLS];

/* How loud the game is: it tells its sound engine for each kind (2 its sounds, 3 voices, 4 music, 5 the sounds of the stage) at its start and in its own options.
 * What it says is kept, and goes on as so much of it as the companion wants: on this PC only, nothing of it is saved, and the game's
 * options stay as they are. The game's own number for the kind is in x0, the loudness in s0 (0 to 1). */
#define LOUD 0x71037375f0ull
static const struct { uint64_t at; uint32_t code[4]; } LOUD_IS[] = {{LOUD, {0xd10143ff, 0xfd0013e8, 0xa9034ff4, 0xa9047bfd}}};
enum { LOUD_FIRST = 2, LOUD_LAST = 5, CTX_V = 256 };   /* (v0 lies behind x0 to x30 and sp) */
/* (one that it never spoke of is as loud as its engine began: whole) */
static HookOrig loud_o;
static float loud_wants[LOUD_LAST + 1] = {1, 1, 1, 1, 1, 1}, loud_music = 1, loud_game = 1;
static float loud_part(int kind) { return (kind == 4 ? loud_music : 1) * loud_game; }
static void loud(Ctx *c, void *user) {
    float *v = (float *)((char *)c + CTX_V), said = *v;
    uint32_t kind = (uint32_t)c->x[0];
    (void)user;
    if (kind >= LOUD_FIRST && kind <= LOUD_LAST && said >= 0 && said <= 4) { loud_wants[kind] = said; *v = said * loud_part((int)kind); }
    loud_o(c);
}
static void loud_look(float *music, float *game) {
    int there = tv && loud_o && tv->loud_at && (int32_t)((uint32_t)GetTickCount64() - (uint32_t)tv->loud_at) < 3000;
    LONG m = there ? tv->music : 100, g = there ? tv->game : 100;
    *music = (m < 0 ? 0 : m > 100 ? 100 : m) / 100.0f; *game = (g < 0 ? 0 : g > 100 ? 100 : g) / 100.0f;
}
static int loud_wanted(void) { float m, g; loud_look(&m, &g); return m != loud_music || g != loud_game; }
static void loud_frame(Ctx *c) {   /* on a thread of the game's, between two frames */
    static uint8_t keep[CTX_V + 32 * 16];
    float m, g;
    loud_look(&m, &g);
    if (m == loud_music && g == loud_game) return;
    loud_music = m; loud_game = g;
    memcpy(keep, c, sizeof keep);
    for (int kind = LOUD_FIRST; kind <= LOUD_LAST; kind++) {
        c->x[0] = (uint64_t)kind; memset((char *)c + CTX_V, 0, 16); *(float *)((char *)c + CTX_V) = loud_wants[kind] * loud_part(kind);
        loud_o(c);
        memcpy(c, keep, sizeof keep);
    }
    InterlockedIncrement(&tv->loud_set);
}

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
    if (image == TV_STILLS + 1) return tv_film2.whole && tv->second ? hud_texture(tv_film2.made[tv_film2.now]) : 0;
    if (image < 1 || image > TV_STILLS) return 0;
    return tv_stills[image - 1].whole ? hud_texture(tv_stills[image - 1].made[tv_stills[image - 1].now]) : 0;
}

static uint8_t tv_pixels[TV_STILL_WIDE * TV_STILL_HIGH * 4];
/* a film's next picture, when there is one and its time has come; whether the graphics card had work with it */
static int tv_next(Ctx *c, uint32_t now, TvFilm *film, TvFrame *frames, int place, int share) {
    if (place < 0 || place > 1) return 0;
    TvFrame *f = &frames[place];
    LONG turn = f->turn;
    MemoryBarrier();
    int wide = f->wide, high = f->high, k = (film->now + 1) % TV_KEPT;
    if (turn & 1 || (film->whole && place == film->place && turn == film->turn) || wide <= 0 || wide > TV_WIDE || high <= 0 || high > TV_HIGH) return 0;
    uint32_t every = (uint32_t)(film->cost * share / 1000);
    every = every < TV_LEAST_MS ? TV_LEAST_MS : every > TV_MOST_MS ? TV_MOST_MS : every;
    tv->every_ms = (LONG)every;
    if (film->at && now - film->at + 8 < every) return 0;   /* (+ 8: the frames of the game are not in step with it) */
    memcpy(tv_pixels, f->rgba, (size_t)wide * high * 4);
    MemoryBarrier();
    if (f->turn != turn) return 0;   /* (it was written meanwhile: there is a newer one) */
    LARGE_INTEGER a, b, hz;
    QueryPerformanceFrequency(&hz);
    QueryPerformanceCounter(&a);
    int whole = hud_make(c, film->made[k], tv_pixels, wide, high);
    QueryPerformanceCounter(&b);
    float us = (float)((double)(b.QuadPart - a.QuadPart) * 1e6 / (double)hz.QuadPart);
    if (us > 200000) us = 200000;   /* (the first of all makes the queue) */
    film->cost += (us - film->cost) * .1f;
    film->at = now | 1;
    tv->cost_us = (LONG)film->cost;
    if (!whole) return 1;
    film->now = k; film->whole = 1; film->turn = turn; film->place = place;
    InterlockedIncrement(&tv->taken);
    return 1;
}

/* After the drawing: what is made here is seen from the next frame on. One in a frame; two films share the time that one has */
static void tv_make(Ctx *c, uint32_t now) {
    static int other;
    uint8_t *const pixels = tv_pixels;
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
    const int two = tv->second != 0, share = TV_SHARE << two;
    if (!two) { tv_film2.whole = 0; tv_next(c, now, &tv_film, tv->frame, (int)tv->newest - 1, share); return; }
    other ^= 1;
    for (int i = 0; i < 2; i++)
        if (i ^ other ? tv_next(c, now, &tv_film2, tv->frame2, (int)tv->second - 1, share) : tv_next(c, now, &tv_film, tv->frame, (int)tv->newest - 1, share)) return;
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
    uint32_t code[4];
    if (!peek(LOUD, code, 16) || memcmp(code, LOUD_IS[0].code, 16) || !api->install(LOUD, loud, NULL, &loud_o)) { loud_o = NULL; api->log("friends menu: the game stays as loud as it is"); }
}
