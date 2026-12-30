# Releases of OpenSmash Friends, for its owner. RELEASES.md says how. Nothing goes to GitHub without -Publish or -Withdraw, and
# both ask first. The private key never leaves its file: only signatures are made with it.
#   -Setup owner/name            once: makes the signing key, and writes the GitHub place and the public key into the add-on
#   -Version 3.1.0 -Notes x.md   sets the version and makes the signed package in out\3.1.0
#   -Version 3.1.0 -Publish      after commit and push to main: publishes that package
#   -Withdraw 3.1.0              nobody is offered that release any more
#   -Tried                       signs friends_addon\versions.json, the game versions that were tried with Friends, into out\versions
#   -Tried -Publish              players get that list within the hour: a version on it with "ok": true goes in by itself
#   -ChangeKey                   with -Version: the signing key is one that the new version itself does not trust any more
param([string]$Setup, [string]$Version, [string]$Notes, [switch]$Publish, [switch]$ChangeKey, [string]$Withdraw, [switch]$Tried, [string]$Key = (Join-Path $HOME 'OpenSmash Friends signing\private.pem'))
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot; $repoRoot = Split-Path $here; $addon = Join-Path $repoRoot 'friends_addon'
$source = Join-Path $addon 'update_source.json'
$powershell = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"
function Stop-With($m) { "NOT DONE: $m"; exit 1 }
function Sign { & dotnet run --project (Join-Path $here 'Sign') -c Release -v q -- @args; if ($LASTEXITCODE) { exit 1 } }
function Ask-Git { $ErrorActionPreference = 'Continue'; $o = @(& git.exe -C $repoRoot @args 2>$null); if ($LASTEXITCODE) { Stop-With "git $args" }; $o }
function Write-Inventory { $o = @(& $powershell -NoProfile -ExecutionPolicy Bypass -File "$addon\update.ps1" -List); if ($LASTEXITCODE -or -not (Test-Path "$addon\files.txt")) { Stop-With "files.txt was not written: $o" }; $o }
# (tests\foundation.py wrote down which files passed it: these very ones have to be)
function Test-Foundation {
    $lines = [string[]]@([IO.File]::ReadAllLines("$addon\files.txt") | Where-Object { $_ -and -not $_.EndsWith('version.txt') }); [Array]::Sort($lines, [StringComparer]::Ordinal)
    $sha = [Security.Cryptography.SHA256]::Create(); $is = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($lines -join "`n"))).Replace('-', '').ToLowerInvariant()
    if (-not (Test-Path "$here\out\foundation.txt") -or (Get-Content "$here\out\foundation.txt" -Raw).Trim() -ne $is) { Stop-With 'these files have not passed the foundation test: python friends_addon\tests\foundation.py <OpenSmash folder>' }
}
$change = @(if ($ChangeKey) { 'changekey' })
function Set-Source($repo, $keys) { [IO.File]::WriteAllText($source, "{`n  `"repo`": `"$repo`",`n  `"keys`": [" + (($keys | ForEach-Object { "`"$_`"" }) -join ', ') + "]`n}`n") }

