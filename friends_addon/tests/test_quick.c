/* SPDX-License-Identifier: GPL-3.0-or-later
 * route\quick.c without a game: what a held Start does, and what the game gets of the controller meanwhile. */
#include <windows.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>
static void say(const char *t) { (void)t; }
static struct { void (*log)(const char *); } api_ = {say}, *api = &api_;
static int peek(uint64_t a, void *to, size_t n) { memcpy(to, (void *)(uintptr_t)a, n); return 1; }
#include "../route/quick.c"
static int bad;
#define CHECK(c, t) do { int ok_ = !!(c); bad += !ok_; printf("%s %s\n", ok_ ? "ok  " : "FAIL", t); } while (0)
static QuickShared mem;
static uint32_t now;
static QuickRaw go(int pad, uint32_t buttons, int x, int y, uint32_t ms) {   /* held for that long, read every 4 ms */
    QuickRaw r = {buttons, {x, y}}, o = {0};
    for (uint32_t end = now + ms; now < end; now += 4) { mem.there_at = (LONG)now; o = quick_step(&quick.pad[pad], r, now); }
    return o;
}
static void fresh(void) { memset(&mem, 0, sizeof mem); memset(&quick, 0, sizeof quick); quick.shared = &mem; now = 100000; }
static int last(void) { return mem.events ? mem.event[(mem.events - 1) % Q_EVENTS] : 0; }
int main(void) {
    enum { START = Q_START, X = 4 };
    fresh();
    CHECK(go(0, START, 0, 0, 300).buttons == 0 && mem.held_since, "Start goes down: the game waits, the hold is seen");
    CHECK(go(0, 0, 0, 0, 40).buttons == START && !mem.held_since, "let go early: the game gets a press");
    CHECK(go(0, 0, 0, 0, 100).buttons == 0 && !(mem.open & 1), "which ends, and nothing opened");
    go(0, START | X, 0, 0, 4);
    CHECK(go(0, START | X, 0, 0, 3000).buttons == (START | X) && !(mem.open & 1), "Start with another button is the game's");
    go(0, 0, 0, 0, 20);
    go(0, START, 0, 0, 500);
    CHECK(go(0, START | X, 0, 0, 40).buttons == (START | X) && !mem.held_since, "another button joins: both are the game's");
    go(0, 0, 0, 0, 20);
    CHECK(go(0, START, 20000, 0, 1500).axis[0] == 20000, "walking on while Start is held");
    go(0, START, 0, 0, 600);
    CHECK((mem.open & 1) && !mem.held_since, "two seconds: it is open");
    CHECK(go(0, START, 0, 0, 1000).buttons == 0 && (mem.open & 1) && !mem.events, "still held: nothing, and it stays open");
    QuickRaw o = go(0, X | Q_EAST, 30000, 30000, 8);
    CHECK(!o.buttons && !o.axis[0] && !o.axis[1], "open: the game gets nothing of this controller");
    CHECK(last() == QE_YES && mem.events >= 1, "A chooses");
    CHECK(go(1, X, 9000, 0, 8).buttons == X, "the other controllers play on");
    go(0, 0, 0, 0, 20);
    LONG n = mem.events;
    go(0, Q_DOWN, 0, 0, 200); CHECK(mem.events == n + 1 && last() == QE_DOWN, "down: one step");
    go(0, Q_DOWN, 0, 0, 500); CHECK(mem.events > n + 2, "held: more steps");
    go(0, 0, 0, 0, 20); n = mem.events;
    go(0, 0, -30000, 100, 100); CHECK(mem.events == n + 1 && last() == QE_LEFT, "the stick too");
    go(0, 0, -12000, 100, 100); CHECK(mem.events == n + 1, "a stick on its way back is no second step");
    go(0, 0, 0, 0, 20);
    CHECK(go(0, Q_SOUTH, 0, 0, 400).buttons == 0 && !(mem.open & 1) && last() == QE_BACK, "B closes it, and the game does not hear that B");
    go(0, 0, 0, 0, 20);
    CHECK(go(0, Q_SOUTH, 0, 0, 20).buttons == Q_SOUTH, "the next B is the game's");
    go(0, 0, 0, 0, 20); go(0, START, 0, 0, 2100); go(0, 0, 0, 0, 20);
    CHECK(mem.open & 1, "open again"); go(0, START, 0, 0, 3000);
    CHECK(!(mem.open & 1), "Start closes, and held on does not open it at once"); go(0, 0, 0, 0, 20);
    go(0, START, 0, 0, 2100); go(0, 0, 0, 0, 15100); CHECK(!(mem.open & 1), "nobody touches it: it closes");
    go(0, 0, 0, 0, 20); go(0, START, 0, 0, 2100); mem.close++; go(0, 0, 0, 0, 20); CHECK(!(mem.open & 1), "the companion closes it");
    go(0, 0, 0, 0, 20); go(0, START, 0, 0, 2100); go(0, 0, 0, 0, 20); mem.labels = 1; go(0, Q_SOUTH, 0, 0, 8);
    CHECK(last() == QE_YES && (mem.open & 1), "letters: A is at the bottom");
    go(0, Q_EAST, 0, 0, 8); go(0, 0, 0, 0, 20); mem.close++; go(0, 0, 0, 0, 20); mem.labels = 0;
    /* what is pressed anew after it closed counts at once; what was held then does not */
    go(0, START, 0, 0, 2100); go(0, 0, 0, 0, 20); go(0, Q_SOUTH, 0, 0, 8);
    o = go(0, Q_SOUTH | X, 25000, 0, 8); CHECK(o.buttons == X && o.axis[0] == 25000, "closed with B: the next button and the stick are the game's at once, that B is not");
    go(0, 0, 0, 0, 20); n = mem.events; go(0, START, 25000, 0, 2100); go(0, START, 25000, 0, 900);
    CHECK((mem.open & 1) && mem.events == n, "opened while running: the stick held since before chooses nothing");
    go(0, 0, 0, 0, 20); go(0, 0, 25000, 0, 20); CHECK(mem.events == n + 1 && last() == QE_RIGHT, "after a rest it does");
    mem.close++; go(0, 0, 25000, 0, 8); CHECK(go(0, 0, 25000, 0, 8).axis[0] == 0 && go(0, 0, 25000, 0, 700).axis[0] == 25000, "a stick held as it closes is the game's a moment later");
    go(0, 0, 0, 0, 20);
    /* two short presses */
    go(0, START, 0, 0, 100); go(0, 0, 0, 0, 40);
    CHECK(go(0, START, 0, 0, 40).buttons == 0 && go(0, 0, 0, 0, 8).buttons == START, "pressed twice quickly: the game gets both");
    go(0, 0, 0, 0, 100); go(0, START, 0, 0, 2100); go(0, 0, 0, 0, 20);
    /* the companion ends while it is open */
    now += 3500; QuickRaw z = {0}; quick_step(&quick.pad[0], z, now); quick_step(&quick.pad[0], z, now);
    CHECK(!(mem.open & 1), "the companion is gone: closed");
    QuickRaw s = {START}; CHECK(quick_step(&quick.pad[0], s, now).buttons == START, "and Start is the game's at once");
    printf(bad ? "%d FAILED\n" : "ALL PASS\n", bad);
    return bad != 0;
}
