/* SPDX-License-Identifier: GPL-3.0-or-later
 * One button in the arena's own screen, for the companion. No menu script runs there, so menu.lua cannot press it (part of menu.c).
 *
 *   "press:plus"  Smash! again, when everybody said Yes to a rematch
 *   "press:out"   out of the arena: the hand goes to Leave in the top left corner and presses it, and the game's question is answered with
 *                 Yes, because the player has said so in the friends' menu already. Only that question is answered: if it does not come,
 *                 nothing more is pressed. The player's B ends it at any moment.
 *
 * It comes the way the walks do, as a text in the companion's page. Pressed once, or never: only in the arena, when its screen has
 * been the same for 1.5 s, no match is on, the friends' menu is closed and the controller holds nothing. Whoever presses first, wins. */

enum { P_A = 1, P_B = 2, P_PLUS = 1 << 10, P_RIGHT = 1 << 14, P_LEFT = 1 << 16, P_UP = 1 << 17 /* the left stick */, P_UP_MS = 1200, P_OUT = 1 << 30, P_WAY_MS = 2000, P_ASKS_MS = 4000, P_READY_MS = 500, P_CALM_MS = 1500, P_LATE_MS = 10000, P_HELD_MS = 60 };
static struct { uint64_t pad; volatile LONG want; LONG turn; int down; volatile LONG question;   /* the last time a question of the game lay over its screen */ uint32_t asked, since, from; char scene[32]; } press_;

static void press_ask(const char *what, uint32_t now) {
    LONG b = !strcmp(what, "press:plus") ? P_PLUS : !strcmp(what, "press:out") ? P_OUT : 0;
    press_.asked = now;
    press_.down = 0;
    InterlockedExchange(&press_.want, b);
}

/* the companion's page and the scene, looked at now and then beside the game's own threads */
static void press_look(volatile LONG *turn_, volatile LONG *size_, const char *page, const char *scene, uint32_t now) {
    char what[16];
    LONG turn = *turn_, size = *size_;
    if (strncmp(press_.scene, scene, 31)) { snprintf(press_.scene, sizeof press_.scene, "%.31s", scene); press_.since = now; }
    if (!turn || turn & 1 || turn == press_.turn) return;
    if (size < 0 || size >= (LONG)sizeof what) { press_.turn = turn; return; }
    memcpy(what, page, (size_t)size);
    what[size] = 0;
    MemoryBarrier();
    if (*turn_ != turn) return;
    press_.turn = turn;
    if (!strncmp(what, "press:", 6)) press_ask(what, now);
}

/* one reading of a controller. x: as in drop_step; mine: it is the one the player pressed A on last (what the game keeps at +8 of a
 * controller is no number of it: those are the buttons it held at the reading before); busy: a match, or a menu of the friends' */
static void press_step(uint64_t *x, int mine, int busy, uint32_t now) {
    LONG b = press_.want;
    if (!b || (press_.down ? x[0] != press_.pad : !mine)) return;
    if (press_.down && b == P_OUT) {
        const uint32_t t = now - press_.from;
        const int asked = press_.question && (int32_t)(now - (uint32_t)press_.question) < 1000;   /* (the game does not draw all of it anew in every frame; signed: it can be drawn a moment after this reading began) */
        if (busy || x[1] & P_B) { InterlockedCompareExchange(&press_.want, 0, b); return; }
        x[1] = x[2] = x[3] = x[4] = x[5] = 0;
        const int was = press_.down;
        switch (press_.down) {
        case 1: if (t < P_UP_MS) { x[1] = P_UP; x[3] = 32767; } else if (t < P_UP_MS + P_WAY_MS) { x[1] = P_LEFT; x[2] = (uint32_t)-32767; } else press_.down = 2; break;
        case 2: if (t < 100) break; if (t < 100 + P_HELD_MS) x[1] = P_A; else press_.down = 3; break;
        case 3: if (asked) press_.down = 4; else if (t > P_ASKS_MS) InterlockedCompareExchange(&press_.want, 0, b); break;
        case 4: if (t < P_READY_MS) break; if (!asked) { InterlockedCompareExchange(&press_.want, 0, b); break; } if (t < P_READY_MS + P_HELD_MS) x[1] = P_RIGHT; else press_.down = 5; break;
        case 5:   /* (while it still comes in it takes no press: again, until it is gone) */
            if (t > P_ASKS_MS || (int32_t)(now - (uint32_t)press_.question) > 1500) InterlockedCompareExchange(&press_.want, 0, b);
            else if (asked && t % 700 >= 300 && t % 700 < 300 + P_HELD_MS) x[1] = P_A;
            break;
        }
        if (was != press_.down) press_.from = now;
        return;
    }
    if (press_.down) {   /* (a few readings, then never again for this one) */
        if (now - press_.from < P_HELD_MS && !busy) x[1] |= (uint64_t)b; else InterlockedCompareExchange(&press_.want, 0, b);
        return;
    }
    if (now - press_.asked > P_LATE_MS || strcmp(press_.scene, "OnlineMeleeRoomScene") || (b != P_OUT && x[1] & (uint32_t)b)) { InterlockedCompareExchange(&press_.want, 0, b); return; }
    if (busy || (uint32_t)x[1] || now - press_.since < P_CALM_MS) return;
    press_.down = 1;
    press_.pad = x[0];
    press_.from = now;
    if (b == P_OUT) return;
    x[1] |= (uint64_t)b;
}