if ($Setup) {
    if ($Setup -notmatch '^[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9_.-]{1,100}$') { Stop-With 'write it as owner/name, as in github.com/owner/name' }
    if ([IO.Path]::GetFullPath($Key).StartsWith([IO.Path]::GetFullPath($repoRoot) + '\', 'OrdinalIgnoreCase')) { Stop-With 'keep the private key outside of this folder' }
    $said = @(Sign $(if (Test-Path -LiteralPath $Key) { 'public' } else { 'newkey' }) $Key)
    $public = ($said -match '^KEY ')[0]; if (-not $public) { $said; exit 1 }
    $old = Get-Content $source -Raw | ConvertFrom-Json
    Set-Source $Setup @(@($public.Substring(4)) + @($old.keys) | Where-Object { $_ } | Select-Object -Unique)
    Write-Inventory
    "Updates come from github.com/$Setup. The private key is in $Key : copy that file to a USB stick, and keep its password apart from it."
    exit 0
}
if ($Withdraw) {
    if ($Withdraw -notmatch '^\d+\.\d+\.\d+$') { Stop-With 'which version? For example 3.1.0' }
    $repo = (Get-Content $source -Raw | ConvertFrom-Json).repo
    if ((Read-Host "Nobody is offered Friends $Withdraw any more. Who has it keeps it until you publish a higher version. Type $Withdraw to do it") -ne $Withdraw) { Stop-With 'stopped by you' }
    & gh release edit "v$Withdraw" --repo $repo --prerelease --latest=false; exit $LASTEXITCODE
}
if ($Tried) {
    $list = "$here\out\versions"; $repo = (Get-Content $source -Raw | ConvertFrom-Json).repo
    if (-not $Publish) { Sign 'list' $addon $list $Key; "Ready in $list. To hand it out: release.ps1 -Tried -Publish"; exit 0 }
    if (-not (Test-Path "$list\versions.sig") -or (Get-FileHash "$list\versions.json").Hash -ne (Get-FileHash "$addon\versions.json").Hash) { Stop-With 'sign it first: release.ps1 -Tried' }
    $n = (Get-Content "$list\versions.json" -Raw | ConvertFrom-Json).number
    if ((Read-Host "Everyone with Friends goes by list $n from github.com/$repo. Type $n to publish it") -ne "$n") { Stop-With 'stopped by you' }
    $ErrorActionPreference = 'Continue'
    & gh release view versions --repo $repo 2>$null | Out-Null
    if ($LASTEXITCODE) { & gh release create versions --repo $repo --title 'Game versions that were tried with Friends' --notes 'Friends reads this list by itself. There is nothing to download here.' --prerelease --latest=false; if ($LASTEXITCODE) { exit 1 } }
    & gh release upload versions "$list\versions.json" "$list\versions.sig" --repo $repo --clobber; exit $LASTEXITCODE
}
if ($Version -notmatch '^\d{1,4}\.\d{1,4}\.\d{1,4}$') { Stop-With 'which version? For example -Version 3.1.0 -Notes notes.md' }
$out = Join-Path $here "out\$Version"
$now = [version](Get-Content "$addon\version.txt" -TotalCount 1).Trim()
if (-not $Publish) {
    if ([version]$Version -lt $now) { Stop-With "players never go back: take a higher version than $now" }
    if (-not $Notes -or -not (Test-Path -LiteralPath $Notes)) { Stop-With 'write what is new into a text file, and name it with -Notes' }
    if (-not (Get-Content $source -Raw | ConvertFrom-Json).keys) { Stop-With 'run release.ps1 -Setup owner/name once first' }
    if (Test-Path "$out\signer.txt") { Stop-With "$Version is made already ($out). Take a higher version, or delete that folder yourself if nobody got it" }
    [IO.File]::WriteAllText("$addon\version.txt", "$Version`r`n")
    Remove-Item "$addon\files.txt" -Force -ErrorAction SilentlyContinue   # (an old list never passes for this one)
    Write-Inventory
    Test-Foundation
    Sign 'make' $addon $out $Key (Resolve-Path -LiteralPath $Notes).Path @change
    & (Join-Path $here 'build_setup.ps1') -Package (Join-Path $out 'OpenSmash_FriendsAddon.zip') -Output (Join-Path $out 'LuminaPlaySetup.exe')
    "Ready in $out. Try it on your own PC, commit and push to main, then: release.ps1 -Version $Version -Publish"
    exit 0
}
# only what is on main, looked at once more, and only after a yes
if (-not (Test-Path "$out\update.json") -or -not (Test-Path "$out\OpenSmash_FriendsAddon.zip") -or -not (Test-Path "$out\LuminaPlaySetup.exe")) { Stop-With "make the signed ZIP and guided Setup.exe first: release.ps1 -Version $Version -Notes notes.md" }
if ("$(Ask-Git rev-parse --abbrev-ref HEAD)" -ne 'main') { Stop-With 'releases are made from the branch main' }
if (Ask-Git status --porcelain) { Stop-With 'commit everything first' }
$null = Ask-Git fetch origin main
$head = "$(Ask-Git rev-parse HEAD)"
if ($head -ne "$(Ask-Git rev-parse origin/main)") { Stop-With 'push main to GitHub first (or pull)' }
if ("$now" -ne $Version) { Stop-With "version.txt says $now" }
Sign 'check' $addon $out @change
# (the players who have the release before must trust this key: what that one trusts stands in it)
$null = Ask-Git fetch origin --tags
$last = Ask-Git tag -l 'v*' | Where-Object { $_ -match '^v\d+\.\d+\.\d+$' -and [version]$_.Substring(1) -lt [version]$Version } | Sort-Object { [version]$_.Substring(1) } | Select-Object -Last 1
if ($last) { $trusted = @((Ask-Git show "${last}:friends_addon/update_source.json") -join "`n" | ConvertFrom-Json).keys; if ($trusted -and $trusted -notcontains [IO.File]::ReadAllText("$out\signer.txt")) { Stop-With "players of $last do not trust the key this is signed with: sign it with the key from before (RELEASES.md)" } }
$known = @(Ask-Git ls-files friends_addon | ForEach-Object { $_.Replace('/', '\') })
$odd = @(Get-Content "$addon\files.txt" | Where-Object { $_ -and $known -notcontains "friends_addon\$($_.Substring(66))" })
if ($odd) { Stop-With "in the package, but not in the repository: $($odd[0].Substring(66))" }
$bad = @(Get-Content "$addon\files.txt" | Where-Object { $_ -and (Get-FileHash -LiteralPath "$addon\$($_.Substring(66))").Hash -ne $_.Substring(0, 64) })
if ($bad) { Stop-With "changed since the package was made: $($bad[0].Substring(66))" }
$j = Get-Content $source -Raw | ConvertFrom-Json
if ((Read-Host "Everyone with Friends gets $Version from github.com/$($j.repo). Type $Version to publish it") -ne $Version) { Stop-With 'stopped by you' }
# (a draft until the guided setup and signed package assets are there)
$text = Join-Path $out 'notes.txt'; [IO.File]::WriteAllText($text, (Get-Content "$out\update.json" -Raw -Encoding UTF8 | ConvertFrom-Json).notes)
& gh release create "v$Version" --repo $j.repo --target $head --title "Lumina Play $Version" --notes-file $text --draft "$out\LuminaPlaySetup.exe" "$out\OpenSmash_FriendsAddon.zip" "$out\update.json" "$out\update.sig"
if ($LASTEXITCODE) { Stop-With 'GitHub did not take it: nothing is published' }
& gh release edit "v$Version" --repo $j.repo --draft=false --latest
if ($LASTEXITCODE) { Stop-With 'it is a draft on GitHub, not published' }
"Friends $Version is published. It reaches players within a day, or when they start Friends."
