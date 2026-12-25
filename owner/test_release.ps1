# release.ps1 with a made-up repository, a made-up GitHub (a gh that only writes down what it is asked) and a key made for this
# test. Nothing goes to the network.
$ErrorActionPreference = 'Stop'
$env:PSModulePath = "$env:ProgramFiles\WindowsPowerShell\Modules;$env:SystemRoot\system32\WindowsPowerShell\v1.0\Modules"
$box = Join-Path ([IO.Path]::GetTempPath()) "friends release $PID"; $repo = "$box\my repo"; $key = "$box\secret\private.pem"; $script:bad = 0
function Check($ok, $what) { if ($ok) { "PASS $what" } else { "FAIL $what  [$script:code $script:said]"; $script:bad++ } }
function Release([string]$typed, [string[]]$a) { $ErrorActionPreference = 'Continue'; $script:said = ($typed | & powershell -NoProfile -ExecutionPolicy Bypass -File "$repo\owner\release.ps1" @a -Key $key 2>&1 | ForEach-Object { "$_" }) -join ' | '; $script:code = $LASTEXITCODE }
# what tests\foundation.py leaves behind when everything passed, for the files as they are now
function Pass-Foundation {
    & powershell -NoProfile -ExecutionPolicy Bypass -File "$repo\friends_addon\update.ps1" -List | Out-Null
    $l = [string[]]@([IO.File]::ReadAllLines("$repo\friends_addon\files.txt") | Where-Object { $_ -and -not $_.EndsWith('version.txt') }); [Array]::Sort($l, [StringComparer]::Ordinal)
    New-Item -ItemType Directory "$repo\owner\out" -Force | Out-Null
    [IO.File]::WriteAllText("$repo\owner\out\foundation.txt", [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes($l -join "`n"))).Replace('-', '').ToLowerInvariant())
}
function Save($what) { $ErrorActionPreference = 'Continue'; & git.exe -C $repo add -A 2>$null; & git.exe -C $repo -c user.name=t -c user.email=t@t commit -q -m $what 2>$null | Out-Null }
function Asked { if (Test-Path "$box\gh.txt") { @(Get-Content "$box\gh.txt") } else { @() } }
try {
    New-Item -ItemType Directory $repo, "$box\bin" -Force | Out-Null
    foreach ($d in 'friends_addon', 'owner') { robocopy "$(Split-Path $PSScriptRoot)\$d" "$repo\$d" /E /XD bin obj out app kept work __pycache__ /NFL /NDL /NJH /NJS /NP | Out-Null }
    Copy-Item "$(Split-Path $PSScriptRoot)\.git*" $repo -Exclude .git
    # The fixture starts before the first signed release, even when run from a configured later version.
    [IO.File]::WriteAllText("$repo\friends_addon\version.txt", "3.0.0`r`n")
    [IO.File]::WriteAllText("$repo\friends_addon\update_source.json", '{"repo":"","keys":[]}')
    Set-Content "$box\bin\gh.cmd" "@echo %*>>`"$box\gh.txt`"" -Encoding ASCII
    $env:PATH = "$box\bin;$env:PATH"; $env:OPENSMASH_FRIENDS_KEY_PASS = 'a test password'
    if ((Get-Command gh -ErrorAction Stop).Source -ne "$box\bin\gh.cmd") { throw "test gh was not selected" }
    & git.exe init -q --bare "$box\origin.git"; & git.exe -C $repo init -q -b main; & git.exe -C $repo remote add origin "$box\origin.git"
    Set-Content "$box\notes.txt" "Voice is clearer.`r`nMore." -Encoding UTF8
    Release '' '-Version', '3.0.1', '-Notes', "$box\notes.txt"; Check ($code -eq 1 -and $said -match '-Setup') 'no key yet: it says what to do first'
    $keep = $key; $key = "$repo\owner\private.pem"; Release '' '-Setup', 'someone/some-game'; Check ($code -eq 1 -and $said -match 'outside' -and -not (Test-Path $key)) 'a private key inside the repository is refused'; $key = $keep
    Release '' '-Setup', 'someone/some-game'
    $j = Get-Content "$repo\friends_addon\update_source.json" -Raw | ConvertFrom-Json; $pem = Get-Content $key -Raw
    Check ($code -eq 0 -and $j.repo -eq 'someone/some-game' -and $j.keys.Count -eq 1 -and $pem -match 'BEGIN ENCRYPTED PRIVATE KEY') 'set up: an encrypted key outside, its public half in the add-on'
    Release '' '-Setup', 'someone/some-game'; Check ($code -eq 0 -and (Get-Content $key -Raw) -ceq $pem -and @((Get-Content "$repo\friends_addon\update_source.json" -Raw | ConvertFrom-Json).keys).Count -eq 1) 'set up again: the same key'
    $env:OPENSMASH_FRIENDS_KEY_PASS = ''; Release '' '-Setup', 'someone/some-game'; Check ($code -eq 0 -and $said -notmatch 'Password of' -and -not ([Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes("$key.pass")).Contains('a test password'))) 'the password is remembered on this PC, and not readable'; $env:OPENSMASH_FRIENDS_KEY_PASS = 'a test password'
    Release '' '-Tried', '-Publish'; Check ($code -eq 1 -and $said -match 'sign it first') 'the list of tried versions: not without a signature'
    Release '' '-Tried'; $l = "$repo\owner\out\versions"; Check ($code -eq 0 -and $said -match 'signature good' -and (Test-Path "$l\versions.sig") -and -not (Asked)) 'it is signed, and nothing goes out'
    Release 'no' '-Tried', '-Publish'; Check ($code -eq 1 -and $said -match 'stopped by you' -and -not (Asked)) 'published only after a yes'
    Release "$((Get-Content "$l\versions.json" -Raw | ConvertFrom-Json).number)" '-Tried', '-Publish'; Check ($code -eq 0 -and (Asked)[-1] -match 'release upload versions .*versions\.json.*versions\.sig.* --clobber') 'then both files go up together'; Remove-Item "$box\gh.txt" -ErrorAction SilentlyContinue
    Release '' '-Version', '2.9.9', '-Notes', "$box\notes.txt"; Check ($code -eq 1 -and $said -match 'never go back') 'a lower version is refused'
    Release '' '-Version', '3.0.1', '-Notes', "$box\notes.txt"; Check ($code -eq 1 -and $said -match 'foundation test' -and -not (Test-Path "$repo\owner\out\3.0.1\update.json")) 'files that have not passed the foundation test: no release'
    Pass-Foundation
    $env:OPENSMASH_FRIENDS_KEY_PASS = 'another password'; Release '' '-Version', '3.0.1', '-Notes', "$box\notes.txt"; Check ($code -eq 1 -and $said -match 'wrong password') 'a wrong password: nothing is signed'; $env:OPENSMASH_FRIENDS_KEY_PASS = 'a test password'
    Release '' '-Version', '3.0.1', '-Notes', "$box\notes.txt"; $out = "$repo\owner\out\3.0.1"; $first = (Get-FileHash "$out\OpenSmash_FriendsAddon.zip").Hash
    Check ($code -eq 0 -and $said -match 'signature good' -and (Get-Content "$out\update.json" -Raw | ConvertFrom-Json).sha256 -eq $first) "made and signed, and read with the players' own code ($((Get-Item "$out\OpenSmash_FriendsAddon.zip").Length) bytes)"
    Add-Type -AssemblyName System.IO.Compression.FileSystem; $z = [IO.Compression.ZipFile]::OpenRead("$out\OpenSmash_FriendsAddon.zip"); $names = $z.Entries.FullName; $z.Dispose()
    Check (-not ($names -match '^(?!friends_addon/)|/owner/|\.pem$|friends\.json$')) "no key and nothing of the owner in it ($($names.Count) files)"
    Release '' '-Version', '3.0.1', '-Notes', "$box\notes.txt"; Check ($code -eq 1 -and $said -match 'made already' -and (Get-FileHash "$out\OpenSmash_FriendsAddon.zip").Hash -eq $first) 'a version that is made is not made again over it'
    Release '3.0.1' '-Version', '3.0.1', '-Publish'; Check ($code -eq 1 -and -not (Asked)) 'not committed: not published'
    Save 'one'; $where = & git.exe -C $repo status --porcelain --ignored; Check (-not (& git.exe -C $repo ls-files | Select-String 'pem|owner/out|/obj/')) 'no key, no package and no leftovers in the repository'
    Release '3.0.1' '-Version', '3.0.1', '-Publish'; Check ($code -eq 1 -and -not (Asked)) 'not pushed: not published'
    & git.exe -C $repo push -q origin main 2>$null
    Release 'yes' '-Version', '3.0.1', '-Publish'; Check ($code -eq 1 -and $said -match 'stopped by you' -and -not (Asked)) 'the version was not typed: not published'
    & git.exe -C $repo checkout -q -b try 2>$null; Release '3.0.1' '-Version', '3.0.1', '-Publish'; Check ($code -eq 1 -and $said -match 'branch main' -and -not (Asked)) 'another branch than main: not published'; & git.exe -C $repo checkout -q main 2>$null
    Release '3.0.1' '-Version', '3.0.1', '-Publish'; $g = Asked
    Check ($code -eq 0 -and $g.Count -eq 2 -and $g[0] -match '^release create "?v3\.0\.1"? .*--draft .*OpenSmash_FriendsAddon\.zip.*update\.json.*update\.sig' -and $g[1] -match '^release edit "?v3\.0\.1"? .*--draft=false --latest') 'published: a draft with all three files first, then for everybody'
    & git.exe clone -q -b main "$box\origin.git" "$box\copy" 2>$null; $wrong = @(Get-Content "$box\copy\friends_addon\files.txt" | Where-Object { $_ -and (Get-FileHash -LiteralPath "$box\copy\friends_addon\$($_.Substring(66))").Hash -ne $_.Substring(0, 64) })
    Check ($wrong.Count -eq 0) "a copy out of Git has the very same files $wrong"
    [IO.File]::AppendAllText("$repo\friends_addon\core\Talk.cs", "`n"); Save 'two'; & git.exe -C $repo push -q origin main 2>$null; Remove-Item "$box\gh.txt"
    Release '3.0.1' '-Version', '3.0.1', '-Publish'; Check ($code -eq 1 -and $said -match 'changed since' -and -not (Asked)) 'the source changed after the package was made: not published'
    # a file that only lies on the owner's PC; a key that the players of the release before do not know
    & git.exe -C $repo tag v3.0.1 HEAD~1 2>$null; & git.exe -C $repo push -q origin v3.0.1 2>$null; [IO.File]::AppendAllText("$repo\.git\info\exclude", "`nfriends_addon/core/Mine.cs`n"); Set-Content "$repo\friends_addon\core\Mine.cs" '// mine'
    Pass-Foundation; Release '' '-Version', '3.0.2', '-Notes', "$box\notes.txt"; Save 'three'; & git.exe -C $repo push -q origin main 2>$null
    Release '3.0.2' '-Version', '3.0.2', '-Publish'; Check ($code -eq 1 -and $said -match 'not in the repository: core\\Mine\.cs' -and -not (Asked)) 'a file in the package that is not in the repository: not published'; Remove-Item "$repo\friends_addon\core\Mine.cs"
    $keep = $key; $key = "$box\secret\second.pem"; Release '' '-Setup', 'someone/some-game'; Pass-Foundation; Release '' '-Version', '3.0.3', '-Notes', "$box\notes.txt"; Save 'four'; & git.exe -C $repo push -q origin main 2>$null
    Release '3.0.3' '-Version', '3.0.3', '-Publish'; Check ($code -eq 1 -and $said -match 'do not trust the key' -and -not (Asked)) 'signed with a key that the players of the release before do not know: not published'; $key = $keep
    Release '' '-Withdraw', '3.0.1'; Check ($code -eq 1 -and -not (Asked)) 'withdraw asks first'
    Release '3.0.1' '-Withdraw', '3.0.1'; Check ($code -eq 0 -and "$(Asked)" -match 'release edit "?v3\.0\.1"? .*--prerelease --latest=false') 'withdrawn: nobody is offered it'
}
catch { "FAIL stopped: $_ $($_.ScriptStackTrace)"; $bad++ }
finally { Remove-Item $box -Recurse -Force -ErrorAction SilentlyContinue }
if ($bad) { "$bad FAILED"; exit 1 } else { 'ALL PASS' }
