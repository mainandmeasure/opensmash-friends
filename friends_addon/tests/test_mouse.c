/* SPDX-License-Identifier: GPL-3.0-or-later */
#include <windows.h>
static HWND test_front;
static BOOL client(HWND w, RECT *r) { (void)w; r->right = 1920; r->bottom = 1080; return TRUE; }
#define GetForegroundWindow() test_front
#define GetClientRect client
#define ScreenToClient(w,p) TRUE
#define CallNextHookEx(a,b,c,d) 0
#include "../route/menu.c"
#include <assert.h>

int main(void) {
    LONG centre = mouse_point(960, 540, 1920, 1080);
    assert(centre == mouse_point(640, 360, 1280, 720));
    assert(centre == mouse_point(1280, 540, 2560, 1080));
    assert(centre == mouse_point(512, 384, 1024, 768));
    assert(mouse_point(512, 95, 1024, 768) == -1);
    assert(mouse_point(319, 0, 2560, 1080) == -1);
    assert(mouse_point(320, 0, 2560, 1080) == 1);
    assert(mouse_point(0, 0, 0, 0) == 0);
    assert(mouse_hit(1, mouse_point(443, 33, 1920, 1080)));
    assert(!mouse_hit(1, mouse_point(575, 33, 1920, 1080)));
    assert(mouse_hit(2, mouse_point(760, 441, 960, 540)));
    assert(mouse_hit(2, mouse_point(890, 441, 960, 540)));
    assert(!mouse_hit(2, mouse_point(834, 441, 960, 540)));
    assert(mouse_hit(-1, -1) && !mouse_hit(0, centre));
    assert(mouse_hit(960 | (540 << 16), centre));
    DropShared sample = {0};
    drop.shared = &sample;
    sample.there_at = (LONG)GetTickCount64() | 1;
    sample.mouse = -1;
    MSG m = {0};
    m.hwnd = (HWND)&sample;
    m.message = WM_LBUTTONDOWN;
    m.pt.x = 960; m.pt.y = 540;
    mouse_message(HC_ACTION, PM_REMOVE, (LPARAM)&m);
    assert(!sample.click && !sample.position && m.message == WM_LBUTTONDOWN);
    test_front = m.hwnd;
    mouse_message(HC_ACTION, PM_NOREMOVE, (LPARAM)&m);
    assert(!sample.click && m.message == WM_LBUTTONDOWN);
    mouse_message(HC_ACTION, PM_REMOVE, (LPARAM)&m);
    assert(sample.click == centre && m.message == WM_NULL);
    sample.mouse = 0;
    m.message = WM_LBUTTONUP;
    mouse_message(HC_ACTION, PM_REMOVE, (LPARAM)&m);
    assert(m.message == WM_NULL);
    sample.mouse = -2;
    m.message = WM_MOUSEMOVE;
    sample.position = 0;
    mouse_message(HC_ACTION, PM_REMOVE, (LPARAM)&m);
    assert(!sample.position && m.message == WM_MOUSEMOVE);
    m.message = WM_MOUSEWHEEL;
    m.wParam = MAKEWPARAM(0, -120);
    mouse_message(HC_ACTION, PM_REMOVE, (LPARAM)&m);
    assert(m.message == WM_NULL && sample.wheel == -120);
    sample.mouse = 2;
    sample.may = 1;
    m.message = WM_LBUTTONDOWN;
    mouse_message(HC_ACTION, PM_REMOVE, (LPARAM)&m);
    assert(m.message == WM_LBUTTONDOWN && !drop.ask);
    m.pt.x = 1780; m.pt.y = 882;
    mouse_message(HC_ACTION, PM_REMOVE, (LPARAM)&m);
    assert(m.message == WM_NULL && drop.ask == DP_INVITE);
    sample.mouse = 1;
    m.message = WM_LBUTTONDOWN;
    m.pt.x = 443; m.pt.y = 33;
    mouse_message(HC_ACTION, PM_REMOVE, (LPARAM)&m);
    assert(m.message == WM_NULL && drop.ask == DP_FRIENDS);
    sample.mouse = 2;
    m.message = WM_LBUTTONDOWN;
    m.pt.x = 1520; m.pt.y = 882;
    mouse_message(HC_ACTION, PM_REMOVE, (LPARAM)&m);
    assert(m.message == WM_NULL && drop.ask == DP_MENU);
    sample.there_at = 0;
    m.message = WM_LBUTTONDOWN;
    mouse_message(HC_ACTION, PM_REMOVE, (LPARAM)&m);
    assert(m.message == WM_LBUTTONDOWN);
    puts("PASS mouse geometry, targets, focus, press, release and wheel");
    return 0;
}
