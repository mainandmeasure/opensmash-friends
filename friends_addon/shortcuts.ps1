# Every icon that opened OpenSmash's own launcher opens the one with Friends: OpenSmash puts "OpenSmash-Launcher" and
# "OpenSmash-Ultimate" on the desktop and in the Start menu, and a player pins them to the taskbar or lets one start with Windows.
# friends.ps1 looks at each of its starts, for OpenSmash makes them anew. Nothing is deleted: each one is kept as it was in
# <addon>\shortcuts, and restore.ps1 puts it back (-Undo).
#   . shortcuts.ps1; Set-Shortcuts <addon> <OpenSmash's folder>        the names of those it changed
function Get-ShortcutPlaces {
    if ($env:OPENSMASH_FRIENDS_DESKTOP) { return @($env:OPENSMASH_FRIENDS_DESKTOP) }   # (tests: never the player's own)
    if ($env:OPENSMASH_FRIENDS_QUIET -eq '1' -or $env:OPENSMASH_FRIENDS_DIR) { return @() }
    $pins = Join-Path ([Environment]::GetFolderPath('ApplicationData')) 'Microsoft\Internet Explorer\Quick Launch'
    @([Environment]::GetFolderPath('Desktop'), [Environment]::GetFolderPath('CommonDesktopDirectory'), [Environment]::GetFolderPath('Programs'), [Environment]::GetFolderPath('CommonPrograms'), $pins) | Where-Object { $_ }
}

# an OpenSmash.exe that is not the launcher with Friends: this folder's own one, or an older OpenSmash in another folder without Friends
function Test-OldLauncher($target, $root) {
    if (-not $target -or [IO.Path]::GetFileName($target) -ne 'OpenSmash.exe') { return $false }
    if ($target -eq "$root\OpenSmash.exe" -or $target -eq "$root\OpenSmash.Launcher\bin\Release\OpenSmash.exe") { return $true }
    $folder = [IO.Path]::GetDirectoryName($target)
    if (-not (Test-Path -LiteralPath $target) -or -not (Test-Path -LiteralPath "$folder\tools\install_opensmash.ps1") -or (Test-Path -LiteralPath "$folder\friends_addon") -or (Test-Path -LiteralPath "$([IO.Path]::GetDirectoryName([IO.Path]::GetDirectoryName($folder)))\friends_addon")) { return $false }
    try { [version]((Get-Item -LiteralPath $target).VersionInfo.FileVersion) -le [version]((Get-Item -LiteralPath "$root\OpenSmash.exe").VersionInfo.FileVersion) } catch { $false }
}

function Get-ShortcutStart($addon, [switch]$Play) { "--headless powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$addon\friends.ps1`"" + $(if ($Play) { ' -Play' }) }

function Set-Shortcuts($addon, $root) {
    $shell = New-Object -ComObject WScript.Shell
    $keep = Join-Path $addon 'shortcuts'; $list = Join-Path $keep 'list.txt'; $icon = Join-Path $addon 'companion\LuminaPlay.ico'
    foreach ($place in Get-ShortcutPlaces) {
        foreach ($f in Get-ChildItem -LiteralPath $place -Filter '*.lnk' -Recurse -File -ErrorAction SilentlyContinue) {
            try {
                $l = $shell.CreateShortcut($f.FullName)
                if ($f.BaseName -match '^OpenSmash Friends( \d+)?$' -and $l.Arguments -eq (Get-ShortcutStart $addon) -and $l.IconLocation -notlike "$icon*") { $l.IconLocation = "$icon,0"; $l.Save(); continue }   # (made by a version before: OpenSmash's old picture)
                if (-not (Test-OldLauncher $l.TargetPath $root)) { continue }
                $play = $l.Arguments.Trim() -eq '--play'
                if ($l.Arguments.Trim() -and -not $play) { continue }   # (something else of OpenSmash's: the player made it)
                $null = New-Item -ItemType Directory $keep -Force
                $known = @(if (Test-Path -LiteralPath $list) { Get-Content -LiteralPath $list -Encoding UTF8 })
                $old = @($known | Where-Object { ($_ -split "`t")[1] -eq $f.FullName })
                $n = if ($old) { ($old[0] -split "`t")[0] } else { "$([guid]::NewGuid().ToString('n')).lnk" }
                Copy-Item -LiteralPath $f.FullName (Join-Path $keep $n) -Force
                if (-not $old) { Add-Content -LiteralPath $list "$n`t$($f.FullName)" -Encoding UTF8 }
                $l.TargetPath = "$env:SystemRoot\System32\conhost.exe"; $l.Arguments = Get-ShortcutStart $addon -Play:$play
                $l.WorkingDirectory = $root; $l.IconLocation = "$icon,0"; $l.Description = $(if ($play) { 'Play Super Smash Bros. Ultimate' } else { 'OpenSmash' })
                $l.Save()
                $f.BaseName
            } catch { }   # (one for all the PC's users needs an administrator: it stays, and the companion looks after it)
        }
    }
}

# the ones that are still as we left them are again what they were
function Undo-Shortcuts($addon) {
    $keep = Join-Path $addon 'shortcuts'; $list = Join-Path $keep 'list.txt'
    if (-not (Test-Path -LiteralPath $list)) { return }
    $shell = New-Object -ComObject WScript.Shell
    foreach ($line in Get-Content -LiteralPath $list -Encoding UTF8) {
        $n, $at = $line -split "`t"
        try {
            if (-not (Test-Path -LiteralPath $at) -or $shell.CreateShortcut($at).Arguments.IndexOf("`"$addon\friends.ps1`"", [StringComparison]::OrdinalIgnoreCase) -lt 0) { continue }
            Copy-Item -LiteralPath (Join-Path $keep $n) $at -Force
            "Put the $([IO.Path]::GetFileNameWithoutExtension($at)) shortcut back."
        } catch { "The shortcut $at could not be put back: $_" }
    }
    Remove-Item -LiteralPath $list -Force
}
