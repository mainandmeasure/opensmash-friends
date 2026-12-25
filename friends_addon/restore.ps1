# Takes the FRIENDS tab away again: the official launcher and the old shortcut come back. The friends list stays in
# %LOCALAPPDATA%\OpenSmashFriends (delete that folder yourself if you do not want it). Only what the add-on made is taken away:
# a launcher or a shortcut that is another one by now stays, and is named.
# Exit code: 0 all is as it came; 1 something is not, the reason is written out; 3 a setup is running.
param([switch]$KeepShortcut)
$ErrorActionPreference = 'Stop'
$env:PSModulePath = "$env:ProgramFiles\WindowsPowerShell\Modules;$env:SystemRoot\system32\WindowsPowerShell\v1.0\Modules"
$addon = $PSScriptRoot
$root = Split-Path -Parent $addon
if (-not (Test-Path (Join-Path $root 'tools\install_opensmash.ps1'))) { $root = Join-Path $root 'downloads\OpenSmash' }
if (Get-Process OpenSmash -ErrorAction SilentlyContinue) { 'Close OpenSmash first, then run this again.'; exit 1 }
if (Get-Process ssbu -ErrorAction SilentlyContinue) { 'Close the game first, then run this again.'; exit 1 }
$busy = New-Object Threading.Mutex($false, ('Local\OpenSmashFriendsUpdate' + ($addon -replace '\W', '_')))   # (as friends.ps1 and update.ps1)
try { $free = $busy.WaitOne(3000) } catch [Threading.AbandonedMutexException] { $free = $true }
if (-not $free) { 'Friends is being set up by another window. Run this again when that is done.'; exit 3 }
function Remove-FriendsRules($folder) {
    $helper = Get-FirewallHelper $folder
    if (!$helper) { return 'failed' }
    $status = & $helper -Folder $folder -Remove
    if ($status -ne 'change') { return $status }
    try { $answer = Read-Host 'Remove the Windows Firewall rules added by Friends? Type YES to remove them' -ErrorAction Stop }
    catch { return 'skipped' }
    if ($answer -ne 'YES') { return 'skipped' }
    & $helper -Folder $folder -Remove -Apply
}

