/* SPDX-License-Identifier: GPL-3.0-or-later
 * One button in the arena's own screen, for the companion. No menu script runs there, so menu.lua cannot press it (part of menu.c).
 *
 *   "press:plus"  Smash! again, when everybody said Yes to a rematch
 *   "press:out"   B, once: the game then asks whether to leave, and the player answers that
 *
 * It comes the way the walks do, as a text in the companion's page. Pressed once, or never: only in the arena, when its screen has
 * been the same for 1.5 s, no match is on, the friends' menu is closed and player 1 holds nothing. Whoever presses first, wins. */

enum { P_B = 2, P_PLUS = 1 << 10, P_CALM_MS = 1500, P_LATE_MS = 10000, P_HELD_MS = 60 };
static struct { volatile LONG want; LONG turn; int down; uint32_t asked, since, from; char scene[32]; } press_;

static void press_ask(const char *what, uint32_t now) {
    LONG b = !strcmp(what, "press:plus") ? P_PLUS : !strcmp(what, "press:out") ? P_B : 0;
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

/* one reading of a controller. x: as in drop_step; busy: a match, or a menu of the friends' */
static void press_step(uint64_t *x, uint32_t slot, int busy, uint32_t now) {
    LONG b = press_.want;
    if (!b || slot) return;
    if (press_.down) {   /* (a few readings, then never again for this one) */
        if (now - press_.from < P_HELD_MS && !busy) x[1] |= (uint64_t)b; else InterlockedCompareExchange(&press_.want, 0, b);
        return;
    }
    if (now - press_.asked > P_LATE_MS || strcmp(press_.scene, "OnlineMeleeRoomScene") || x[1] & (uint32_t)b) { InterlockedCompareExchange(&press_.want, 0, b); return; }
    if (busy || (uint32_t)x[1] || now - press_.since < P_CALM_MS) return;
    press_.down = 1;
    press_.from = now;
    x[1] |= (uint64_t)b;
}
