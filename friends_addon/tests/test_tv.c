/* SPDX-License-Identifier: GPL-3.0-or-later
 * route\tv.c without a game: which picture is taken, how often, and what is drawn where. The real shared memory, written as the companion does. */
#include <windows.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>
#include <math.h>
typedef struct { uint64_t x[31]; } Ctx;
typedef struct HudSprite { float from[2], to[2], size[2]; uint32_t at, ms, shown, gone, colour; int32_t image; float alpha_from, alpha_to; } HudSprite;
static float hud_ease(float t) { t = t < 0 ? 0 : t > 1 ? 1 : t; return 1 - (1 - t) * (1 - t) * (1 - t); }
static uint64_t hud_texture(const uint64_t *made) { return made[0]; }
static int makes, slow, fails, got_wide, got_high;
static uint8_t got;
static int hud_make(Ctx *c, uint64_t *made, const void *rgba, int wide, int high) {
    (void)c; makes++; got = *(const uint8_t *)rgba; got_wide = wide; got_high = high;
    if (slow) Sleep(slow);
    if (fails) return 0;
    made[0] = (uint64_t)makes; return 1;
}
/* the game's memory and its sound engine, as far as the loudness needs them */
static const uint32_t loud_code[4] = {0xd10143ff, 0xfd0013e8, 0xa9034ff4, 0xa9047bfd};
static int peek(uint64_t at, void *to, size_t n) { (void)at; memcpy(to, loud_code, n); return 1; }
typedef void (*HookFn)(Ctx *c, void *user);
typedef void (*HookOrig)(Ctx *c);
static HookFn hooked;
static float engine[8];
static void engine_is(Ctx *c) { engine[c->x[0] & 7] = *(float *)((char *)c + 256); c->x[0] = 99; }
static int install(uint64_t at, HookFn f, void *user, HookOrig *was) { (void)at; (void)user; hooked = f; *was = engine_is; return 1; }
static void say(const char *t) { (void)t; }
static const struct { int (*install)(uint64_t, HookFn, void *, HookOrig *); void (*log)(const char *); } api_ = {install, say}, *api = &api_;
#include "../route/tv.c"
static int bad;
#define CHECK(c, t) do { int ok_ = !!(c); bad += !ok_; printf("%s %s\n", ok_ ? "ok  " : "FAIL", t); } while (0)
static Ctx ctx;
static HudSprite out[TV_SPRITES];
static void put(uint8_t v, int wide, int high) {
    int to = tv->newest == 1;
    TvFrame *f = &tv->frame[to];
    f->turn++; f->wide = wide; f->high = high; memset(f->rgba, v, sizeof f->rgba); f->turn++; tv->newest = to + 1;
}
static void beat(void) { tv->there_at = (LONG)(uint32_t)GetTickCount64(); }
static int seen(LONG phase, uint32_t now) { beat(); return tv_sprites(out + TV_SPRITES, phase, now); }
int main(void) {
    uint32_t now = 1000000;
    CHECK(!tv_on(0) && !tv_sprites(out + TV_SPRITES, 0, now), "no memory: nothing");
    tv_start();
    CHECK(tv && !memcmp(tv->mark, "OST1", 4) && sizeof(TvSprite) == 60, "its memory is there");
    CHECK(offsetof(Tv, sprite) == 64 && offsetof(Tv, frame) == 64 + 8 * 60 && offsetof(Tv, still) == 544 + 2 * (16 + 640 * 360 * 4), "laid out as companion\\Tv.cs has it");
    tv->count = 1; tv->sprite[0].image = 0; tv->sprite[0].colour = ~0u; tv->sprite[0].alpha_from = tv->sprite[0].alpha_to = 1;
    CHECK(!seen(0, now), "off: nothing");
    tv->on = 1;
    CHECK(seen(0, now) == 1 && !seen(1, now) && !seen(2, now) && !seen(3, now), "on: drawn, but in no part of a match");
    tv->there_at = (LONG)((uint32_t)GetTickCount64() - 5000);
    CHECK(!tv_on(0), "the companion is gone: nothing");
    tv->turn = 1; CHECK(!seen(0, now), "half written: not in this frame"); tv->turn = 2;
    tv->count = 99; CHECK(!seen(0, now), "a count that cannot be"); tv->count = 1;
    TvSprite *s = tv->sprite;
    s->from[0] = 0; s->to[0] = 100; s->from[2] = 200; s->to[2] = 400; s->from[3] = s->to[3] = 50; s->at = now; s->ms = 400; s->swing = 1;
    float most = 0;
    for (uint32_t t = 0; t <= 400; t += 10) { seen(0, now + t); if (out[7].size[0] > most) most = out[7].size[0]; if (!t) CHECK(fabsf(out[7].size[0] - 200) < .1f && fabsf(out[7].to[0]) < .1f, "a move begins where it was"); }
    CHECK(out[7].size[0] == 400 && out[7].to[0] == 100 && most > 402 && most < 440, "it swings a little too far, and is there at its end");
    CHECK(out[7].image == TV_IMAGE, "the moving picture");
    CHECK(!tv_texture(TV_IMAGE) && !tv_texture(TV_IMAGE + 1) && !tv_texture(TV_IMAGE + 9), "no texture before there is a picture");
    tv_make(&ctx, now); CHECK(!makes, "nothing new: nothing is made");
    put(7, 640, 360); tv_make(&ctx, now);
    CHECK(makes == 1 && got == 7 && got_wide == 640 && tv->taken == 1 && tv_texture(TV_IMAGE), "the first picture");
    tv_make(&ctx, now += 100); CHECK(makes == 1, "the same one is not made twice");
    put(8, 640, 360); put(9, 640, 360); put(10, 320, 180); tv_make(&ctx, now += 100);
    CHECK(makes == 2 && got == 10 && got_wide == 320, "of three only the newest");
    put(11, 640, 360); tv_make(&ctx, now += 5); CHECK(makes == 2, "not before its time"); tv_make(&ctx, now += 40); CHECK(makes == 3 && got == 11, "then");
    put(12, 9999, 360); tv_make(&ctx, now += 100); put(12, 640, -1); tv_make(&ctx, now += 100); put(12, 0, 0); tv_make(&ctx, now += 100);
    tv->newest = 7; tv_make(&ctx, now += 100); tv->newest = -3; tv_make(&ctx, now += 100);
    CHECK(makes == 3, "sizes and places that cannot be are left alone");
    tv->newest = 1; put(13, 640, 360); tv->frame[tv->newest - 1].turn++; tv_make(&ctx, now += 100); CHECK(makes == 3, "one that is being written is not taken"); tv->frame[tv->newest - 1].turn++;
    fails = 1; uint64_t before = tv_texture(TV_IMAGE); tv_make(&ctx, now += 100); CHECK(makes == 4 && tv_texture(TV_IMAGE) == before, "one that could not be made: the one before stays"); fails = 0;
    uint64_t kept[3]; for (int i = 0; i < 3; i++) { put((uint8_t)(20 + i), 640, 360); tv_make(&ctx, now += 100); kept[i] = tv_texture(TV_IMAGE); }
    int there = 0; for (int i = 0; i < TV_KEPT; i++) for (int k = 0; k < 3; k++) there += tv_film.made[i][0] == kept[k];
    CHECK(there == 3, "the ones before are kept while the graphics card may have them");
    slow = 12; for (int i = 0; i < 40; i++) { put((uint8_t)i, 640, 360); tv_make(&ctx, now += 600); }
    CHECK(tv->cost_us > 8000 && tv->every_ms > 90 && tv->every_ms <= TV_MOST_MS, "slow to make: made less often");
    int m = makes; for (int i = 0; i < 100; i++) { put((uint8_t)i, 640, 360); tv_make(&ctx, now += 16); }
    CHECK(makes - m <= 20, "so it has a small part of the time only"); slow = 0;
    m = makes; tv->still[0].wide = 768; tv->still[0].high = 432; tv->still[0].turn = 2; tv_make(&ctx, now += 600); CHECK(makes == m + 1 && got_wide == 768 && tv_texture(TV_IMAGE + 1), "the frame around it");
    /* two channels at once */
    m = makes; put(50, 640, 360); tv_make(&ctx, now += 600); CHECK(makes == m + 1 && !tv_texture(TV_IMAGE + 3), "one channel: no second picture");
    CHECK(offsetof(Tv, second) == 56 && offsetof(Tv, frame2) == offsetof(Tv, still) + 2 * (16 + 768 * 432 * 4), "the second one's place, as companion\\TvLink.cs has it");
    for (int i = 0; i < 80; i++) { put(1, 640, 360); tv_make(&ctx, now += 600); }   /* (the cost of before is forgotten) */
    TvFrame *f2 = &tv->frame2[0]; f2->wide = 640; f2->high = 360; memset(f2->rgba, 77, sizeof f2->rgba); f2->turn = 2; tv->second = 1;
    m = makes; put(51, 640, 360); before = tv_texture(TV_IMAGE); tv_make(&ctx, now += 600); CHECK(makes == m + 1, "two are new: one in a frame"); tv_make(&ctx, now += 16);
    CHECK(makes == m + 2 && tv_texture(TV_IMAGE + 3) && tv_texture(TV_IMAGE) != before && tv_texture(TV_IMAGE + 3) != tv_texture(TV_IMAGE), "both are there, each its own");
    tv_make(&ctx, now += 600); CHECK(makes == m + 2, "nothing new at either: nothing is made");
    tv->second = 0; CHECK(!tv_texture(TV_IMAGE + 3), "one again: the second is gone at once"); tv_make(&ctx, now += 600); tv->second = 1; CHECK(!tv_texture(TV_IMAGE + 3), "and nothing old comes back with the next"); tv->second = 0;
    /* how loud the game is */
    _Alignas(16) static uint8_t room[256 + 32 * 16]; Ctx *c = (Ctx *)room; float *v0 = (float *)(room + 256);
    memset(engine, 0, sizeof engine); c->x[0] = 4; *v0 = .5f; hooked(c, NULL); CHECK(engine[4] == .5f, "the game's own word goes through");
    CHECK(!loud_wanted(), "nobody asks: nothing to do");
    tv->music = 0; tv->game = 50; tv->loud_at = (LONG)GetTickCount64() | 1; CHECK(loud_wanted(), "asked");
    c->x[0] = 7; c->x[5] = 5; *v0 = 3; loud_frame(c); CHECK(engine[4] == 0 && engine[2] == .5f && engine[3] == .5f && engine[5] == .5f, "no music, and the rest at half");
    CHECK(c->x[0] == 7 && c->x[5] == 5 && *v0 == 3 && !loud_wanted(), "the game's registers are as they were");
    c->x[0] = 2; *v0 = .8f; hooked(c, NULL); CHECK(engine[2] == .4f, "changed in the game's options meanwhile: half of that");
    tv->music = 900; tv->game = -5; loud_frame(c); CHECK(engine[4] == 0 && engine[2] == 0, "never louder than the game wants, never under nothing");
    tv->loud_at = (LONG)((uint32_t)GetTickCount64() - 4000) | 1; loud_frame(c); CHECK(engine[4] == .5f && engine[2] == .8f && engine[3] == 1, "the companion is gone: as the game wants it");
    printf("%s\n", bad ? "FAILED" : "all fine");
    return bad;
}
