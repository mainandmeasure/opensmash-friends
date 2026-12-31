"""foundation.py <OpenSmash folder> [--quick]: what everything in Friends stands on, in one run. All of it has to pass before a release
(owner/release.ps1 asks for it) and against every new OpenSmash version: give it that version's folder. It only reads that folder.

  launcher   Friends fits into the launcher's sources, and a launcher that it does not fit is left alone
  game       the code in the game that the add-ins hook is the code they were written for
  add-ins    they build with OpenSmash's own compiler, and pass their tests without a game
  lobbies    a private lobby never lets an account number out unmasked
  connection the ports, the start command and the netplay files are the ones that were proven
  friends    (not --quick) the list, invites, Steam, updates, notices, and the launcher builds with Friends in it
No game is started."""
import concurrent.futures, hashlib, os, pathlib, re, shutil, struct, subprocess, sys, tempfile, time
here = pathlib.Path(__file__).resolve().parent; addon = here.parent
args = [a for a in sys.argv[1:] if not a.startswith("--")]; quick = "--quick" in sys.argv
if not args or not (pathlib.Path(args[0]) / "OpenSmash.Launcher").is_dir(): sys.exit(__doc__)
root = pathlib.Path(args[0]).resolve(); out = pathlib.Path(tempfile.mkdtemp(prefix="osf foundation ")); bad = []; skipped = []
def check(ok, what, why=""):
    print(("PASS " if ok else "FAIL ") + what + (f": {why}" if why and not ok else ""), flush=True)
    if not ok: bad.append(what)
def run(cmd, seconds=600, **how):
    try: p = subprocess.run([str(c) for c in cmd], capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=seconds, **how); return p.returncode, p.stdout + p.stderr
    except subprocess.TimeoutExpired: return -1, f"not done after {seconds} s"
