"""apart.py <command...>: runs it in a window station of its own, with its own clipboard and screen: the user's clipboard and
desktop are not touched. Its output goes where this script's goes.
apart.py desktop <command...>: only a desktop of its own, never shown, in the user's window station. A window counts as visible
there, which a window station of its own does not give; the clipboard is the user's, so only for what does not use it."""
import ctypes, msvcrt, os, subprocess, sys
from ctypes import wintypes as w
u, k = ctypes.WinDLL("user32", use_last_error=True), ctypes.WinDLL("kernel32", use_last_error=True)
class SI(ctypes.Structure):
    _fields_ = [("cb", w.DWORD), ("r", w.LPWSTR), ("desktop", w.LPWSTR), ("title", w.LPWSTR)] + [(f"n{i}", w.DWORD) for i in range(7)] + [("flags", w.DWORD), ("show", w.WORD), ("r2", w.WORD), ("r3", w.LPVOID), ("i", w.HANDLE), ("o", w.HANDLE), ("e", w.HANDLE)]
class PI(ctypes.Structure): _fields_ = [("p", w.HANDLE), ("t", w.HANDLE), ("pid", w.DWORD), ("tid", w.DWORD)]
u.CreateWindowStationW.restype = u.CreateDesktopW.restype = u.GetProcessWindowStation.restype = w.HANDLE
u.CreateWindowStationW.argtypes = [w.LPCWSTR, w.DWORD, w.DWORD, w.LPVOID]
u.CreateDesktopW.argtypes = [w.LPCWSTR, w.LPVOID, w.LPVOID, w.DWORD, w.DWORD, w.LPVOID]
u.SetProcessWindowStation.argtypes = [w.HANDLE]
u.GetUserObjectInformationW.argtypes = [w.HANDLE, ctypes.c_int, w.LPVOID, w.DWORD, w.LPVOID]
k.CreateProcessW.argtypes = [w.LPCWSTR, w.LPWSTR, w.LPVOID, w.LPVOID, w.BOOL, w.DWORD, w.LPVOID, w.LPCWSTR, w.LPVOID, w.LPVOID]
k.WaitForSingleObject.argtypes, k.GetExitCodeProcess.argtypes = [w.HANDLE, w.DWORD], [w.HANDLE, w.LPVOID]
own, args, desktop = sys.argv[1] != "desktop", sys.argv[1:], "Default"
if own:
    station = u.CreateWindowStationW(None, 0, 0x10000000, None)
    if not station or not u.SetProcessWindowStation(station): sys.exit(f"no window station: {ctypes.get_last_error()}")
else: station, args, desktop = u.GetProcessWindowStation(), args[1:], f"friends test {os.getpid()}"
if not u.CreateDesktopW(desktop, None, None, 0, 0x10000000, None): sys.exit(f"no desktop: {ctypes.get_last_error()}")
name = ctypes.create_unicode_buffer(256)
u.GetUserObjectInformationW(station, 2, name, 512, None)
if own and name.value.lower() == "winsta0": sys.exit("this is still the user's own window station")
def out(f):
    h = msvcrt.get_osfhandle(f.fileno()); os.set_handle_inheritable(h, True); return h
si, pi, code = SI(), PI(), w.DWORD()
si.cb, si.desktop, si.flags, si.o, si.e = ctypes.sizeof(SI), name.value + "\\" + desktop, 0x100, out(sys.stdout), out(sys.stderr)
if not k.CreateProcessW(None, subprocess.list2cmdline(args), None, None, True, 0x08000000, None, None, ctypes.byref(si), ctypes.byref(pi)): sys.exit(f"not started: {ctypes.get_last_error()}")
k.WaitForSingleObject(pi.p, 0xFFFFFFFF); k.GetExitCodeProcess(pi.p, ctypes.byref(code)); sys.exit(code.value)
