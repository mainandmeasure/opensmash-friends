# The player's own Steam entry for OpenSmash: "Super Smash Bros Ultimate" with its icon and banner. Steam then shows the
# player as playing, however OpenSmash was started (companion\SteamShow.cs). Install.cmd runs it, restore.ps1 with -Remove.
#   -Ask     asks before Steam is closed for it (Steam reads its list only when it starts, and writes it when it ends)
#   -Quiet   never closes Steam: while Steam is open and something is to be done, it only says so (exit code 11)
#   -Remove  takes the entry away again
# There is one entry: an entry that starts OpenSmash itself, or a Friends that is older or not there any more, becomes this one
# (its number, options and favorites stay, and so do the hours played), and further ones of that kind go. Every Steam account that was used on this PC gets it.
# It belongs to the OpenSmash folder whose program it starts: another folder's entry, and the note of it, stay when this one is restored.
# No other game's entry is ever changed or taken away. Which one is ours stands in steam-made.txt, a line for each Steam
# account (account, app id, program), written before the list is changed: a setup that is stopped in between can still tell. The list before is kept beside it as shortcuts.vdf.opensmash.bak.
# Exit code: 0 done; 1 nothing was changed, the reason is written out; 11 see -Quiet; 12 the same as 1, because a game runs. (-Steam, -Account, -Game, -Later, -Data, -Wait: tests)
param([switch]$Ask, [switch]$Quiet, [switch]$Remove, [string]$Steam, [long]$Account = -1, [int]$Game = -1, [int]$Later = -1, [string]$Data, [int]$Wait = 60)
$ErrorActionPreference = 'Stop'
$env:PSModulePath = "$env:ProgramFiles\WindowsPowerShell\Modules;$env:SystemRoot\system32\WindowsPowerShell\v1.0\Modules"
$title = 'Super Smash Bros Ultimate'
$here = Join-Path $PSScriptRoot 'steam'
$exe = Join-Path $here 'OpenSmash-Steam.exe'
$real = -not $Steam
$raw = [Text.Encoding]::GetEncoding(28591)   # (one character for each byte: what is not ours goes back as it was)
function Stop-Here($why, $code = 1) { Write-Output "Steam: $why"; exit $code }
function Read-Reg($key, $name) { $v = Get-ItemProperty "HKCU:\Software\Valve\Steam$key" -ErrorAction SilentlyContinue; if ($v) { $v.$name } }

