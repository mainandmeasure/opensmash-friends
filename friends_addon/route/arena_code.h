/* SPDX-License-Identifier: GPL-3.0-or-later
 * Request 55: only accept a fresh result while its own call says success.
 * Unknown storage, a missed completion or a stale pointer leaves the code blank. */
static struct {
    uint64_t call, result;
    uint32_t until, gathering;
    char before[6], code[6];
} display;
static SRWLOCK display_lock = SRWLOCK_INIT;

#define DISPLAY_TEXT 0x28           /* in the answer: where its text is (seen in the game, 13.0.4) */
static int display_text(uint64_t result, char text[6]) {
    uint64_t at;
    if (!result || !peek(result + DISPLAY_TEXT, &at, 8) || !at || !peek(at, text, 6) || text[5]) return 0;
    for (int i = 0; i < 5; ++i)
        if (!text[i] || !strchr("0123456789ABCDEFGHJKLMNPQRSTUVWXY", text[i])) return 0;
    return 1;
}
static void display_begin(uint32_t gathering, uint64_t call, uint64_t result) {
    if (!TryAcquireSRWLockExclusive(&display_lock)) return;
    memset(&display, 0, sizeof display);
    display.gathering = gathering;
    display.call = call;
    display.result = result;
    display.until = (uint32_t)GetTickCount64() + 15000;
    if (!display_text(result, display.before)) display.before[0] = 0;
    ReleaseSRWLockExclusive(&display_lock);
}
static void display_sample(Spatial *s) {
    if (!TryAcquireSRWLockExclusive(&display_lock)) return;
    if (!s->arena || s->arena != display.gathering || s->opened != s->arena) {
        memset(&display, 0, sizeof display);
    } else {
        uint32_t state;
        if (display.call && display.result) {
            if ((int32_t)(display.until - (uint32_t)GetTickCount64()) <= 0 ||
                !peek(display.call + CALL_STATE, &state, 4) || state == 3) display.call = 0;
            else if (state == 2) {
                char text[6];
                if (display_text(display.result, text) && memcmp(text, display.before, 6) &&
                    peek(display.call + CALL_STATE, &state, 4) && state == 2) memcpy(display.code, text, 6);
                display.call = 0;
            }
        }
        memcpy(s->code, display.code, 6);
    }
    ReleaseSRWLockExclusive(&display_lock);
}
