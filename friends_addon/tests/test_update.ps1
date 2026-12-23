# test_update.ps1: update.ps1 on made-up OpenSmash folders. The real one is not touched, and nothing is built.
$ErrorActionPreference = 'Stop'
$env:PSModulePath = "$env:ProgramFiles\WindowsPowerShell\Modules;$env:SystemRoot\system32\WindowsPowerShell\v1.0\Modules"
$box = Join-Path ([IO.Path]::GetTempPath()) "friends [update] $PID & co"; $src = Split-Path $PSScriptRoot; $script:bad = 0
$root = "$box\Open Smash"; $a = "$root\friends_addon"; $zip = "$box\Downloads\OpenSmash_FriendsAddon\friends_addon"
function Check($ok, $what) { if ($ok) { "PASS $what" } else { "FAIL $what  [$script:code $script:said]"; $script:bad++ } }
function Run { $script:said = (& powershell -NoProfile -ExecutionPolicy Bypass -File "$zip\update.ps1" -Quiet -NoSetup @args) -join ' '; $script:code = $LASTEXITCODE }
function Keep { $env:OSF_SETUP = $a; $null = & powershell -NoProfile -ExecutionPolicy Bypass -File "$a\update.ps1" -Keep; $env:OSF_SETUP = $null }   # (as update.ps1 has it done by Install.cmd)
function Make-List { $null = & powershell -NoProfile -ExecutionPolicy Bypass -File "$zip\update.ps1" -List }
function Put($file, $text) { [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file)); [IO.File]::WriteAllText($file, $text) }
function Get-All($folder) { (Get-ChildItem -LiteralPath $folder -Recurse -File | Sort-Object FullName | ForEach-Object { $_.FullName.Substring($folder.Length) + (Get-FileHash -LiteralPath $_.FullName).Hash }) -join "`n" }
try {
    Put "$root\OpenSmash.exe" 'x'; Put "$root\tools\install_opensmash.ps1" ''
    [void][IO.Directory]::CreateDirectory($zip)
    foreach ($f in Get-ChildItem $src -File | Where-Object { $_.Extension -in '.ps1', '.cmd', '.md', '.py' -or $_.Name -eq 'version.txt' }) { [IO.File]::Copy($f.FullName, "$zip\$($f.Name)") }
    foreach ($d in 'core', 'ui', 'companion', 'integration', 'patcher', 'route', 'steam') { & robocopy "$src\$d" "$zip\$d" /E /XD bin obj /XF *.exe *.log built.txt /NFL /NDL /NJH /NJS /NP | Out-Null }
    Make-List
    $package = Get-All $zip
    Run -To "$box\Downloads"; Check ($code -eq 1 -and $said -match 'not found') 'a folder without OpenSmash is refused'
    Run -To $root; Keep; Check ($code -eq 0 -and (Get-All $a) -ceq $package) 'the first time, from another folder: all of it is in place'
    # an older version with a file that is no more, and the player's own files, in the add-on's folders too
    Put "$a\version.txt" '2.0.0'; Put "$a\core\Gone.cs" 'no such file any more'; Put "$a\core\Engine.cs" 'old'; Put "$a\companion\obj\x.txt" 'b'; Put "$a\app\built.txt" 'b'; Put "$a\state.json" '{}'; Put "$a\steam\OpenSmash-Steam.exe" 'e'; Put "$a\mine.txt" 'm'
    Put "$a\core\my notes.txt" 'n'; Put "$a\steam\my cover.png" 'c'; Put "$a\previous\photo.txt" 'p'
    [IO.File]::AppendAllText("$a\files.txt", "$((Get-FileHash -LiteralPath "$a\core\Gone.cs").Hash)  core\Gone.cs`r`n")
    $before = Get-All $a
    [IO.File]::WriteAllText("$zip\ui\FriendsPage.cs", 'new'); Run -To $root; Check ($code -eq 1 -and $said -match 'not whole \(ui\\FriendsPage' -and (Get-All $a) -ceq $before) 'a file that is not as the list says: nothing is changed'
    Make-List
    $held = [IO.File]::Open("$a\core\Engine.cs", 'Open', 'Read', 'None'); Run -To $root; $held.Dispose()
    Check ($code -eq 1 -and $said -match 'Nothing was changed' -and (Get-All $a) -ceq $before) 'the version before cannot be put aside: every file is as it was'
    $held = [IO.File]::Open("$a\ui\FriendsPage.cs", 'Open', 'Read', 'Read'); Run -To $root; $held.Dispose()
    Check ($code -eq 1 -and $said -match 'in place as it was' -and (Get-All $a) -ceq $before) 'a file that cannot be written: the version before is back, every file of it'
    Run -To $root
    $kept = @(Get-ChildItem -LiteralPath $a -Directory -Filter 'previous-*')
    Check ($code -eq 0 -and $said -match 'replaces 2\.0' -and -not (Test-Path -LiteralPath "$a\core\Gone.cs") -and [IO.File]::ReadAllText("$a\ui\FriendsPage.cs") -eq 'new' -and [IO.File]::ReadAllText("$a\core\Engine.cs").Length -gt 9999) 'a newer version replaces the one before, with its files that are no more'
    Check ($kept.Count -eq 1 -and [IO.File]::ReadAllText("$($kept[0].FullName)\core\Engine.cs") -eq 'old') 'the version before is kept until the new one is built'
    Check (@('companion\obj\x.txt', 'app\built.txt', 'state.json', 'steam\OpenSmash-Steam.exe', 'mine.txt', 'core\my notes.txt', 'steam\my cover.png', 'previous\photo.txt' | Where-Object { -not (Test-Path -LiteralPath "$a\$_") }).Count -eq 0) 'what is not the package''s stays, in the add-on''s own folders too'
    # stopped before it was built: the next setup first puts the version before back, then does its own work
    Run -To $root; Check ($code -eq 0 -and $said -match 'stopped half way' -and $said -match 'replaces 2\.0' -and @(Get-ChildItem -LiteralPath $a -Directory -Filter 'previous-*').Count -eq 1) 'a setup that was stopped: the next one begins from the version before'
    Keep; Check (-not @(Get-ChildItem -LiteralPath $a -Directory -Filter 'previous-*') -and (Test-Path -LiteralPath "$a\previous\photo.txt")) 'built: the version before goes, and nothing else'
    # the whole way with a build that fails, then one that works (Install.cmd stood in for)
    $real = [IO.File]::ReadAllText("$zip\Install.cmd"); Put "$a\version.txt" '2.0.0'; Put "$a\core\Engine.cs" 'old'; $before = Get-All $a
    if (-not (Get-Process OpenSmash, ssbu -ErrorAction SilentlyContinue)) {
        [IO.File]::WriteAllText("$zip\Install.cmd", "@exit /b 1`r`n"); Make-List; $script:said = (& powershell -NoProfile -ExecutionPolicy Bypass -File "$zip\update.ps1" -Quiet -To $root) -join ' '; $script:code = $LASTEXITCODE
        Check ($code -eq 1 -and $said -match 'taken back' -and (Get-All $a) -ceq $before) 'the new version does not build: the one before is back, every file of it'
        [IO.File]::WriteAllText("$zip\Install.cmd", "@powershell -NoProfile -ExecutionPolicy Bypass -File `"%~dp0update.ps1`" -Keep`r`n"); Make-List; $script:said = (& powershell -NoProfile -ExecutionPolicy Bypass -File "$zip\update.ps1" -Quiet -To $root) -join ' '; $script:code = $LASTEXITCODE
        Check ($code -eq 0 -and -not @(Get-ChildItem -LiteralPath $a -Directory -Filter 'previous-*') -and [IO.File]::ReadAllText("$a\core\Engine.cs").Length -gt 9999) 'it builds: in place, and nothing is left over'
    } else { 'NOT RUN: the two builds (OpenSmash or Smash is open)' }
    [IO.File]::WriteAllText("$zip\Install.cmd", $real); Make-List; Run -To $root; Keep
    Run -To $root; Check ($code -eq 0 -and $said -match 'again') 'the same version again: a repair'
    Put "$a\version.txt" '99.0.0'; $before = Get-All $a; Run -To $root; Check ($code -eq 1 -and $said -match 'older' -and (Get-All $a) -ceq $before) 'an older package does not replace a newer version'
    Put "$a\version.txt" '1.0.0'
    $keep = "$root\new"; Copy-Item -LiteralPath (Split-Path $zip) $keep -Recurse; $script:said = (& powershell -NoProfile -ExecutionPolicy Bypass -File "$keep\friends_addon\update.ps1" -Quiet -NoSetup) -join ' '; $script:code = $LASTEXITCODE
    Check ($code -eq 0 -and (Get-Content -LiteralPath "$a\version.txt") -eq (Get-Content "$src\version.txt")) 'unpacked inside the OpenSmash folder it finds its place by itself'
    $null = & powershell -NoProfile -ExecutionPolicy Bypass -File "$a\update.ps1" -Quiet -NoSetup; Check ($LASTEXITCODE -eq 10) 'run in its place it copies nothing'
    # back to the version before, on a folder of its own: two small packages, and a friends.ps1 that says what the test wants
    $env:OPENSMASH_FRIENDS_DIR = "$box\data"; $r2 = "$box\Second"; $b = "$r2\friends_addon"; Put "$r2\OpenSmash.exe" 'x'; Put "$r2\tools\install_opensmash.ps1" ''
    function Setup($from) { $script:said = (& powershell -NoProfile -ExecutionPolicy Bypass -File "$from\update.ps1" -Quiet @args) -join ' | '; $script:code = $LASTEXITCODE }
    function Result { foreach ($f in Get-ChildItem -LiteralPath $b, "$box\data" -Recurse -File -Filter '*result.txt' -ErrorAction SilentlyContinue) { ([IO.File]::ReadAllText($f.FullName) -split '\r?\n')[0]; Remove-Item -LiteralPath $f.FullName } }
    function Pending { @(Get-ChildItem -LiteralPath $b -Directory -Filter 'previous-*').Count }
    foreach ($v in '3.0.0', '3.1.0') {
        $p = "$box\pack $v\friends_addon"; Put "$p\version.txt" $v; Put "$p\core\Both.cs" $v; Put "$p\$(if ($v -eq '3.0.0') { 'core\Old.cs' } else { 'core\New.cs' })" $v
        Put "$p\friends.ps1" "if (`$env:OSF_TEST) { 'no companion: a test'; exit 3 }; 'ready'; exit 0"; [IO.File]::Copy("$src\update.ps1", "$p\update.ps1"); $null = & powershell -NoProfile -ExecutionPolicy Bypass -File "$p\update.ps1" -List
    }
    $p0 = "$box\pack 3.0.0\friends_addon"; $p1 = "$box\pack 3.1.0\friends_addon"
    Setup $p0 -NoSetup -To $r2; $env:OSF_SETUP = $b; Setup $b -Keep; $env:OSF_SETUP = $null; $first = Get-All $b
    Setup $p1 -NoSetup -To $r2; Put "$b\app\built.txt" 'new'; Put "$b\state.json" '{}'
    Setup $b -Keep; Check ($code -eq 3 -and (Pending) -eq 1) 'a setup in its place does not end the one of another window'
    Setup $b -Recover; $res = Result; Check ($code -eq 0 -and $res -match '^again\|' -and (Get-All $b) -ceq $first) 'no companion and no state before: what the new version made of them goes too'
    Put "$b\app\half.dll" 'h'; $half = Get-All $b; Setup $p1 -NoSetup -To $r2; Put "$b\app\built.txt" 'new'; Setup $b -Recover; $null = Result; Check ($code -eq 0 -and (Get-All $b) -ceq $half) 'a damaged companion before: it is as it was'; Remove-Item -LiteralPath "$b\app" -Recurse
    function Go-New { Setup $p1 -NoSetup -To $r2; Put "$b\app\built.txt" 'new'; Put "$b\state.json" '{}'; $env:OSF_SETUP = $b; Setup $b -Keep; $env:OSF_SETUP = $null }
    Go-New; Put "$b\core\Old.cs" 'the player made it again'
    $held = [IO.File]::Open("$b\version.txt", 'Open', 'Read', 'Read'); Setup $b -Back; $held.Dispose()
    Check ($code -eq 1 -and -not (Result) -and (Pending) -eq 1) 'the way back is stopped half way: the next start can finish it, and nothing is called done'
    Setup $b -Recover; $res = Result; $own = @(Get-ChildItem -LiteralPath "$b\yours" -Recurse -File)
    Check ($own.Count -eq 1 -and $own[0].Name -eq 'Old.cs' -and [IO.File]::ReadAllText($own[0].FullName) -eq 'the player made it again') 'a file that the new version no longer had and the player made again is kept for them'
    Remove-Item -LiteralPath "$b\yours" -Recurse; Check ($code -eq 0 -and $res -eq 'back|3.1.0|' -and (Pending) -eq 0 -and (Get-All $b) -ceq $first) "finished: every file of the version before, and it is told as the way back: $res"
    Go-New; $env:OSF_TEST = '1'; Setup $b -Back; $env:OSF_TEST = $null; $res = Result; Check ($code -eq 1 -and $res -eq 'back|3.1.0|no companion: a test' -and (Get-All $b) -ceq $first) "back, but it does not build: the result says so: $res"
    Go-New; Setup $b -Back; $res = Result; Check ($code -eq 0 -and $res -eq 'back|3.1.0|' -and (Get-All $b) -ceq $first) 'back, and it builds'
    # in its place: the lock, and a file that is missing
    $m = New-Object Threading.Mutex($true, ('Local\OpenSmashFriendsUpdate' + ($b -replace '\W', '_'))); Setup $b -NoSetup; $was = $code; $m.ReleaseMutex(); $m.Dispose()
    Setup $b -NoSetup; Check ($was -eq 3 -and $code -eq 10) 'in its place it waits for another setup'
    Put "$b\core\Both.cs" 'changed by the player'; Setup $b -NoSetup; $was = $code; Remove-Item -LiteralPath "$b\core\Both.cs"; Setup $b -NoSetup; Check ($was -eq 10 -and $code -eq 1 -and $said -match 'core\\Both\.cs is missing') 'in its place: a changed file is the player''s, a missing one is said'
    # an open launcher: only this folder's own counts
    if (-not (Get-Process OpenSmash, ssbu -ErrorAction SilentlyContinue)) {
        $exe = Join-Path ([IO.Path]::GetTempPath()) "osf sleeps $PID.exe"; Add-Type -OutputAssembly $exe -OutputType WindowsApplication -TypeDefinition 'static class L { static void Main() { System.Threading.Thread.Sleep(60000); } }'
        [void][IO.Directory]::CreateDirectory("$r2\Inner\tools"); [IO.File]::WriteAllText("$r2\Inner\tools\install_opensmash.ps1", '')
        foreach ($d in "$box\Other", "$r2\Inner", "$r2\OpenSmash.Launcher\bin\Release") {
            [void][IO.Directory]::CreateDirectory($d); [IO.File]::Copy($exe, "$d\OpenSmash.exe"); $l = [Diagnostics.Process]::Start("$d\OpenSmash.exe"); Start-Sleep -Milliseconds 500
            Setup $b -Close; $open = -not $l.HasExited; if ($open) { $l.Kill(); $l.WaitForExit() }
            if ($d -notmatch 'Launcher') { Check ($code -eq 0 -and $open) "the launcher of another OpenSmash folder stays open, and is not in the way: $(Split-Path $d -Leaf)" } else { Check ($code -eq 1 -and $said -match 'still open') 'the launcher of this folder is' }
        }
        Remove-Item -LiteralPath $exe -Force
    } else { 'NOT RUN: the launchers of two folders (OpenSmash or Smash is open)' }
    # the desktop shortcut, on a made-up desktop (in a folder without brackets)
    $p3 = Join-Path ([IO.Path]::GetTempPath()) "friends desk $PID"; $desk = "$p3\desktop"; $c = "$p3\Third\friends_addon"; [void][IO.Directory]::CreateDirectory($desk); $env:OPENSMASH_FRIENDS_DESKTOP = $desk; $shell = New-Object -ComObject WScript.Shell
    try {
        Put "$p3\Third\OpenSmash.exe" 'x'; Put "$p3\Third\tools\install_opensmash.ps1" ''; Put "$c\steam.ps1" 'exit 0'; Put "$p3\first\friends.ps1" 'x'; [IO.File]::Copy("$src\update.ps1", "$c\update.ps1")
        [IO.File]::WriteAllText("$c\restore.ps1", (([IO.File]::ReadAllText("$src\restore.ps1") -split "`r?`n" | Where-Object { $_ -notmatch 'AppUserModelId' }) -join "`r`n"))
        $l = $shell.CreateShortcut("$desk\OpenSmash Friends.lnk"); $l.TargetPath = "$env:SystemRoot\System32\conhost.exe"; $l.Arguments = "-File `"$p3\first\friends.ps1`" mine"; $l.Save(); [IO.File]::Delete("$p3\first\friends.ps1"); $was1 = (Get-FileHash "$desk\OpenSmash Friends.lnk").Hash
        Setup $c -Shortcut; $c1 = $code; Setup $c -Shortcut; $l = $shell.CreateShortcut("$desk\OpenSmash Friends 2.lnk")
        Check ($c1 -eq 0 -and $code -eq 0 -and @(Get-ChildItem $desk).Count -eq 2 -and $l.Arguments -match [regex]::Escape("`"$c\friends.ps1`"") -and (Get-FileHash "$desk\OpenSmash Friends.lnk").Hash -eq $was1) 'the shortcut of another folder stays, also of one that is not there now; this one''s gets a number, once'
        $l = $shell.CreateShortcut("$desk\OpenSmash Friends Logs.lnk"); $l.TargetPath = "$c\friends.log"; $l.Save(); $l = $shell.CreateShortcut("$desk\OpenSmash Friends 3.lnk"); $l.TargetPath = "$env:SystemRoot\notepad.exe"; $l.Arguments = "`"$c\friends.log`""; $l.Save()
        if (-not (Get-Process OpenSmash, ssbu -ErrorAction SilentlyContinue)) {
            $m = New-Object Threading.Mutex($true, ('Local\OpenSmashFriendsUpdate' + ($c -replace '\W', '_'))); $null = & powershell -NoProfile -ExecutionPolicy Bypass -File "$c\restore.ps1"; $c1 = $LASTEXITCODE; $m.ReleaseMutex(); $m.Dispose(); $n = @(Get-ChildItem $desk).Count
            $script:said = (& powershell -NoProfile -ExecutionPolicy Bypass -File "$c\restore.ps1") -join ' | '; $script:code = $LASTEXITCODE
            Check ($c1 -eq 3 -and $n -eq 4 -and $code -eq 0 -and @(Get-ChildItem $desk).Count -eq 3 -and (Test-Path "$desk\OpenSmash Friends Logs.lnk") -and (Test-Path "$desk\OpenSmash Friends 3.lnk") -and -not (Test-Path "$desk\OpenSmash Friends 2.lnk") -and (Get-FileHash "$desk\OpenSmash Friends.lnk").Hash -eq $was1) 'Restore waits for a setup, then takes only its own shortcut away: the player''s into its folder stay'
        } else { 'NOT RUN: Restore and the shortcut (OpenSmash or Smash is open)' }
    }
    finally { $env:OPENSMASH_FRIENDS_DESKTOP = $null; Remove-Item -LiteralPath $p3 -Recurse -Force -ErrorAction SilentlyContinue }
    # set up in its place: the lock is held until its Install.cmd ends
    Put "$b\friends.ps1" "exit 0"; Put "$b\Install.cmd" "@powershell -NoProfile -Command `"`$m = New-Object Threading.Mutex(`$false, ('Local\OpenSmashFriendsUpdate' + ('$b' -replace '\W', '_'))); if (`$m.WaitOne(0)) { exit 5 } else { exit 4 }`"`r`n"; Put "$b\core\Both.cs" 'x'
    Setup $b; Check ($code -eq 4) "set up in its place: nobody else gets in before the end ($code)"
    # the end of Install.cmd, with stand-ins for the scripts and without its shortcut
    $end = "$box\end"; Put "$end\Install.cmd" (($real -split "`r?`n" | Where-Object { $_ -notmatch 'CreateShortcut' }) -join "`r`n"); Put "$end\update.ps1" 'exit 0'; Put "$end\steam.ps1" 'exit 0'
    $ends = foreach ($n in 0, 3) { Put "$end\friends.ps1" "param([switch]`$Check, [switch]`$NoStart); if (`$Check -or `$NoStart) { exit 0 }; exit $n"; $script:said = (cmd /c "`"$end\Install.cmd`" placed <nul") -join ' '; $script:code = $LASTEXITCODE; "$code $($said -match 'Done\.') $($said -match 'could not be opened')" }
    Check (($ends -join ', ') -eq '0 True False, 1 False True') "Install.cmd says Done only when Friends opened: $($ends -join ', ')"
    Remove-Item -LiteralPath "$zip\core" -Recurse; $before = Get-All $a; Run -To $root; Check ($code -eq 1 -and $said -match 'not whole' -and (Get-All $a) -ceq $before) 'half a package changes nothing'
}
finally { Remove-Item -LiteralPath $box -Recurse -Force -ErrorAction SilentlyContinue }
if ($script:bad) { "$script:bad FAILED"; exit 1 } else { 'ALL PASS' }
