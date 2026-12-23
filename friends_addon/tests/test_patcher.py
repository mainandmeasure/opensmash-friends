"""test_patcher.py <OpenSmash folder> <built Patcher.dll>: the launcher's sources changed in many ways, then patched."""
import pathlib, re, shutil, subprocess, sys, tempfile
from concurrent.futures import ThreadPoolExecutor
src, dll = pathlib.Path(sys.argv[1]) / "OpenSmash.Launcher", sys.argv[2]
files = {p.name: p.read_text(encoding="utf-8-sig") for p in src.glob("*.cs")}
F, P = "LauncherForm.cs", "LauncherForm.Paint.cs"
def sub(f, pattern, new, count=1):
    def go(t):
        t[f], n = re.subn(pattern, new, t[f], count=count, flags=re.S)
        assert n, f"test text not found: {pattern}"
    return go
def many(*steps):
    def go(t):
        for s in steps: s(t)
    return go
def spaced(t):
    for f in (F, P): t[f] = t[f].replace("(", " ( ").replace(";\n", " ;  // x\n").replace("\n", "\r\n") if f == P else t[f].replace("\n        {\n", " {\n").replace("\n            ", "\n\t\t\t")
def moved(t):
    m = re.search(r"\n        void GoView\(.*?\n        }\n", t[F], re.S); assert m
    t[F] = t[F].replace(m.group(0), "\n"); t["LauncherForm.Nav.cs"] = "using System; using System.Drawing; using System.Windows.Forms;\nnamespace OpenSmash.Launcher { public partial class LauncherForm {" + m.group(0) + "} }"
def twice(t): t["Extra.cs"] = "namespace OpenSmash.Launcher { public partial class LauncherForm { void ActivateHit(string other) { } } }"
fits = {
    "as released": lambda t: None,
    "other spacing, braces, comments, line ends": spaced,
    "a page added before NEWS": many(sub(P, r'\("nav:play", "PLAY"\),', '("nav:play", "PLAY"), ("nav:clips", "CLIPS"),'), sub(P, r'case "news": PaintNews', 'case "clips": PaintNews(g, W, H); break;\n case "news": PaintNews')),
    "GoView in another file": moved,
    "new code around the places": many(sub(F, r"_view = name;", "System.Diagnostics.Debug.WriteLine(name);\n            _view = name;\n            Invalidate();")),
    "no key hints": sub(P, r'"news" => "[^"]*ESC[^"]*",', ""),
}
refused = {
    "GoView renamed": (sub(F, r"void GoView\(", "void OpenView("), "GoView"),
    "HeaderPages gone": (sub(P, r"HeaderPages", "TopTabs", 0), "HeaderPages"),
    "PaintNews with other arguments": (sub(P, r'case "news": PaintNews\(g, W, H\)', 'case "news": PaintNews(g, W, H, 1)'), "arguments"),
    "ActivateHit twice": (twice, "more than once"),
    "the keys rewritten": (sub(F, r"PlayKey\(e\)", "PageKey(e)", 0), "OnKeyDown"),
    "a Friends page of its own": (lambda t: t.update({"X.cs": "public partial class LauncherForm { void PaintFriends(int g) { } }"}), "own"),
}
def run(job):
    name, change, why = job
    t = dict(files); change(t)
    with tempfile.TemporaryDirectory() as d:
        for f, x in t.items(): pathlib.Path(d, f).write_text(x, encoding="utf-8", newline="")
        r = subprocess.run(["dotnet", dll, d], capture_output=True, text=True)
        after = {p.name: p.read_bytes().decode() for p in pathlib.Path(d).glob("*.cs")}
        joined = "".join(after.values())
        if why is None: ok = r.returncode == 0 and all(joined.count(x) == 1 for x in ("PaintFriends", "FriendsEnter()", "ActivateFriendsHit(", "FriendsKey(", "FriendsWheel(", '("nav:friends", "FRIENDS")'))
        else: ok = r.returncode == 1 and why in r.stdout and after == t
    return ok, f"{'PASS' if ok else 'FAIL'} {'fits' if why is None else 'refused'}: {name} -> {r.stdout.splitlines()[0] if r.stdout else r.stderr[:300]}"
with ThreadPoolExecutor(3) as pool: results = list(pool.map(run, [(n, c, None) for n, c in fits.items()] + [(n, c, w) for n, (c, w) in refused.items()]))
print("\n".join(r[1] for r in results)); sys.exit(not all(r[0] for r in results))
