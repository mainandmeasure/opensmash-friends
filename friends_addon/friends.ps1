# OpenSmash Friends. The desktop shortcut runs this. It starts the Friends companion and the launcher with its FRIENDS tab.
# After an OpenSmash update the tab is built again from a copy of the new sources first. OpenSmash.exe and the official
# sources are never changed. OpenSmash's own launcher is not shown: icons that open it open ours (shortcuts.ps1), and one that is
# open is closed first. If the tab does not fit the new version, Friends opens in a window of its own, and Smash starts from there.
#   -NoStart  build and install only
#   -Retry    try again a version whose tab failed before
#   -Check    only look whether this PC can build the add-on
#   -Play     Smash starts as soon as the launcher is ready
#   -Wait     how long to wait for another setup that is running, in seconds
# Exit code: 0 all is ready; 2 Friends works, but its tab is not there; 3 no Friends companion;
# 4 another setup is still running; 5 no .NET 8 SDK; 6 the new companion was not built, the one before is kept; 7 a setup that was
# stopped half way could not be taken back, so nothing was built or started; 8 another OpenSmash folder uses Friends now. The reason is written out with -NoStart and -Check.
param([switch]$NoStart, [switch]$Retry, [switch]$Check, [switch]$Play, [int]$Wait = 600)
$ErrorActionPreference = 'Stop'
# (started again by the companion, it inherits what the start before decided about OpenSmash's own update)
if ($env:OSF_KEEP) { $env:OSF_KEEP = $null; $env:OSF_UPDATE_OK = $null; $env:OPENSMASH_FORCED_UPDATE = $null }
# (started from PowerShell 7, Windows PowerShell inherits its module path and loses Get-FileHash)
$env:PSModulePath = "$env:ProgramFiles\WindowsPowerShell\Modules;$env:SystemRoot\system32\WindowsPowerShell\v1.0\Modules"
# Only a swap or update waits to show a window. Do not pass that intent on to children.
$automatic = $env:OSF_REOPEN -eq '1'
$env:OSF_REOPEN = $null
function Test-Game { [bool](Get-Process ssbu, mkw, mtf-recomp -ErrorAction SilentlyContinue) }
function Wait-Reopen { while ($automatic -and (Test-Game)) { Start-Sleep 1 } }
$addon = $PSScriptRoot
$root = Split-Path -Parent $addon   # (put inside the OpenSmash folder, or beside its downloads folder)
if (-not (Test-Path (Join-Path $root 'tools\install_opensmash.ps1'))) { $root = Join-Path $root 'downloads\OpenSmash' }
$x64Dotnet = @(
    (Join-Path $env:ProgramFiles 'dotnet'),
    $env:DOTNET_ROOT,
    (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet')
) | Where-Object { $_ -and (Test-Path -LiteralPath (Join-Path $_ 'dotnet.exe')) }
$x86Dotnet = if (${env:ProgramFiles(x86)}) { Join-Path ${env:ProgramFiles(x86)} 'dotnet' } else { '' }
$firstDotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if ($firstDotnet -and $x86Dotnet -and $firstDotnet.Source.StartsWith("$x86Dotnet\", 'OrdinalIgnoreCase')) {
    $prefer = $x64Dotnet | Where-Object { -not $_.TrimEnd('\').Equals($x86Dotnet.TrimEnd('\'), 'OrdinalIgnoreCase') } | Select-Object -First 1
    if ($prefer) { $env:PATH = "$prefer;$env:PATH" }
}
foreach ($d in $x64Dotnet) { $env:PATH += ";$d" }
$env:MSBUILDDISABLENODEREUSE = '1'
$official = Join-Path $root 'OpenSmash.exe'
# (a build output folder of the launcher's own: started from there it works in $root, and its updater also updates $official)
$tabbed = Join-Path $root 'OpenSmash.Launcher\bin\Release\OpenSmash.exe'
$app = Join-Path $addon 'app\OpenSmash.Friends.exe'
$kept = Join-Path $addon 'kept'
$stateFile = Join-Path $addon 'state.json'
$log = Join-Path $addon 'friends.log'
function Write-Log($m) { try { Add-Content $log ("{0} {1}" -f (Get-Date -Format 's'), $m) } catch { } }
function Say($m, $seconds) {
    if ($NoStart -or $env:OPENSMASH_FRIENDS_QUIET -eq '1') { return }
    . "$addon\window.ps1"
    Wait-Reopen
    Open-SetupWindow -Title 'Lumina Play' -Steps @()
    try { $null = Ask-Setup -Question $m -Buttons @('OK') -After $seconds }
    finally { Close-SetupWindow }
}
function Get-Hash($f) { if (Test-Path $f) { (Get-FileHash $f).Hash } else { '' } }

# the add-on's own files, as files.txt names them; none: it has no such list
function Get-Names { $list = Join-Path $addon 'files.txt'; if (Test-Path $list) { Get-Content $list | Where-Object { $_ -match '^[0-9A-F]{64}  [^:]+$' } | ForEach-Object { $_.Substring(66) } } }

function Get-Stamp([string[]]$folders, [string[]]$files = @()) {   # one hash for the text of many files; of the add-on's, those that are built (Copy-Sources)
    $all = @($folders | Where-Object { Test-Path $_ } | ForEach-Object { Get-ChildItem $_ -Recurse -File | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' } }) + @($files | Where-Object { Test-Path $_ } | Get-Item)
    $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($name in Get-Names) { $null = $names.Add("$addon\$name") }
    # Keep the same sort, names and SHA-256 content checks. Avoid a cmdlet pipeline per file.
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $lines = foreach ($f in $all | Sort-Object FullName) {
            if ($names.Count -and $f.FullName.StartsWith("$addon\", 'OrdinalIgnoreCase') -and !$names.Contains($f.FullName)) { continue }
            $stream = [IO.File]::OpenRead($f.FullName)
            try { $f.Name + ' ' + [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '') }
            finally { $stream.Dispose() }
        }
        [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($lines -join "`n"))).Replace('-', '')
    } finally { $sha.Dispose() }
}

# "" when .NET can build the add-on and run it: an SDK of 8 or later, and the desktop runtime
function Test-Dotnet {
    $ErrorActionPreference = 'Continue'
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { return 'the .NET 8 SDK is not installed' }
    $sdks = @(& dotnet --list-sdks 2>$null | Where-Object { $_ -match '^(\d+)\.' -and [int]$Matches[1] -ge 8 })
    $desktop = @(& dotnet --list-runtimes 2>$null | Where-Object { $_ -match '^Microsoft\.WindowsDesktop\.App (\d+)\.' -and [int]$Matches[1] -eq 8 })
    if (-not $sdks) { return 'the .NET SDK 8 or later is not installed' }
    if (-not $desktop) { return 'the .NET 8 desktop runtime is not installed' }
    ''
}

# One program of the setup. It never hangs the setup: after ten minutes it is ended, with all it started. -Any: its exit code and
# what it said, whatever that code is.
$limit = if ($env:OPENSMASH_FRIENDS_LIMIT) { [int]$env:OPENSMASH_FRIENDS_LIMIT } else { 600 }   # (tests: shorter)
function Invoke-Dotnet($what, $arguments, $exe = 'dotnet', [switch]$Any) {
    $ErrorActionPreference = 'Continue'   # (Windows PowerShell treats a native warning on stderr as fatal)
    # (a game that starts meanwhile has the PC for itself: the build ends, and is done after it)
    New-Item -ItemType Directory (Join-Path $addon 'work') -Force | Out-Null
    $to = Join-Path $addon ('work\out-' + $PID)
    $p = Start-Process $exe (($arguments | ForEach-Object { if ($_ -match '\s') { "`"$_`"" } else { $_ } }) -join ' ') -NoNewWindow -PassThru -RedirectStandardOutput $to -RedirectStandardError "$to.err"
    $null = $p.Handle   # (else its exit code is not kept)
    $end = ''; $since = [Diagnostics.Stopwatch]::StartNew()
    while (-not $p.WaitForExit(400)) {
        if (Test-Game) { $end = 'a game started' } elseif ($since.Elapsed.TotalSeconds -gt $limit) { $end = 'it took too long' }
        if ($end) { & taskkill.exe /T /F /PID $p.Id 2>&1 | Out-Null; if (-not $p.WaitForExit(10000)) { $end += ', and it could not be ended' }; break }
    }
    if (-not $end) { $p.WaitForExit() }
    $code = $p.ExitCode
    $said = @(Get-Content $to -Encoding UTF8 -ErrorAction SilentlyContinue)
    $out = $said + @(Get-Content "$to.err" -Encoding UTF8 -ErrorAction SilentlyContinue)
    Remove-Item $to, "$to.err" -Force -ErrorAction SilentlyContinue
    Add-Content (Join-Path $addon 'build.log') (@("== $what") + $out)
    if ($end) { throw [IO.IOException]"$what did not finish: $end" }
    if ($Any) { return @{ Code = $code; Said = $said } }
    if ($code -ne 0) {
        $first = $out | Where-Object { $_ -match ': error ' } | Select-Object -First 1
        # (no internet for the launcher's own packages, or a locked file: not this version's fault, so tried again next time)
        if ($first -match 'NU1301|NU1101|MSB3021|MSB3027|MSB4018' -or -not $first) { throw [IO.IOException]"$what did not finish: $first" }
        throw "$what failed: $($first -replace '^.*?([^\\]+\(\d+,\d+\))', '$1' -replace ' \[.*$', '')"
    }
    , $out
}

# What is built is the package's own files, the ones files.txt names: a copy of an old source that lies beside them, or a file of a
# version before, does not get into it. (A source folder without files.txt is built as it is.)
function Copy-Sources($to, [string[]]$folders) {
    if ($folders -contains 'core') { Copy-Item -LiteralPath "$addon\firewall.ps1" -Destination $to }
    if ($folders -contains 'companion') { Copy-Item -LiteralPath "$addon\version.txt" -Destination $to }
    $names = @(Get-Names)
    foreach ($d in $folders) {
        if (-not $names) { Copy-Item (Join-Path $addon $d) $to -Recurse; continue }
        foreach ($n in $names | Where-Object { $_.StartsWith("$d\", 'OrdinalIgnoreCase') }) {
            if (-not (Test-Path (Join-Path $addon $n))) { throw "$n is missing: extract the ZIP again and run Install.cmd" }
            New-Item -ItemType Directory (Split-Path "$to\$n") -Force | Out-Null
            Copy-Item (Join-Path $addon $n) "$to\$n"
        }
    }
}

function Install-File($from, $to, [switch]$GuardGame) {   # one rename: the whole new file or the old one
    New-Item -ItemType Directory (Split-Path $to) -Force | Out-Null
    Copy-Item $from "$to.new" -Force
    if ((Get-Hash "$to.new") -ne (Get-Hash $from)) { Remove-Item "$to.new" -Force -ErrorAction SilentlyContinue; throw [IO.IOException]"the copy of $(Split-Path -Leaf $to) is not whole" }
    if ($GuardGame -and (Test-Game)) { Remove-Item "$to.new" -Force -ErrorAction SilentlyContinue; return $false }
    Move-Item "$to.new" $to -Force
    if ($GuardGame) { return $true }
}

# app\built.txt: what the companion was built from, then each of its files with its hash, then "whole"
function Test-App($folder) {
    $list = Join-Path $folder 'built.txt'
    if (-not (Test-Path $list)) { return $false }
    $lines = @(Get-Content $list)
    if ($lines.Count -lt 4 -or $lines[-1] -ne 'whole') { return $false }
    foreach ($line in $lines[1..($lines.Count - 2)]) {
        $hash, $name = $line.Split(' ', 2)
        if ((Get-Hash (Join-Path $folder $name)) -ne $hash) { return $false }
    }
    $true
}

# The add-in that walks the game's menus into the room, with the compiler OpenSmash brought along. Without it (or when it
# does not build) all else works, and the player walks the menus. A compiler that comes later is noticed at the next start;
# one that failed is asked again only when it or the source is another (route.failed).
function Get-RouteKey { $c = Get-Item (Join-Path $root 'deps\llvm\bin\clang-cl.exe'); (Get-Stamp @("$addon\route")) + " $($c.Length) $($c.LastWriteTimeUtc.Ticks) r2" }
function Build-Route($to) {
    $ErrorActionPreference = 'Continue'
    $clang = Join-Path $root 'deps\llvm\bin\clang-cl.exe'
    $sdk = Join-Path $root 'deps\msvc'
    if (-not (Test-Path $clang)) { Write-Log 'no compiler in deps\llvm: the menus stay with the player'; return }
    New-Item -ItemType Directory $to -Force | Out-Null
    $code = 0
    foreach ($part in 'route', 'menu', 'lobby') {
        $units = @($part)
        if ($part -eq 'route') { $units += 'friends' }
        if ($part -eq 'lobby') { $units += 'tunnel', 'nex\net_nex_core', 'nex\net_nex_match', 'nex\net_nex_ranked' }
        $sources = @($units | ForEach-Object { Join-Path $addon "route\$_.c" })
        $flags = @('/nologo', '/O2', '/MT', '/W3', '/LD', '-D_CRT_SECURE_NO_WARNINGS=') + $(if (Test-Path $sdk) { '/winsysroot', $sdk }) + $sources + @("/Fo$to/", "/Fe$to\osf_$part.dll", '-fuse-ld=lld', '/link', '/incremental:no') + $(if (Test-Path $sdk) { "/winsysroot:$sdk" })
        if ($part -eq 'menu') { $flags += 'user32.lib' }
        if ($part -eq 'lobby') { $flags += 'ws2_32.lib', 'ole32.lib', 'oleaut32.lib', 'iphlpapi.lib', 'bcrypt.lib' }
        try { $code = [Math]::Max($code, [Math]::Abs((Invoke-Dotnet "the $part" $flags $clang -Any).Code)) } catch { if ("$_" -match 'a game started') { throw }; Write-Log "$_"; $code = 1 }
        foreach ($unit in $units) { Remove-Item -LiteralPath "$to\$(Split-Path $unit -Leaf).obj" -Force -ErrorAction SilentlyContinue }
        Remove-Item -LiteralPath "$to\osf_$part.lib" -Force -ErrorAction SilentlyContinue
    }
    Copy-Item (Join-Path $addon 'route\menu.lua') $to -Force
    if ($code -ne 0 -or -not (Test-Path "$to\osf_route.dll") -or -not (Test-Path "$to\osf_menu.dll") -or -not (Test-Path "$to\osf_lobby.dll") -or -not (Test-Path "$to\menu.lua")) {
        Remove-Item $to -Recurse -Force -ErrorAction SilentlyContinue
        Set-Content (Join-Path $addon 'route.failed') (Get-RouteKey)
        Write-Log 'the route did not build: the menus stay with the player'
    }
    else { Remove-Item (Join-Path $addon 'route.failed') -Force -ErrorAction SilentlyContinue }
}

# A companion that is whole but has no route (or is missing any of its four files): the compiler was not there when it was built.
function Add-Route($folder) {
    $list = Join-Path $folder 'built.txt'
    $lines = @(Get-Content $list)
    if ($lines -match ' route\\osf_route\.dll$' -and $lines -match ' route\\osf_menu\.dll$' -and $lines -match ' route\\osf_lobby\.dll$' -and $lines -match ' route\\menu\.lua$') { return }
    if (-not (Test-Path (Join-Path $root 'deps\llvm\bin\clang-cl.exe'))) { return }
    $failed = Join-Path $addon 'route.failed'
    if ($Retry) { Remove-Item $failed -Force -ErrorAction SilentlyContinue }
    if ((Test-Path $failed) -and (Get-Content $failed -TotalCount 1) -eq (Get-RouteKey)) { return }
    if (Test-Game) { return }
    $stage = Join-Path $addon 'work\route'
    try {
        if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
        Build-Route $stage
        $dll = Join-Path $stage 'osf_route.dll'
        if (-not (Test-Path $dll) -or (Test-Game)) { return }
        $made = @()
        foreach ($f in 'menu.lua', 'osf_menu.dll', 'osf_lobby.dll', 'osf_route.dll') {
            if (-not (Install-File (Join-Path $stage $f) (Join-Path $folder "route\$f") -GuardGame)) { return }
            $made += (Get-Hash (Join-Path $stage $f)) + " route\$f"
        }
        if (Test-Game) { return }
        Set-Content "$list.new" (@($lines[0..($lines.Count - 2)] | Where-Object { $_ -notmatch ' route\\' }) + $made + 'whole') -Encoding UTF8
        if (Test-Game) { Remove-Item "$list.new" -Force -ErrorAction SilentlyContinue; return }
        Move-Item "$list.new" $list -Force
        Write-Log 'the route was built: the compiler is there now'
    }
    finally { Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue }
}

# "" when this version's companion is in place, else why not (the one before then stays, if it is whole)
function Update-Companion {
    $folder = Split-Path $app
    $old = Join-Path $addon 'app.old'
    $whole = Test-App $folder
    if (-not $whole -and (Test-App $old)) {   # (a setup that was cut off while it put a new one in place)
        if (Test-Game) { return 'a game started' }
        if (Test-Path $folder) { Remove-Item $folder -Recurse -Force }
        Rename-Item $old 'app'
        $whole = $true
        Write-Log 'the companion before was put back'
    }
    $stamp = Get-Stamp @("$addon\core", "$addon\ui", "$addon\companion", "$addon\route") @("$addon\version.txt", "$addon\firewall.ps1")
    if ($whole -and (Get-Content (Join-Path $folder 'built.txt') -TotalCount 1) -eq $stamp) {
        try { Add-Route $folder } catch { Write-Log "the route: $_" }   # (all else works without it)
        return ''
    }
    if (Test-Game) { return 'a game started' }
    $no = Test-Dotnet
    if ($no) { return $no }
    Write-Log $(if ($whole -or -not (Test-Path $folder)) { 'building the companion' } else { 'the companion is damaged or of an older setup: building it again' })
    $stage = Join-Path $addon 'work\companion'
    try {
        if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
        New-Item -ItemType Directory $stage -Force | Out-Null
        Copy-Sources $stage 'core', 'ui', 'companion'
        $null = Invoke-Dotnet 'the companion' @('publish', "$stage\companion\OpenSmash.Friends.csproj", '-c', 'Release', '-o', "$stage\out", '-maxcpucount:1', '-p:UseSharedCompilation=false', '--nologo', '-v', 'q')
        Build-Route "$stage\out\route"
        $null = Invoke-Dotnet 'the companion''s first start' @("$stage\out\OpenSmash.Friends.dll", '--check')   # (all its parts load)
        $files = Get-ChildItem "$stage\out" -Recurse -File | ForEach-Object { (Get-Hash $_.FullName) + ' ' + $_.FullName.Substring("$stage\out\".Length) }
        Set-Content "$stage\out\built.txt" (@($stamp) + $files + 'whole') -Encoding UTF8
        if (-not (Test-App "$stage\out")) { throw 'the companion was not built whole' }
        # A game may have started during the build. Only an automatic reopen can wait here.
        if (-not $NoStart) { Wait-Reopen }
        if (Test-Game) { return 'a game started' }
        try { $null = Invoke-Dotnet 'closing the companion before' @("$stage\out\OpenSmash.Friends.dll", '--quit', '--root', $root) }
        catch { if (Test-Game) { return 'a game started' }; throw }
        if (Test-Game) { return 'a game started' }
        if (Test-Path $old) { Remove-Item $old -Recurse -Force }
        if (Test-Path $folder) { Rename-Item $folder 'app.old' }
        try { Move-Item "$stage\out" $folder; if (-not (Test-App $folder)) { throw 'the companion was not copied whole' } }
        catch {
            if (Test-Path $old) { if (Test-Path $folder) { Remove-Item $folder -Recurse -Force }; Rename-Item $old 'app' }
            throw
        }
        Remove-Item $old -Recurse -Force -ErrorAction SilentlyContinue
        Write-Log 'companion installed'
    }
    finally { Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue }
    ''
}

# What the launcher is built from beside its own four folders: the files its projects name with a path of their own (..\tools\arena_replay.py
# since OpenSmash 0.6.4, ThemePresets.cs before it), so the next one they name comes along by itself. Only files inside $root. Missing: a
# file that is named plainly and is not there. A path or condition that only MSBuild can work out is left to the build.
$parts = 'OpenSmash.Launcher', 'OpenSmash.Core', 'locales', 'media'
function Get-Named {
    $base = [IO.Path]::GetFullPath($root).TrimEnd('\') + '\'
    $found = @{}; $missing = @{}; $seen = @{}
    $todo = [Collections.Generic.Queue[string]]::new(); $todo.Enqueue("${base}OpenSmash.Launcher\OpenSmash.Launcher.csproj")
    while ($todo.Count) {
        $project = $todo.Dequeue()
        if ($seen[$project] -or -not (Test-Path -LiteralPath $project)) { continue }
        $seen[$project] = $true
        try { $xml = [xml][IO.File]::ReadAllText($project) } catch { continue }   # (the build says what is wrong with it)
        foreach ($node in $xml.SelectNodes('//*[@Include]/@Include | //*[local-name()="Import"]/@Project | //*[local-name()="ApplicationIcon"]/text()')) {
            $element = if ($node.OwnerElement) { $node.OwnerElement } else { $node.ParentNode }
            foreach ($name in $node.Value.Split(';')) {
                $name = $name.Trim().Replace('/', '\').Replace('$(MSBuildThisFileDirectory)', '').Replace('$(MSBuildProjectDirectory)\', '')
                if (-not $name.Contains('\') -or $name -match '[$%@]\(|[:"<>|]') { continue }
                $path = [IO.Path]::GetFullPath((Join-Path (Split-Path $project) ($name -replace '[*?]', '~')))   # (GetFullPath takes no wildcards)
                if (-not $path.StartsWith($base, 'OrdinalIgnoreCase')) { continue }
                if ($name -match '[*?]') {
                    $folder = [IO.Path]::GetFullPath((Join-Path (Split-Path $project) ($name -replace '[^\\]*[*?].*$', '')))
                    if ($folder -eq $base -or -not (Test-Path -LiteralPath $folder)) { continue }
                    $files = @(Get-ChildItem -LiteralPath $folder -Filter (Split-Path $name -Leaf) -Recurse:$name.Contains('**') -File | ForEach-Object FullName)
                }
                elseif (Test-Path -LiteralPath $path -PathType Leaf) { $files = @($path) }
                else {
                    $short = $path.Substring($base.Length)
                    if ($short.Split('\')[0] -notin $parts -and -not $element.SelectSingleNode('ancestor-or-self::*[@Condition]')) { $missing[$short] = $true }
                    continue
                }
                if ($element.LocalName -in 'ProjectReference', 'Import') {
                    foreach ($f in $files) { $todo.Enqueue($f) }
                    # (a project in a folder of its own: all that is in there is compiled)
                    if ($element.LocalName -eq 'ProjectReference') { $files += @(foreach ($f in $files) { if ((Split-Path $f) + '\' -eq $base) { continue }; Get-ChildItem -LiteralPath (Split-Path $f) -Recurse -File | ForEach-Object FullName | Where-Object { $_.Substring($base.Length) -notmatch '\\(bin|obj)\\' } }) }
                }
                foreach ($f in $files) { $short = $f.Substring($base.Length); if ($short.Split('\')[0] -notin $parts) { $found[$short] = $true } }
            }
        }
    }
    @{ Files = @($found.Keys | Sort-Object); Missing = @($missing.Keys | Sort-Object) }
}

# "" when the tab is in place, else why there is none
function Update-Tab {
    $state = if (Test-Path $stateFile) { Get-Content $stateFile -Raw | ConvertFrom-Json } else { $null }
    # The add-on before 2.0 replaced OpenSmash.exe: the official one goes back.
    $before = Join-Path $addon 'OpenSmash.official.exe'
    if ($state -and $state.hash -and -not $state.key -and (Test-Path $before) -and (Get-Hash $official) -eq $state.hash) { Install-File $before $official; Write-Log 'official OpenSmash.exe put back' }
    if (-not (Test-Path $official) -or (Get-Item $official).Length -eq 0) { if (Test-Path $before) { Install-File $before $official; Write-Log 'missing OpenSmash.exe restored' } else { throw 'OpenSmash.exe is missing' } }

    $version = (Get-Item $official).VersionInfo.ProductVersion.Split('+')[0]
    if (Test-Path (Join-Path $root 'config\update-game-build.pending')) { return 'the OpenSmash update is not finished' }
    # (the launcher's icon: the player's own launcher.ico in Friends' folder, else ours)
    $icon = Join-Path $(if ($env:OPENSMASH_FRIENDS_DIR) { $env:OPENSMASH_FRIENDS_DIR } else { Join-Path $env:LOCALAPPDATA 'OpenSmashFriends' }) 'launcher.ico'
    if (-not (Test-Path $icon)) { $icon = Join-Path $addon 'companion\LuminaPlay.ico' }
    $named = Get-Named
    $key = Get-Stamp @("$root\OpenSmash.Launcher", "$root\OpenSmash.Core", "$root\locales", "$addon\core", "$addon\ui", "$addon\integration", "$addon\patcher") (@($icon, "$addon\firewall.ps1") + @($named.Files | ForEach-Object { "$root\$_" }))
    $key = "$version-" + $key.Substring(0, 24)
    $ready = Join-Path $kept "$key.exe"
    $running = [bool](Get-Process OpenSmash -ErrorAction SilentlyContinue)
    # (a kept launcher is used only when it is whole)
    if (-not (Test-Path $ready) -or -not (Test-Path "$ready.sha256") -or (Get-Content "$ready.sha256" -TotalCount 1) -ne (Get-Hash $ready)) {
        if (-not $Retry -and $state -and $state.failedKey -eq $key) { return $state.failed }
        # A new launcher over old sources: the official one finishes that update first.
        $source = Join-Path $root 'tools\source_version.txt'
        $source = if (Test-Path $source) { (Get-Content $source -TotalCount 1).Split(' ')[0] } else { '' }
        if ($state -and $state.version -and $state.version -ne $version -and $state.source -eq $source) { return 'the OpenSmash update is not finished' }
        if (Test-Game) { return 'it is added after the game is closed' }   # (no build beside a match)
        $no = Test-Dotnet
        if ($no) { return $no }
        Write-Log "building the tab onto $version"
        Say 'Adding your FRIENDS tab to this OpenSmash version. It opens in a minute or two.' 6
        $work = Join-Path $addon 'work\launcher'
        try {
            if (Test-Path $work) { Remove-Item $work -Recurse -Force }
            New-Item -ItemType Directory $work -Force | Out-Null
            if ($named.Missing) { throw "OpenSmash's own files are not complete, $($named.Missing -join ' and ') is missing: repair or update OpenSmash, then start Friends again" }
            foreach ($d in $parts) {
                & robocopy (Join-Path $root $d) (Join-Path $work $d) /E /XD bin obj /NFL /NDL /NJH /NJS /NP | Out-Null
                if ($LASTEXITCODE -ge 8) { throw [IO.IOException]"copying $d failed" }
            }
            foreach ($f in $named.Files) {
                New-Item -ItemType Directory (Split-Path "$work\$f") -Force | Out-Null
                Copy-Item -LiteralPath "$root\$f" -Destination "$work\$f"
            }
            Copy-Item $icon (Join-Path $work 'media\opensmash.ico') -Force
            Copy-Sources $work 'core', 'patcher'
            New-Item -ItemType Directory "$work\addon" -Force | Out-Null
            Copy-Sources "$work\addon" 'ui', 'integration'
            $quiet = '-maxcpucount:1', '-p:UseSharedCompilation=false', '--nologo', '-v', 'q'
            $null = Invoke-Dotnet 'the core' (@('build', "$work\core\OpenSmash.Friends.Core.csproj", '-c', 'Release', '-o', "$work\coreout") + $quiet)
            $null = Invoke-Dotnet 'the patcher' (@('build', "$work\patcher\Patcher.csproj", '-c', 'Release', '-o', "$work\patcherout") + $quiet)
            $look = Invoke-Dotnet 'the look at the launcher' @("$work\patcherout\Patcher.dll", "$work\OpenSmash.Launcher") -Any
            $said = @($look.Said | Where-Object { $_ })
            if ($look.Code -ne 0) { throw "this version's launcher changed ($(@($said)[-1]))" }
            Write-Log (@($said) -join '; ')
            $null = Invoke-Dotnet 'the launcher with its tab' (@('publish', "$work\OpenSmash.Launcher\OpenSmash.Launcher.csproj", '-c', 'Release', '-o', "$work\out", "-p:Version=$version",
                "-p:CustomAfterMicrosoftCommonTargets=$work\addon\integration\Friends.targets", "-p:FriendsAddon=$work\addon", "-p:FriendsCoreDll=$work\coreout\OpenSmash.Friends.Core.dll",
                "-p:FriendsHas=$((@($said)[-1]) -replace '^has: ', '')") + $quiet)
            $built = Join-Path $work 'out\OpenSmash.exe'
            if ((Get-Item $built).Length -lt 1MB) { throw 'the built launcher is too small' }
            Install-File $built $ready
            Set-Content "$ready.sha256" (Get-Hash $ready)
            Get-ChildItem $kept -Filter '*.exe' | Sort-Object LastWriteTime -Descending | Select-Object -Skip 2 | ForEach-Object { Remove-Item $_.FullName, "$($_.FullName).sha256" -Force -ErrorAction SilentlyContinue }
            @{ key = $key; hash = (Get-Hash $ready); version = $version; source = $source; failedKey = ''; failed = '' } | ConvertTo-Json | Set-Content $stateFile
        }
        catch {
            if ("$_" -match 'a game started') { Write-Log "deferred on ${version}: $_"; return 'it is added after the game is closed' }
            # (a passing trouble is tried again at the next two starts, then counts as a failure of this version)
            $tries = if ($_.Exception -is [IO.IOException]) { 1 + $(if ($state -and $state.triedKey -eq $key) { [int]$state.tries } else { 0 }) } else { 9 }
            Write-Log "FAILED on ${version}: $_"
            if ($tries -lt 3) {
                @{ key = "$($state.key)"; hash = "$($state.hash)"; version = "$($state.version)"; source = "$($state.source)"; failedKey = "$($state.failedKey)"; failed = "$($state.failed)"; triedKey = $key; tries = $tries } | ConvertTo-Json | Set-Content $stateFile
                return "$_"
            }
            @{ key = "$($state.key)"; hash = "$($state.hash)"; version = $version; source = $source; failedKey = $key; failed = "$_" } | ConvertTo-Json | Set-Content $stateFile
            return "$_"
        }
        finally { Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue }
        $running = [bool](Get-Process OpenSmash -ErrorAction SilentlyContinue)
    }
    if ((Get-Hash $tabbed) -ne (Get-Hash $ready)) {
        if (Test-Game) { return 'it is added after the game is closed' }
        if ($running) { return 'it is put in place the next time a closed OpenSmash opens' }
        if (-not (Install-File $ready $tabbed -GuardGame)) { return 'it is added after the game is closed' }
        Write-Log "tab installed on $version"
    }
    return ''
}

# One setup at a time, from its first file to its last: update.ps1 holds this lock too, and tells the calls of this script that are
# a part of it (OSF_SETUP). A setup of a new version that was stopped half way (a power cut) is taken back first; when that does
# not work nothing is built or started out of the mixture.
$ours = $env:OSF_SETUP -and $env:OSF_SETUP.TrimEnd('\') -eq $addon.TrimEnd('\'); $env:OSF_SETUP = $null
function Enter-Lock($m, $ms) { try { $m.WaitOne($ms) } catch [Threading.AbandonedMutexException] { $true } }
$busy = $null
if (-not $Check -and -not $ours) {
    $busy = New-Object Threading.Mutex($false, ('Local\OpenSmashFriendsUpdate' + ($addon -replace '\W', '_')))
    $free = Enter-Lock $busy 3000
    if (-not $free) { Say 'Friends is being set up. OpenSmash opens when that is done, in a minute or two.' 6; $free = Enter-Lock $busy ($Wait * 1000) }
    if (-not $free) {
        Write-Log 'another setup did not end: nothing was done'
        if ($NoStart) { 'another setup is still running: nothing was done' } else { Say 'Friends is still being set up. Try again in a few minutes.' 15 }
        exit 4
    }
    Wait-Reopen
    if (Get-ChildItem $addon -Directory -Filter 'previous-*' | Where-Object { Test-Path (Join-Path $_.FullName 'undo.txt') }) {
        Write-Log 'a setup was stopped half way: going back'
        $env:OSF_SETUP = $addon
        $said = @(& powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$addon\update.ps1" -Recover); $code = $LASTEXITCODE
        $env:OSF_SETUP = $null
        $said | ForEach-Object { Write-Log $_ }
        if ($code -ne 0) {
            $busy.ReleaseMutex()
            $no = "a setup was stopped half way, and the version before is not back yet: $(@($said)[0])"
            if ($NoStart) { $no; exit 7 }
            Say "Friends: $no`n`nIt is tried again at the next start. OpenSmash opens without Friends." 20
            if (-not (Get-Process OpenSmash -ErrorAction SilentlyContinue)) { Wait-Reopen; Start-Process $official -WorkingDirectory $root }
            exit 7
        }
    }
}

$one = New-Object Threading.Mutex($false, ('Local\OpenSmashFriendsSetup' + ($addon -replace '\W', '_')))   # (two quick clicks build once)
if ($Check) { $no = Test-Dotnet; if ($no) { $no; exit 5 }; 'this PC can build it'; exit 0 }
try { $got = $one.WaitOne($Wait * 1000) } catch [Threading.AbandonedMutexException] { $got = $true }
if (-not $got) {
    Write-Log 'another setup did not end: nothing was done'
    if ($NoStart) { 'another setup is still running: nothing was done' } else { Say 'Friends is still being set up. Try again in a few minutes.' 15 }
    exit 4
}
# An OpenSmash that is not ours is open, and nothing is at work in it or played: it closes, as with its own X
function Close-Old {
    Wait-Reopen
    if (Test-Game) { return }
    if (Test-Path (Join-Path $root 'config\update-game-build.pending')) { return }
    . "$addon\shortcuts.ps1"
    $mine = @(Get-Content (Join-Path $kept '*.sha256') -ErrorAction SilentlyContinue)
    foreach ($p in Get-Process OpenSmash -ErrorAction SilentlyContinue) {
        $at = try { $p.Path } catch { '' }
        if (-not $at -or -not (Test-OldLauncher $at $root) -or ($at -eq $tabbed -and $mine -contains (Get-Hash $at))) { continue }   # (ours, or that of another folder with Friends)
        $works = @(Get-CimInstance Win32_Process -Filter "ParentProcessId = $($p.Id)" -ErrorAction SilentlyContinue | Where-Object { $_.Name -notin 'conhost.exe', 'msedgewebview2.exe' })
        if ($works) { Write-Log 'the old launcher is at work: it stays open'; continue }
        Wait-Reopen
        if ($p.HasExited -or (Test-Game)) { continue }
        & taskkill.exe /PID $p.Id 2>&1 | Out-Null   # (says it to each of its windows)
        if (-not $p.WaitForExit(4000)) { Wait-Reopen; if (Test-Game) { continue }; try { $p.Kill() } catch { }; $null = $p.WaitForExit(4000) }   # (it only shows itself: nothing is lost)
        Write-Log $(if ($p.HasExited) { 'the old launcher was open: closed' } else { 'the old launcher did not close' })
    }
}

$why = ''; $lacks = ''
Remove-Item (Join-Path $addon 'restored.txt') -Force -ErrorAction SilentlyContinue
try {
    if (Test-Path "$addon\build.log") { Remove-Item "$addon\build.log" -Force -ErrorAction SilentlyContinue }
    Wait-Reopen
    try { $lacks = Update-Companion } catch { $lacks = "$_" }
    $deferred = $lacks -eq 'a game started' -or (Test-Game)
    if ($lacks) { Write-Log "the companion was not updated: $lacks" }
    $can = Test-App (Split-Path $app)
    # (a way back to the version before that was finished just now: whether that also could be built)
    $result = Join-Path $(if ($env:OPENSMASH_FRIENDS_DIR) { $env:OPENSMASH_FRIENDS_DIR } else { Join-Path $env:LOCALAPPDATA 'OpenSmashFriends' }) 'update\result.txt'
    try {
        if (Test-Path -LiteralPath $result) {
            $lines = @([IO.File]::ReadAllLines($result))
            if ($lines.Count -ge 2 -and $lines[0] -match '^(back\|[^|]*\|)it is not built yet\.$' -and $lines[1].TrimEnd('\') -eq $addon.TrimEnd('\')) { [IO.File]::WriteAllText($result, $Matches[1] + $(if ($lacks -or -not $can) { "$lacks" -replace '\s+', ' ' }) + "`r`n$($lines[1])`r`n") }
        }
    } catch { Write-Log "the result was not written: $_" }
    if (-not $NoStart -and $can) { Close-Old }
    # OpenSmash's next version (core\Keep.cs): it goes in only when it was tried with Friends, and what does not work is taken back.
    # (OSF_UPDATE_OK is empty then, and a variable that is empty is none: OSF_KEEP says that somebody looked)
    $may = 'own'; $closed = -not (Get-Process OpenSmash, ssbu -ErrorAction SilentlyContinue)
    if (-not $NoStart -and $can -and $closed -and -not $deferred) {
        Wait-Reopen
        $held = Join-Path $root 'friends_good\state.json'
        if ((Test-Path $held) -and (Get-Content $held -Raw) -match '"(To|Back)":"[^"]') { Say 'Finishing the OpenSmash update. It takes a minute.' 6 }
        $may = "$(& $app --keep start --root $root --addon $addon | Select-Object -First 1)"
        if ($may -ne 'hold') { Write-Log "OpenSmash's version: $may" }
        if ($may -match '^(back|good|stuck) (.+)') { Say $Matches[2] 8 }
    }
    Wait-Reopen
    # A manual shortcut can still show the current companion, even without a usable tab.
    if (-not $deferred) { try { $why = Update-Tab } catch { $why = "$_"; Write-Log "FAILED: $_" } }
    elseif (-not $NoStart) { $why = 'Open Friends again after the game to finish updating.' }
    $s = if (Test-Path $stateFile) { Get-Content $stateFile -Raw | ConvertFrom-Json } else { $null }
    if (-not $NoStart -and $can -and $closed -and $why -and $s -and $s.failed -eq $why) {   # (the tab does not fit this version: the one before comes back, if it is kept)
        $may = "$(& $app --keep failed --why ($why -replace '["\\]', '') --root $root --addon $addon | Select-Object -First 1)"
        if ($may -match '^back (.+)') { Write-Log "OpenSmash's version: $may"; Say $Matches[1] 8; try { $why = Update-Tab } catch { $why = "$_"; Write-Log "FAILED: $_" } }
    }
}
finally { $one.ReleaseMutex(); if ($busy) { $busy.ReleaseMutex() } }
if ($NoStart) {
    if (-not $can) { "no companion: $lacks" } elseif ($lacks) { "the companion before is kept: $lacks" }
    if ($why) { "no tab: $why" }
    if (-not $can) { exit 3 }
    if ($lacks) { exit 6 }   # (the version in place is not the one that runs: Install.cmd and update.ps1 take it back)
    if ($why) { exit 2 }
    'ready'; exit 0
}
if (-not $can) {   # (a tab with no companion behind it does nothing)
    Say "Friends could not start: $lacks. OpenSmash opens without it." 20
    if (-not (Get-Process OpenSmash -ErrorAction SilentlyContinue)) { Wait-Reopen; Start-Process $official -WorkingDirectory $root }
    exit 3
}

# Resolving a shell link can block for minutes. Never scan when reopening from
# this companion, and on a cold start dispatch the requested UI before maintenance.
$repairLinks = -not (Get-Process -Name OpenSmash.Friends -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $app })
$show = if ($automatic) { '--show --reopen' } else { '--show' }
Wait-Reopen
# Setup is serialized above, but two shortcuts can reach this final start together.
# Hold the launch lock until the new process exists, then a later click can focus it.
$launchOne = New-Object Threading.Mutex($false, ('Local\OpenSmashFriendsLaunch' + ($root -replace '\W', '_')))
try { $launchGot = $launchOne.WaitOne(10000) } catch [Threading.AbandonedMutexException] { $launchGot = $true }
if (-not $launchGot) { $launchOne.Dispose(); Say 'Lumina Play is opening. Try again in a moment.' 8; exit 4 }
try {
    $runningLaunchers = @(Get-Process OpenSmash -ErrorAction SilentlyContinue | Where-Object {
        try {
            $command = (Get-CimInstance Win32_Process -Filter "ProcessId = $($_.Id)" -ErrorAction SilentlyContinue).CommandLine
            $command -notmatch '(?i)(?:^|\s)--play(?:\s|$)' # --play waits for the game without showing a launcher
        } catch { $true }
    })
    if ($runningLaunchers.Count) {
        $ours = @($runningLaunchers | Where-Object {
            try { $_.Path -and $_.Path.StartsWith($root.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase) } catch { $false }
        })
        if (-not $ours.Count) {
            Say 'Another OpenSmash launcher is already running. Close it before opening this one.' 15
            exit 8
        }
        Add-Type -Namespace LuminaPlay -Name ExistingWindow -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll")]
public static extern bool ShowWindow(System.IntPtr window, int how);
[System.Runtime.InteropServices.DllImport("user32.dll")]
public static extern bool SetForegroundWindow(System.IntPtr window);
'@
        for ($i = 0; $i -lt 30; $i++) {
            foreach ($p in $ours) {
                try {
                    $p.Refresh()
                    if ($p.MainWindowHandle -ne [IntPtr]::Zero) {
                        Wait-Reopen
                        [LuminaPlay.ExistingWindow]::ShowWindow($p.MainWindowHandle, 9) | Out-Null
                        [LuminaPlay.ExistingWindow]::SetForegroundWindow($p.MainWindowHandle) | Out-Null
                        return
                    }
                } catch { }
            }
            Start-Sleep -Milliseconds 100
        }
        # A live launcher can still be starting or doing hidden update work. Do not start a second one.
        return
    }
if ($may -match '^go (\S+)') { $env:OSF_KEEP = '1'; $env:OSF_UPDATE_OK = $Matches[1] } elseif ($may -and $may -ne 'own') { $env:OSF_KEEP = '1'; $env:OSF_UPDATE_OK = ''; $env:OPENSMASH_FORCED_UPDATE = '0' }
$env:OPENSMASH_FRIENDS_APP = $app; $env:OPENSMASH_FRIENDS_ROOT = $root; $env:OPENSMASH_FRIENDS_ADDON = $addon
if ($Play) { $env:OSF_PLAY = '1' }
if (-not $why) { Start-Process $app "--root `"$root`" --addon `"$addon`""; Wait-Reopen; Start-Process $tabbed -WorkingDirectory $root }
else {
    # (no launcher with Friends now: our own window has everything, and starts Smash. Only an update of OpenSmash's own needs its launcher:
    # that works minimized, our window says what goes on, and the companion opens the new one after it)
    Wait-Reopen
    Start-Process $app "--root `"$root`" --addon `"$addon`" --no-tab `"$($why -replace '["\\]', '')`" $show"
    if ($why -eq 'the OpenSmash update is not finished') { Wait-Reopen; Start-Process $official -WorkingDirectory $root -WindowStyle Minimized }
}
}
finally { $launchOne.ReleaseMutex(); $launchOne.Dispose() }
if ($repairLinks) {
    try { . "$addon\shortcuts.ps1"; $did = @(Set-Shortcuts $addon $root); if ($did) { Write-Log "now open this launcher: $($did -join ', ')" } } catch { Write-Log "the shortcuts: $_" }
}
