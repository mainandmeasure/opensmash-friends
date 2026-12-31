# test_setup.ps1 -Root <OpenSmash folder> -Official <that version's official OpenSmash.exe> -Part good|bad|files
# friends.ps1 on a made-up OpenSmash folder: builds, updates, damage and failures. Starts no launcher (-NoStart).
param($Root, $Official, $Part)
$ErrorActionPreference = 'Stop'
$env:PSModulePath = "$env:ProgramFiles\WindowsPowerShell\Modules;$env:SystemRoot\system32\WindowsPowerShell\v1.0\Modules"   # (as in friends.ps1)
$box = Join-Path ([IO.Path]::GetTempPath()) "friends setup $Part $PID"
$src = Split-Path $PSScriptRoot; $r = "$box\Open Smash"; $a = "$r\friends_addon"; $script:bad = 0
$env:OPENSMASH_FRIENDS_DIR = "$box\data"; $env:OPENSMASH_FRIENDS_ROUTER = 'off'; $env:OPENSMASH_FRIENDS_STEAM = 'off'; $env:OPENSMASH_FRIENDS_UPDATE = 'off'; $env:OPENSMASH_FRIENDS_QUIET = '1'
$env:OPENSMASH_FRIENDS_PORT = "$(43000 + $PID % 2000)"
function Check($ok, $what) { if ($ok) { "PASS $what" } else { "FAIL $what"; $script:bad++ } }
function Hash($f) { if (Test-Path $f) { (Get-FileHash $f).Hash } else { '' } }
function Run { $script:t = [Diagnostics.Stopwatch]::StartNew(); $script:said = (& powershell -NoProfile -ExecutionPolicy Bypass -File "$a\friends.ps1" -NoStart @args) -join ' '; $script:code = $LASTEXITCODE; $script:t.Stop() }
function Whole { (Test-Path "$a\app\built.txt") -and -not @(Get-Content "$a\app\built.txt" | Where-Object { $_ -match '^([0-9A-F]{64}) (.+)$' -and (Hash "$a\app\$($Matches[2])") -ne $Matches[1] }) }
function Edit($f, $from, $to) { $t = [IO.File]::ReadAllText($f); if (-not $t.Contains($from)) { throw "test text missing in $f" }; [IO.File]::WriteAllText($f, $t.Replace($from, $to)) }
if (Get-Process OpenSmash, ssbu -ErrorAction SilentlyContinue) { 'OpenSmash is running: not tested'; exit 3 }
try {
    New-Item -ItemType Directory "$r\tools", "$r\OpenSmash.Avalonia\Core", $a -Force | Out-Null
    foreach ($d in 'OpenSmash.Launcher', 'OpenSmash.Core', 'locales', 'media') { robocopy "$Root\$d" "$r\$d" /E /XD bin obj /NFL /NDL /NJH /NJS /NP | Out-Null }
    if (Test-Path "$Root\OpenSmash.Avalonia\Core\ThemePresets.cs") { Copy-Item "$Root\OpenSmash.Avalonia\Core\ThemePresets.cs" "$r\OpenSmash.Avalonia\Core" }
    Copy-Item "$Root\tools\install_opensmash.ps1", "$Root\tools\source_version.txt" "$r\tools"
    if (Test-Path "$Root\tools\arena_replay.py") { Copy-Item "$Root\tools\arena_replay.py" "$r\tools" }   # (in the launcher since 0.6.4)
    $version = (Get-Item $Official).VersionInfo.ProductVersion.Split('+')[0]
    foreach ($d in 'core', 'ui', 'companion', 'route', 'integration', 'patcher') { robocopy "$src\$d" "$a\$d" /E /XD bin obj /NFL /NDL /NJH /NJS /NP | Out-Null }
    Copy-Item "$src\friends.ps1", "$src\restore.ps1", "$src\update.ps1", "$src\shortcuts.ps1", "$src\steam.ps1", "$src\Install.cmd", "$src\setup.ps1", "$src\window.ps1", "$src\firewall.ps1", "$src\report.ps1", "$src\version.txt", "$src\update_source.json", "$src\test_private_lobby.py" $a
    & powershell -NoProfile -ExecutionPolicy Bypass -File "$a\update.ps1" -List | Out-Null
    Copy-Item $Official "$r\OpenSmash.exe"
    $tab = "$r\OpenSmash.Launcher\bin\Release\OpenSmash.exe"; $off = Hash $Official; $form = "$r\OpenSmash.Launcher\LauncherForm.cs"
    if ($Part -eq 'good') {
        # a copy of a source that somebody left beside the package's own: it is no part of it
        [IO.File]::WriteAllText("$a\core\Talk - Copy.cs", 'this does not compile')
        # as left by the add-on before 2.0: its launcher in place of the official one
        Copy-Item $Official "$a\OpenSmash.official.exe"; [IO.File]::WriteAllText("$r\OpenSmash.exe", 'old add-on launcher')
        @{ version = $version; source = 'x'; hash = (Hash "$r\OpenSmash.exe") } | ConvertTo-Json | Set-Content "$a\state.json"
        $before = Get-ChildItem "$r\OpenSmash.Launcher", "$r\OpenSmash.Core" -Recurse -File | ForEach-Object { Hash $_.FullName }
        Run
        Check ($said -eq 'ready' -and (Test-Path $tab) -and (Test-Path "$a\app\OpenSmash.Friends.exe")) "built and installed, without a stray source file ($([int]$t.Elapsed.TotalSeconds) s): $said"
        Check ($code -eq 0 -and (Whole)) 'exit code 0, and the companion has a list of its files'
        Check ((Get-Content "$a\friends.log" -Raw) -match 'the menus stay with the player' -and -not (Test-Path "$a\app\route\osf_route.dll")) 'an OpenSmash without its compiler: all but the way through the menus'
        # a compiler that comes later (a stand-in that writes the file it is asked for)
        $built = Hash "$a\app\OpenSmash.Friends.dll"; New-Item -ItemType Directory "$r\deps\llvm\bin" -Force | Out-Null
        $cl = 'using System.IO; static class P { static int Main(string[] a) { File.AppendAllText(Path.Combine(Path.GetDirectoryName(typeof(P).Assembly.Location), "asked.txt"), "x"); foreach (var s in a) if (s.StartsWith("/Fe")) { if (WORKS) File.WriteAllText(s.Substring(3), "the route"); } return WORKS ? 0 : 1; } }'
        Add-Type -TypeDefinition $cl.Replace('WORKS', '(a.Length < 0)') -OutputAssembly "$box\fails.exe" -OutputType ConsoleApplication
        Add-Type -TypeDefinition $cl.Replace('WORKS', '(a.Length >= 0)').Replace('class P', 'class Q').Replace('typeof(P)', 'typeof(Q)') -OutputAssembly "$box\works.exe" -OutputType ConsoleApplication
        Copy-Item "$box\fails.exe" "$r\deps\llvm\bin\clang-cl.exe"; Run; Run
        Check ($code -eq 0 -and (Whole) -and (Get-Item "$r\deps\llvm\bin\asked.txt").Length -eq 3 -and -not (Test-Path "$a\app\route\osf_route.dll")) 'a compiler that fails is asked once for each of the three, not at every start'
        Copy-Item "$box\works.exe" "$r\deps\llvm\bin\clang-cl.exe" -Force; Run
        Check ($code -eq 0 -and (Whole) -and (Test-Path "$a\app\route\osf_route.dll") -and (Get-Content "$a\app\built.txt") -match ' route\\osf_route\.dll$' -and (Hash "$a\app\OpenSmash.Friends.dll") -eq $built -and $t.Elapsed.TotalSeconds -lt 15) "a compiler that works comes later: the route alone is added ($([int]$t.Elapsed.TotalSeconds) s)"
        Run; Check ($code -eq 0 -and (Get-Item "$r\deps\llvm\bin\asked.txt").Length -eq 6) 'and is not built again after that'
        # the companion: damaged, cut off while it was replaced, and one that does not build
        $dll = "$a\app\OpenSmash.Friends.Core.dll"; $d = Hash $dll
        [IO.File]::WriteAllText($dll, 'half'); Run
        Check ($code -eq 0 -and (Whole) -and (Get-Item $dll).Length -gt 50KB) "a damaged DLL beside a whole exe: built again ($([int]$t.Elapsed.TotalSeconds) s)"
        Remove-Item "$a\app\OpenSmash.Friends.runtimeconfig.json"; Rename-Item "$a\app" 'app.x'; Copy-Item "$a\app.x" "$a\app.old" -Recurse
        Run; Check ($code -eq 0 -and (Whole)) 'a missing file and no whole one before: built again'
        Remove-Item "$a\app.x", "$a\app.old" -Recurse -Force -ErrorAction SilentlyContinue
        $d = Hash $dll; Rename-Item "$a\app" 'app.old'; New-Item -ItemType Directory "$a\app" | Out-Null; Set-Content "$a\app\OpenSmash.Friends.exe" 'half'
        Run; Check ($code -eq 0 -and (Whole) -and (Hash $dll) -eq $d -and $t.Elapsed.TotalSeconds -lt 10 -and -not (Test-Path "$a\app.old")) 'cut off while a new one was put in place: the one before is back, no build'
        $eng = [IO.File]::ReadAllText("$a\companion\Program.cs"); [IO.File]::WriteAllText("$a\companion\Program.cs", $eng + 'x')
        Run; Check ($code -eq 6 -and $said -match 'the companion before is kept: .*failed' -and (Whole) -and (Hash $dll) -eq $d) "a companion that does not build: the one before is kept, and it is said ($code)"
        if ($code -eq 6) {   # (else it would go on to the shortcut on this PC's desktop)
            New-Item -ItemType Directory "$a\previous-00000000" | Out-Null; Set-Content "$a\previous-00000000\undo.txt" '+nothing'
            # (its window stays with the reason until it is closed, here: ended. The exit codes: test_panel.ps1)
            $env:OSF_SETUP = $a; $p = Start-Process cmd "/c `"`"$a\Install.cmd`" placed`"" -WindowStyle Hidden -PassThru; $env:OSF_SETUP = $null   # (as update.ps1 calls it)
            for ($i = 0; $i -lt 240 -and -not $p.HasExited -and -not (Test-Path "$a\Friends-report.txt"); $i++) { Start-Sleep -Milliseconds 500 }; Start-Sleep 3
            $waits = -not $p.HasExited; & taskkill /pid $p.Id /t /f 2>&1 | Out-Null
            Check ($waits -and (Test-Path "$a\previous-00000000\undo.txt") -and (Test-Path "$a\Friends-report.txt")) 'a setup that fails says so, writes a report and keeps the way back'
            Remove-Item "$a\previous-00000000" -Recurse -Force
        }
        [IO.File]::WriteAllText("$a\companion\Program.cs", $eng.Replace('? 0 : 4;', '? 4 : 4;'))
        Run; Check ($code -eq 6 -and (Whole) -and (Hash $dll) -eq $d) "one that builds but does not start is not put in place"
        Remove-Item "$a\app" -Recurse -Force
        Run; Check ($code -eq 3 -and $said -match 'no companion') "no companion at all is not called ready: $said"
        [IO.File]::WriteAllText("$a\companion\Program.cs", $eng); Run; Check ($code -eq 0 -and (Whole)) 'repaired: ready again'
        # which files are built counts too, not only what is in them
        $names = [IO.File]::ReadAllText("$a\files.txt"); $stamp = Get-Content "$a\app\built.txt" -TotalCount 1; [IO.File]::WriteAllText("$a\companion\More.cs", '// more'); Run; $same = (Get-Content "$a\app\built.txt" -TotalCount 1) -eq $stamp
        [IO.File]::WriteAllText("$a\files.txt", $names + "$(Hash "$a\companion\More.cs")  companion\More.cs`r`n"); Run
        Check ($same -and $code -eq 0 -and (Whole) -and (Get-Content "$a\app\built.txt" -TotalCount 1) -ne $stamp) 'a file beside the package is not built; once files.txt names it, it is'
        [IO.File]::WriteAllText("$a\files.txt", $names); Remove-Item "$a\companion\More.cs"; Run
        # a setup stopped half way that cannot be taken back; a compiler that hangs
        New-Item -ItemType Directory "$a\previous-00000001" | Out-Null; Set-Content "$a\previous-00000001\undo.txt" '=core\Talk.cs'; $d = Hash $dll
        Run; Check ($code -eq 7 -and $said -match 'not back yet' -and (Hash $dll) -eq $d -and (Test-Path "$a\previous-00000001\undo.txt")) "a setup that was stopped and cannot be taken back: nothing is built out of the mixture ($code)"
        Remove-Item "$a\previous-00000001" -Recurse -Force
        [IO.File]::WriteAllText("$a\companion\Program.cs", $eng + "`n// slow"); $env:OPENSMASH_FRIENDS_LIMIT = '1'; Run; $env:OPENSMASH_FRIENDS_LIMIT = $null
        Check ($code -eq 6 -and $said -match 'took too long' -and (Whole) -and (Hash $dll) -eq $d -and $t.Elapsed.TotalSeconds -lt 40) "a build that does not end is ended, and the companion before is kept ($([int]$t.Elapsed.TotalSeconds) s)"
        [IO.File]::WriteAllText("$a\companion\Program.cs", $eng); Run
        # another setup running; no SDK
        $m = New-Object Threading.Mutex($true, ('Local\OpenSmashFriendsSetup' + ($a -replace '\W', '_')))
        Run -Wait 1; Check ($code -eq 4 -and $said -match 'another setup') 'another setup holds the lock: nothing is done, and it is said'
        $m.ReleaseMutex(); $m.Dispose()
        $path = $env:PATH; New-Item -ItemType Directory "$box\sdk" | Out-Null; $env:PATH = "$box\sdk;$path"
        Set-Content "$box\sdk\dotnet.cmd" "@echo 6.0.100 [C:\x]" -Encoding ASCII
        Run -Check; Check ($code -eq 5 -and $said -match 'SDK 8 or later') "an old SDK is not enough: $said"
        Set-Content "$box\sdk\dotnet.cmd" "@if %1==--list-sdks (echo 8.0.428 [C:\x]) else (echo Microsoft.NETCore.App 8.0.1 [C:\x])" -Encoding ASCII
        Run -Check; Check ($code -eq 5 -and $said -match 'desktop runtime') "nor an SDK without the desktop runtime: $said"
        $env:PATH = $path; Run -Check; Check ($code -eq 0) 'this PC''s .NET is enough'
        Check ((Hash "$r\OpenSmash.exe") -eq $off) 'the old add-on launcher was replaced by the official one'
        $after = Get-ChildItem "$r\OpenSmash.Launcher", "$r\OpenSmash.Core" -Recurse -File | Where-Object FullName -ne $tab | ForEach-Object { Hash $_.FullName }
        Check (-not (Compare-Object $before $after)) 'no official source was changed'
        Check ((Get-Item $tab).VersionInfo.ProductVersion.StartsWith($version)) 'the tab''s launcher has the official version number'
        Check (-not (Test-Path "$a\work\launcher")) 'build leftovers removed'
        $h = Hash $tab
        Run; Check ($said -eq 'ready' -and $t.Elapsed.TotalSeconds -lt 10 -and (Hash $tab) -eq $h) "second start builds nothing ($([math]::Round($t.Elapsed.TotalSeconds, 1)) s)"
        [IO.File]::WriteAllText($tab, 'half'); Set-Content "$tab.new" 'half'
        Run; Check ($said -eq 'ready' -and (Hash $tab) -eq $h -and $t.Elapsed.TotalSeconds -lt 10) 'a damaged installed launcher is replaced from the kept one'
        # an update without a rebuilt tab: the updater writes the new official launcher to both places
        Copy-Item $Official $tab -Force
        Run; Check ($said -eq 'ready' -and (Hash $tab) -eq $h) 'after the official updater wrote over it, the tab is back'
        Set-Content "$r\OpenSmash.Launcher\Extra.cs" 'namespace OpenSmash.Launcher { static class Extra { } }'
        New-Item -ItemType Directory "$r\config" -Force | Out-Null; Set-Content "$r\config\update-game-build.pending" x
        Run; Check ($said -match 'update is not finished') 'an unfinished OpenSmash update is left alone'
        Remove-Item "$r\config\update-game-build.pending"
        Run; Check ($said -eq 'ready' -and (Hash $tab) -ne $h) 'changed compatible sources: built again'
        Remove-Item "$r\OpenSmash.Launcher\Extra.cs"
        Run; Check ($said -eq 'ready' -and (Hash $tab) -eq $h -and $t.Elapsed.TotalSeconds -lt 10) 'the version before again: its kept launcher is used, no build'
        $x = (& powershell -NoProfile -ExecutionPolicy Bypass -File "$a\restore.ps1" -KeepShortcut) -join ' '
        Check ($x -match 'as it came' -and -not (Test-Path $tab) -and (Hash "$r\OpenSmash.exe") -eq $off) 'restore: the official launcher alone is left'
        Run; Check ($said -eq 'ready' -and (Hash $tab) -eq $h) 'after a restore it installs again'
    }
    elseif ($Part -eq 'files') {
        # files that OpenSmash's projects name outside the launcher's own folders, as 0.6.4 began to (it named tools\arena_replay.py: error CS1566)
        Run; $first = Hash $tab
        Check ($code -eq 0 -and $said -eq 'ready' -and $first) "$version as it came: $said"
        New-Item -ItemType Directory "$r\extra one\deep", "$r\Shared\Part" -Force | Out-Null
        Set-Content "$r\tools\named.py" 'named'; Set-Content "$r\extra one\a.txt" 'a'; Set-Content "$r\extra one\deep\b.txt" 'b'; Set-Content "$r\tools\not_named.py" 'x'
        Set-Content "$r\Shared\Part\Part.csproj" '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>netstandard2.0</TargetFramework></PropertyGroup><ItemGroup><EmbeddedResource Include="..\far.txt" LogicalName="far" /></ItemGroup></Project>'
        Set-Content "$r\Shared\Part\Part.cs" 'public static class Part { }'; Set-Content "$r\Shared\far.txt" 'far'
        $core = "$r\OpenSmash.Core\OpenSmash.Core.csproj"; $was = [IO.File]::ReadAllText($core)
        Edit $core '</Project>' ('<ItemGroup><EmbeddedResource Include="..\tools\named.py" LogicalName="named" /><EmbeddedResource Include="..\extra one\**\*.txt" /><ProjectReference Include="..\Shared\Part\Part.csproj" /></ItemGroup>' +
            '<ItemGroup Condition="Exists(''..\tools\perhaps.py'')"><EmbeddedResource Include="..\tools\perhaps.py" /></ItemGroup></Project>')
        Run; $second = Hash $tab
        Check ($code -eq 0 -and $said -eq 'ready' -and $second -ne $first) "a new version names a file, a folder and a project elsewhere: they come along: $said"
        Set-Content "$r\tools\not_named.py" 'y'; Run; Check ($said -eq 'ready' -and (Hash $tab) -eq $second -and $t.Elapsed.TotalSeconds -lt 10) 'a file that no project names changes: nothing is built'
        Set-Content "$r\tools\named.py" 'named otherwise'; Run; $third = Hash $tab
        Check ($said -eq 'ready' -and $third -ne $second) 'one that is named changes: built again'
        Remove-Item "$r\tools\named.py"; Run
        Check ($code -eq 2 -and $said -match 'not complete, tools\\named\.py is missing' -and $said -notmatch 'perhaps') "one that is named is missing: it is said which: $said"
        Check ((Hash $tab) -eq $third -and (Whole) -and (Hash "$r\OpenSmash.exe") -eq $off -and -not (Test-Path "$a\work\launcher")) 'and the launcher and the companion that worked are still in place'
        Run; Check ($code -eq 2 -and $said -match 'named\.py is missing' -and $t.Elapsed.TotalSeconds -lt 10) 'the same again is not tried again'
        Set-Content "$r\tools\named.py" 'named otherwise'; Run; Check ($code -eq 0 -and $said -eq 'ready' -and (Hash $tab) -eq $third) 'it is there again: ready, by itself'
        [IO.File]::WriteAllText($core, $was); Run; Check ($code -eq 0 -and $said -eq 'ready') 'the project as it came: ready'
    }
    else {
        Edit $form 'void GoView(' 'void OpenView('
        Run; Check ($code -eq 2 -and $said -match 'no tab: .*GoView') "a rewritten launcher: $said"
        Check ((Test-Path "$a\app\OpenSmash.Friends.exe") -and -not (Test-Path $tab) -and (Hash "$r\OpenSmash.exe") -eq $off) 'the companion is there, the official launcher untouched'
        Run; Check ($said -match 'GoView' -and $t.Elapsed.TotalSeconds -lt 10) "the same version is not tried again ($([math]::Round($t.Elapsed.TotalSeconds, 1)) s)"
        Edit $form 'void OpenView(' 'void GoView('
        Edit "$r\OpenSmash.Launcher\Theme.cs" 'RoundRect(' 'RoundShape('
        Get-ChildItem "$r\OpenSmash.Launcher\*.cs" | Where-Object Name -ne 'Theme.cs' | ForEach-Object { $x = [IO.File]::ReadAllText($_.FullName); if ($x.Contains('RoundRect(')) { [IO.File]::WriteAllText($_.FullName, $x.Replace('RoundRect(', 'RoundShape(')) } }
        Run; Check ($said -match 'failed: .*RoundRect') "the tab does not compile: $said"
        Check (-not (Test-Path $tab) -and (Hash "$r\OpenSmash.exe") -eq $off -and -not (Test-Path "$a\work\launcher")) 'nothing half-made is installed'
        Get-ChildItem "$r\OpenSmash.Launcher\*.cs" | ForEach-Object { $x = [IO.File]::ReadAllText($_.FullName); if ($x.Contains('RoundShape(')) { [IO.File]::WriteAllText($_.FullName, $x.Replace('RoundShape(', 'RoundRect(')) } }
        Run; Check ($said -eq 'ready' -and (Test-Path $tab)) "a later compatible version: the tab comes back by itself: $said"
        $k = (Get-ChildItem "$a\kept\*.exe")[0].FullName; $h = Hash $k
        [IO.File]::WriteAllText($k, 'half'); [IO.File]::WriteAllText($tab, 'half')
        Run; Check ($said -eq 'ready' -and (Get-Item $tab).Length -gt 1MB) 'kept and installed launcher both damaged: built again'
    }
}
finally { if ($bad) { Get-Content "$a\friends.log" }; Remove-Item $box -Recurse -Force -ErrorAction SilentlyContinue }
if ($bad) { "$bad FAILED"; exit 1 }; 'ALL PASS'
