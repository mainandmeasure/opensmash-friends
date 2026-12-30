# Puts this version of Friends in the place of the one in your OpenSmash folder, wherever this folder was unpacked, and
# starts its setup there. Install.cmd runs it. files.txt names every file of the package with its SHA-256: only those are
# checked, replaced, or taken away when a later version no longer has them. Everything else in the folder stays. The version
# before is kept in a folder of its own until the new one is built, and put back when that fails.
#   -To      the OpenSmash folder, when it is not found by itself
#   -Close   only close OpenSmash, for the setup
#   -Quiet   no questions and no waiting (tests)
#   -NoSetup only put the files in place: nothing is closed or started (tests)
#   -Auto    from Friends itself, for a package whose signature it has checked: puts it in place, builds it, sees that it starts,
#            and goes back to the version before when any of that fails. No window, no question; result.txt tells Friends
#   -Reopen  with -Auto: OpenSmash may be closed for it, and opens again
#   -Recover a setup that was stopped half way: the version before is put back (friends.ps1 asks for it at each start)
#   -Back    go back to the version before this one, by hand (stopped half way, -Recover finishes it)
#   -Keep    the new version is built: the one before is kept as before-..., for -Back (Install.cmd says so)
#   -Shortcut the desktop shortcut for this folder (Install.cmd); one that starts another folder stays, ours then gets a number
#   -List    writes files.txt for the package in this folder (whoever makes a ZIP of it)
# Exit code: 0 done; 1 not done, nothing was changed; 3 another setup is running; 10 this folder is in its place already.
param([switch]$Wizard, [string]$To, [switch]$Close, [switch]$Quiet, [switch]$NoSetup, [switch]$Keep, [switch]$List, [switch]$Auto, [switch]$Reopen, [switch]$Recover, [switch]$Back, [switch]$Shortcut, $Panel, [switch]$MissingTab)
$ErrorActionPreference = 'Stop'
$env:PSModulePath = "$env:ProgramFiles\WindowsPowerShell\Modules;$env:SystemRoot\system32\WindowsPowerShell\v1.0\Modules"
$here = $PSScriptRoot
if ($Auto) { $Quiet = $true }
if ($Panel) { $script:SetupSession = $Panel }
$data = if ($env:OPENSMASH_FRIENDS_DIR) { $env:OPENSMASH_FRIENDS_DIR } else { Join-Path $env:LOCALAPPDATA 'OpenSmashFriends' }
$sources = 'core', 'ui', 'companion', 'integration', 'patcher', 'route', 'tests'   # (all in them is the package's)
$bins = '\\(bin|obj|__pycache__)(\\|$)|^tests\\fixtures\\'
# The local Dire, Dire Docks track is not a redistributable asset.
$localOnlyAssets = @('ui\Assets\bgm_dire_dire_docks.mp3')

# the add-on's folder for something inside an OpenSmash folder, or '' (the add-on can also be beside its downloads folder)
function Get-Addon([string]$path) {
    for ($p = $path; $p; $p = [IO.Path]::GetDirectoryName($p)) {
        if ((Test-Path -LiteralPath "$p\OpenSmash.exe") -and (Test-Path -LiteralPath "$p\tools\install_opensmash.ps1")) { return "$p\friends_addon" }
        if ((Test-Path -LiteralPath "$p\friends.ps1") -and (Test-Path -LiteralPath "$([IO.Path]::GetDirectoryName($p))\downloads\OpenSmash\OpenSmash.exe") -and -not (Test-Path -LiteralPath "$([IO.Path]::GetDirectoryName($p))\OpenSmash.exe")) { return $p }
    }
    ''
}

function Find-OpenSmashOnPc {
    # 1. Check Steam shortcuts.vdf (if user already added OpenSmash to Steam)
    try {
        $steam = (Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue).SteamPath
        if ($steam -and (Test-Path -LiteralPath "$steam\userdata")) {
            foreach ($vdf in Get-ChildItem -LiteralPath "$steam\userdata" -Filter 'shortcuts.vdf' -Recurse -Depth 3 -ErrorAction SilentlyContinue) {
                $raw = [IO.File]::ReadAllText($vdf.FullName, [Text.Encoding]::UTF8)
                foreach ($m in [regex]::Matches($raw, '(?i)[A-Z]:\\[^"\x00-\x1f]{1,220}OpenSmash\.exe')) {
                    if ((Test-Path -LiteralPath $m.Value -PathType Leaf) -and (Get-Addon $m.Value)) { return $m.Value }
                }
            }
        }
    } catch { }
    # 2. Scan common user folders and all ready fixed drives (bounded depth <= 3)
    $roots = [System.Collections.Generic.List[string]]::new()
    foreach ($u in @(
        (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'LuminaPlay'),
        (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'OpenSmash'),
        (Join-Path ([Environment]::GetFolderPath('UserProfile')) 'Downloads'),
        ([Environment]::GetFolderPath('Desktop')),
        ([Environment]::GetFolderPath('MyDocuments'))
    )) { if ($u -and (Test-Path -LiteralPath $u)) { $roots.Add($u) } }
    foreach ($d in [IO.DriveInfo]::GetDrives() | Where-Object { $_.DriveType -eq 'Fixed' -and $_.IsReady }) {
        foreach ($rel in @('Games', 'Games\PC Recompilations', 'PC Recompilations', 'Emulators', 'Recomp', 'OpenSmash', 'LuminaPlay', 'SteamLibrary')) {
            $cand = Join-Path $d.Name $rel
            if (Test-Path -LiteralPath $cand) { $roots.Add($cand) }
        }
        try {
            foreach ($top in [IO.Directory]::GetDirectories($d.Name)) {
                $tn = [IO.Path]::GetFileName($top)
                if ($tn -match '(?i)opensmash|smash|lumina|recomp|games') { $roots.Add($top) }
            }
        } catch { }
    }
    $seen = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $q = [System.Collections.Generic.Queue[object]]::new()
    foreach ($r in $roots) { if ($seen.Add($r)) { $q.Enqueue(@($r, 0)) } }
    while ($q.Count -gt 0) {
        $item = $q.Dequeue()
        $dir = [string]$item[0]; $depth = [int]$item[1]
        $exe = Join-Path $dir 'OpenSmash.exe'
        if ((Test-Path -LiteralPath $exe) -and (Test-Path -LiteralPath (Join-Path $dir 'tools\install_opensmash.ps1'))) { return $exe }
        if ($depth -ge 3) { continue }
        try {
            foreach ($sub in [IO.Directory]::GetDirectories($dir)) {
                $bn = [IO.Path]::GetFileName($sub)
                if ($bn -match '^\.|^(Windows|ProgramData|\$Recycle\.Bin|node_modules|work|backups|AppData|System Volume Information)$') { continue }
                if ($seen.Add($sub)) { $q.Enqueue(@($sub, $depth + 1)) }
            }
        } catch { }
    }
    ''
}