def run_windows_powershell(script, *args):
    # Windows PowerShell must discover its own modules when the caller is PowerShell 7.
    env = {key: value for key, value in os.environ.items() if key.upper() != "PSMODULEPATH"}
    return run(["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, *args], env=env)

def last(text, n=3): return " | ".join([l for l in text.splitlines() if l.strip()][-n:])[:600]
def text(path): return path.read_text(encoding="utf-8-sig", errors="replace")

def game():
    image = root / "dump/modules/main.reloc.bin"
    if not image.is_file(): skipped.append("game: this folder has no prepared game (dump/modules)"); return
    seen = 0; wrong = []
    with open(image, "rb") as f:
        for c in ("route", "friends", "menu", "hud", "tv"):
            s = text(addon / f"route/{c}.c"); names = {k: int(v, 16) for k, v in re.findall(r"#define (\w+) (0x71[0-9a-f]{8})ull", s)}
            pairs = re.findall(r"\{(\w+), \{((?:0x[0-9a-f]+|0)(?:, ?(?:0x[0-9a-f]+|0)){3})\}\}", s)
            one = dict(re.findall(r"(\w+_CODE)\[4\] = \{([^}]*)\}", s))
            for at, code in (("ARENA_ID", "ID_CODE"), ("ARENA_LEFT", "LEFT_CODE"), ("ARENA_JOIN", "JOIN_CODE"), ("PAD_SET", "PAD_CODE")):
                if at in names and code in one: pairs.append((at, one[code]))
            for at in re.findall(r"JOIN_ANSWER\[2\] = \{(0x\w+)ull, (0x\w+)ull\}", s)[:1]:
                for a in at: names[a] = int(a, 16); pairs.append((a, one["ANSWER_CODE"]))
            for name, code in pairs:
                want = [int(x, 16) for x in code.split(",")]; seen += 1
                if name not in names: wrong.append(f"{c}.c {name}: address not found in the source"); continue
                f.seek(names[name] - 0x7100000000); got = struct.unpack("<4I", f.read(16))
                n = max(i + 1 for i in range(4) if want[i])
                if list(got[:n]) != want[:n]: wrong.append(f"{c}.c {name}")
    check(seen >= 25 and not wrong, f"game: the {seen} places the add-ins hook are the known code", "; ".join(wrong) or "too few places read")

def native():
    clang, sdk = root / "deps/llvm/bin/clang-cl.exe", root / "deps/msvc"
    if not clang.is_file(): skipped.append("add-ins, lobbies: this folder has no compiler (deps/llvm)"); return
    nex = ["tunnel", "nex/net_nex_core", "nex/net_nex_match", "nex/net_nex_ranked"]
    test_libs = ["ws2_32.lib", "ole32.lib", "oleaut32.lib", "iphlpapi.lib", "bcrypt.lib", "user32.lib"]
    # Match per-DLL link libraries to production friends.ps1 Build-Route so missing libs cannot be masked by foundation.py
    dll_libs = {"osf_route.dll": [], "osf_menu.dll": ["user32.lib"], "osf_lobby.dll": ["ws2_32.lib", "ole32.lib", "oleaut32.lib", "iphlpapi.lib", "bcrypt.lib"]}
    # (the file under test may bring a source with it: the others are given beside it)
    jobs = {"osf_route.dll": ["route", "friends"], "osf_menu.dll": ["menu"], "osf_lobby.dll": ["lobby"] + nex,
            "test_route": [], "test_friends": [], "test_quick": [], "test_drop": [], "test_tv": [], "test_mouse": [], "test_tunnel": ["tunnel"], "test_lobby": nex}
    def one(job):
        name, units = job; box = out / name.replace(".", "_"); box.mkdir(); dll = name.endswith(".dll")
        sources = [addon / f"route/{u}.c" for u in units] + ([] if dll else [here / f"{name}.c"])
        exe = box / (name if dll else "t.exe")
        libs = dll_libs[name] if dll else test_libs
        code, said = run([clang, "/nologo", "/O2" if dll else "/O1", "/MT", "/W3", "-D_CRT_SECURE_NO_WARNINGS=", *(["/LD"] if dll else []), "/winsysroot", sdk, *sources, f"/Fo{box}/", f"/Fe{exe}", "-fuse-ld=lld", "/link", "/incremental:no", f"/winsysroot:{sdk}", *libs])
        if code or not exe.is_file(): return name, False, "did not build: " + last("\n".join(l for l in said.splitlines() if "error" in l) or said)
        if dll: return name, True, ""
        code, said = run([exe], 300, cwd=box); return name, code == 0 and "FAIL" not in said, last(said)
    with concurrent.futures.ThreadPoolExecutor(4) as pool:
        for name, ok, why in pool.map(one, jobs.items()): check(ok, ("lobbies: account numbers stay masked, each room for itself" if name == "test_lobby" else "add-ins: " + name), why)
    # Also exercise real production friends.ps1 Build-Route / Add-Route recovery against bundled clang-cl + deps\msvc
    if (here / "test_route_build.ps1").is_file():
        code, said = run_windows_powershell(here / "test_route_build.ps1", "-Root", root)
        check(code == 0 and "FAIL" not in said, "add-ins: production Build-Route, stale route.failed and partial recovery", last("\n".join(l for l in said.splitlines() if "FAIL" in l) or said))
    lobby = text(addon / "route/lobby.c")
    check("protected_login() ? masked(*to) : 0" in lobby, "lobbies: without protection no account number goes out at all", "that line in route/lobby.c is another one now: look at it closely")

def connection():
    pins = {"core/PrivatePlay.cs": "const int Port = 39420;", "core/Presence.cs": "const int DefaultPort = 39421;", "route/lobby.c": "static u16 port = 39420;", "core/GameStart.cs": r'"build\\ssbu.exe dump\\modules --status 30"'}
    for f, s in pins.items(): check(s in text(addon / f), f"connection: {f} as proven", f"{s} is not there")

def dotnet():
    def build(project, to): code, said = run(["dotnet", "build", addon / project, "-c", "Release", "-o", out / to, "-v", "q", "--nologo"]); return code == 0 or check(False, project + " builds", last("\n".join(l for l in said.splitlines() if " error " in l)))
    if not build("patcher/Patcher.csproj", "patcher"): return
    copy = out / "launcher/OpenSmash.Launcher"; shutil.copytree(root / "OpenSmash.Launcher", copy, ignore=shutil.ignore_patterns("bin", "obj"))
    code, said = run(["dotnet", out / "patcher/Patcher.dll", copy]); has = next((l[5:].strip() for l in said.splitlines() if l.startswith("has: ")), "")
    check(code == 0 and "places edited" in said, "launcher: Friends fits into it", last(said)); gone = [o for o in WANTED if f"FRIENDS_HAS_{o}" not in has.split("+")]
    check(not gone, "launcher: it has everything Friends uses of it", "gone, so what needs it is off: " + ", ".join(gone))
    if not build("tests/Tests.csproj", "tests") or not build("companion/OpenSmash.Friends.csproj", "comp"): return
    fake = out / "fake"
    if not build(next((here / "fakegame").glob("*.csproj")).relative_to(addon), "fake"): return
    def suite(name):
        code, said = run([sys.executable, here / "apart.py", "dotnet", out / "tests/Tests.dll", addon if name == "ota" else root, out / "comp", fake, *([name] if name else [])])
        return code == 0 and "FAIL" not in said, last("\n".join(l for l in said.splitlines() if "FAIL" in l) or said)
    ok, why = suite("compat"); check(ok, "connection: the game's netplay files work as Friends starts them", why)
    if quick: return
    code, said = run([sys.executable, here / "test_patcher.py", root, out / "patcher/Patcher.dll"]); check(code == 0, "launcher: 20 ways it can change, each fits or is left alone", last("\n".join(l for l in said.splitlines() if "FAIL" in l) or said))
    for d in ("ui", "integration"): shutil.copytree(addon / d, out / "launcher/addon" / d, ignore=shutil.ignore_patterns("bin", "obj"))
    for d in ("OpenSmash.Core", "OpenSmash.Avalonia/Core", "locales", "media"):
        if (root / d).is_dir(): shutil.copytree(root / d, out / "launcher" / d, ignore=shutil.ignore_patterns("bin", "obj"))
    if (root / "tools/arena_replay.py").is_file(): (out / "launcher/tools").mkdir(); shutil.copy(root / "tools/arena_replay.py", out / "launcher/tools")   # (in the launcher since 0.6.4)
    for f in root.glob("*.ico"): shutil.copy(f, out / "launcher")
    code, said = run(["dotnet", "publish", copy / "OpenSmash.Launcher.csproj", "-c", "Release", "-o", out / "built", f"-p:CustomAfterMicrosoftCommonTargets={out}/launcher/addon/integration/Friends.targets", f"-p:FriendsAddon={out}/launcher/addon", f"-p:FriendsCoreDll={out}/comp/OpenSmash.Friends.Core.dll", f"-p:FriendsHas={has}", "-maxcpucount:1", "--nologo", "-v", "q"])
    check(code == 0 and (out / "built/OpenSmash.exe").is_file(), "launcher: it builds with Friends in it", last("\n".join(l for l in said.splitlines() if " error " in l) or said))
    for name, what in (("", "the list, invites, voice and saved data"), ("steam", "Steam friends and adding them"), ("news", "requests and notices"), ("ota", "updates are checked, and undone when they fail"), ("games", "the games"), ("keep", "a game's new version goes in only when it was tried, and comes out when it fails")):
        ok, why = suite(name)
        if not ok:   # (the only part with timing in it: once more, and it is said)
            print(f"     again: {what}: {why}"); ok, why = suite(name)
        check(ok, "friends: " + what, why)
    for name, more, what in (("test_steam", [], "Smash gets into Steam and stays there"), ("test_update", [], "a new version goes in whole, or the old one stays"), ("test_panel", ["-Finish"], "nothing is asked"), ("test_panel", ["-Rules"], "the firewall"), ("test_panel", ["-Copy"], "a failed one is undone")):
        code, said = run_windows_powershell(here / f"{name}.ps1", *more); check(code == 0 and "FAIL" not in said, "setup: " + what, last("\n".join(l for l in said.splitlines() if "FAIL" in l) or said))

WANTED = re.findall(r'"([A-Za-z_]\w*)"', (re.search(r"optional\s*=[^;]*?\{(.*?)\}\s*;", text(addon / "patcher/Program.cs"), re.S) or [None, ""])[1])
def stamp():
    return hashlib.sha256("\n".join(sorted(l for l in text(addon / "files.txt").splitlines() if l and not l.endswith("version.txt"))).encode()).hexdigest()
began = time.time(); print(f"Friends {text(addon / 'version.txt').strip()} on {root}" + (" (quick)" if quick else ""))
try:
    for part in (connection, game, native, dotnet): part()
finally: shutil.rmtree(out, ignore_errors=True)
for s in skipped: print("NOT TESTED " + s)
if not quick and not bad and not skipped:   # (owner/release.ps1 looks for this: exactly these files passed)
    place = addon.parent / "owner/out"
    if place.parent.is_dir(): place.mkdir(exist_ok=True); (place / "foundation.txt").write_text(stamp())
print(f"{'FOUNDATION OK' if not bad and not skipped else 'FOUNDATION OK, WITH GAPS' if not bad else str(len(bad)) + ' FAILED'} ({time.time() - began:.0f} s)")
sys.exit(1 if bad else 3 if skipped else 0)