$left = @()
$app = Join-Path $addon 'app\OpenSmash.Friends.exe'
if (Test-Path $app) { try { $q = Start-Process $app "--quit --root `"$root`"" -PassThru; if (-not $q.WaitForExit(25000)) { $q.Kill() } } catch { } }
foreach ($p in Get-Process OpenSmash.Friends -ErrorAction SilentlyContinue) { if ($p.Path -and $p.Path.StartsWith("$addon\app\", 'OrdinalIgnoreCase')) { try { $p.Kill(); if (-not $p.WaitForExit(5000)) { throw 'it goes on' } } catch { $left += 'Friends itself did not close: quit it from its icon near the clock.' } } }
if (-not $KeepShortcut) {
    # (a damaged folder must not stop the rest: then only the rules are left, and it is said)
    $rules = try { . "$addon\window.ps1"; Remove-FriendsRules $addon } catch { 'failed' }
    if ($rules -eq 'skipped') { 'The Friends firewall rules were left in place.' }
    elseif ($rules -ne 'ready') { $left += 'Could not remove the Friends firewall rules. Check Windows Firewall.' }
    Set-Content (Join-Path $addon 'restored.txt') 'Restore.cmd was run: the Steam entry, if it is still there, opens the official launcher.'
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $addon 'steam.ps1') -Remove -Ask
    if ($LASTEXITCODE -ne 0) { $left += 'The Steam entry is still in your library (the reason is above). It opens the official launcher now.' }
    Remove-Item 'HKCU:\Software\Classes\AppUserModelId\OpenSmash.Friends' -Recurse -Force -ErrorAction SilentlyContinue   # (its name for Windows' notifications)
}
$tabbed = Join-Path $root 'OpenSmash.Launcher\bin\Release\OpenSmash.exe'
if (Test-Path $tabbed) {
    $made = @(Get-Content (Join-Path $addon 'kept\*.sha256') -ErrorAction SilentlyContinue)
    try { $made += (Get-Content (Join-Path $addon 'state.json') -Raw | ConvertFrom-Json).hash } catch { }
    if ($made -contains (Get-FileHash $tabbed).Hash) { try { Remove-Item $tabbed -Force; 'Removed the launcher with the tab.' } catch { $left += "The launcher with the tab could not be removed: $_" } }
    else { "Left as it is, for it is not the add-on's: $tabbed" }
}
$official = Join-Path $root 'OpenSmash.exe'
$copy = Join-Path $addon 'OpenSmash.official.exe'
if (-not (Test-Path $official) -and (Test-Path $copy)) { Copy-Item $copy $official; 'Put the official OpenSmash.exe back.' }
if (-not (Test-Path $official) -or (Get-Item $official).Length -eq 0) { $left += 'OpenSmash.exe is missing, and there is no copy of it here: install OpenSmash again (your game and saves stay).' }
if (-not $KeepShortcut) {
    $desktop = if ($env:OPENSMASH_FRIENDS_DESKTOP) { $env:OPENSMASH_FRIENDS_DESKTOP } else { [Environment]::GetFolderPath('Desktop') }; $shell = New-Object -ComObject WScript.Shell
    function Test-Mine($link) { $l = $shell.CreateShortcut($link); $l.Arguments.IndexOf("`"$addon\friends.ps1`"", [StringComparison]::OrdinalIgnoreCase) -ge 0 -or $l.TargetPath -eq $tabbed }
    # exactly what the setup makes: a shortcut of the player's own stays, whatever it opens here
    function Test-Made($link) { $l = $shell.CreateShortcut($link); $l.TargetPath -eq "$env:SystemRoot\System32\conhost.exe" -and $l.Arguments -eq "--headless powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$addon\friends.ps1`"" }
    if (Test-Path -LiteralPath "$addon\shortcuts.ps1") { . "$addon\shortcuts.ps1"; Undo-Shortcuts $addon }
    $was = Join-Path $addon 'OpenSmash.original.lnk'; $now = Join-Path $desktop 'OpenSmash.lnk'
    if ((Test-Path $was) -and (-not (Test-Path $now) -or (Test-Mine $now))) { Copy-Item $was $now -Force; 'Put the old desktop shortcut back.' }
    $start = if ($env:OPENSMASH_FRIENDS_DESKTOP) { "$desktop\Start" } else { [Environment]::GetFolderPath('Programs') }
    foreach ($l in Get-ChildItem -LiteralPath @(@($desktop, $start) | Where-Object { $_ -and (Test-Path -LiteralPath $_) }) -Filter 'OpenSmash Friends*.lnk' | Where-Object BaseName -Match '^OpenSmash Friends( \d+)?$') {   # (a number behind the name: another folder's was there first)
        if (Test-Made $l.FullName) { Remove-Item -LiteralPath $l.FullName -Force; "Removed the $($l.BaseName) shortcut." } else { "The shortcut `"$($l.BaseName)`" on your desktop is not the one that this setup made: it stays." }
    }
}
# The game's settings that Friends changed (settings_before.txt: file, setting, before, now; the last two in base 64: core\Tune.cs), where they are still as it left them.
$before = Join-Path $(if ($env:OPENSMASH_FRIENDS_DIR) { $env:OPENSMASH_FRIENDS_DIR } else { Join-Path $env:LOCALAPPDATA 'OpenSmashFriends' }) 'settings_before.txt'
if (Test-Path -LiteralPath $before) {
    $latin = [Text.Encoding]::GetEncoding(28591); $keep = @(); $back = 0; $folder = [IO.Path]::GetFullPath($root).TrimEnd('\')
    # where the setting's value stands, as the game reads it (key '': the first line that is no comment)
    function Get-Setting([string]$text, [string]$key) {
        foreach ($m in [regex]::Matches($text, '[^\n]*(\n|$)')) {
            if ($m.Length -eq 0) { continue }
            $skip = if ($m.Index -eq 0 -and $text.StartsWith("$([char]0xef)$([char]0xbb)$([char]0xbf)", 'Ordinal')) { 3 } else { 0 }
            $v = [regex]::Match($m.Value.Substring($skip).TrimEnd("`n", "`r"), $(if ($key) { '^[ \t]*' + [regex]::Escape($key) + '[ \t]*=[ \t]*(?<v>.*?)[ \t]*((?<=[ \t])[;#].*)?$' } else { '^[ \t]*(?<v>[^#\s].*?)[ \t]*$' }), 'IgnoreCase')
            if ($v.Success) { [pscustomobject]@{ From = $m.Index + $skip; At = $m.Index + $skip + $v.Groups['v'].Index; Length = $v.Groups['v'].Length; To = $m.Index + $m.Length }; if (-not $key) { return } }
        }
    }
    # the whole new file or the old one, never a half
    function Set-Whole([string]$file, [byte[]]$bytes) {
        $part = "$file.$([guid]::NewGuid().ToString('n').Substring(0, 8)).friends"
        try { [IO.File]::WriteAllBytes($part, $bytes); [IO.File]::Replace($part, $file, [NullString]::Value) } finally { if (Test-Path -LiteralPath $part) { Remove-Item -LiteralPath $part -Force } }
    }
    foreach ($l in [IO.File]::ReadAllLines($before)) {
        try {
            $f, $key, $was, $now = $l -split "`t"
            $in = [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($f))
            if ($in -ne $folder -and $in -ne "$folder\config") { $keep += $l; continue }   # (another OpenSmash folder's)
            if (-not (Test-Path -LiteralPath $f)) { continue }
            $was = $latin.GetString([Convert]::FromBase64String($was)); $now = $latin.GetString([Convert]::FromBase64String($now))
            $text = $latin.GetString([IO.File]::ReadAllBytes($f)); $at = @(Get-Setting $text $key)
            if ($at.Count -ne 1 -or $text.Substring($at[0].At, $at[0].Length) -cne $now) { continue }   # (the player's by now)
            $new = if ($was[0] -eq '=') { $text.Substring(0, $at[0].At) + $was.Substring(1) + $text.Substring($at[0].At + $at[0].Length) } else { $text.Remove($at[0].From, $at[0].To - $at[0].From) }
            if ($was -eq '-' -and -not $new.Trim()) { Remove-Item -LiteralPath $f } else { Set-Whole $f $latin.GetBytes($new) }   # ("-": there was no such file)
            $back++
        } catch { $keep += $l; $left += "A setting could not be put back ($(($l -split "`t")[0])): $_" }
    }
    if ($keep) { Set-Whole $before ([Text.Encoding]::UTF8.GetBytes(($keep -join "`r`n") + "`r`n")) } else { Remove-Item -LiteralPath $before -Force }
    if ($back) { "Put $back of the game's settings back." }
}
$busy.ReleaseMutex()
if ($left) { 'NOT all is back:'; $left; 'Run Restore.cmd again when that is put right.'; exit 1 }
'Done: OpenSmash is as it came. Run Install.cmd to get Friends again.'
