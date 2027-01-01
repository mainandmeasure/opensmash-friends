# test_ota.ps1 -Root <OpenSmash folder> -Official <official OpenSmash.exe> -Part good|bad|stop
# update.ps1 -Auto as Friends starts it, on a made-up OpenSmash folder: real builds, the real companion, and what goes wrong.
# (what comes before it, the signature and the download, is in Otas.cs.) Starts no launcher.
param($Root, $Official, $Part)
$ErrorActionPreference = 'Stop'
$env:PSModulePath = "$env:ProgramFiles\WindowsPowerShell\Modules;$env:SystemRoot\system32\WindowsPowerShell\v1.0\Modules"
$box = Join-Path ([IO.Path]::GetTempPath()) "friends ota $Part $PID"; $src = Split-Path $PSScriptRoot
$r = "$box\Open Smash"; $a = "$r\friends_addon"; $data = "$box\data"; $pack = "$data\update\3.1.0\friends_addon"; $script:bad = 0
foreach ($v in @{ DIR = $data; ROUTER = 'off'; STEAM = 'off'; UPDATE = 'off'; QUIET = '1'; PORT = "$(41000 + $PID % 2000)" }.GetEnumerator()) { Set-Item "env:OPENSMASH_FRIENDS_$($v.Key)" $v.Value }
function Check($ok, $what) { if ($ok) { "PASS $what" } else { "FAIL $what  [$script:code $script:said]"; $script:bad++ } }
function Get-All {
    $files = Get-ChildItem -LiteralPath $a -Recurse -File | Sort-Object FullName
    ($files | ForEach-Object {
        $name = $_.FullName.Substring($a.Length)
        if ($name -notmatch '^\\(kept|work|before-\w+)\\|\.log$') {
            "$name $((Get-FileHash -LiteralPath $_.FullName).Hash)"
        }
    }) -join "`n"
}
function Update { $script:t = [Diagnostics.Stopwatch]::StartNew(); $script:said = (& powershell -NoProfile -ExecutionPolicy Bypass -File "$pack\update.ps1" -Auto -To $a @args) -join ' | '; $script:code = $LASTEXITCODE; $script:t.Stop() }
function Result { $f = "$data\update\result.txt"; $observed = "$f.observed"; if (-not (Test-Path $f) -and (Test-Path $observed)) { $f = $observed }; if (Test-Path $f) { $all = [IO.File]::ReadAllLines($f); Remove-Item $f; if ($all.Count -eq 2 -and $all[1] -eq $a) { $all[0] } else { "for another folder: $all" } } else { '' } }
function Mine { @(Get-Process OpenSmash.Friends -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$($a.Replace('[', '`['))\app\*" }) }
function Version { (Get-Content "$a\version.txt" -TotalCount 1).Trim() }
function Edit($f, $from, $to) { $x = [IO.File]::ReadAllText($f); if (-not $x.Contains($from)) { throw "test text missing in $f" }; [IO.File]::WriteAllText($f, $x.Replace($from, $to)) }
function New-Package([scriptblock]$change) {   # 3.1.0: another companion, no change to the tab
    for ($i = 0; $i -lt 24 -and (Test-Path $pack) -and (Mine); $i++) { Start-Sleep -Milliseconds 250 }   # (a companion that has just started takes the old package away)
    if (Test-Path $pack) { Remove-Item $pack -Recurse -Force }
    Remove-Item "$data\update\result.txt.observed" -Force -ErrorAction SilentlyContinue
    foreach ($l in [IO.File]::ReadAllLines("$src\files.txt")) { if ($l) { $n = $l.Substring(66); $null = New-Item -ItemType Directory (Split-Path "$pack\$n") -Force; Copy-Item "$src\$n" "$pack\$n" } }
    # Preserve the exact result text read by the test companion before it consumes the file.
    Edit "$pack\core\Ota.cs" "                File.Delete(file);" "                File.WriteAllText(file + `".observed`", text);`r`n                File.Delete(file);"
    [IO.File]::WriteAllText("$pack\version.txt", "3.1.0`r`n"); if (-not $change) { [IO.File]::AppendAllText("$pack\companion\AtPc.cs", "`r`n// 3.1.0`r`n") } else { & $change }
    & powershell -NoProfile -ExecutionPolicy Bypass -File "$pack\update.ps1" -List | Out-Null
}
function Start-Game { Start-Process "$box\ssbu.exe" -WindowStyle Hidden -PassThru }
if (Get-Process OpenSmash, ssbu -ErrorAction SilentlyContinue) { 'OpenSmash is running: not tested'; exit 3 }
try {
    New-Item -ItemType Directory "$r\tools", "$r\OpenSmash.Avalonia\Core", "$r\config", $a, "$data\update" -Force | Out-Null
    foreach ($d in 'OpenSmash.Launcher', 'OpenSmash.Core', 'locales', 'media') { robocopy "$Root\$d" "$r\$d" /E /XD bin obj /NFL /NDL /NJH /NJS /NP | Out-Null }
    if (Test-Path "$Root\OpenSmash.Avalonia\Core\ThemePresets.cs") { Copy-Item "$Root\OpenSmash.Avalonia\Core\ThemePresets.cs" "$r\OpenSmash.Avalonia\Core" }; Copy-Item "$Root\tools\install_opensmash.ps1", "$Root\tools\source_version.txt" "$r\tools"; if (Test-Path "$Root\tools\arena_replay.py") { Copy-Item "$Root\tools\arena_replay.py" "$r\tools" }; Copy-Item $Official "$r\OpenSmash.exe"
    Add-Type -OutputAssembly "$box\ssbu.exe" -OutputType WindowsApplication -TypeDefinition 'static class G { static void Main() { System.Threading.Thread.Sleep(120000); } }'
    New-Package { [IO.File]::WriteAllText("$pack\version.txt", "3.0.0`r`n") }; Copy-Item "$pack\*" $a -Recurse
    $script:said = (& powershell -NoProfile -ExecutionPolicy Bypass -File "$a\friends.ps1" -NoStart) -join ' '; if ($said -ne 'ready') { throw "3.0.0 did not build: $said" }
    [IO.File]::WriteAllText("$data\friends.json", '{"Version":2,"Tray":true,"List":[{"Name":"Alex","Code":"","Note":"fox"}]}')
    New-Item -ItemType Directory "$a\steam" -Force | Out-Null; [IO.File]::WriteAllText("$a\steam\my cover.png", 'c'); [IO.File]::WriteAllText("$a\mine.txt", 'm')
    $tab = "$r\OpenSmash.Launcher\bin\Release\OpenSmash.exe"; $tabHash = (Get-FileHash $tab).Hash; $officialHash = (Get-FileHash $Official).Hash
    function Start-Old { if (-not (Mine)) { Start-Process "$a\app\OpenSmash.Friends.exe" "--root `"$r`" --addon `"$a`""; for ($i = 0; $i -lt 40 -and -not (Test-Path "$data\started.txt"); $i++) { Start-Sleep -Milliseconds 250 }; Start-Sleep 1 } }
    Start-Old; $first = Get-All
    if ($Part -eq 'good') {
        New-Package; [IO.File]::AppendAllText("$a\SMOKE_TEST.md", 'my own words'); $old = @(Mine)[0].Id
        Update; $res = Result
        Check ($code -eq 0 -and $res -eq 'done|3.1.0|' -and (Version) -eq '3.1.0') "a new version goes in, built and started ($([int]$t.Elapsed.TotalSeconds) s)"
        $now = @(Mine); Check ($now.Count -eq 1 -and $now[0].Id -ne $old) 'one companion runs, the new one'
        Check ([IO.File]::ReadAllText("$data\friends.json").Contains('"fox"') -and (Test-Path "$a\mine.txt") -and (Test-Path "$a\steam\my cover.png")) 'the friends, the settings and the player''s own files are as before'
        Check (@(Get-ChildItem "$a\yours\3.0.0-*\SMOKE_TEST.md" | Where-Object { [IO.File]::ReadAllText($_.FullName).EndsWith('my own words') }).Count -eq 1) 'a file of the package that the player had changed is kept for them'
        Check ((Get-FileHash $tab).Hash -eq $tabHash -and (Get-FileHash "$r\OpenSmash.exe").Hash -eq $officialHash) 'the official launcher is untouched, and the tab is there'
        $before = @(Get-ChildItem $a -Directory -Filter 'before-*'); Check ($before.Count -eq 1 -and (Test-Path "$($before[0].FullName)\app\built.txt") -and -not @(Get-ChildItem $a -Directory -Filter 'previous-*')) 'the version before is kept, with its built companion'
        New-Package { [IO.File]::WriteAllText("$pack\version.txt", "3.1.0`r`n") }; Update; Check ($code -eq 1 -and (Result) -match '^later\|3\.1\.0\|it is not newer' -and (Version) -eq '3.1.0') 'the same version again: nothing is done'
        [IO.File]::AppendAllText("$a\RESTORE_NOTES.txt", 'mine'); [IO.File]::AppendAllText("$a\companion\AtPc.cs", "// changed by me`r`n")
        $script:t = [Diagnostics.Stopwatch]::StartNew(); $script:said = (& powershell -NoProfile -ExecutionPolicy Bypass -File "$a\update.ps1" -Back) -join ' | '; $script:code = $LASTEXITCODE
        Check (@(Get-ChildItem "$a\yours\3.1.0-*-back\companion\AtPc.cs" | Where-Object { [IO.File]::ReadAllText($_.FullName) -match 'changed by me' }).Count -eq 1) 'what the player changed in the version that goes is kept for them too'; Remove-Item "$a\yours", "$a\RESTORE_NOTES.txt" -Recurse -Force
        Check ($code -eq 0 -and (Result) -eq 'back|3.1.0|' -and (Version) -eq '3.0.0' -and (Get-All) -ceq ($first -replace '(?m)^\\SMOKE_TEST\.md .*$', "\SMOKE_TEST.md $((Get-FileHash "$a\SMOKE_TEST.md").Hash)")) "back to it by hand: every file as it was, no build ($([int]$t.Elapsed.TotalSeconds) s)"
        Start-Old; New-Package { [IO.File]::AppendAllText("$pack\SMOKE_TEST.md", 'x') }; $old = @(Mine)[0].Id; Update; Check ($code -eq 0 -and (Result) -eq 'done|3.1.0|' -and @(Mine).Count -eq 1 -and @(Mine)[0].Id -ne $old) "a new version of a text only: nothing is built ($([int]$t.Elapsed.TotalSeconds) s)"
    }
    if ($Part -eq 'bad') {
        New-Package { [IO.File]::AppendAllText("$pack\companion\Program.cs", 'x') }; $old = @(Mine)[0].Id
        Update; $res = Result; Check ($code -eq 1 -and $res -match '^failed\|3\.1\.0\|it did not build here: .*error' -and (Get-All) -ceq $first) "a version that does not build: every file is as before ($([int]$t.Elapsed.TotalSeconds) s)"
        Check (@(Mine).Count -eq 1 -and @(Mine)[0].Id -eq $old) 'and the companion before never stopped'
        New-Package { Edit "$pack\companion\Program.cs" 'Application.Run(app);' 'return 7;' }
        Update; $res = Result; Check ($code -eq 1 -and $res -match '^failed\|3\.1\.0\|it was built, but did not start' -and (Get-All) -ceq $first) "one that builds but does not start: every file is as before, the companion too ($([int]$t.Elapsed.TotalSeconds) s)"
        Check (@(Mine).Count -eq 1 -and (Get-FileHash $tab).Hash -eq $tabHash) 'and the version before runs again, with its tab'
        New-Package { Edit "$pack\companion\Program.cs" 'Application.Run(app);' 'System.Threading.Thread.Sleep(-1);' }
        Update; Check ($code -eq 1 -and (Result) -match 'did not start' -and (Get-All) -ceq $first -and @(Mine).Count -eq 1) "one that hangs at its start: the same ($([int]$t.Elapsed.TotalSeconds) s)"
    }
    if ($Part -eq 'stop') {
        New-Package
        $g = Start-Game; Update; $g.Kill(); $g.WaitForExit(); Check ($code -eq 1 -and (Result) -match '^later\|3\.1\.0\|a game runs' -and (Get-All) -ceq $first) 'a game runs: nothing is done'
        Set-Content "$r\config\update-game-build.pending" 'x'; Update; Remove-Item "$r\config\update-game-build.pending"; Check ($code -eq 1 -and (Result) -match '^later.*OpenSmash update' -and (Get-All) -ceq $first) 'an official OpenSmash update that is not finished: nothing is done'
        $env:OPENSMASH_FRIENDS_DISK = '1000'; Update; $env:OPENSMASH_FRIENDS_DISK = $null; Check ($code -eq 1 -and (Result) -match '^later.*disk space' -and (Get-All) -ceq $first) 'no disk space: nothing is done'
        $held = [IO.File]::Open("$a\companion\AtPc.cs", 'Open', 'Read', 'Read'); Update; $held.Dispose(); Check ($code -eq 1 -and (Result) -match '^again\|' -and (Get-All) -ceq $first) 'a file that another program holds: every file is as before, and it is tried again'
        [IO.File]::AppendAllText("$pack\core\Talk.cs", 'x'); Update; Check ($code -eq 1 -and $said -match 'not whole' -and (Get-All) -ceq $first) 'a package that was changed after it was checked: nothing is done'; New-Package
        # a game starts in the middle of the build (seen at work, not guessed by the clock)
        function Start-Setup { Start-Process powershell "-NoProfile -ExecutionPolicy Bypass -File `"$pack\update.ps1`" -Auto -To `"$a`"" -WindowStyle Hidden -PassThru }
        function Wait-Build { for ($i = 0; $i -lt 1500 -and -not (Test-Path "$a\work\companion\core"); $i++) { Start-Sleep -Milliseconds 20 } }
        if (Test-Path "$a\work") { Remove-Item "$a\work" -Recurse -Force }
        $one = Start-Setup; Wait-Build
        $g = Start-Game; $w = [Diagnostics.Stopwatch]::StartNew(); $null = $one.WaitForExit(60000); $sec = [int]$w.Elapsed.TotalSeconds; $res = Result; $g.Kill(); $g.WaitForExit()
        Check ($one.HasExited -and $res -match '^again\|3\.1\.0\|.*game' -and (Get-All) -ceq $first) "a game that starts during the build: the build stops at once, and the version before is back ($sec s): $res"
        # the power goes at two moments: while files are replaced, and while it builds
        foreach ($when in 'files', 'build') {
            New-Package; if (Test-Path "$a\work") { Remove-Item "$a\work" -Recurse -Force }
            $one = Start-Process powershell "-NoProfile -ExecutionPolicy Bypass -File `"$pack\update.ps1`" -Auto -To `"$a`"" -WindowStyle Hidden -PassThru
            for ($i = 0; $i -lt 1500; $i++) { if ($when -eq 'files' -and @(Get-ChildItem $a -Directory -Filter 'previous-*' | Where-Object { Test-Path "$($_.FullName)\undo.txt" }) -or $when -eq 'build' -and (Test-Path "$a\work\companion\core")) { break }; Start-Sleep -Milliseconds 20 }
            if ($when -eq 'build') { Start-Sleep -Milliseconds 300 }   # (the build itself takes about two seconds here)
            & taskkill /T /F /PID $one.Id | Out-Null; Start-Sleep 1; $mid = (Get-All) -cne $first
            $script:said = (& powershell -NoProfile -ExecutionPolicy Bypass -File "$a\friends.ps1" -NoStart) -join ' '; $script:code = $LASTEXITCODE
            Check ($mid -and $code -eq 0 -and (Get-All) -ceq $first -and (Result) -match '^again\|.*stopped half way') "stopped while it was at the ${when}: the next start puts every file back"
        }
        # two at once: the second comes while the first builds
        New-Package; if (Test-Path "$a\work") { Remove-Item "$a\work" -Recurse -Force }
        $one = Start-Setup; Wait-Build; Update; Check ($code -eq 3 -and (Result) -match 'another setup') 'a second setup beside a running one does nothing'
        $null = $one.WaitForExit(90000); Check ($one.HasExited -and (Result) -eq 'done|3.1.0|' -and (Version) -eq '3.1.0' -and @(Mine).Count -eq 1) 'and after all that the first one still goes in'
    }
}
catch { "FAIL stopped: $_ $($_.ScriptStackTrace)"; $bad++ }
finally {
    Mine | ForEach-Object { $_.Kill(); $null = $_.WaitForExit(5000) }; Start-Sleep 1
    Get-Process ssbu -ErrorAction SilentlyContinue | Where-Object Path -EQ "$box\ssbu.exe" | Stop-Process -Force
    Remove-Item $box -Recurse -Force -ErrorAction SilentlyContinue
}
if ($bad) { "$bad FAILED"; exit 1 } else { 'ALL PASS' }
