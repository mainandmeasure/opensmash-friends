# test_steam.ps1 [-Real <a shortcuts.vdf>]: steam.ps1 on made-up Steam folders with a stand-in for steam.exe. The player's own
# Steam is not touched. (-Real: that list, copied, is read too and must come back byte for byte.)
param($Real)
$ErrorActionPreference = 'Stop'
$env:PSModulePath = "$env:ProgramFiles\WindowsPowerShell\Modules;$env:SystemRoot\system32\WindowsPowerShell\v1.0\Modules"
$box = Join-Path ([IO.Path]::GetTempPath()) "friends steam ü $PID"; $src = Split-Path $PSScriptRoot; $script:bad = 0
$raw = [Text.Encoding]::GetEncoding(28591); $root = "$box\Open Smash"; $a = "$root\friends_addon"; $steam = "$box\Steam"; $data = "$box\data"; $user = 1234
$config = "$steam\userdata\$user\config"; $list = "$config\shortcuts.vdf"; $told = "$data\steam.txt"; $exe = "$a\steam\OpenSmash-Steam.exe"
function Check($ok, $what) { if ($ok) { "PASS $what" } else { "FAIL $what  [$script:code $script:said]"; $script:bad++ } }
function Run { $script:said = (& powershell -NoProfile -ExecutionPolicy Bypass -File "$a\steam.ps1" -Steam $steam -Data $data -Wait 3 @args) -join ' '; $script:code = $LASTEXITCODE }
function Get-Text { if (Test-Path $list) { $raw.GetString([IO.File]::ReadAllBytes($list)) } else { '' } }
function Set-Text($t) { [IO.File]::WriteAllBytes($list, $raw.GetBytes($t)) }
function Entry($name, $exe, $id) { "$([char]2)appid`0" + $raw.GetString([BitConverter]::GetBytes([uint32]$id)) + "$([char]1)AppName`0" + $raw.GetString([Text.Encoding]::UTF8.GetBytes($name)) + "`0$([char]1)Exe`0`"$exe`"`0$([char]7)Later`012345678`0tags`0$([char]1)0`0favorite`0$([char]8)$([char]8)" }
function List { $n = 0; "`0shortcuts`0" + (-join @($args | ForEach-Object { "`0$n`0$_"; $n++ })) + [char]8 + [char]8 }
function Asked { if (Test-Path "$steam\asked.txt") { (Get-Item "$steam\asked.txt").Length } else { 0 } }
function Start-Fake { Remove-Item "$steam\stop" -ErrorAction SilentlyContinue; Start-Process "$steam\steam.exe" 'run'; Start-Sleep -Milliseconds 700 }
function Stop-Fake { Set-Content "$steam\kill" 'x'; Start-Sleep -Milliseconds 700; Remove-Item "$steam\kill" }
function Fakes { @(Get-Process steam -ErrorAction SilentlyContinue | Where-Object Path -EQ "$steam\steam.exe").Count }
try {
    New-Item -ItemType Directory "$root\tools", "$a", $config, "$steam\config" -Force | Out-Null
    Set-Content "$root\tools\install_opensmash.ps1" ''; Copy-Item "$src\steam.ps1" $a; robocopy "$src\steam" "$a\steam" /E /XF *.exe *.log built.txt /NFL /NDL /NJH /NJS /NP | Out-Null
    # stand-in: runs until -shutdown (or longer: "deaf"), then writes its own list as Steam does
    Add-Type -OutputAssembly "$steam\steam.exe" -OutputType WindowsApplication -TypeDefinition 'using System.IO; using System.Threading; static class S { static void Main(string[] a) { string d = System.AppDomain.CurrentDomain.BaseDirectory;
        if (a.Length > 0 && a[0] == "-shutdown") { File.AppendAllText(d + "asked.txt", "x"); File.WriteAllText(d + "stop", ""); return; }
        File.Delete(d + "stop");
        for (int i = 0; i < 600 && !File.Exists(d + "kill"); i++) { if (File.Exists(d + "stop") && !File.Exists(d + "deaf")) { if (File.Exists(d + "own.vdf")) File.Copy(d + "own.vdf", File.ReadAllText(d + "list.txt"), true); return; } Thread.Sleep(100); } } }'
    [IO.File]::WriteAllText("$steam\list.txt", $list)
    $other = Entry 'Zelda ü' 'C:\Games\z.exe' 2147483999; $second = Entry 'Two' 'D:\two.exe' 5; $two = List $other $second

    Run -Account $user; $t = Get-Text
    Check ($code -eq 0 -and $t.StartsWith("`0shortcuts`0`00`0$([char]2)appid`0", "Ordinal") -and $t.Contains("$([char]1)AppName`0Super Smash Bros Ultimate`0")) 'no list yet: the entry is made'
    $id = [BitConverter]::ToUInt32($raw.GetBytes($t.Substring($t.IndexOf("appid`0", [StringComparison]::Ordinal) + 6, 4)), 0)
    Check ($id -ge 2147483648 -and (Get-Content $told -Raw) -eq "$(([uint64]$id -shl 32) -bor [uint64]33554432) OpenSmash-Steam $user`r`n") 'and Friends is told its game id'
    Check ($t.Contains($raw.GetString([Text.Encoding]::UTF8.GetBytes("Exe`0`"$exe`"`0")))) 'its program is the one in this folder, also with a special letter in the path'
    Check ((Get-FileHash "$config\grid\${id}_hero.png").Hash -eq (Get-FileHash "$src\steam\hero.png").Hash -and $t.Contains('smash.ico')) 'with its banner and icon'
    Check ((Get-Item $exe).Length -gt 200KB) 'and its helper was built'
    Run -Account $user; Check ($code -eq 0 -and (Get-Text) -ceq $t) 'a second time changes nothing'
    Run -Account $user -Remove; Check ($code -eq 0 -and (Get-Text) -ceq (List) -and -not (Test-Path $told) -and -not (Test-Path "$config\grid\${id}_hero.png")) 'taken away again, with its banner'

    Set-Text $two; Run -Account $user; $t = Get-Text
    Check ($code -eq 0 -and $t.StartsWith($two.Substring(0, $two.Length - 2), "Ordinal") -and $t.Contains("`02`0$([char]2)appid`0")) 'other games stay byte for byte, ours comes after them'
    Check ($raw.GetString([IO.File]::ReadAllBytes("$list.opensmash.bak")) -ceq $two) 'the list before is kept'
    Set-Content "$config\grid\${id}_hero.png" 'the player''s own'; Run -Account $user; $own = Get-Content "$config\grid\${id}_hero.png"
    Run -Account $user -Remove; Check ((Get-Text) -ceq $two -and $own -eq 'the player''s own' -and (Test-Path "$config\grid\${id}_hero.png")) 'taken away: the other games as before, and a banner of the player''s own stays'
    Remove-Item "$config\grid" -Recurse

    # Steam is open: closed once, its last list counts, opened again
    [IO.File]::WriteAllBytes("$steam\own.vdf", $raw.GetBytes((List $other $second (Entry 'New' 'E:\n.exe' 9)))); Start-Fake
    Run -Account $user -Game 0; $t = Get-Text
    Check ($code -eq 0 -and (Asked) -eq 1 -and $t.Contains("New`0") -and $t.Contains("`03`0$([char]2)appid`0")) 'Steam open: a game it saved while closing is kept too'
    Start-Sleep -Milliseconds 500; Check ((Fakes) -eq 1) 'and it is open again'
    Run -Account $user -Game 0; Check ($code -eq 0 -and (Asked) -eq 1) 'ready already: Steam is not closed again'
    Stop-Fake; Remove-Item "$steam\own.vdf"; Set-Text $two; Start-Fake
    Run -Account $user -Game 77; Check ($code -eq 12 -and (Asked) -eq 1 -and (Get-Text) -ceq $two -and $said -match 'game is running') 'a Steam game runs: nothing is closed or changed'
    New-Item -ItemType Directory "$box\race" | Out-Null; Copy-Item "$steam\steam.exe" "$box\race\mkw.exe"; Start-Process "$box\race\mkw.exe" 'run'; Start-Sleep -Milliseconds 700
    Run -Account $user; Check ($code -eq 12 -and (Asked) -eq 1 -and (Get-Text) -ceq $two -and $said -match 'game is running') 'Mario Kart runs, and Steam does not know it: nothing is closed or changed'
    Set-Content "$box\race\kill" 'x'; Start-Sleep -Milliseconds 700
    Set-Content "$steam\deaf" 'x'; Run -Account $user -Game 0
    Check ($code -eq 1 -and (Get-Text) -ceq $two -and $said -match 'did not close' -and (Fakes) -eq 1) 'Steam does not close: nothing is changed, nothing is killed'
    Remove-Item "$steam\deaf"; Stop-Fake
    [IO.File]::WriteAllText("$steam\own.vdf", 'strange'); Start-Fake; Run -Account $user -Game 0; Start-Sleep -Milliseconds 500
    Check ($code -eq 1 -and (Get-Text) -ceq 'strange' -and (Fakes) -eq 1) 'a list that turns out strange after closing: left alone, and Steam is opened again'
    Stop-Fake; Remove-Item "$steam\own.vdf"

    foreach ($odd in @('text', $two.Substring(0, $two.Length - 9), ($two + 'x'), "`0shortcuts`0`00`0$([char]5)a`0$([char]8)$([char]8)$([char]8)")) {
        Set-Text $odd; Run -Account $user; Check ($code -eq 1 -and (Get-Text) -ceq $odd) "a list of another form is left alone ($($odd.Length) bytes)" }

    # one made by hand, and one whose folder was moved
    Set-Content "$box\OpenSmash-Steam.exe" 'x'; $hand = List $other (Entry 'My Smash' "$box\OpenSmash-Steam.exe".Replace('ü', $raw.GetString([Text.Encoding]::UTF8.GetBytes('ü'))) 3000000000)
    Set-Text $hand; Run -Account $user; Check ($code -eq 0 -and (Get-Text) -ceq $hand -and (Get-Content $told -Raw).StartsWith("$(([uint64]3000000000 -shl 32) -bor [uint64]33554432) OpenSmash-Steam")) 'an entry set up by hand is used as it is, no second one'
    Run -Account $user -Remove; Check ($code -eq 0 -and (Get-Text) -ceq $hand) 'and is not taken away'
    $off = Entry 'Smash' 'Q:\old\steam\OpenSmash-Steam.exe' 3000000001; Set-Text (List $off $other); Run -Account $user; $t = Get-Text
    Check ($code -eq 0 -and $t.Contains("AppName`0Smash`0") -and -not $t.Contains('Q:\old') -and -not $t.Contains('Ultimate') -and $t.Contains($raw.GetString([Text.Encoding]::UTF8.GetBytes($exe)))) 'one whose program is gone becomes ours: no second one'

    # an entry made here whose folder is then moved: only the program's place changes, all that the player set stays
    Remove-Item $list, "$data\steam-made.txt", $told -ErrorAction SilentlyContinue; Set-Text (List $other); Run -Account $user; $t = Get-Text
    $mark = "$([char]1)LaunchOptions`0"; $own = $t.Replace("AppName`0Super Smash Bros Ultimate`0", "AppName`0Smash night`0").Replace("$mark`0", "$mark-x 1`0").Replace("`0tags`0$([char]8)", "`0tags`0$([char]1)0`0favorite`0$([char]8)")
    $enc = $raw.GetString([Text.Encoding]::UTF8.GetBytes("$a\steam")); $gone = $own.Replace($enc, 'Q:\old\steam'); Set-Text $gone
    (Get-Content "$data\steam-made.txt" -Encoding UTF8).Replace($exe, 'Q:\old\steam\OpenSmash-Steam.exe') | Set-Content "$data\steam-made.txt" -Encoding UTF8
    Run -Account $user; Check ($code -eq 0 -and (Get-Text) -ceq $own) 'a moved folder: the entry shows the new place; name, options, favorite and id stay'
    # the same program added by hand too: Restore takes ours only
    $hand2 = Entry 'By hand' "$enc\OpenSmash-Steam.exe" 3000000002; $both = $own.Substring(0, $own.Length - 2) + "`02`0$hand2" + [char]8 + [char]8; Set-Text $both
    Run -Account $user -Remove; Check ($code -eq 0 -and (Get-Text) -ceq (List $other $hand2)) 'an entry of this very program that the player made by hand is not taken away'
    # while Steam closes, its last list has ours changed to another program
    Set-Text $two; Run -Account $user; [IO.File]::WriteAllBytes("$steam\own.vdf", $raw.GetBytes((List $other $hand2))); Start-Fake; Run -Account $user -Remove -Game 0
    Check ($code -eq 0 -and (Get-Text) -ceq (List $other $hand2)) 'ours is gone from the list that Steam writes at its end: nothing else is taken instead'
    Start-Sleep -Milliseconds 500; Stop-Fake; Remove-Item "$steam\own.vdf"
    Set-Text $two; $had = Asked; Start-Fake; Run -Account $user -Game 0 -Later 77; Check ($code -eq 12 -and (Asked) -eq $had -and (Get-Text) -ceq $two -and $said -match 'meanwhile') 'a game started while it asked: Steam is not closed'; Stop-Fake
    Set-Text (List $other ((Entry 'S' 'X:\OpenSmash-Steam.exe' 7).Substring(11))); $t = Get-Text; Run -Account $user; Check ($code -eq 1 -and (Get-Text) -ceq $t) 'an entry of ours without its number: the list is left alone'
    $lock = $null; Set-Text $two; $lock = [IO.File]::Open($list, 'Open', 'Read', 'Read'); Run -Account $user; $lock.Dispose()
    Check ($code -eq 1 -and (Get-Text) -ceq $two -and $said -match 'as it was') 'the list cannot be replaced: it stays whole, and that is said'
    # two accounts on one PC
    New-Item -ItemType Directory "$steam\userdata\55\config" -Force | Out-Null; Run -Account $user; Run -Account 55; $lines = @(Get-Content $told)
    Check ($lines.Count -eq 2 -and $lines[0].EndsWith(" $user") -and $lines[1].EndsWith(' 55')) 'a second Steam account gets an entry of its own'
    Run -Account 55 -Remove; Check ($code -eq 0 -and (Get-Text) -ceq $two -and $raw.GetString([IO.File]::ReadAllBytes("$steam\userdata\55\config\shortcuts.vdf")) -ceq (List) -and -not (Test-Path $told)) 'and Restore takes both away'

    # two OpenSmash folders on this PC: each takes away its own only
    $a1 = $a; $b1 = "$box\Second\friends_addon"; New-Item -ItemType Directory $b1 -Force | Out-Null; robocopy $a1 $b1 /E /NFL /NDL /NJH /NJS /NP | Out-Null; $exe2 = "$b1\steam\OpenSmash-Steam.exe"
    Remove-Item $list, "$data\steam-made.txt", $told -ErrorAction SilentlyContinue; Set-Text $two; Run -Account $user; $one = Get-Text; $tell = Get-Content $told -Raw; $note = Get-Content "$data\steam-made.txt" -Raw
    $a = $b1; Run -Account $user; $c1 = $code; Run -Account $user -Remove; $a = $a1
    Check ($c1 -eq 0 -and $code -eq 0 -and (Get-Text) -ceq $one -and (Get-Content $told -Raw) -ceq $tell -and (Get-Content "$data\steam-made.txt" -Raw) -ceq $note) 'a second folder uses the first one''s entry; its Restore leaves entry, note and Friends'' line'
    Move-Item "$a1\steam" "$a1\away"; $a = $b1; $id1 = [regex]::Match($note, '^\S+ (\d+)').Groups[1].Value
    $e2 = Entry 'Second' ($raw.GetString([Text.Encoding]::UTF8.GetBytes($exe2))) 3100000000; $enc1 = $one.Substring($two.Length - 2); $enc1 = $enc1.Substring(3, $enc1.Length - 5); Set-Text (List $other $second $enc1 $e2)
    Add-Content "$data\steam-made.txt" "$user 3100000000 $exe2" -Encoding UTF8; Set-Content $told "$(([uint64]3100000000 -shl 32) -bor [uint64]33554432) OpenSmash-Steam $user" -Encoding ASCII; Copy-Item "$b1\steam\hero.png" "$config\grid\3100000000_hero.png"
    Run -Account $user; $c1 = $code; $t = Get-Text; Run -Account $user -Remove; $a = $a1; Move-Item "$a1\away" "$a1\steam"
    Check ($c1 -eq 0 -and $t -ceq (List $other $second $enc1 $e2) -and $code -eq 0 -and (Get-Text) -ceq $one -and (Get-Content $told -Raw) -ceq $tell -and (Get-Content "$data\steam-made.txt" -Raw) -ceq $note) 'each has its own: Restore of the second takes only that, and Friends goes on with the first'
    Check ((Test-Path "$config\grid\${id1}_hero.png") -and -not (Test-Path "$config\grid\3100000000_hero.png")) 'the first one''s banner stays'
    Run -Account $user -Remove; Check ($code -eq 0 -and (Get-Text) -ceq $two -and -not (Test-Path $told) -and -not (Test-Path "$data\steam-made.txt")) 'and the first one''s own Restore takes the rest'

    # the first folder's entry is one that works and that Friends did not make: no record. The second folder's Restore leaves the line
    Set-Text $one; Set-Content $told $tell -NoNewline -Encoding ASCII; $a = $b1; Run -Account $user -Remove; $a = $a1; Check ($code -eq 0 -and (Get-Content $told -Raw) -ceq $tell -and (Get-Text) -ceq $one) 'an entry that nobody here made: Restore of another folder leaves Friends'' line'
    Set-Content $told "99 OpenSmash-Steam 77" -Encoding ASCII; Add-Content $told $tell -NoNewline -Encoding ASCII; Run -Account $user -Remove; Check ($code -eq 0 -and (Get-Content $told -Raw) -eq "99 OpenSmash-Steam 77`r`n" -and (Get-Text) -ceq $one) 'its own folder''s takes only its own line'

    # two entries with one number, and a setup that was stopped between the note of whose entry it is and the list
    Remove-Item $list, "$data\steam-made.txt", $told -ErrorAction SilentlyContinue; Set-Text (List $second (Entry 'Same number' 'D:\three.exe' 5)); $t = Get-Text; Run -Account $user; Check ($code -eq 1 -and (Get-Text) -ceq $t) 'two entries with one number: the list is left alone'
    Set-Text $two; Run -Account $user; $t = Get-Text; Set-Text $two; Run -Account $user; Check ($code -eq 0 -and (Get-Text) -ceq $t -and @(Get-Content "$data\steam-made.txt").Count -eq 1) 'noted, but not in the list yet (the power went): it is put in, once'
    # Restore while the list cannot be written: it stays, and is still known as made here
    $t = Get-Text; $lock = [IO.File]::Open($list, 'Open', 'Read', 'Read'); Run -Account $user -Remove; $lock.Dispose(); Check ($code -eq 1 -and (Get-Text) -ceq $t -and (Test-Path "$data\steam-made.txt")) 'Restore cannot write the list: it says so, and a later one still knows what is ours'
    # the helper is changed but cannot be put in place
    Set-Content "$a\steam\built.txt" 'older'; $h0 = (Get-FileHash $exe).Hash; $null = New-Item -ItemType Directory "$exe.old\x" -Force; $lock = [IO.File]::Open($exe, 'Open', 'Read', 'Read'); Run -Account $user; $lock.Dispose()
    Check ($code -eq 1 -and $said -match 'folder occupies' -and (Test-Path -LiteralPath "$exe.old\x" -PathType Container) -and (Get-FileHash $exe).Hash -eq $h0) 'a new helper that cannot be put in place: the one before stays'
    Remove-Item "$exe.old" -Recurse -Force -ErrorAction SilentlyContinue; Run -Account $user; Check ($code -eq 0 -and (Get-Content "$a\steam\built.txt" -TotalCount 1) -ne 'older') 'and the next time it goes in'; Run -Account $user -Remove
    # OpenSmash itself was in Steam, twice, and an older Friends: one entry is left, and it is ours
    $first = Entry 'OpenSmash' 'D:\Smash\OpenSmash.exe' 2900000001; $again = Entry 'Smash Bros' 'E:\Old\OpenSmash.exe' 2900000002
    Set-Text (List $other $first $second $again); Run -Account $user; $t = Get-Text; $mine = $raw.GetString([Text.Encoding]::UTF8.GetBytes($exe))
    Check ($code -eq 0 -and $t.StartsWith((List $other).Substring(0, (List $other).Length - 2), 'Ordinal') -and $t.Contains($second) -and [regex]::Matches($t, 'appid').Count -eq 3 -and $t.Contains($mine) -and $t.Contains("AppName`0Super Smash Bros Ultimate`0") -and -not $t.Contains('OpenSmash.exe') -and (Get-Content $told -Raw).StartsWith("$(([uint64]2900000001 -shl 32) -bor [uint64]33554432) ")) 'the original OpenSmash is replaced: one entry, with its number, and the other games stay'
    Check ($raw.GetString([IO.File]::ReadAllBytes("$list.opensmash.bak")) -ceq (List $other $first $second $again)) 'and the list before is kept'
    Run -Account $user; Check ($code -eq 0 -and (Get-Text) -ceq $t) 'a second time changes nothing there'
    $late = $t.Substring(0, $t.Length - 2) + "`03`0$again" + [char]8 + [char]8; Set-Text $late; Run -Account $user; Check ($code -eq 0 -and (Get-Text) -ceq $t) 'the original added again beside ours: only ours is left'
    $here0 = "$box\Was"; New-Item -ItemType Directory $here0 -Force | Out-Null; Set-Content "$here0\OpenSmash.exe" 'x'; $w = $raw.GetString([Text.Encoding]::UTF8.GetBytes("$here0\OpenSmash.exe"))
    Run -Account $user -Remove; Set-Text (List $other (Entry 'OpenSmash' $w 2900000003)); Run -Account $user; $c1 = $code; Run -Account $user -Remove; $t = Get-Text
    Check ($c1 -eq 0 -and $code -eq 0 -and $t.Contains($w) -and -not $t.Contains('OpenSmash-Steam') -and -not (Test-Path $told)) 'Restore: OpenSmash is back in Steam as it was before Friends'
    Set-Content "$a\version.txt" '3.7.0'; $o = "$box\Older\friends_addon"; New-Item -ItemType Directory "$o\steam" -Force | Out-Null; Set-Content "$o\version.txt" '3.4.0'; Set-Content "$o\steam\OpenSmash-Steam.exe" 'x'; $w = $raw.GetString([Text.Encoding]::UTF8.GetBytes("$o\steam\OpenSmash-Steam.exe"))
    Set-Text (List $other (Entry 'Smash' $w 2900000004)); Run -Account $user; $t = Get-Text; Check ($code -eq 0 -and $t.Contains($mine) -and -not $t.Contains($w) -and [regex]::Matches($t, 'appid').Count -eq 2) 'an older Friends in another folder is replaced'
    Set-Content "$o\version.txt" '3.7.0'; Set-Text (List $other (Entry 'Smash' $w 2900000004)); $t = Get-Text; Run -Account $user; Check ($code -eq 0 -and (Get-Text) -ceq $t) 'one of the same version stays'; Remove-Item "$a\version.txt"
    # Steam is open and this may not close it
    Set-Text $two; $had = Asked; Start-Fake; Run -Account $user -Quiet -Game 0; Check ($code -eq 11 -and (Asked) -eq $had -and (Get-Text) -ceq $two) 'quiet: Steam is open, so nothing is closed or changed, and it says so'
    Stop-Fake; Run -Account $user -Quiet -Game 0; Check ($code -eq 0 -and (Get-Text).Contains($mine)) 'quiet, and Steam is closed: it goes in'
    Start-Fake; Run -Account $user -Quiet -Game 0; Check ($code -eq 0 -and (Asked) -eq $had) 'quiet, and all is well: nothing to do'; Stop-Fake
    # everybody who signs in to Steam here
    Remove-Item $list, "$data\steam-made.txt", $told, "$steam\userdata\55\config\shortcuts.vdf" -ErrorAction SilentlyContinue; New-Item -ItemType Directory "$steam\userdata\56\config" -Force | Out-Null
    $both = "`"users`"`n{`n`"$(76561197960265728 + $user)`"`n{`n`"MostRecent`"`t`t`"1`"`n}`n`"$(76561197960265728 + 55)`"`n{`n`"MostRecent`"`t`t`"0`"`n}`n}"; [IO.File]::WriteAllText("$steam\config\loginusers.vdf", $both)
    Run -Account -1 -Quiet; $n55 = "$steam\userdata\55\config\shortcuts.vdf"
    if ([int](Get-ItemProperty 'HKCU:\Software\Valve\Steam\ActiveProcess' -ErrorAction SilentlyContinue).ActiveUser) { 'somebody is signed in to the real Steam: the made-up accounts were not all tested' }
    else { Check ($code -eq 0 -and (Get-Text).Contains($mine) -and (Test-Path $n55) -and -not (Test-Path "$steam\userdata\56\config\shortcuts.vdf") -and @(Get-Content $told).Count -eq 2) 'every account that signed in here gets it, no other' }
    Remove-Item $n55, "$data\steam-made.txt", $told, "$steam\config\loginusers.vdf" -ErrorAction SilentlyContinue; Set-Text $two
    # which account
    Remove-Item $list; Run -Account 0; Check ($code -eq 1 -and $said -match 'signed in' -and -not (Test-Path $list)) 'nobody signed in yet: said, nothing made'
    [IO.File]::WriteAllText("$steam\config\loginusers.vdf", "`"users`"`n{`n`"76561197960265800`"`n{`n`"MostRecent`"`t`t`"0`"`n}`n`"$(76561197960265728 + $user)`"`n{`n`"MostRecent`"`t`t`"1`"`n}`n}")
    Run -Account 0; Check ($code -eq 0 -and (Test-Path $list)) 'Steam closed: the account used last'
    if ($Real) { $t = $raw.GetString([IO.File]::ReadAllBytes($Real)); Set-Text $t; Run -Account $user; $more = (Get-Text).Length - $t.Length; Run -Account $user -Remove; Check ((Get-Text) -ceq $t) "a real list comes back whole ($more bytes added and taken away)" }

    # the helper: opens friends.ps1, stays while the launcher runs, and ends after it
    Add-Type -OutputAssembly "$root\OpenSmash.exe" -OutputType WindowsApplication -TypeDefinition 'static class L { static void Main() { System.Threading.Thread.Sleep(5000); } }'
    Set-Content "$a\friends.ps1" 'Add-Content (Join-Path $PSScriptRoot "opened.txt") x; Start-Process (Join-Path $PSScriptRoot "..\OpenSmash.exe")'
    $busy = [Threading.Mutex]::new($false, 'Local\OpenSmashFriendsSteam')
    if (-not $busy.WaitOne(0)) { 'the player''s own Steam entry runs: the helper was not tested' }
    else {
        $busy.ReleaseMutex(); $busy.Dispose(); $w = [Diagnostics.Stopwatch]::StartNew()
        $h = Start-Process $exe -PassThru; Start-Sleep 4; $second = Start-Process $exe -PassThru; $null = $second.WaitForExit(3000)
        Check (-not $h.HasExited -and $second.HasExited -and (Get-Content "$a\opened.txt").Count -eq 1) 'the helper opens OpenSmash once, also when Play is pressed twice'
        Set-Content "$data\steam.asked" ''; $env:OPENSMASH_FRIENDS_DIR = $data
        Check ($h.WaitForExit(12000) -and $w.Elapsed.TotalSeconds -gt 5) "and ends after the launcher ($([int]$w.Elapsed.TotalSeconds) s)"
        $w.Restart(); $h = Start-Process $exe -PassThru; $null = $h.WaitForExit(12000); $env:OPENSMASH_FRIENDS_DIR = $null
        Check ($h.HasExited -and $w.Elapsed.TotalSeconds -lt 10 -and (Get-Content "$a\opened.txt").Count -eq 1 -and -not (Test-Path "$data\steam.asked")) 'asked for by Friends after OpenSmash was closed: it opens nothing'
    }
}
finally {
    Set-Content "$steam\kill" 'x' -ErrorAction SilentlyContinue; Start-Sleep 1
    Remove-Item $box -Recurse -Force -ErrorAction SilentlyContinue
}
if ($bad) { "$bad FAILED"; exit 1 }
'ALL PASS'
