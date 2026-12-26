/* SPDX-License-Identifier: GPL-3.0-or-later
 * Only the game's own window thread. The four spare words of OSD1 hold the visible
 * target, last position, one pending press and wheel travel. No queue or waits. */
static LONG mouse_point(int x, int y, int width, int height) {
    if (width <= 0 || height <= 0) return 0;
    double scale = width * 9.0 < height * 16.0 ? width / 1920.0 : height / 1080.0;
    double px = (x - width * .5) / scale + 960, py = (y - height * .5) / scale + 540;
    if (px < 0 || py < 0 || px >= 1920 || py >= 1080) return -1;
    return 1 + (int)px + ((int)py << 16);
}

static int mouse_hit(LONG target, LONG point) {
    if (target == -1 || target == -2) return 1;  /* open menu, including outside */
    if (point <= 0) return 0;
    int x = ((point - 1) & 65535), y = (point - 1) >> 16;
    if (target == 1) return x >= 311 && x < 575 && y < 66;
    if (target == 2 || target == -3 || target == -4) {
        if (y >= 851 && y < 913 && ((x >= 1376 && x < 1664) || (x >= 1672 && x < 1888))) return 1;
        if (target == -3) return x >= 90 && x < 400 && y >= 848 && y < 902;   /* Stage Select red Arena TV */
        if (target == -4) return x >= 120 && x < 360 && y >= 283 && y < 347;  /* Select Music TV tile */
        return 0;
    }
    return target > 2 && abs(x - (target & 65535)) <= 28 && abs(y - (target >> 16)) <= 28;
}

static HWND volatile mouse_held;
static LRESULT CALLBACK mouse_message(int code, WPARAM removed, LPARAM data) {
    MSG *m = (MSG *)data;
    if (code == HC_ACTION && removed == PM_REMOVE && m->message >= WM_MOUSEFIRST && m->message <= WM_MOUSELAST) {
        DropShared *s = drop.shared;
        LONG target = s->mouse;
        UINT msg = m->message;
        /* In a fight the badge needs clicks only. Leave motion off this path. */
        if (msg == WM_MOUSEMOVE && (target > 2 || target == -2)) return CallNextHookEx(NULL, code, removed, data);
        if (msg == WM_LBUTTONUP && mouse_held == m->hwnd && mouse_held) {
            mouse_held = NULL;
            m->message = WM_NULL;
        } else if (target && m->hwnd && m->hwnd == GetForegroundWindow() && drop_there((uint32_t)GetTickCount64())) {
            RECT r;
            POINT p = m->pt;  /* client and screen in the window thread's DPI context */
            if (GetClientRect(m->hwnd, &r) && ScreenToClient(m->hwnd, &p)) {
                LONG point = mouse_point(p.x, p.y, r.right, r.bottom);
                s->position = point;
                if (target == -1 && (msg == WM_MOUSEWHEEL || msg == WM_LBUTTONDOWN))
                    InterlockedExchange((volatile LONG *)&drop.moved, (LONG)GetTickCount64());
                if (msg == WM_LBUTTONDOWN || msg == WM_LBUTTONDBLCLK) {
                    mouse_held = NULL;
                    if (mouse_hit(target, point)) {
                        mouse_held = m->hwnd;
                        int px = (point - 1) & 65535;
                        if (target == 1 || ((target == 2 || target == -3 || target == -4) && px >= 1376))
                            drop_ask(target == 1 ? DP_FRIENDS : px >= 1672 ? DP_INVITE : DP_MENU, (uint32_t)GetTickCount64());
                        else InterlockedCompareExchange(&s->click, point, 0);
                        m->message = WM_NULL;
                    }
                } else if (msg == WM_MOUSEWHEEL && (target == -1 || target == -2)) {
                    InterlockedExchangeAdd(&s->wheel, (SHORT)HIWORD(m->wParam));
                    m->message = WM_NULL;
                }
            }
        }
    }
    return CallNextHookEx(NULL, code, removed, data);
}

static void mouse_watch(void) {
    static HHOOK hook;
    static DWORD thread;
    DropShared *s = drop.shared;
    if (!s || (!hook && !s->mouse)) return;
    DWORD pid = 0, next = 0;
    HWND front = GetForegroundWindow();
    if (front && (s->mouse || mouse_held == front) && drop_there((uint32_t)GetTickCount64())) {
        next = GetWindowThreadProcessId(front, &pid);
        if (pid != GetCurrentProcessId()) next = 0;
    }
    if (next == thread) return;
    if (hook) UnhookWindowsHookEx(hook);
    mouse_held = NULL;
    s->position = s->click = s->wheel = 0;
    hook = next ? SetWindowsHookExW(WH_GETMESSAGE, mouse_message, NULL, next) : NULL;
    thread = hook ? next : 0;
}