function Find-Addon {
    if ($Wizard) {
        if (!$To -or !(Test-Path -LiteralPath $To -PathType Container)) { throw 'Select an installation folder.' }
        return Join-Path ([IO.Path]::GetFullPath($To)) 'friends_addon'
    }
    if ($To) { return Get-Addon ([IO.Path]::GetFullPath($To)) }
    $places = @($here)   # (in its place already, or unpacked somewhere in the OpenSmash folder)
    foreach ($p in Get-Process OpenSmash.Friends, OpenSmash -ErrorAction SilentlyContinue) { try { $places += $p.Path } catch { } }
    $shortcut = Join-Path ([Environment]::GetFolderPath('Desktop')) 'OpenSmash Friends.lnk'
    if (Test-Path -LiteralPath $shortcut) { $l = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut); if ($l.Arguments -match '"([^"]+\\friends\.ps1)"') { $places += $Matches[1] } }
    $official = Join-Path ([Environment]::GetFolderPath('Desktop')) 'OpenSmash.lnk'
    if (Test-Path -LiteralPath $official) { $places += (New-Object -ComObject WScript.Shell).CreateShortcut($official).TargetPath }
    foreach ($p in $places | Where-Object { $_ }) { $a = Get-Addon $p; if ($a) { return $a } }
    # Automatic multi-drive & Steam scan before ever asking the user to pick manually
    if ($env:OPENSMASH_FRIENDS_NO_SCAN -ne '1' -and !$Quiet) {
        $scanFound = Find-OpenSmashOnPc
        if ($scanFound) { $a = Get-Addon $scanFound; if ($a) { return $a } }
    }
    if ($Quiet) { return '' }
    if ($Panel) {
        $file = Select-SetupFile -Title 'Choose OpenSmash.exe' -Filter 'OpenSmash|OpenSmash.exe'
        if ($file) { return Get-Addon $file }
        return ''
    }
    'Where is OpenSmash? Pick its OpenSmash.exe in the window that opens.' | Out-Host
    Add-Type -AssemblyName System.Windows.Forms
    $pick = New-Object Windows.Forms.OpenFileDialog -Property @{ Title = 'Pick OpenSmash.exe in your OpenSmash folder'; Filter = 'OpenSmash|OpenSmash.exe' }
    if ($pick.ShowDialog() -ne 'OK') { return '' }
    Get-Addon $pick.FileName
}