# Steam's binary list: 0 name { ... 8, 1 name text 0, 2 name 4 bytes, 7 name 8 bytes. Any other form: it is left alone.
function Read-Name($t, [ref]$at) { $end = $t.IndexOf([char]0, $at.Value); if ($end -lt 0) { throw 'form' }; $s = $t.Substring($at.Value, $end - $at.Value); $at.Value = $end + 1; $s }
function Read-Map($t, [ref]$at) {   # name -> its kind, value, and where the value stands
    $map = @{}
    while ($true) {
        if ($at.Value -ge $t.Length) { throw 'form' }
        $kind = [int]$t[$at.Value]; $at.Value++
        if ($kind -eq 8) { return $map }
        $name = (Read-Name $t $at).ToLowerInvariant(); $from = $at.Value; $value = $null
        if ($kind -eq 0) { $value = Read-Map $t $at }
        elseif ($kind -eq 1) { $value = Read-Name $t $at }
        elseif ($kind -eq 2 -or $kind -eq 7) {
            $size = if ($kind -eq 2) { 4 } else { 8 }
            if ($from + $size -gt $t.Length) { throw 'form' }
            $bytes = $raw.GetBytes($t.Substring($from, $size)); $at.Value += $size
            $value = if ($kind -eq 2) { [BitConverter]::ToUInt32($bytes, 0) } else { [BitConverter]::ToUInt64($bytes, 0) }
        }
        else { throw 'form' }
        if ($map.ContainsKey($name)) { throw 'form' }
        $map[$name] = [pscustomobject]@{ Kind = $kind; Value = $value; From = $from }
    }
}
function Read-List($t) {   # each entry: its own text without number; Id and Exe of those that are OpenSmash's by their program
    if ($t.Length -eq 0) { return }
    if (-not $t.StartsWith("`0shortcuts`0", [StringComparison]::OrdinalIgnoreCase)) { throw 'form' }
    $p = 11
    while ($true) {
        if ($p -ge $t.Length) { throw 'form' }
        $kind = [int]$t[$p]; $p++
        if ($kind -eq 8) { break }
        if ($kind -ne 0) { throw 'form' }
        $null = Read-Name $t ([ref]$p); $from = $p
        $map = Read-Map $t ([ref]$p)
        $e = [pscustomobject]@{ Text = $t.Substring($from, $p - $from); From = $from; Is = $map; Ours = $false; First = $false; Id = [uint32]0; Exe = '' }
        if ($map.appid -and $map.appid.Kind -eq 2) { $e.Id = [uint32]$map.appid.Value }
        if ($map.exe -and $map.exe.Kind -eq 1) { $e.Exe = [Text.Encoding]::UTF8.GetString($raw.GetBytes($map.exe.Value)).Trim('"') }
        $e.Ours = $e.Exe -match '(^|[\\/])OpenSmash-Steam\.exe$'
        $e.First = $e.Exe -match '(^|[\\/])OpenSmash\.exe$'   # (OpenSmash itself, as somebody added it by hand)
        if ($e.Ours -and $e.Id -eq 0) { throw 'form' }   # (without its number nothing can be done with it)
        $e
    }
    if ($t.Substring($p) -cne "$([char]8)") { throw 'form' }
}
function Write-List($entries) { $n = 0; "`0shortcuts`0" + (-join @($entries | ForEach-Object { "`0$n`0" + $_; $n++ })) + [char]8 + [char]8 }
function ConvertTo-Raw($s) { $raw.GetString([Text.Encoding]::UTF8.GetBytes($s)) }
function Get-Crc($s) {
    [uint32]$c = 4294967295
    foreach ($b in [Text.Encoding]::UTF8.GetBytes($s)) { $c = $c -bxor $b; for ($i = 0; $i -lt 8; $i++) { $c = if ($c -band 1) { ($c -shr 1) -bxor [uint32]3988292384 } else { $c -shr 1 } } }
    $c -bxor [uint32]4294967295
}
function New-Entry([uint32]$id) {
    $text = { param($k, $v) "$([char]1)$k`0" + (ConvertTo-Raw $v) + "`0" }
    $number = { param($k, [uint32]$v) "$([char]2)$k`0" + $raw.GetString([BitConverter]::GetBytes($v)) }
    (& $number 'appid' $id) + (& $text 'AppName' $title) + (& $text 'Exe' "`"$exe`"") + (& $text 'StartDir' $here) + (& $text 'icon' (Join-Path $here 'smash.ico')) +
    (& $text 'ShortcutPath' '') + (& $text 'LaunchOptions' '') + (& $number 'IsHidden' 0) + (& $number 'AllowDesktopConfig' 1) + (& $number 'AllowOverlay' 1) + (& $number 'OpenVR' 0) +
    (& $number 'Devkit' 0) + (& $text 'DevkitGameID' '') + (& $number 'DevkitOverrideAppID' 0) + (& $number 'LastPlayTime' 0) + (& $text 'FlatpakAppID' '') + (& $text 'sortas' '') + "`0tags`0" + [char]8 + [char]8
}
# The same entry with this folder's program: its name, options, favorites and all else stay the player's.
function Move-Entry($e, $target) {
    $exe = if ($target) { $target } else { $script:exe }
    $here = [IO.Path]::GetDirectoryName($exe); $icon = if ($exe -match 'OpenSmash-Steam\.exe$') { Join-Path $here 'smash.ico' } else { $exe }
    $was = [IO.Path]::GetDirectoryName($e.Exe);   # (its drive may not be there)
    $t = $e.Text
    $to = @{ exe = "`"$exe`""; startdir = $here; icon = $icon; appname = $title }
    $old = @{ exe = $e.Is.exe.Value; startdir = (ConvertTo-Raw $was); icon = (ConvertTo-Raw "$was\smash.ico"); appname = 'OpenSmash' }
    foreach ($k in @('exe', 'startdir', 'icon', 'appname' | Where-Object { $e.Is.$_ -and $e.Is.$_.Kind -eq 1 } | Sort-Object { -$e.Is.$_.From })) {
        $value = $e.Is.$k.Value
        $same = $value.Trim('"').TrimEnd('\') -eq $old.$k.Trim('"') -or ($e.First -and (($k -eq 'icon' -and $value.Trim('"') -in '', $e.Is.exe.Value.Trim('"')) -or ($k -eq 'appname' -and $value -eq 'OpenSmash.exe')))
        if (-not $same -or ($k -eq 'appname' -and -not $e.First)) { continue }   # (one the player set)
        $at = $e.Is.$k.From - $e.From
        $t = $t.Substring(0, $at) + (ConvertTo-Raw $to.$k) + $t.Substring($at + $value.Length)
    }
    $t
}
function Get-Steam { Get-Process steam -ErrorAction SilentlyContinue | Where-Object { try { $_.Path -eq (Join-Path $Steam 'steam.exe') } catch { $false } } }
function Read-File { if (Test-Path -LiteralPath $list) { $raw.GetString([IO.File]::ReadAllBytes($list)) } else { '' } }
function Test-Game([switch]$Second) { $g = if ($Second -and $Later -ge 0) { $Later } elseif ($Game -ge 0) { $Game } else { 0 + (Read-Reg '' 'RunningAppID') }; if (-not $g -and $Game -lt 0 -and (Get-Process ssbu, mkw, mtf-recomp -ErrorAction SilentlyContinue)) { $g = 1 }; $g -ne 0 }
function Read-Made { if (Test-Path -LiteralPath $madeFile) { Get-Content -LiteralPath $madeFile -Encoding UTF8 | Where-Object { $_ -match '^(\d+) (\d+) (.+)$' } | ForEach-Object { [pscustomobject]@{ Account = [long]$Matches[1]; Id = [uint32]$Matches[2]; Exe = $Matches[3] } } } }
function Write-Made($records) { if (@($records).Count) { Set-Content -LiteralPath $madeFile @($records | ForEach-Object { "$($_.Account) $($_.Id) $($_.Exe)" }) -Encoding UTF8 } else { Remove-Item -LiteralPath $madeFile -Force -ErrorAction SilentlyContinue } }

# Which entries started OpenSmash itself before: Restore gives them back. A line as in steam-made.txt
function Read-Was { if (Test-Path -LiteralPath $wasFile) { Get-Content -LiteralPath $wasFile -Encoding UTF8 | Where-Object { $_ -match '^(\d+) (\d+) (.+)$' } | ForEach-Object { [pscustomobject]@{ Account = [long]$Matches[1]; Id = [uint32]$Matches[2]; Exe = $Matches[3] } } } }
function Get-Version($folder) { try { [version]((Get-Content -LiteralPath (Join-Path $folder 'version.txt') -TotalCount 1 -ErrorAction Stop).Trim()) } catch { $null } }
function Test-Older($program) {   # (another folder's Friends, of an earlier version than this one)
    if ($program -eq $exe) { return $false }
    $a = Get-Version (Split-Path (Split-Path $program)); $b = Get-Version $PSScriptRoot
    $a -and $b -and $a -lt $b
}

# What is to be done with a list, and with which entry. Asked anew after Steam wrote its last list.
function Get-Plan($entries) {
    $own = @($entries | Where-Object { $e = $_; $e.Ours -and ($made | Where-Object { $_.Id -eq $e.Id -and $_.Exe -eq $e.Exe }) })
    if (@($own | Where-Object { $_.Exe -eq $exe }).Count -gt 1 -or @($entries | Where-Object { $_.Id } | Group-Object Id | Where-Object { $_.Count -gt 1 }).Count) { throw 'form' }   # (two entries with one number: which of them is meant?)
    if ($Remove) {
        if (-not $own.Count) { return @{ Do = ''; Id = [uint32]0 } }
        $back = Read-Was | Where-Object { $_.Id -eq $own[0].Id -and $_.Account -eq $one -and (Test-Path -LiteralPath $_.Exe) } | Select-Object -Last 1   # (it was OpenSmash's own before)
        return @{ Do = $(if ($back) { 'back' } else { 'remove' }); Entry = $own[0]; Id = $own[0].Id; Exe = $back.Exe }
    }
    # (one whose program is there works, whoever made it: it stays as it is)
    $works = @(@($own | Sort-Object { $_.Exe -ne $exe }) + @($entries | Where-Object { $_.Ours }) | Where-Object { (Test-Path -LiteralPath $_.Exe) -and -not (Test-Older $_.Exe) })
    $spare = @(@($own) + @($entries | Where-Object { $_.First }) + @($entries | Where-Object { $_.Ours }) | Where-Object { $_.Id -and $_.Id -notin $works.Id })
    $spare = @($entries | Where-Object { $_.Id -in $spare.Id } | Sort-Object { $_.Id -notin $own.Id }, { -not $_.First }, From)
    if ($works.Count) {
        $spare = @($spare | Where-Object { $_.First -or (Test-Path -LiteralPath $_.Exe) })   # (one that is only not there now, on a drive that is unplugged, stays)
        if ($spare.Count) { return @{ Do = 'tidy'; Extra = $spare; Id = $works[0].Id } }
        return @{ Do = ''; Id = $works[0].Id }
    }
    if ($spare.Count) { return @{ Do = 'move'; Entry = $spare[0]; Extra = @($spare | Select-Object -Skip 1); Id = $spare[0].Id } }
    $id = (Get-Crc "`"$exe`"$title") -bor [uint32]2147483648
    while ($entries | Where-Object { $_.Id -eq $id }) { $id = if ($id -eq [uint32]4294967295) { [uint32]2147483648 } else { $id + 1 } }
    @{ Do = 'add'; Id = $id }
}

# The new list in place of the old one, in one step of the file system's; the old one stays whole if that fails.
function Save-List($after) {
    $bytes = $raw.GetBytes($after); $bak = "$list.opensmash.bak"
    $file = [IO.File]::Create("$list.new"); try { $file.Write($bytes, 0, $bytes.Length); $file.Flush($true) } finally { $file.Dispose() }
    if ($raw.GetString([IO.File]::ReadAllBytes("$list.new")) -cne $after) { throw 'the new list was not written whole' }
    if (-not (Test-Path -LiteralPath $list)) { [IO.File]::Move("$list.new", $list); return }
    try { [IO.File]::Replace("$list.new", $list, $bak) }
    catch {
        if (-not (Test-Path -LiteralPath $list) -and (Test-Path -LiteralPath $bak)) { [IO.File]::Copy($bak, $list) }
        throw
    }
}

if ($real) { $Steam = "$(Read-Reg '' 'SteamPath')".Replace('/', '\'); $Data = if ($env:OPENSMASH_FRIENDS_DIR) { $env:OPENSMASH_FRIENDS_DIR } else { Join-Path $env:LOCALAPPDATA 'OpenSmashFriends' } }
$told = Join-Path $Data 'steam.txt'; $madeFile = Join-Path $Data 'steam-made.txt'; $wasFile = Join-Path $Data 'steam-was.txt'
$turn = New-Object Threading.Mutex($false, 'Local\OpenSmashFriendsSteamList'); try { $free = $turn.WaitOne(180000) } catch [Threading.AbandonedMutexException] { $free = $true }; if (-not $free) { Stop-Here 'another window is at it.' }
$records = @(Read-Made); $mine = @($records | Where-Object { $_.Exe -eq $exe })   # (the others are another OpenSmash folder's)
if ($Remove -and $mine.Count -eq 0) {   # (none was made here. Friends' line goes only when its entry starts this folder's program all the same: any other is another folder's, or the player's)
    if ($Steam -and (Test-Path -LiteralPath $told)) {
        $all = @(Get-Content -LiteralPath $told | Where-Object { $_ })
        $lines = @($all | Where-Object {
            if ($_ -notmatch '^(\d+) \S+ (\d+)$') { return $true }
            $id = [uint64]$Matches[1] -shr 32; $list = Join-Path $Steam "userdata\$($Matches[2])\config\shortcuts.vdf"
            -not @(try { Read-List (Read-File) } catch { }).Where({ $_.Id -eq $id -and $_.Exe -eq $exe }).Count
        })
        if ($lines.Count -eq 0) { Remove-Item -LiteralPath $told -Force } elseif ($lines.Count -lt $all.Count) { Set-Content -LiteralPath $told $lines -Encoding ASCII }
    }
    exit 0
}
if (-not $Steam -or -not (Test-Path -LiteralPath (Join-Path $Steam 'steam.exe'))) { Stop-Here 'it is not installed on this PC.' }
if ($Remove) { $accounts = @($mine | ForEach-Object { $_.Account } | Select-Object -Unique) }   # (each account's own, whoever is signed in now)
else {
    $every = $Account -lt 0
    if ($Account -lt 0) { $Account = [long][uint32]"$(0 + (Read-Reg '\ActiveProcess' 'ActiveUser'))" }
    if ($Account -eq 0) {   # (Steam is closed: the account that was used last)
        $users = Join-Path $Steam 'config\loginusers.vdf'
        if (Test-Path -LiteralPath $users) {
            $found = [regex]::Matches([IO.File]::ReadAllText($users), '(?s)"(7656\d{13})"\s*\{([^}]*)\}')
            $last = @($found | Where-Object { $_.Groups[2].Value -match '(?i)"MostRecent"\s*"1"' })
            if ($last.Count -eq 0 -and $found.Count -eq 1) { $last = @($found[0]) }
            if ($last.Count -eq 1) { $Account = [long]$last[0].Groups[1].Value - 76561197960265728 }
        }
    }
    if ($Account -le 0 -or -not (Test-Path -LiteralPath (Join-Path $Steam "userdata\$Account\config"))) { Stop-Here 'nobody has signed in yet. Sign in to Steam, then run Install.cmd again.' }
    $accounts = @($Account)
    if ($every) {   # (and everybody else who signed in to Steam on this PC)
        $users = Join-Path $Steam 'config\loginusers.vdf'
        if (Test-Path -LiteralPath $users) { $accounts += @([regex]::Matches([IO.File]::ReadAllText($users), '"(7656\d{13})"\s*\{') | ForEach-Object { [long]$_.Groups[1].Value - 76561197960265728 } | Where-Object { $_ -gt 0 -and $_ -ne $Account -and (Test-Path -LiteralPath (Join-Path $Steam "userdata\$_\config")) } | Select-Object -Unique) }
    }
}

if (-not $Remove) {
    # the program behind the entry, with the compiler every Windows has
    $source = Join-Path $here 'OpenSmash-Steam.cs'; $stamp = Join-Path $here 'built.txt'
    $hash = (Get-FileHash $source).Hash
    if (-not (Test-Path $exe) -or -not (Test-Path $stamp) -or (Get-Content $stamp -TotalCount 1) -ne $hash) {
        # A directory in a helper slot must never prompt for recursive deletion or become a move destination.
        foreach ($slot in $exe, "$exe.new", "$exe.old") {
            if (Test-Path -LiteralPath $slot -PathType Container) { Stop-Here "a folder occupies the helper path $slot. Nothing was changed." }
        }
        $csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
        if (-not (Test-Path $csc)) { Stop-Here 'Windows'' own compiler is missing. Nothing was changed.' }
        $said = & $csc /nologo /target:winexe /optimize+ "/out:$exe.new" "/win32icon:$here\smash.ico" $source 2>&1
        if ($LASTEXITCODE -ne 0) { Stop-Here "its helper did not build: $(@($said)[0])" }
        # (a running one can be renamed, not replaced)
        Remove-Item "$exe.old" -Force -ErrorAction SilentlyContinue
        if (Test-Path $exe) { Move-Item $exe "$exe.old" -Force }
        try { Move-Item "$exe.new" $exe }
        catch { if (-not (Test-Path $exe) -and (Test-Path "$exe.old")) { Move-Item "$exe.old" $exe }; Stop-Here "its helper could not be put in place: $_" }
        Set-Content $stamp $hash
        Remove-Item "$exe.old" -Force -ErrorAction SilentlyContinue
    }
}

$strange = 'its list of games has a form that is not known here. Nothing was changed.'
$jobs = @(foreach ($one in $accounts) {
    $config = Join-Path $Steam "userdata\$one\config"; $list = Join-Path $config 'shortcuts.vdf'
    $made = @($(if ($Remove) { $mine } else { $records }) | Where-Object { $_.Account -eq $one })
    try { $plan = Get-Plan @(Read-List (Read-File)) } catch { if (-not $Remove -and $one -ne $Account) { continue }; Stop-Here $strange }   # (somebody else's strange list does not keep this player from theirs)
    @{ Account = $one; Config = $config; List = $list; Made = $made; Plan = $plan }
})
$did = $false
if ($jobs | Where-Object { $_.Plan.Do }) {
    $open = Get-Steam
    if ($open -and $Quiet) { Write-Output 'Steam: it is open.'; exit 11 }
    if ($open -and (Test-Game)) { Stop-Here 'a game is running. Close it, then run this again.' 12 }
    if ($open -and $Ask) {
        Write-Host ''
        Write-Host $(if ($Remove) { 'Steam closes and opens again once to take "Super Smash Bros Ultimate" out of your library.' } else { 'Smash is added to your Steam library, so your Steam friends see you playing. Steam closes and opens again once for it.' })
        & "$env:SystemRoot\System32\choice.exe" /c YN /t 30 /d Y /m 'Go ahead (Y after 30 seconds)' | Out-Host
        if ($LASTEXITCODE -ne 1) { Stop-Here 'left as it was.' }
    }
    if ($open) {
        if (Test-Game -Second) { Stop-Here 'a game was started meanwhile. Close it, then run this again.' 12 }
        Start-Process (Join-Path $Steam 'steam.exe') '-shutdown'
        for ($i = 0; $i -lt 2 * $Wait -and (Get-Steam); $i++) { Start-Sleep -Milliseconds 500 }
        if (Get-Steam) { Stop-Here 'it did not close. Nothing was changed.' }
    }
    try {
        foreach ($job in $jobs) {
            $list = $job.List; $made = $job.Made; $one = $job.Account
            try { $before = Read-File; $entries = @(Read-List $before); $plan = Get-Plan $entries } catch { Stop-Here $strange }   # (Steam wrote its list when it ended)
            $job.Plan = $plan
            if (-not $plan.Do) { continue }
            $gone = @($plan.Extra | Where-Object { $_ })
            $new = @(switch ($plan.Do) {
                'tidy' { $entries | Where-Object { $_ -notin $gone } | ForEach-Object { $_.Text } }
                'back' { $entries | ForEach-Object { if ($_ -eq $plan.Entry) { Move-Entry $_ $plan.Exe } else { $_.Text } } }
                'remove' { $entries | Where-Object { $_ -ne $plan.Entry } | ForEach-Object { $_.Text } }
                'move' { $entries | Where-Object { $_ -notin $gone } | ForEach-Object { if ($_ -eq $plan.Entry) { Move-Entry $_ } else { $_.Text } } }
                'add' { $entries | ForEach-Object { $_.Text }; New-Entry $plan.Id }
            })
            # (read back before it goes in place: every other entry as it was, and ours as meant)
            $after = Write-List $new
            try { $back = @(Read-List $after) } catch { Stop-Here 'the new list did not read back. Nothing was changed.' }
            $others = @($entries | Where-Object { $_ -ne $plan.Entry -and $_ -notin $gone } | ForEach-Object { $_.Text })
            $now = @($back | Where-Object { $plan.Do -in 'remove', 'tidy' -or -not ($_.Id -eq $plan.Id -and $_.Exe -eq $(if ($plan.Exe) { $plan.Exe } else { $exe })) } | ForEach-Object { $_.Text })
            if ($back.Count -ne $new.Count -or ($others -join "`n") -cne ($now -join "`n")) { Stop-Here 'the new list did not read back. Nothing was changed.' }
            # (whose entry it is stands there before the entry does)
            $was = $records; $new = @(if ($plan.Do -in 'add', 'move') { [pscustomobject]@{ Account = $job.Account; Id = $plan.Id; Exe = $exe } })
            New-Item -ItemType Directory $Data -Force | Out-Null
            Write-Made ($records + $new)
            if ($plan.Do -eq 'move' -and $plan.Entry.First) { Add-Content -LiteralPath $wasFile "$($job.Account) $($plan.Id) $($plan.Entry.Exe)" -Encoding UTF8 }
            try { Save-List $after } catch { $why = $_.Exception.Message; Write-Made $was; Stop-Here "its list could not be written: $why Your list is as it was." }
            $did = $true
            if ($plan.Do -ne 'tidy') { $records = @($records | Where-Object { $_.Account -ne $job.Account -or ($_.Exe -ne $exe -and ($plan.Do -ne 'move' -or $_.Id -ne $plan.Id)) }) + $new }
            Write-Made $records
        }
    }
    finally {
        if ($open) {
            Start-Process (Join-Path $Steam 'steam.exe') '-silent'
            if ($real) { for ($i = 0; $i -lt 60 -and -not (Read-Reg '\ActiveProcess' 'ActiveUser'); $i++) { Start-Sleep 1 } }   # (signed in: the first start already shows)
        }
    }
}

if ($Remove) {
    foreach ($job in $jobs) {
        $banner = Join-Path $job.Config "grid\$($job.Plan.Id)_hero.png"
        if ($job.Plan.Do -and (Test-Path -LiteralPath $banner) -and (Get-FileHash -LiteralPath $banner).Hash -eq (Get-FileHash "$here\hero.png").Hash) { Remove-Item -LiteralPath $banner -Force }
    }
    $records = @($records | Where-Object { $_.Exe -ne $exe }); Write-Made $records
    # (Friends is told of ours no longer; an account that has another folder's entry goes on with that one)
    $entry = { param($r) "$(([uint64]$r.Id -shl 32) -bor [uint64]33554432) OpenSmash-Steam $($r.Account)" }
    # (an entry that still has our number is one the player pointed elsewhere: Friends goes on with it)
    $kept = @(foreach ($job in $jobs | Where-Object { $_.Plan.Do -ne 'back' }) { $list = $job.List; @(try { Read-List (Read-File) } catch { }) | ForEach-Object { "$($job.Account) $($_.Id)" } })
    $gone = @($mine | Where-Object { $kept -notcontains "$($_.Account) $($_.Id)" } | ForEach-Object { & $entry $_ })
    $lines = @(if (Test-Path -LiteralPath $told) { Get-Content -LiteralPath $told | Where-Object { $_ -and $gone -notcontains $_ } })
    foreach ($job in $jobs) {
        if ($lines | Where-Object { $_.EndsWith(" $($job.Account)") }) { continue }
        $list = $job.List
        $there = @(try { Read-List (Read-File) } catch { })
        $next = @($records | Where-Object { $r = $_; $r.Account -eq $job.Account -and ($there | Where-Object { $_.Id -eq $r.Id -and $_.Exe -eq $r.Exe }) })
        if ($next.Count) { $lines += & $entry $next[0] }
    }
    if ($lines.Count) { Set-Content -LiteralPath $told $lines -Encoding ASCII } else { Remove-Item -LiteralPath $told -Force -ErrorAction SilentlyContinue }
    if ($did) { 'Steam: took "Super Smash Bros Ultimate" out of your library.' }
    exit 0
}
New-Item -ItemType Directory $Data -Force | Out-Null
foreach ($job in $jobs) {
    $id = $job.Plan.Id; $grid = Join-Path $job.Config 'grid'
    if (-not (Get-ChildItem $grid -Filter "${id}_hero.*" -ErrorAction SilentlyContinue)) {   # (the player's own banner stays)
        New-Item -ItemType Directory $grid -Force | Out-Null
        Copy-Item "$here\hero.png" (Join-Path $grid "${id}_hero.png")
    }
    $lines = @(if (Test-Path -LiteralPath $told) { Get-Content -LiteralPath $told | Where-Object { $_ -match '^\d+ \S+ (\d+)$' -and $Matches[1] -ne "$($job.Account)" } })   # (other accounts' entries on this PC)
    Set-Content -LiteralPath $told ($lines + "$(([uint64]$id -shl 32) -bor [uint64]33554432) OpenSmash-Steam $($job.Account)") -Encoding ASCII
}
if ($did) {   # (Steam had the last word on its list when it started: is it still in there?)
    if ($open -and $real) { Start-Sleep 5 }
    foreach ($job in $jobs) {
        $list = $job.List; $one = $job.Account; $made = @($records | Where-Object { $_.Account -eq $one })
        if ($(try { (Get-Plan @(Read-List (Read-File))).Do } catch { 'form' })) { Stop-Here 'it did not keep the entry. Friends tries again by itself.' }
    }
}
$(if ($did) { 'Steam: "Super Smash Bros Ultimate" is in your library.' } else { 'Steam: your entry for OpenSmash is ready.' })
exit 0
