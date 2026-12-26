/* SPDX-License-Identifier: GPL-3.0-or-later
 * route\drop.c without a game: what opens the friends' drop-down, what its presses become, and what the game gets meanwhile. */
#include <windows.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>
static void say(const char *t) { (void)t; }
static struct { void (*log)(const char *); } api_ = {say}, *api = &api_;
static int peek(uint64_t a, void *to, size_t n) { (void)a; (void)to; (void)n; return 0; }
#include "../route/drop.c"
#include "../route/press.h"
static int bad;
#define CHECK(c, t) do { int ok_ = !!(c); bad += !ok_; printf("%s %s\n", ok_ ? "ok  " : "FAIL", t); } while (0)
static DropShared mem;
static uint32_t now;
static int fight, silent;
static uint64_t x[6];
static uint32_t go(uint64_t pad, uint32_t buttons, int across, int up, uint32_t ms) {   /* held for that long, read each frame; what the game gets at the end */
    for (uint32_t end = now + ms; now < end; now += 16) {
        x[0] = pad; x[1] = buttons; x[2] = (uint64_t)(int64_t)across; x[3] = (uint64_t)(int64_t)up; x[4] = x[5] = 0;
        if (!silent) mem.there_at = (LONG)(now | 1);
        drop_step(x, fight, now);
    }
    return (uint32_t)x[1];
}
static void fresh(void) { memset(&mem, 0, sizeof mem); memset(&drop, 0, sizeof drop); drop.shared = &mem; now = 100000; fight = silent = 0; mem.may = 1; go(1, 0, 0, 0, 32); }
static int is_open(void) { return mem.open & 1; }
static int last(void) { return mem.events ? mem.event[(mem.events - 1) % D_EVENTS] : 0; }
static void opened(void) { fresh(); go(1, DB_MINUS, 0, 0, 64); go(1, 0, 0, 0, 64); }
/* the one press in the arena's screen */
static volatile LONG turn, size;
static char page[64];
static void asks(const char *t) { strcpy(page, t); size = (LONG)strlen(t); turn += 2; }
static int pressed(const char *scene, uint32_t held, uint32_t other, int busy, uint32_t ms) {   /* how many presses the game saw */
    int n = 0; uint32_t was = held;
    for (uint32_t end = now + ms; now < end; now += 16) {
        press_look(&turn, &size, page, scene, now);
        x[0] = 1 + other; x[1] = held; x[2] = x[3] = x[4] = x[5] = 0; press_step(x, !other, busy, now);
        n += (uint32_t)x[1] & ~was ? 1 : 0; was = (uint32_t)x[1];
    }
    return n;
}
static void presses(void) {
    const char *ring = "OnlineMeleeRoomScene";
    now = 500000;
    pressed(ring, 0, 0, 0, 100); asks("press:plus");
    CHECK(pressed(ring, 0, 0, 0, 1300) == 0, "+ waits until the arena is calm");
    CHECK(pressed(ring, 0, 0, 0, 30000) == 1, "then once, and never twice");
    asks("press:out"); pressed(ring, 0, 0, 0, 48); CHECK((int32_t)x[3] > 20000 && x[1] == P_UP, "leaving: the hand goes up,"); pressed(ring, P_UP, 0, 0, 1300); CHECK((int32_t)x[2] < -20000 && x[1] == P_LEFT, "and to the left");
    CHECK(pressed(ring, P_LEFT, 0, 0, 2200) == 1, "A on Leave"); CHECK(pressed(ring, 0, 0, 0, 9000) == 0 && !press_.want, "no question came: nothing more");
    asks("press:out"); pressed(ring, 0, 0, 0, 3400);
    { int n = 0, right = 0, yes = 0; for (int i = 0; i < 180; i++) { if (!yes) press_.question = (LONG)now + 16 * (i & 1); pressed(ring, 0, 0, 0, 16); if (x[1] == P_RIGHT) right++; if (x[1] == P_A) { yes++; n = right; } }
      CHECK(right && yes && n == right && !press_.want, "its question: Yes, once"); }
    asks("press:out"); pressed(ring, 0, 0, 0, 500); pressed(ring, P_B, 0, 0, 32); CHECK(!press_.want && (x[1] & P_B), "the player's B ends it, and the game gets it"); pressed(ring, 0, 0, 0, 200);
    asks("press:plus"); CHECK(pressed("MainMenuScene", 0, 0, 0, 200) + pressed(ring, 0, 0, 0, 5000) == 0, "on another screen: never, also not later");
    asks("press:plus"); CHECK(pressed(ring, 0, 0, 1, 3000) == 0 && pressed(ring, 0, 0, 0, 200) == 1, "a match or an open menu: it waits"); pressed(ring, 0, 0, 0, 200);
    asks("press:plus"); CHECK(pressed(ring, 0, 0, 1, 11000) == 0 && pressed(ring, 0, 0, 0, 3000) == 0, "too late: not at all");
    asks("press:plus"); CHECK(pressed(ring, 0, 1, 0, 1000) == 0, "not on another controller"); pressed(ring, 0, 0, 0, 200);
    asks("press:plus"); CHECK(pressed(ring, P_PLUS, 0, 0, 100) == 0 && pressed(ring, 0, 0, 0, 3000) == 0, "the player pressed it first");
    asks("press:plus"); CHECK(pressed(ring, 1, 0, 0, 1000) == 0 && pressed(ring, 0, 0, 0, 200) == 1, "never together with another button"); pressed(ring, 0, 0, 0, 200);
    asks("press:other"); CHECK(pressed(ring, 0, 0, 0, 3000) == 0, "no other button");
    asks("walk:join"); CHECK(pressed(ring, 0, 0, 0, 3000) == 0, "a walk is no press");
}
int main(void) {
    presses();
    fresh();
    CHECK(go(1, DB_MINUS, 0, 0, 16) == 0 && is_open(), "- opens it, and the game does not get the press");
    go(1, DB_MINUS, 0, 0, 1000);
    CHECK(is_open() && !mem.events, "held on: it stays open, nothing is pressed");
    go(1, 0, 0, 0, 32);
    CHECK(go(1, DB_A, 0, 0, 64) == 0 && last() == DE_YES && mem.events == 1, "A is one yes, not the game's");
    go(1, 0, 0, 0, 32); go(1, DB_B, 0, 0, 32); CHECK(last() == DE_BACK, "B");
    go(1, 0, 0, 0, 32); go(1, DB_X, 0, 0, 32); CHECK(last() == DE_MORE, "X");
    go(1, 0, 0, 0, 32); go(1, DB_L, 0, 0, 32); CHECK(last() == DE_PREV, "L");
    go(1, 0, 0, 0, 32); go(1, DB_R, 0, 0, 32); CHECK(last() == DE_NEXT, "R");
    go(1, 0, 0, 0, 32); LONG n = mem.events; go(1, DB_DOWN, 0, 0, 200);
    CHECK(last() == DE_DOWN && mem.events == n + 1, "down: one step");
    go(1, DB_DOWN, 0, 0, 800); CHECK(mem.events >= n + 4 && mem.events <= n + 7, "held: it goes on");
    go(1, 0, 0, 0, 32); n = mem.events; go(1, 0, 0, 30000, 64);
    CHECK(last() == DE_UP && mem.events == n + 1 && !x[3], "the stick is a way too, and not the game's");
    go(1, 0, 0, 0, 32); go(1, 0, -30000, 2000, 64); CHECK(last() == DE_LEFT, "the stick to the left");
    go(1, 0, 0, 0, 32); n = mem.events; go(1, 0, 5000, 5000, 200); CHECK(mem.events == n, "a stick that is not quite in its middle is nothing");
    go(1, 0, 0, 0, 32);
    CHECK(go(2, DB_A, 0, 0, 64) == DB_A && mem.events == n, "another controller is the game's");
    go(1, DB_MINUS, 0, 0, 32); CHECK(!is_open(), "- closes it");
    CHECK(go(1, DB_MINUS, 0, 0, 200) == 0 && !is_open(), "held on: neither the game nor a new opening gets it");
    go(1, 0, 0, 0, 32); CHECK(go(1, DB_A, 0, 0, 32) == DB_A, "then the controller is the game's again");
    opened(); mem.close++; go(1, DB_A, 0, 0, 32);
    CHECK(!is_open(), "the companion closes it");
    CHECK(go(1, DB_A, 0, 0, 100) == 0, "the press that did it does not reach the game");
    opened(); n = mem.events; mem.pass = 1;
    CHECK(go(1, DB_A, 0, 0, 400) == 0 && mem.events == n && is_open(), "the keyboard is there: neither the menu nor the game behind it gets a press");
    now += D_IDLE_MS + 5000; go(1, 0, 0, 0, 32); CHECK(is_open(), "however long somebody writes");
    mem.pass = 0; go(1, DB_A, 0, 0, 100); CHECK(mem.events == n, "what is still held as it goes is no press");
    opened(); fight = 1; CHECK(go(1, 0, 0, 0, 32) == 0 && !is_open(), "a match begins: closed");
    CHECK(go(1, DB_MINUS, 0, 0, 64) == DB_MINUS && !is_open(), "in a match - is the game's");
    opened(); silent = 1; now += 4000; go(1, 0, 0, 0, 32); CHECK(!is_open(), "the companion is gone: closed");
    CHECK(go(1, DB_MINUS, 0, 0, 64) == DB_MINUS && !is_open(), "and it does not open without it");
    fresh(); mem.may = 0; CHECK(go(1, DB_MINUS, 0, 0, 64) == DB_MINUS && !is_open(), "on another screen - is the game's");
    fresh(); CHECK(go(1, DB_L | DB_R | DB_MINUS, 0, 0, 64) == (DB_L | DB_R | DB_MINUS) && !is_open(), "with L and R it is something else of the game's");
    fresh(); go(3, DB_MINUS, 0, 0, 64); CHECK(!is_open(), "held since before the controller was seen: nothing");
    opened(); now += D_IDLE_MS + 100; go(1, 0, 0, 0, 16); CHECK(!is_open(), "left alone for two minutes: closed");
    fresh(); go(1, DB_A, 0, 0, 32); CHECK(drop_ask(DP_INBOX, now) && go(1, DB_A, 0, 0, 32) == 0 && is_open() && mem.page == DP_INBOX, "the game's letter opens it at the inbox, for the one who pressed");
    go(1, DB_A, 0, 0, 200); CHECK(!mem.events, "the press that did it is no press in it");
    fresh(); go(1, DB_A, 0, 0, 32); go(2, 0, 0, 0, 32); drop_ask(DP_ARENA, now); go(2, 0, 0, 0, 100); CHECK(!is_open(), "another controller does not take it");
    go(2, 0, 0, 0, 300); CHECK(is_open() && mem.page == DP_ARENA, "unless the first one is gone");
    fresh(); go(1, DB_ZL, 0, 0, 32); CHECK(!is_open(), "ZL is the game's outside an arena");
    fresh(); mem.zl = 1; go(1, DB_ZL, 0, 0, 32); CHECK(is_open() && mem.page == DP_INVITE, "in an arena it invites");
    fresh(); mem.vote = 1; go(1, 0, 0, 0, 32); CHECK(!is_open(), "no question outside the arena");
    mem.zl = 1; fight = 1; go(1, 0, 0, 0, 32); CHECK(!is_open(), "no question during a fight");
    fight = 0; go(1, DB_A, 0, 0, 64); CHECK(is_open() && !mem.events, "rematch opens without accepting a held button");
    mem.vote = 0; mem.close++; go(1, 0, 0, 0, 64); CHECK(!is_open(), "vote expires");
    fresh(); mem.there_at = (LONG)(now - 9000); CHECK(!drop_ask(DP_ARENA, now), "without the companion the Vault is the Vault");
    fresh(); mem.may = 0; CHECK(!drop_ask(DP_INBOX, now), "nor on another screen");
    mem.sound = 2; CHECK(!strcmp(drop_sound(), "se_system_fixed") && !*drop_sound(), "a sound is played once");
    mem.sound = 99; CHECK(!*drop_sound(), "an unknown one never");
    /* full-screen TV watch controls: D-pad layout/swap, right stick pop-out, B back */
    fresh(); mem.tv_full = 1; n = mem.events;
    CHECK(go(1, DB_RIGHT, 0, 0, 32) == 0 && last() == DE_RIGHT && mem.events == n + 1, "tv_full: D-pad right cycles layout and is eaten");
    go(1, 0, 0, 0, 32); CHECK(go(1, DB_LEFT, 0, 0, 32) == 0 && last() == DE_LEFT, "tv_full: D-pad left cycles layout back");
    go(1, 0, 0, 0, 32); CHECK(go(1, DB_UP, 0, 0, 32) == 0 && last() == DE_UP, "tv_full: D-pad up swaps channels");
    go(1, 0, 0, 0, 32); n = mem.events;
    for (uint32_t end = now + 48; now < end; now += 16) { x[0] = 1; x[1] = 0; x[2] = x[3] = 0; x[4] = 30000; x[5] = 0; mem.there_at = (LONG)(now | 1); drop_step(x, 0, now); }
    CHECK(last() == DE_POP && mem.events == n + 1 && !x[4], "tv_full: right stick flick toggles pop-out once and is eaten");
    for (uint32_t end = now + 32; now < end; now += 16) { x[0] = 1; x[1] = 0; x[2] = x[3] = x[4] = x[5] = 0; mem.there_at = (LONG)(now | 1); drop_step(x, 0, now); }
    for (uint32_t end = now + 32; now < end; now += 16) { x[0] = 1; x[1] = 0; x[2] = x[3] = 0; x[4] = -30000; x[5] = 0; mem.there_at = (LONG)(now | 1); drop_step(x, 0, now); }
    CHECK(last() == DE_POP && mem.events == n + 2, "tv_full: right stick re-triggers after returning to center");
    go(1, 0, 0, 0, 32); CHECK(go(1, DB_B, 0, 0, 32) == 0 && last() == DE_BACK, "tv_full: B returns to Wall and is eaten");
    mem.tv_full = 0; CHECK(go(1, DB_B, 0, 0, 32) == 0, "tv_full: held B stays eaten after closing");
    go(1, 0, 0, 0, 32); CHECK(go(1, DB_B, 0, 0, 32) == DB_B, "tv_full: B belongs to the game again once released");
    /* M3: genuinely simultaneous Right+B from neutral exits with B, held Right stays eaten, and held analog right stick stays zeroed across exit */
    fresh(); mem.tv_full = 1;
    CHECK(go(1, DB_RIGHT | DB_B, 0, 0, 32) == 0 && last() == DE_BACK, "tv_full: simultaneous Right+B from neutral prioritizes Back and eats both");
    mem.tv_full = 0; CHECK(go(1, DB_RIGHT, 0, 0, 32) == 0, "tv_full: held Right stays eaten after tv_full clears");
    go(1, 0, 0, 0, 32); CHECK(go(1, DB_RIGHT, 0, 0, 32) == DB_RIGHT, "tv_full: Right belongs to game again after release");
    fresh(); mem.tv_full = 1;
    for (uint32_t end = now + 32; now < end; now += 16) { x[0] = 1; x[1] = DB_RSTICK; x[2] = x[3] = 0; x[4] = 30000; x[5] = 0; mem.there_at = (LONG)(now | 1); drop_step(x, 0, now); }
    CHECK((x[1] & DB_RSTICK) == 0 && x[4] == 0, "tv_full: right stick digital + analog suppressed while active");
    mem.tv_full = 0;
    for (uint32_t end = now + 32; now < end; now += 16) { x[0] = 1; x[1] = DB_RSTICK; x[2] = x[3] = 0; x[4] = 30000; x[5] = 0; mem.there_at = (LONG)(now | 1); drop_step(x, 0, now); }
    CHECK((x[1] & DB_RSTICK) == 0 && x[4] == 0, "tv_full: held right stick stays suppressed after exit until recentered");
    for (uint32_t end = now + 32; now < end; now += 16) { x[0] = 1; x[1] = 0; x[2] = x[3] = x[4] = x[5] = 0; mem.there_at = (LONG)(now | 1); drop_step(x, 0, now); }
    for (uint32_t end = now + 32; now < end; now += 16) { x[0] = 1; x[1] = 0; x[2] = x[3] = 0; x[4] = 30000; x[5] = 0; mem.there_at = (LONG)(now | 1); drop_step(x, 0, now); }
    CHECK((int32_t)x[4] == 30000, "tv_full: right stick belongs to game again after recentering");
    /* M3: intermediate deflection (between D_NEAR=9000 and D_FAR=18000) stays suppressed on exit for both axes and signs */
    {
        const int cases[4][2] = { {12000, 0}, {-12000, 0}, {0, 12000}, {0, -12000} };
        int ok_mid = 1;
        for (int c = 0; c < 4; c++) {
            fresh(); mem.tv_full = 1;
            for (uint32_t end = now + 32; now < end; now += 16) { x[0] = 1; x[1] = 0; x[2] = x[3] = 0; x[4] = (uint64_t)(int64_t)cases[c][0]; x[5] = (uint64_t)(int64_t)cases[c][1]; mem.there_at = (LONG)(now | 1); drop_step(x, 0, now); }
            if (x[4] != 0 || x[5] != 0) ok_mid = 0;
            mem.tv_full = 0;
            for (uint32_t end = now + 32; now < end; now += 16) { x[0] = 1; x[1] = 0; x[2] = x[3] = 0; x[4] = (uint64_t)(int64_t)cases[c][0]; x[5] = (uint64_t)(int64_t)cases[c][1]; mem.there_at = (LONG)(now | 1); drop_step(x, 0, now); }
            if (x[4] != 0 || x[5] != 0) ok_mid = 0;
            for (uint32_t end = now + 32; now < end; now += 16) { x[0] = 1; x[1] = 0; x[2] = x[3] = x[4] = x[5] = 0; mem.there_at = (LONG)(now | 1); drop_step(x, 0, now); }
            for (uint32_t end = now + 32; now < end; now += 16) { x[0] = 1; x[1] = 0; x[2] = x[3] = 0; x[4] = (uint64_t)(int64_t)cases[c][0]; x[5] = (uint64_t)(int64_t)cases[c][1]; mem.there_at = (LONG)(now | 1); drop_step(x, 0, now); }
            if ((int32_t)x[4] != cases[c][0] || (int32_t)x[5] != cases[c][1]) ok_mid = 0;
        }
        CHECK(ok_mid, "tv_full: intermediate right-stick deflections stay suppressed on exit until recentered");
    }
    /* N4: recentering during active tv_full clears rstick_eat so immediate deflection after exit is not eaten */
    fresh(); mem.tv_full = 1;
    for (uint32_t end = now + 32; now < end; now += 16) { x[0] = 1; x[1] = 0; x[2] = x[3] = 0; x[4] = 12000; x[5] = 0; mem.there_at = (LONG)(now | 1); drop_step(x, 0, now); }
    for (uint32_t end = now + 32; now < end; now += 16) { x[0] = 1; x[1] = 0; x[2] = x[3] = x[4] = x[5] = 0; mem.there_at = (LONG)(now | 1); drop_step(x, 0, now); }
    mem.tv_full = 0;
    for (uint32_t end = now + 32; now < end; now += 16) { x[0] = 1; x[1] = 0; x[2] = x[3] = 0; x[4] = 12000; x[5] = 0; mem.there_at = (LONG)(now | 1); drop_step(x, 0, now); }
    CHECK((int32_t)x[4] == 12000, "tv_full: recentering while active clears suppression for post-exit stick");
    /* N3: pending DP_MENU and DP_INVITE cleared when mouse target drops to 0 */
    fresh(); mem.mouse = 2; drop_ask(DP_MENU, now); mem.mouse = 0; go(1, 0, 0, 0, 32);
    CHECK(!is_open() && drop.ask == 0, "N3: hidden arena signs clear pending DP_MENU request");
    fresh(); mem.mouse = 2; drop_ask(DP_INVITE, now); mem.mouse = 0; go(1, 0, 0, 0, 32);
    CHECK(!is_open() && drop.ask == 0, "N3: hidden arena signs clear pending DP_INVITE request");
    mem.tv_full = 1; fight = 1; CHECK(go(1, DB_RIGHT, 0, 0, 32) == DB_RIGHT, "tv_full: inactive during a match");
    puts(bad ? "SOMETHING FAILED" : "ALL PASS");
    return bad != 0;
}