# The launchers of this OpenSmash folder: one of another folder is no concern of this setup. (One that does not say where it is counts.)
function Get-Launchers($root) {
    $in = $root.TrimEnd('\')
    @(Get-Process OpenSmash -ErrorAction SilentlyContinue | Where-Object {
        if (-not $_.Path) { return $true }
        if (-not $_.Path.StartsWith("$in\", 'OrdinalIgnoreCase')) { return $false }
        for ($p = [IO.Path]::GetDirectoryName($_.Path); $p.Length -gt $in.Length; $p = [IO.Path]::GetDirectoryName($p)) { if ((Test-Path -LiteralPath "$p\OpenSmash.exe") -and (Test-Path -LiteralPath "$p\tools\install_opensmash.ps1")) { return $false } }   # (another OpenSmash that lies inside this one)
        $true
    })
}

function Test-WizardBusy($folder) {
    [bool](Get-Process OpenSmash.Friends -ErrorAction SilentlyContinue | Where-Object {
        !$_.Path -or $_.Path.StartsWith("$folder\app\", 'OrdinalIgnoreCase')
    })
}
function Test-Game { [bool](Get-Process ssbu, mkw, mtf-recomp -ErrorAction SilentlyContinue) }
# Once replacement has begun, finish it after play, even on the way back.
function Wait-Game { while (Test-Game) { Start-Sleep 1 } }

# A match is never closed: this waits for its end.
function Close-Launcher($root) {
    $said = ''
    $asked = $false
    for ($i = 0; ; $i++) {
        if ($Panel -and (Test-SetupClosed)) { return $false }
        $launchers = @(Get-Launchers $root)
        $why = ''
        if (Test-Game) { $why = 'A game is running: this goes on by itself when you have closed the game.' }
        elseif (-not $launchers) { return $true }
        else {
            $busy = @($launchers | ForEach-Object { Get-CimInstance Win32_Process -Filter "ParentProcessId=$($_.Id)" } | Where-Object Name -NotIn 'msedgewebview2.exe', 'OpenSmash.Friends.exe', 'conhost.exe')
            if ($busy) { $why = 'OpenSmash is busy (an update or a build): this goes on by itself when that is done.' }
            else {
                if ($Panel -and !$asked) {
                    if ((Ask-Setup -Question 'Close the OpenSmash launcher to set up Friends?' -Buttons @('CLOSE LAUNCHER','CANCEL')) -ne 0) { return $false }
                    $asked = $true
                    continue
                }
                if ($i -lt 3) {
                    foreach ($l in $launchers) {
                        if (Test-Game) { return $false }
                        [void]$l.CloseMainWindow(); [void]$l.WaitForExit(8000)
                        if ($Auto -and $Reopen) { Wait-Game }   # keep the reopen request if play began during close
                    }
                    if (-not (Get-Launchers $root)) { continue }
                }
                $why = 'OpenSmash is still open: close it, and this goes on by itself.'
            }
        }
        if ($Quiet) { $why | Out-Host; return $false }
        if ($why -ne $said) { if ($Panel) { Set-SetupText 'Waiting for OpenSmash' $why } else { $why | Out-Host }; $said = $why }
        Start-Sleep 2
    }
}

# (for -List: name -> file; the folders' own build leftovers do not count)
function Find-Files($folder) {
    $all = @{}
    foreach ($f in Get-ChildItem -LiteralPath $folder -File) { if ($f.Extension -in '.ps1', '.cmd', '.md', '.py' -or $f.Name -in 'version.txt', 'versions.json', 'update_source.json') { $all[$f.Name] = $f.FullName } }
    foreach ($d in $sources) { if (Test-Path -LiteralPath "$folder\$d") { foreach ($f in Get-ChildItem -LiteralPath "$folder\$d" -Recurse -File) { $name = $f.FullName.Substring($folder.TrimEnd('\').Length + 1); if ($name -notmatch $bins -and $name -notin $localOnlyAssets) { $all[$name] = $f.FullName } } } }
    if (Test-Path -LiteralPath "$folder\steam") { foreach ($f in Get-ChildItem -LiteralPath "$folder\steam" -File) { if ($f.Extension -in '.cs', '.png', '.ico', '.jpg', '.md') { $all["steam\$($f.Name)"] = $f.FullName } } }
    $all
}
# (beside it first, on the disk and compared, then one rename: with a power cut there is the old file or the new one, whole)
function Copy-Whole($from, $to) {
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($to))
    $part = "$to.osfnew"
    try {
        $r = [IO.File]::OpenRead($from)
        try { $w = New-Object IO.FileStream($part, [IO.FileMode]::Create); try { $r.CopyTo($w); $w.Flush($true) } finally { $w.Dispose() } } finally { $r.Dispose() }
        if ((Get-FileHash -LiteralPath $from).Hash -ne (Get-FileHash -LiteralPath $part).Hash) { throw "the copy of $to is not whole" }
        if (Test-Path -LiteralPath $to) { [IO.File]::Replace($part, $to, [NullString]::Value) } else { [IO.File]::Move($part, $to) }
    }
    finally { if (Test-Path -LiteralPath $part) { Remove-Item -LiteralPath $part -Force } }
}

# files.txt of a folder: name -> SHA-256; nothing when there is none (before 3.0) or it is damaged
function Get-List($folder, $file = 'files.txt') {
    $all = @{}
    $f = Join-Path $folder $file
    if (Test-Path -LiteralPath $f) { foreach ($l in [IO.File]::ReadAllLines($f)) { if (-not $l) { continue }; if ($l -notmatch '^([0-9A-F]{64})  ([^:*?"<>|]+)$' -or $Matches[2] -match '(^|\\)\.\.?(\\|$)|^\\') { return @{} }; $all[$Matches[2]] = $Matches[1] } }
    $all
}
function Get-Safe($folder) { if (Test-Path -LiteralPath $folder) { Get-ChildItem -LiteralPath $folder -Directory | Where-Object { $_.Name -match '^previous-[0-9a-f]{8}$' -and (Test-Path -LiteralPath "$($_.FullName)\undo.txt") } } }

function Get-Stamp($folder) { if (Test-Path -LiteralPath "$folder\built.txt") { Get-Content -LiteralPath "$folder\built.txt" -TotalCount 1 } else { '' } }
function Get-Root($addon) { $up = [IO.Path]::GetDirectoryName($addon); if (Test-Path -LiteralPath "$up\tools\install_opensmash.ps1") { $up } else { "$up\downloads\OpenSmash" } }

# Launches a process with CREATE_NO_WINDOW via .NET ProcessStartInfo (avoids Windows Terminal flash on Win11).
function Start-HiddenProcess([string]$FilePath, [string]$Arguments) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $FilePath
    $psi.Arguments = $Arguments
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    [System.Diagnostics.Process]::Start($psi)
}

# The companion that runs out of this folder ends: when asked, and one that hangs too.
function Close-Friends($folder) {
    if (Test-Path -LiteralPath "$folder\app\OpenSmash.Friends.dll") { try { Wait-Game; $q = Start-HiddenProcess 'dotnet' "`"$folder\app\OpenSmash.Friends.dll`" --quit --root `"$(Get-Root $folder)`""; try { if ($q -and -not $q.WaitForExit(25000)) { $q.Kill() } } finally { if ($q) { $q.Dispose() } } } catch { } }
    foreach ($p in Get-Process OpenSmash.Friends -ErrorAction SilentlyContinue) { if ($p.Path -and $p.Path.StartsWith("$folder\app\", 'OrdinalIgnoreCase')) { Wait-Game; $p.Kill(); [void]$p.WaitForExit(5000) } }   # (one that hangs)
}

# The built companion of the version before, when another one is there now. The one that runs is closed for it.
function Restore-App($folder, $safe) {
    $none = @(if (Test-Path -LiteralPath "$safe\none.txt") { [IO.File]::ReadAllLines("$safe\none.txt") })   # (what was not there before that setup)
    if (Test-Path -LiteralPath "$safe\state.json") { Copy-Whole "$safe\state.json" "$folder\state.json" }
    elseif ($none -contains 'state.json' -and (Test-Path -LiteralPath "$folder\state.json")) { Remove-Item -LiteralPath "$folder\state.json" -Force }
    $is = Test-Path -LiteralPath "$folder\app"
    if ($none -contains 'app') { if (-not $is) { return } }
    elseif (-not (Test-Path -LiteralPath "$safe\app") -or (!$Wizard -and $is -and (Get-Stamp "$safe\app") -eq (Get-Stamp "$folder\app"))) { return }
    if (!$Auto -and (Test-Game)) { throw 'a game runs: it is put back at the next start' }
    if ($Wizard) {
        if (Test-WizardBusy $folder) { throw 'Close the launcher before restoring the previous files.' }
    } else { Close-Friends $folder }
    if ($none -contains 'app') { Remove-Item -LiteralPath "$folder\app" -Recurse -Force; return }
    if (Test-Path -LiteralPath "$folder\app.back") { Remove-Item -LiteralPath "$folder\app.back" -Recurse -Force }
    foreach ($f in Get-ChildItem -LiteralPath "$safe\app" -Recurse -File) { Copy-Whole $f.FullName ("$folder\app.back" + $f.FullName.Substring("$safe\app".Length)) }
    if (Test-Path -LiteralPath "$folder\app") { Remove-Item -LiteralPath "$folder\app" -Recurse -Force }
    Rename-Item -LiteralPath "$folder\app.back" 'app'
}

# The version before, put back out of its folder. undo.txt: + a file that was new, = one that is kept there.
function Undo($folder, $safe) {
    $lost = $false
    # (what the player changed after that setup is neither the new version's nor the old one's: it is kept for them)
    $new = Get-List $safe 'new.txt'; $yours = "$folder\yours\$(Get-Version $folder)-$([IO.Path]::GetFileName($safe) -replace '^.*-')-back"
    foreach ($l in [IO.File]::ReadAllLines("$safe\undo.txt")) {
        $name = $l.Substring(1); $to = "$folder\$name"
        try {
            if ($new.Count -and $name -ne 'files.txt' -and (Test-Path -LiteralPath $to)) {   # (one that the new version no longer had is in no list of it: there again, it is the player's)
                $is = (Get-FileHash -LiteralPath $to).Hash
                if ($is -ne $new[$name] -and -not ($l[0] -eq '=' -and $is -eq (Get-FileHash -LiteralPath "$safe\$name").Hash)) { Copy-Whole $to "$yours\$name"; "Your own $name is in $yours." | Out-Host }
            }
            if ($l[0] -eq '+') { if (Test-Path -LiteralPath $to) { Remove-Item -LiteralPath $to -Force } }
            elseif (-not (Test-Path -LiteralPath $to) -or (Get-FileHash -LiteralPath $to).Hash -ne (Get-FileHash -LiteralPath "$safe\$name").Hash) { Copy-Whole "$safe\$name" $to }
        } catch { $lost = $true }
    }
    if (-not $lost) { try { Restore-App $folder $safe } catch { "The companion: $_" | Out-Host; $lost = $true } }
    if ($lost) { "Not all of the version before could be put back: it is whole in $safe. Run Install.cmd again." | Out-Host; return $false }
    Remove-Item -LiteralPath "$safe\undo.txt" -Force -ErrorAction SilentlyContinue   # (first: half of this folder is nothing to go back to)
    Remove-Item -LiteralPath $safe -Recurse -Force -ErrorAction SilentlyContinue
    'The version before is in place as it was.' | Out-Host
    $true
}

if ($List) {
    $all = Find-Files $here
    [IO.File]::WriteAllLines("$here\files.txt", [string[]]($all.Keys | Sort-Object | ForEach-Object { "$((Get-FileHash -LiteralPath $all[$_]).Hash)  $_" }))
    "$($all.Count) files"; exit 0
}
# The new version works: the one before becomes before-..., the only one kept. What the player had changed in the package's files,
# or had in the place of a new one, goes to a folder of its own in yours. Before 3.0 there was no list of the package's files, so
# there all that was replaced goes there.
function Keep-Before($folder) {
    foreach ($d in Get-Safe $folder) {
        $s = $d.FullName; $lines = @([IO.File]::ReadAllLines("$s\undo.txt"))
        if (-not ($lines -match '^=')) { Remove-Item -LiteralPath $s -Recurse -Force -ErrorAction SilentlyContinue; continue }   # (nothing was replaced: the first setup, or the same again)
        $was = Get-List $s 'was.txt'
        $yours = "$folder\yours\$(Get-Version $(if (Test-Path -LiteralPath "$s\version.txt") { $s } else { $folder }))-$($d.Name.Substring(9))"; $n = 0
        foreach ($l in $lines) { $name = $l.Substring(1); if ($l[0] -eq '=' -and $name -ne 'files.txt' -and $was[$name] -ne (Get-FileHash -LiteralPath "$s\$name").Hash) { Copy-Whole "$s\$name" "$yours\$name"; $n++; if ($was.Count) { "Your own $name is in $yours." | Out-Host } } }
        if ($n -and -not $was.Count) { "The $n files that were replaced are in $yours`: the version before had no list that tells yours from its own." | Out-Host }
        foreach ($o in Get-ChildItem -LiteralPath $folder -Directory | Where-Object { $_.Name -match '^before-[0-9a-f]{8}$' -and (Test-Path -LiteralPath "$($_.FullName)\undo.txt") }) { Remove-Item -LiteralPath $o.FullName -Recurse -Force -ErrorAction SilentlyContinue }
        Rename-Item -LiteralPath $s ('before-' + $d.Name.Substring(9))
    }
}
function Get-Version($folder) { $f = Join-Path $folder 'version.txt'; if (Test-Path -LiteralPath $f) { [version](Get-Content -LiteralPath $f -TotalCount 1).Trim() } else { [version]'0.0' } }   # (before 3.0: none)
function Tell($what, $version, $why) { if ($Auto -or $Back -or $Recover) { try { [void][IO.Directory]::CreateDirectory("$data\update"); [IO.File]::WriteAllText("$data\update\result.txt", "$what|$version|$("$why" -replace '\s+', ' ')`r`n$place`r`n") } catch { } } }
# friends.ps1 of the version in place, as a part of this setup: what it said and its exit code. Each of its steps has its own limit;
# this is for one that hangs all the same.
function Build-Placed($folder) {
    $out = [IO.Path]::GetTempFileName(); $env:OSF_SETUP = $folder
    try {
        $p = Start-Process powershell.exe "-NoProfile -ExecutionPolicy Bypass -File `"$folder\friends.ps1`" -NoStart" -NoNewWindow -PassThru -RedirectStandardOutput $out -RedirectStandardError "$out.err"
        $null = $p.Handle
        if (-not $p.WaitForExit(2700000)) { & taskkill.exe /T /F /PID $p.Id 2>&1 | Out-Null; [void]$p.WaitForExit(10000); return @{ Code = 9; Said = @('the build did not finish: it took too long') } }
        $p.WaitForExit()
        @{ Code = $p.ExitCode; Said = @(Get-Content -LiteralPath $out, "$out.err" | Where-Object { $_ }) }
    }
    finally { $env:OSF_SETUP = $null; Remove-Item -LiteralPath $out, "$out.err" -Force -ErrorAction SilentlyContinue }
}
function Enter($name, $ms) { $m = New-Object Threading.Mutex($false, ("Local\$name" + ($place -replace '\W', '_'))); try { $ok = $m.WaitOne($ms) } catch [Threading.AbandonedMutexException] { $ok = $true }; if ($ok) { $m } }

function Test-Startup($place, $root, $mark) {
    $why = ''; $started = $null
    try {
        Remove-Item -LiteralPath $mark -Force -ErrorAction SilentlyContinue
        Close-Friends $place   # (it still runs when the new version has the same companion: an update of a script or a text)
        $started = $null
        try { $started = Start-Process "$place\app\OpenSmash.Friends.exe" "--root `"$root`" --addon `"$place`"" -PassThru } catch { $why = "it did not start: $_" }
        $ok = $false
        for ($i = 0; $started -and $i -lt 90 -and -not $ok; $i++) {
            Start-Sleep -Milliseconds 500
            if ((Test-Path -LiteralPath $mark) -and (Get-Content -LiteralPath $mark -TotalCount 1 -ErrorAction SilentlyContinue) -eq (Get-Stamp "$place\app")) { Start-Sleep 3; $ok = -not $started.HasExited; break }
            if ($started.HasExited) { break }
        }
        if (-not $why -and -not $ok) { $why = 'it was built, but did not start' }
    } catch { $why = "it did not start: $_" }
    if ($why -and $started -and -not $started.HasExited) { try { Wait-Game; $started.Kill(); [void]$started.WaitForExit(5000) } catch { } }
    $why
}

function Test-HadTab($folder) {
    try { $s = [IO.File]::ReadAllText("$folder\state.json") | ConvertFrom-Json; $s.key -and !$s.failedKey }
    catch { $false }
}

function Test-HadRoute($folder) {
    try {
        $f = "$folder\app\built.txt"
        if (-not (Test-Path -LiteralPath $f)) { return $false }
        $lines = [IO.File]::ReadAllLines($f)
        ($lines -match ' route\\osf_route\.dll$') -and ($lines -match ' route\\osf_menu\.dll$') -and ($lines -match ' route\\osf_lobby\.dll$') -and ($lines -match ' route\\menu\.lua$')
    }
    catch { $false }
}

if ($Keep) {
    # (the setup that put a version aside holds the lock and says so. Any other has put nothing aside: what lies there is not its own)
    if ($env:OSF_SETUP -and $env:OSF_SETUP.TrimEnd('\') -eq $here.TrimEnd('\')) {
        if ($MissingTab -and (Get-Safe $here | Where-Object { Test-HadTab $_.FullName })) { exit 1 }
        if ($Panel -and (Get-Safe $here | Where-Object { Test-Path -LiteralPath "$($_.FullName)\app" })) {
            $mark = "$data\started.txt"
            if (Test-Startup $here (Get-Root $here) $mark) { exit 1 }
            Remove-Item -LiteralPath $mark -Force -ErrorAction SilentlyContinue
        }
        if ($Panel -and (Test-SetupClosed)) { exit 1 }
        Keep-Before $here
    }
    elseif (Get-Safe $here) { 'Another setup is at work in this folder, or was stopped half way: run Install.cmd again when it is done.'; exit 3 }
    exit 0
}
if ($Shortcut) {
    $desktop = if ($env:OPENSMASH_FRIENDS_DESKTOP) { $env:OPENSMASH_FRIENDS_DESKTOP } else { [Environment]::GetFolderPath('Desktop') }
    $start = if ($env:OPENSMASH_FRIENDS_DESKTOP) { "$desktop\Start" } else { [Environment]::GetFolderPath('Programs') }
    $shell = New-Object -ComObject WScript.Shell; $bad = 0
    foreach ($desktop in $desktop, $start) {   # (the desktop and the Start menu: with or without Steam it is always found)
    if (-not $desktop -or -not (Test-Path -LiteralPath $desktop)) { if ($desktop -ne $start) { $bad = 1 }; continue }
    $free = ''; $there = $false
    foreach ($n in @('') + @(2..99 | ForEach-Object { " $_" })) {
        $file = Join-Path $desktop "OpenSmash Friends$n.lnk"
        if (-not (Test-Path -LiteralPath $file)) { $free = $file; break }
        $starts = if ($shell.CreateShortcut($file).Arguments -match '"([^"]+\\friends\.ps1)"') { $Matches[1] }
        if ($starts -eq "$here\friends.ps1") { $there = $true; break }   # (it is there: as the player has it. Any other stays, also one whose folder is not there now: a drive can be unplugged)
    }
    if ($there) { continue }
    if (-not $free) { $bad = 1; continue }
    $s = $shell.CreateShortcut($free); $s.TargetPath = "$env:SystemRoot\System32\conhost.exe"
    $s.Arguments = "--headless powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$here\friends.ps1`""
    $s.IconLocation = "$here\companion\opensmash.ico,0"; $s.Save()
    if ($free -notmatch 'Friends\.lnk$') { "There is another shortcut `"OpenSmash Friends`": this one's is `"$([IO.Path]::GetFileNameWithoutExtension($free))`"." }
    }
    if (Test-Path -LiteralPath "$here\shortcuts.ps1") { . "$here\shortcuts.ps1"; $null = Set-Shortcuts $here (Get-Root $here) }   # (OpenSmash's own icons open Friends' launcher too)
    exit $bad
}
if ($Recover -or $Back) {
    $place = $here
    $part = $Recover -and $env:OSF_SETUP -and $env:OSF_SETUP.TrimEnd('\') -eq $here.TrimEnd('\')
    # (friends.ps1 holds the lock already when it asks)
    if (-not $part) { $whole = Enter 'OpenSmashFriendsUpdate' 0; if (-not $whole) { 'Friends is being set up by another window.'; exit 3 } }
    $env:OSF_SETUP = $null
    if (Test-Game) { 'Close the game first.'; exit 1 }
    if ($Back) {
        if (Get-Launchers (Get-Root $here)) { 'Close OpenSmash first.'; exit 1 }
        # (a setup that was stopped half way is taken back first, unless it is this very way back: that is only finished)
        foreach ($d in Get-Safe $here | Where-Object { -not (Test-Path -LiteralPath "$($_.FullName)\back.txt") }) { if (-not (Undo $here $d.FullName)) { exit 1 } }
        if (-not (Get-Safe $here)) {
            $from = Get-ChildItem -LiteralPath $here -Directory | Where-Object { $_.Name -match '^before-[0-9a-f]{8}$' -and (Test-Path -LiteralPath "$($_.FullName)\undo.txt") } | Select-Object -First 1
            if (-not $from) { 'There is no version before this one here.'; exit 1 }
            # (from here on it is a setup like any other: stopped half way, the next start of Friends finishes it. back.txt: the version that goes)
            try { [IO.File]::WriteAllText("$($from.FullName)\back.txt", "$(Get-Version $here)"); Rename-Item -LiteralPath $from.FullName ($from.Name -replace '^before-', 'previous-') } catch { "It did not work: $_"; 'Nothing was changed.'; exit 1 }
        }
    }
    $dirs = @(Get-Safe $here); $was = Get-Version $here; $goes = ''; $ok = $true
    foreach ($d in $dirs) { if (Test-Path -LiteralPath "$($d.FullName)\back.txt") { $goes = [IO.File]::ReadAllText("$($d.FullName)\back.txt") }; if (-not (Undo $here $d.FullName)) { $ok = $false } }
    if (-not $ok) { exit 1 }
    if ($Back) {   # (its files are back; whether it also works here is another question)
        $b = Build-Placed $here; $b.Said | Out-Host
        Tell 'back' $goes $(if ($b.Code -in 0, 2) { '' } else { "$($b.Said | Select-Object -Last 1)" })   # (with a reason: its files are back, but it was not built)
        if ($b.Code -notin 0, 2) { "The files of the version before are in place, but it could not be built (see the line above): run Install.cmd in $here."; exit 1 }
    }
    elseif ($goes) { Tell 'back' $goes $(if ($part) { 'it is not built yet.' } else { '' }) }   # (friends.ps1 builds it now, and then says how that went)
    elseif ($dirs) { Tell 'again' $was 'the setup was stopped half way' }
    exit 0
}
if ($Close) { if (Close-Launcher (Get-Root $here)) { exit 0 } else { exit 1 } }

$place = Find-Addon
if (-not $place) { 'Your OpenSmash folder was not found, so nothing was changed. Move this friends_addon folder into it (next to OpenSmash.exe), then run Install.cmd there.'; exit 1 }
if ($place.TrimEnd('\') -eq $here.TrimEnd('\')) {
    $all = Enter 'OpenSmashFriendsUpdate' $(if ($Quiet) { 1000 } else { 600000 })
    if (-not $all) { 'Friends is being set up by another window: run this again later. Nothing was changed.'; exit 3 }
    # (after a setup that was stopped half way friends.ps1 first goes back. A file that the player changed is built as it is)
    if (-not (Get-Safe $here) -and (Test-Path -LiteralPath "$here\files.txt")) {
        $package = Get-List $here; $bad = @($package.Keys | Where-Object { -not (Test-Path -LiteralPath "$here\$_") })
        if (-not $package['update.ps1'] -or $bad) { "This folder is not whole$(if ($bad) { ' (' + $bad[0] + ' is missing)' }). Extract the entire ZIP again, then run Install.cmd in the extracted folder. Nothing was changed."; exit 1 }
    }
    if ($NoSetup) { $all.ReleaseMutex(); exit 10 }
    if ($Panel -and !(Close-Launcher (Get-Root $here))) { exit 1 }
    # (the lock is held until the end, like beside a new version. As a part of this setup friends.ps1 does not go back by itself)
    $env:OSF_SETUP = $here
    if (Get-Safe $here) { & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$here\update.ps1" -Recover; if ($LASTEXITCODE -ne 0) { exit 7 } }
    if ($Panel) {
        try {
            $code = Build-Friends $here
            if (!$code) { Finish-Friends $here }
            exit $code
        }
        finally { $env:OSF_SETUP = $null; $all.ReleaseMutex() }
    }
    & "$here\Install.cmd" placed
    exit $LASTEXITCODE
}

$new = Get-Version $here; $old = Get-Version $place
if ($old -gt $new) { "Friends $old is in place, and this is the older $new`: nothing was changed."; exit 1 }

# (nothing is touched before every file of the package was looked at)
$package = Get-List $here
$bad = @($package.Keys | Where-Object { -not (Test-Path -LiteralPath "$here\$_") -or (Get-FileHash -LiteralPath "$here\$_").Hash -ne $package[$_] })
if (-not $package['update.ps1'] -or $bad) { "This package is not whole$(if ($bad) { ' (' + $bad[0] + ')' }). Extract the entire ZIP first, then run Install.cmd in the extracted folder. Nothing was changed."; exit 1 }
$package['files.txt'] = (Get-FileHash -LiteralPath "$here\files.txt").Hash
$fresh = -not (Test-Path -LiteralPath $place)
$all = $null
if ($Auto) {   # (Friends looked at all this a moment ago; it can have changed since)
    $all = Enter 'OpenSmashFriendsUpdate' 1000   # (first: beside a running setup the version in place says nothing)
    if (-not $all) { 'Friends is being set up already. Nothing was changed.'; Tell 'later' $new 'another setup runs'; exit 3 }
    $root = Get-Root $place
    $wait = if ($new -le $old) { 'it is not newer' } elseif (Test-Game) { 'a game runs' }
        elseif (Test-Path -LiteralPath "$root\config\update-game-build.pending") { 'the OpenSmash update is not finished' }
        elseif ((Get-Launchers $root) -and -not $Reopen) { 'OpenSmash is open' }
        elseif ($(if ($env:OPENSMASH_FRIENDS_DISK) { [long]$env:OPENSMASH_FRIENDS_DISK } else { try { (New-Object IO.DriveInfo([IO.Path]::GetPathRoot($place))).AvailableFreeSpace } catch { [long]::MaxValue } }) -lt 500MB) { 'there is not enough free disk space' }
    if ($wait) { $wait; Tell 'later' $new $wait; exit 1 }
}
if ($Wizard -and ((Test-WizardBusy $place) -or (Get-Launchers (Get-Root $place)) -or (Test-Game))) { throw "Close OpenSmash and games first." }
if (-not $Wizard -and -not $NoSetup -and -not (Close-Launcher (Get-Root $place))) { 'Nothing was changed.'; Tell 'later' $new 'OpenSmash was busy or did not close'; exit 1 }

if (-not $all) { $all = Enter 'OpenSmashFriendsUpdate' $(if ($Quiet) { 1000 } else { 600000 }) }   # (held until the end: nobody takes this setup for one that was stopped)
if (-not $all) { 'Friends is being set up by another window: run this again later. Nothing was changed.'; Tell 'later' $new 'another setup runs'; exit 3 }
$mutex = New-Object Threading.Mutex($false, ('Local\OpenSmashFriendsSetup' + ($place -replace '\W', '_')))   # (friends.ps1's: no build of half a version)
try { $got = $mutex.WaitOne($(if ($Quiet) { 1000 } else { 600000 })) } catch [Threading.AbandonedMutexException] { $got = $true }
if (-not $got) { 'Friends is still being set up by another window: run this again later. Nothing was changed.'; Tell 'later' $new 'another setup runs'; exit 3 }
$safe = Join-Path $place ('previous-' + [guid]::NewGuid().ToString('n').Substring(0, 8))   # (a name nobody else has: whatever is in the folder already stays)
$done = $false; $ready = $false
try {
    foreach ($d in Get-Safe $place) { 'The setup before this one was stopped half way.'; if (-not (Undo $place $d.FullName)) { throw 'the version before is not whole' } }
    $old = Get-Version $place   # (looked at again: another setup can have ended since the first look)
    if ($old -gt $new -or ($Auto -and $old -eq $new)) { throw "Friends $old is in place by now" }
    # first all of what will be replaced or taken away is put aside; only then the first file changes
    $before = Get-List $place
    $gone = @($before.Keys | Where-Object { -not $package.ContainsKey($_) -and (Test-Path -LiteralPath "$place\$_") -and (Get-FileHash -LiteralPath "$place\$_").Hash -eq $before[$_] })   # (files that the new version no longer has would be built into it. One that was changed is the player's)
    $change = @($package.Keys | Where-Object { -not (Test-Path -LiteralPath "$place\$_") -or (Get-FileHash -LiteralPath "$place\$_").Hash -ne $package[$_] })
    [void][IO.Directory]::CreateDirectory($safe)
    $undo = foreach ($name in $gone + $change) { if (Test-Path -LiteralPath "$place\$name") { Copy-Whole "$place\$name" "$safe\$name"; "=$name" } else { "+$name" } }
    $app = @(if (Test-Path -LiteralPath "$place\app") { Get-ChildItem -LiteralPath "$place\app" -Recurse -File })
    foreach ($f in $app) { Copy-Whole $f.FullName ("$safe\app" + $f.FullName.Substring("$place\app".Length)) }
    [IO.File]::WriteAllLines("$safe\none.txt", [string[]]@(if (-not $app) { 'app' }; if (-not (Test-Path -LiteralPath "$place\state.json")) { 'state.json' }))   # (going back takes away what the new version made of these)
    $hadTab = $false
    $hadRoute = Test-HadRoute $place
    if (Test-Path -LiteralPath "$place\state.json") { Copy-Whole "$place\state.json" "$safe\state.json"; $hadTab = Test-HadTab $safe }
    if (Test-Path -LiteralPath "$place\files.txt") { Copy-Whole "$place\files.txt" "$safe\was.txt" }
    Copy-Whole "$here\files.txt" "$safe\new.txt"
    [IO.File]::WriteAllLines("$safe\undo.txt", [string[]]@($undo))
    $ready = $true
    foreach ($name in $change) { Copy-Whole "$here\$name" "$place\$name" }
    foreach ($name in $gone) { Remove-Item -LiteralPath "$place\$name" -Force }
    $done = $true
}
catch {
    "It did not work: $_"; $why = "$_"
    if ($ready) { [void](Undo $place $safe) } else { if (Test-Path -LiteralPath $safe) { Remove-Item -LiteralPath $safe -Recurse -Force -ErrorAction SilentlyContinue }; 'Nothing was changed.' }
}
finally { $mutex.ReleaseMutex() }
if (-not $done) { Tell 'again' $new $why; exit 1 }
if ($fresh) { "Friends $new is in $place." } elseif ($old -eq $new) { "Friends $new was put in place again." } else { "Friends $new replaces $(if ($old.Major) { $old } else { 'the version before' }). Your friends and settings stay." }
if ($NoSetup) { exit 0 }
if ($Wizard) {
    # Keep the update lock until this build passes. An independent -NoStart would recover the old version.
    try {
        $build = Build-Placed $place
        if ($build.Code -notin 0, 2) { throw "Companion build failed ($($build.Code)): $($build.Said -join ' ')" }
        $check = Start-HiddenProcess "$place\app\OpenSmash.Friends.exe" '--check'
        if (!$check) { throw 'Launcher self-check failed to start.' }
        try {
            if (!$check.WaitForExit(60000)) {
                $check.Kill()
                if (!$check.WaitForExit(5000)) { exit 1 }
                throw 'Launcher self-check timed out.'
            }
            if ($check.ExitCode -ne 0) { throw 'Launcher self-check failed.' }
        } finally { $check.Dispose() }
        Keep-Before $place
        exit $build.Code
    } catch {
        Write-Warning "$_"
        if (Test-Path -LiteralPath "$safe\undo.txt") { [void](Undo $place $safe) }
        exit 1
    } finally { $all.ReleaseMutex() }
}
if ($Auto) {
    # build it, then see that this very build starts; each step can say why it goes back
    $why = ''; $again = $false
    $b = Build-Placed $place; $said = $b.Said; $code = $b.Code
    $line = "$($said | Select-Object -Last 1)"
    if ($said -match '^the companion before is kept: a game started$') { $why = 'a game started' }
    elseif ($code -notin 0, 2 -or $said -match '^(the companion before is kept|no companion)' -or ($hadTab -and $said -match '^no tab')) { $why = "it did not build here: $line"; $again = $line -match 'did not finish|a game|still running|not whole|is put in place' }
    elseif ($hadRoute -and (Test-Path -LiteralPath "$root\deps\llvm\bin\clang-cl.exe") -and -not (Test-HadRoute $place)) { $why = 'the in-game arena/menu add-in did not build here' }
    $mark = "$data\started.txt"
    # Test-Startup launches the installed companion. Its Engine.Tick runs the shared network reconciler.
    if (-not $why) { $why = Test-Startup $place $root $mark }
    if ($why) {
        $why
        $back = Undo $place $safe
        Tell $(if ($why -eq 'a game started') { 'later' } elseif ($again) { 'again' } else { 'failed' }) $new $(if ($back) { $why } else { "$why (the rest is put back at the next start)" })
        if (-not $back) {   # (nothing is built or started out of a mixture; the official launcher is not a part of it)
            $all.ReleaseMutex()
            if ($Reopen -and (Test-Path -LiteralPath "$root\OpenSmash.exe")) { Wait-Game; Start-Process "$root\OpenSmash.exe" -WorkingDirectory $root }
            exit 1
        }
        # (the version before: its tab again, then itself)
        if ($why -ne 'a game started') { $null = Build-Placed $place }
        $runs = @(Get-Process OpenSmash.Friends -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith("$place\app\", 'OrdinalIgnoreCase') })
        if (-not $runs -and (Test-Path -LiteralPath "$place\app\OpenSmash.Friends.exe")) { Start-Process "$place\app\OpenSmash.Friends.exe" "--root `"$root`" --addon `"$place`"" }
    }
    else { Keep-Before $place; Tell 'done' $new ''; Remove-Item -LiteralPath $mark -Force -ErrorAction SilentlyContinue }
    $all.ReleaseMutex()
    if ($Reopen) { Wait-Game; $env:OSF_REOPEN = '1'; $reopenProc = Start-HiddenProcess 'powershell.exe' "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$place\friends.ps1`""; if ($reopenProc) { $reopenProc.Dispose() } }
    exit $(if ($why) { 1 } else { 0 })
}
$env:OSF_SETUP = $place   # (its calls of friends.ps1 are a part of this setup: they do not wait for its end)
if ($Panel) {
    try { $code = Build-Friends $place } catch { $code = 1 }
} else { & "$place\Install.cmd" placed; $code = $LASTEXITCODE }
$env:OSF_SETUP = $null
if ($code -ne 0 -and (Test-Path -LiteralPath $safe)) { 'The new version could not be built, so it is taken back.'; [void](Undo $place $safe) }
if ($Panel) {
    try { if (!$code) { Finish-Friends $place } }
    finally { $all.ReleaseMutex() }
}
exit $code
