// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using OpenSmash.FriendsCore;
using OpenSmash.Launcher;

static class TennisGuards
{
    public static async Task Run(Action<bool,string> check, string root, [CallerFilePath] string source = "")
    {
        string addon = Path.GetDirectoryName(Path.GetDirectoryName(source));
        string program = File.ReadAllText(Path.Combine(addon, "companion", "Program.cs"));
        string steam = File.ReadAllText(Path.Combine(addon, "steam.ps1"));
        // Wiring checks complement the live predicates below. Never construct the tray,
        // enumerate launcher windows, or ask Steam to do anything in this suite.
        bool InOrder(string text, params string[] parts)
        {
            int at = 0;
            foreach (string part in parts)
            {
                at = text.IndexOf(part, at, StringComparison.Ordinal);
                if (at < 0) return false;
                at += part.Length;
            }
            return true;
        }
        check(InOrder(program, "OldLauncher.Of(w,", "Run(Swap(old))", "async Task Swap(", "OldLauncher.WaitForGame(old)", "OldLauncher.Away(old, true)", "ShowFriends();"),
            "foreground swap gates the unfinished update window");
        check(InOrder(program, "void Tick()", "OldLauncher.Running(", "Run(Swap(old[0]))", "_steamFix.State == \"restart\"", "Run(SteamAlone())"),
            "periodic swap and pending Steam repair use the guarded paths");
        check(InOrder(program, "await OldLauncher.Close(", "if (OurGames.Any()) _openLater = true; else OpenLauncher(automatic: true);",
            "if (_openLater && !_swaps && !OurGames.Any())", "_openLater = false; if (!LauncherRuns()) OpenLauncher(automatic: true);"),
            "game starting during close defers reopening and consumes it once");
        check(InOrder(program, "void TendUpdate()", "!_swaps && !OurGames.Any()", "OpenLauncher(automatic: true);",
            "!_swaps && !OurGames.Any()", "OpenLauncher(automatic: true);", "&& !OurGames.Any()", "OldLauncher.Away(old[0], false)"),
            "update completion, retry and restore are guarded");
        check(InOrder(program, "_showUpdateLater && !OurGames.Any()", "public void ShowFriends()", "OwnUpdate && OurGames.Any()", "_showUpdateLater = true; return;", "AllowSetForegroundWindow", "_window.Activate()"),
            "update handoff waits before either window can take focus");
        check(InOrder(program, "async Task SteamAlone()", "OurGames.Any() || SteamPlace.Running() != 0) return;", "Idle()", "await _steamFix.Fix()"),
            "automatic repair checks games outside Steam before idleness");

        // Map just the Tennis entry to the existing test process, within this suite.
        // No game, stand-in executable, registry access or process shutdown.
        var names = (string[])typeof(OurGames).GetField("Races", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        int slot = Array.IndexOf(names, "mtf-recomp");
        check(slot >= 0 && SteamPlace.Running() == 0, "direct Tennis launch is covered with no Steam game");
        if (slot < 0) return;
        using var self = Process.GetCurrentProcess();
        CheckUpdate(check, root, names, slot, self.ProcessName);
        check(InOrder(program, "if (quit && OurGames.Any()) return 3;", "quit && !OurGames.Any() ?", "if (FriendsPlace.SameRoot(up.View.Root,",
            "Yes = args.Contains(\"--show\")", "return 3;", "if (quit) return first ? 0 : 1;")
            && !program.Contains("if (!up.View.Free || OurGames.Any())") && InOrder(program, "if (!quit)", "if (!up.Connected) return 1;", "if (FriendsPlace.SameRoot", "return up.SendAsync", "return 3;")
            && InOrder(program, "case \"tell\"", "bool same = FriendsPlace.SameRoot(c.Root, _root);",
                "if (c.Silence && _engine.CanReplaceCompanion(same, LauncherOpen())) { ExitThread(); return; }",
                "if (c.Silence || !same)", "if (c.Yes) ShowOnStart", "Free = _engine.CanReplaceCompanion(false, LauncherOpen())"),
            "handoff checks games before sending quit, advertising availability and accepting shutdown independently of show");
        check(InOrder(program, "void OpenLauncher() => OpenLauncher(automatic: false);", "void OpenLauncher(bool automatic)",
            "if (automatic && OurGames.Any())", "if (automatic) psi.Environment[\"OSF_REOPEN\"] = \"1\";")
            && InOrder(File.ReadAllText(Path.Combine(addon, "companion", "KeepNow.cs")), "friends.ps1", "psi.Environment[\"OSF_REOPEN\"] = \"1\";", "Process.Start(psi)"),
            "swap, update and Keep hand automatic reopening to the script");
        check(InOrder(program, "Name = args.Contains(\"--reopen\") ? \"reopen\" : \"started\"", "app.ShowOnStart(args.Contains(\"--reopen\"))",
            "if (_showOnExit && !OurGames.Any()) ShowOnStart(true)", "if (c.Yes) ShowOnStart(c.Name == \"reopen\")",
            "void ShowOnStart(bool automatic)", "if (automatic && OurGames.Any()) { _showOnExit = true; return; }",
            "ShowFriends();", "_showOnExit = false;"), "delayed IPC activation preserves automatic intent through the receiver");
        await ScriptChecks(check, addon, root);
        var before = DateTime.UtcNow.AddSeconds(-2);
        var later = before.AddMinutes(15);
        try
        {
            names[slot] = self.ProcessName;
            check(OurGames.Any() && OurGames.Others(), "Tennis alone blocks the idle and launcher checks");
            check(OldLauncher.WaitForGame(101) && OldLauncher.WaitForGame(101), "foreground and periodic observations both wait");
            check(OldLauncher.FreshAt(101, before, later) && !OldLauncher.FreshAt(102, before, later)
                && !OldLauncher.FreshAt(101, before.AddMinutes(-1), later) && !OldLauncher.FreshAt(101, before.AddMinutes(1), later),
                "long wait preserves only the originally fresh launcher, not a reused PID or one already at work");
        }
        finally { names[slot] = "mtf-recomp"; }
        check(!OurGames.Any() && !OldLauncher.WaitForGame(101) && OldLauncher.FreshAt(101, before, later),
            "swap may resume after Tennis exits");

        // Only the Test-Game function, with both external queries replaced.
        string test = steam.Split('\n').Single(l => l.StartsWith("function Test-Game("));
        check(InOrder(steam, "if ($open -and (Test-Game))", "12 }", "if (Test-Game -Second)", "12 }", "Start-Process (Join-Path $Steam 'steam.exe') '-shutdown'"),
            "both Steam shutdown gates stop with a retryable result");
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-Command", """
            $ErrorActionPreference = 'Stop'
            function Read-Reg { 0 }
            function Get-Process($Name) { if ($playing -and $Name -contains 'mtf-recomp') { $true } }
            $Game = $Later = -1
            """ + "\n" + test + "\n" + """
            $playing = $true
            if (!(Test-Game)) { exit 1 }
            $playing = $false
            if (Test-Game) { exit 2 }
            $playing = $true
            if (!(Test-Game -Second)) { exit 3 }
            $playing = $false
            if (Test-Game -Second) { exit 4 }
            exit 0
            """ }) psi.ArgumentList.Add(arg);
        using var probe = Process.Start(psi);
        await probe.WaitForExitAsync();
        check(probe.ExitCode == 0, "Tennis before repair or only at the final check blocks shutdown until exit");
        int calls = 0;
        var fix = new SteamFix(root, () => { }) { Runs = _ => Task.FromResult((++calls == 1 ? 12 : 0, "")) };
        await fix.Fix();
        check(fix.State == "restart" && !fix.Busy, "a late game leaves the repair pending");
        await fix.Fix();
        check(fix.State == "ready" && calls == 2, "repair can complete after exit");
    }
    public class IdleShell : TennisTests.Shell
    {
        public bool Open;
        protected override object Invoke(MethodInfo method, object[] args) => method.Name switch
        {
            "InUse" => Open, "Spare" => true, _ => base.Invoke(method, args)
        };
    }

    static void CheckUpdate(Action<bool,string> check, string root, string[] names, int slot, string process)
    {
        string dir = Directory.CreateDirectory(Path.Combine(root, "idle")).FullName;
        var shell = DispatchProxy.Create<IFriendsShell, IdleShell>();
        var old = SynchronizationContext.Current;
        Engine engine;
        try
        {
            SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
            engine = new Engine(dir, dir, shell) { Addon = dir };
        }
        finally { SynchronizationContext.SetSynchronizationContext(old); }
        using (engine)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            FieldInfo Field(string name) => typeof(Engine).GetField(name, flags);
            string Blocked(bool automatic) => (string)typeof(Engine).GetMethod("InTheWay", flags).Invoke(engine, new object[] { automatic });
            var ready = new Release(new Version(99, 0), 1, "test", "");
            Field("_release").SetValue(engine, ready);
            Field("_ready").SetValue(engine, true);
            Field("_updateAt").SetValue(engine, DateTime.UtcNow.AddHours(1));
            engine.Data.AutoUpdate = true;
            engine.Data.UpdateFor = dir;
            check(Blocked(true) == "", "idle companion is eligible before Tennis");
            string second = Directory.CreateDirectory(Path.Combine(root, "second")).FullName;
            bool CanReplace(string folder, bool launcherOpen = false) =>
                engine.CanReplaceCompanion(FriendsPlace.SameRoot(folder, dir), launcherOpen);
            bool free = CanReplace(second);
            check(free && !CanReplace(second, true) && CanReplace(dir, true),
                "only an idle companion without a launcher offers a second folder a takeover");
            try
            {
                names[slot] = process;
                check(free && !CanReplace(second) && !CanReplace(second, true),
                    "Tennis blocks a second folder even if it saw Free before the game started");
                check(!CanReplace(dir) && !CanReplace(dir, true),
                    "same-folder setup cannot shut down the companion during Tennis");
                foreach (bool open in new[] { false, true })
                {
                    ((IdleShell)shell).Open = open;
                    check(Blocked(true) == "It is installed after the game." && Blocked(false) == Blocked(true),
                        "Tennis blocks Friends installation with " + (open ? "an eligible open launcher" : "no window"));
                    typeof(Engine).GetMethod("LookAfterUpdates", flags).Invoke(engine, null);
                    check(ReferenceEquals(Field("_release").GetValue(engine), ready) && (bool)Field("_ready").GetValue(engine)
                        && Field("_setup").GetValue(engine) == null && !engine.Talk.Closed && engine.Data.UpdateFailed == "",
                        "ready update remains pending and companion stays available");
                }
            }
            finally { names[slot] = "mtf-recomp"; }
            check(CanReplace(second) && CanReplace(dir), "both replacement paths are available again after Tennis exits");
            check(Blocked(true) == "" && (bool)Field("_ready").GetValue(engine), "same update eligible on exit");
            var updateDir = Directory.CreateDirectory(Path.Combine(dir, "update"));
            File.WriteAllText(Path.Combine(updateDir.FullName, "result.txt"), $"later|99.0|a game started\r\n{dir}\r\n");
            typeof(Engine).GetMethod("ReadResult", flags).Invoke(engine, null);
            check(engine.Data.UpdateLater == "99.0" && engine.Data.UpdateLaterUntil > DateTime.UtcNow
                && engine.Data.UpdateTries == 0 && engine.Data.UpdateFailed == "" && (bool)Field("_ready").GetValue(engine),
                "a game at script handoff postpones the release without spending a failed attempt");
        }
    }

    // Run only the production decisions. No setup, installation, real process control, or window.
    static async Task ScriptChecks(Action<bool,string> check, string addon, string root)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
            { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.Environment["GuardSource"] = addon;
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-Command", """
            $ErrorActionPreference = 'Stop'
            function Read-Script($name) {
                $errors = $null
                $tree = [Management.Automation.Language.Parser]::ParseFile("$env:GuardSource\$name.ps1", [ref]$null, [ref]$errors)
                if ($errors) { throw "$errors" }
                $tree
            }
            function Definition($tree, $name) {
                $node = $tree.Find({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $name}, $true)
                if (!$node) { throw "missing $name" }
                [scriptblock]::Create($node.Extent.Text)
            }
            $update = Read-Script update
            $friends = Read-Script friends
            $root = $place = $addon = $kept = $pwd.Path
            $app = 'companion'; $tabbed = 'launcher'; $official = 'official'
            $proc = [pscustomobject]@{ Path = "$place\app\old.exe"; HasExited = $false; Id = -1; ExitCode = 0 }
            $proc | Add-Member ScriptMethod WaitForExit { $true }
            $proc | Add-Member ScriptMethod Kill { Record kill }
            $proc | Add-Member ScriptMethod CloseMainWindow { Record close }
            function Get-Process($Name) {
                if ($Name -contains $game -and $playing) { return $proc }
                if ($Name -contains 'OpenSmash.Friends') { $script:playing = $true; return $proc }
                if ($Name -contains 'OpenSmash' -and $open) { $script:playing = $true; return $proc }
            }
            function Start-Sleep {
                if (!$playing -or ++$script:waits -gt 8) { throw 'unexpected wait' }
                $script:playing = $false
            }
            function Record($action) {
                if ($playing -and $automatic) { throw "$action during play" }
                $script:actions += "$action "
            }
            function Start-Process($file, $arguments) {
                if ($file -eq $app -and $arguments -match '--show') {
                    if (($arguments -match '--reopen') -ne $automatic) { throw 'activation lost intent' }
                    Record show; return $proc
                }
                Record $file
                if ($file -eq $app) { $script:playing = $true }
                if ($file -eq 'dotnet') { return $proc }
            }
            function Get-Launchers { $proc }
            function Get-Root { $root }
            function Test-Path { $args -match 'Friends.dll' }
            function Get-CimInstance { $script:playing = $true }
            function Test-OldLauncher { $true }
            function Write-Log {}
            function Get-Content {}
            function taskkill.exe { Record close }
            $automatic = $Auto = $Quiet = $Reopen = $true
            $waits = 0; $actions = ''; $game = 'mtf-recomp'
            foreach ($name in 'Test-Game','Wait-Game','Close-Launcher','Close-Friends') { . (Definition $update $name) }
            $eligibility = $update.Find({param($n)
                $n -is [Management.Automation.Language.AssignmentStatementAst] -and $n.Left.Extent.Text -eq '$wait' }, $true)
            $playing = $true; $new = 2; $old = 1
            . ([scriptblock]::Create($eligibility.Extent.Text))
            if ($wait -ne 'a game runs') { throw 'updater missed Tennis at handoff' }
            $playing = $false
            if ((Close-Launcher $root) -or $actions -or !$playing) { throw 'update closed a launcher after Tennis started' }
            Close-Friends $place
            if ($actions -ne 'dotnet kill ' -or $waits -ne 2) { throw "quit and forced close: $actions / $waits" }
            $resume = $update.Find({param($n)
                $n -is [Management.Automation.Language.IfStatementAst] -and $n.Extent.Text.StartsWith('if ($Reopen)') }, $true)
            $env:OSF_REOPEN = $null
            $playing = $true
            & ([scriptblock]::Create($resume.Extent.Text))
            if ($env:OSF_REOPEN -ne '1' -or $actions -ne 'dotnet kill powershell.exe ' -or $waits -ne 3) { throw 'updater lost reopen' }

            $source = $friends.Extent.Text
            $first = $source.IndexOf('$automatic =')
            . ([scriptblock]::Create($source.Substring($first, $source.IndexOf('$addon = $PSScriptRoot') - $first)))
            if (!$automatic -or $env:OSF_REOPEN) { throw 'automatic reopening intent was lost or inherited' }
            $playing = $true
            foreach ($game in 'ssbu','mkw','mtf-recomp') { if (!(Test-Game)) { throw "missed $game" } }
            $NoStart = $false
            $playing = $false; $open = $true; $waits = 0; $actions = ''
            $close = (Definition $friends Close-Old).ToString().Replace('. "$addon\shortcuts.ps1"', '')
            . ([scriptblock]::Create($close))
            Close-Old
            if ($actions -ne 'close ' -or $waits -ne 1) { throw "old launcher close: $actions / $waits" }

            $finish = [scriptblock]::Create($source.Substring($source.LastIndexOf('$show = if ($automatic)')))
            # Model the existing-window path without calling user32 on a real window.
            $proc | Add-Member NoteProperty MainWindowHandle ([IntPtr]::new(123))
            $proc | Add-Member ScriptMethod Refresh {}
            function Add-Type {}
            $finish = [scriptblock]::Create($finish.ToString().Replace('[LuminaPlay.ExistingWindow]::ShowWindow($p.MainWindowHandle, 9) | Out-Null', 'Record focus').Replace('[LuminaPlay.ExistingWindow]::SetForegroundWindow($p.MainWindowHandle) | Out-Null', 'Record foreground'))
            $actions = ''; $playing = $false
            & $finish
            if ($actions -ne 'focus foreground ' -or $waits -ne 2) { throw 'late game before activation' }
            $actions = ''; $open = $false
            & $finish
            if ($actions -ne 'companion launcher ' -or $waits -ne 3) { throw 'game between companion and launcher starts' }
            $actions = ''; $why = 'the OpenSmash update is not finished'; $playing = $true
            & $finish
            if ($actions -ne 'show official ' -or $waits -ne 4) { throw 'standalone window did not wait' }
            $actions = ''; $automatic = $false; $open = $true
            & $finish
            if ($actions -ne 'focus foreground ' -or $waits -ne 4) { throw 'manual opening was deferred' }

            # Ordinary shortcut, from checking an intact but outdated app through activation.
            # Exercise the whole replacement decision, including a game starting after staging.
            . (Definition $friends Update-Companion)
            function Test-App($folder) { $true }
            function Get-Stamp { 'new' }
            function Get-Content { 'old' }
            function Test-Path { $false }
            function Test-Dotnet { Record build; '' }
            function New-Item {}
            function Remove-Item {}
            function Copy-Sources {}
            function Build-Route {}
            function Get-ChildItem {}
            function Set-Content { if ($late) { $script:playing = $true } }
            function Rename-Item { Record rename }
            function Move-Item { Record install }
            $quitRequests = 0
            function Invoke-Dotnet($what, $arguments) {
                if ($arguments -contains '--quit') {
                    $script:quitRequests++
                    Record quit
                    if ($refuse) { $script:playing = $true; throw 'companion refused shutdown' }
                }
            }
            $app = Join-Path $root 'app\OpenSmash.Friends.exe'
            function Update-Tab { Record tab }
            function Set-Shortcuts {}
            $one = [pscustomobject]@{}
            $one | Add-Member ScriptMethod ReleaseMutex {}
            $env:OPENSMASH_FRIENDS_DIR = $root
            $start = [scriptblock]::Create($source.Substring($source.IndexOf('$why = ''''; $lacks = ''''')).Replace('. "$addon\shortcuts.ps1"', ''))
            $start = [scriptblock]::Create($start.ToString().Replace('[LuminaPlay.ExistingWindow]::ShowWindow($p.MainWindowHandle, 9) | Out-Null', 'Record focus').Replace('[LuminaPlay.ExistingWindow]::SetForegroundWindow($p.MainWindowHandle) | Out-Null', 'Record foreground'))
            foreach ($game in 'ssbu','mkw','mtf-recomp') {
                foreach ($open in $true,$false) {
                    $actions = ''; $playing = $true
                    & $start
                    $expected = if ($open) { 'focus foreground ' } else { 'show ' }
                    if ($actions -ne $expected -or !$playing -or $waits -ne 4) { throw "outdated companion during $game : $actions" }
                }
            }
            $late = $true; $actions = ''; $playing = $false
            & $start
            if ($actions -ne 'build show ' -or !$playing -or $waits -ne 4) { throw "Tennis during shortcut build: $actions" }
            $NoStart = $true; $automatic = $true; $actions = ''; $playing = $false
            if ((Update-Companion) -ne 'a game started' -or $quitRequests -ne 0 -or $actions -ne 'build ' -or $waits -ne 4) { throw 'updater did not postpone before quit' }
            $late = $false; $refuse = $true; $actions = ''; $playing = $false
            if ((Update-Companion) -ne 'a game started' -or $quitRequests -ne 1 -or $actions -ne 'build quit ') { throw 'receiver refusal did not postpone replacement' }
            $NoStart = $false; $automatic = $false; $refuse = $false; $actions = ''; $playing = $false
            if ((Update-Companion) -ne '' -or $quitRequests -ne 2 -or $actions -ne 'build quit install ') { throw "replacement after exit: $actions" }
            'guards passed'
            """ }) psi.ArgumentList.Add(arg);
        using var probe = Process.Start(psi);
        var output = probe.StandardOutput.ReadToEndAsync();
        var error = probe.StandardError.ReadToEndAsync();
        await probe.WaitForExitAsync();
        string result = await output;
        bool passed = probe.ExitCode == 0 && result.Contains("guards passed");
        if (!passed) Console.WriteLine(result + await error);
        check(passed, "automatic activation waits, manual opening works and replacement defers until the game exits");
    }

}
