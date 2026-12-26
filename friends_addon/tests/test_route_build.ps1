# test_route_build.ps1 -Root <OpenSmash folder>: exercises production friends.ps1 Build-Route & Add-Route
# against the real bundled deps\llvm\bin\clang-cl.exe + deps\msvc in an isolated temp directory:
#   1. Cold Build-Route produces all 4 artifacts (osf_route.dll, osf_menu.dll, osf_lobby.dll, menu.lua) with no route.failed
#   2. Stale route.failed recovery via Add-Route rebuilds all 4 artifacts and updates built.txt
#   3. Partial route\ missing osf_menu.dll or menu.lua is detected and repaired by Add-Route
#   4. -Retry clears an exact matching route.failed key and rebuilds cleanly
param([string]$Root)
$ErrorActionPreference = 'Stop'
$srcAddon = Split-Path -Parent $PSScriptRoot
if (-not $Root) { $Root = Split-Path -Parent $srcAddon }
$clang = Join-Path $Root 'deps\llvm\bin\clang-cl.exe'
if (-not (Test-Path $clang)) { 'SKIP no bundled clang-cl.exe'; exit 0 }

$box = Join-Path ([IO.Path]::GetTempPath()) ("osf-route-test-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
$bad = 0
function Check($ok, $what) { if ($ok) { "PASS $what" } else { "FAIL $what"; $script:bad++ } }

try {
    New-Item -ItemType Directory "$box\addon\app", "$box\addon\work" -Force | Out-Null
    Copy-Item "$srcAddon\route" "$box\addon\route" -Recurse -Force

    # Extract exact production functions from friends.ps1 (Get-Hash, Get-Names, Get-Stamp, Invoke-Dotnet, Install-File, Test-App, Get-RouteKey, Build-Route, Add-Route)
    $scriptText = [IO.File]::ReadAllText("$srcAddon\friends.ps1")
    $tokens = $null; $errors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseInput($scriptText, [ref]$tokens, [ref]$errors)
    $wanted = @('Write-Log', 'Get-Hash', 'Get-Names', 'Get-Stamp', 'Invoke-Dotnet', 'Install-File', 'Test-App', 'Get-RouteKey', 'Build-Route', 'Add-Route')
    $defs = $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $wanted -contains $n.Name }, $true)
    $harness = @"
`$ErrorActionPreference = 'Stop'
`$addon = '$($box)\addon'
`$root = '$Root'
`$log = '$($box)\addon\friends.log'
`$limit = 120
`$Retry = `$false
function Test-Game { `$false }
"@ + (($defs | ForEach-Object { $_.Extent.Text }) -join "`r`n")
    . ([scriptblock]::Create($harness))

    # 1. Cold Build-Route with real clang-cl.exe + deps\msvc
    $cold = "$box\cold"
    Build-Route $cold
    $allFour = @('osf_route.dll', 'osf_menu.dll', 'osf_lobby.dll', 'menu.lua')
    $coldOk = ($allFour | Where-Object { -not (Test-Path "$cold\$_") }).Count -eq 0
    Check ($coldOk -and -not (Test-Path "$addon\route.failed")) "cold production Build-Route builds all 4 artifacts with no route.failed"

    # 2. Stale route.failed recovery via Add-Route (simulating existing v3.10.0 install with old route.failed key)
    Set-Content "$addon\app\dummy.txt" "ok" -Encoding UTF8
    $dummyHash = Get-Hash "$addon\app\dummy.txt"
    Set-Content "$addon\app\built.txt" @('STAMP', "$dummyHash dummy.txt", 'whole') -Encoding UTF8
    Set-Content "$addon\route.failed" "OLDSTALEKEY 12345 67890" -Encoding UTF8
    Add-Route "$addon\app"
    $lines = @(Get-Content "$addon\app\built.txt")
    $recovered = (Test-App "$addon\app") -and -not (Test-Path "$addon\route.failed") `
        -and ($lines -match ' route\\osf_route\.dll$') -and ($lines -match ' route\\osf_menu\.dll$') `
        -and ($lines -match ' route\\osf_lobby\.dll$') -and ($lines -match ' route\\menu\.lua$')
    Check $recovered "Add-Route recovers stale route.failed and installs all 4 verified route files"

    # 3. Partial route\ missing osf_menu.dll or menu.lua is repaired by Add-Route
    Remove-Item "$addon\app\route\osf_menu.dll", "$addon\app\route\menu.lua" -Force
    Set-Content "$addon\app\built.txt" (@($lines | Where-Object { $_ -notmatch ' route\\(osf_menu\.dll|menu\.lua)$' })) -Encoding UTF8
    Add-Route "$addon\app"
    $lines2 = @(Get-Content "$addon\app\built.txt")
    Check ((Test-App "$addon\app") -and (Test-Path "$addon\app\route\osf_menu.dll") -and (Test-Path "$addon\app\route\menu.lua") -and ($lines2 -match ' route\\osf_menu\.dll$') -and ($lines2 -match ' route\\menu\.lua$')) "Add-Route repairs partial route missing osf_menu.dll and menu.lua"

    # 4. Exact matching route.failed skips normally, and -Retry clears it and rebuilds
    Remove-Item "$addon\app\route" -Recurse -Force
    Set-Content "$addon\app\built.txt" @('STAMP', "$dummyHash dummy.txt", 'whole') -Encoding UTF8
    Set-Content "$addon\route.failed" (Get-RouteKey) -Encoding UTF8
    Add-Route "$addon\app"
    $skippedOnMatch = -not (Test-Path "$addon\app\route\osf_menu.dll")
    $Retry = $true
    Add-Route "$addon\app"
    $rebuiltOnRetry = (Test-App "$addon\app") -and (Test-Path "$addon\app\route\osf_menu.dll") -and -not (Test-Path "$addon\route.failed")
    Check ($skippedOnMatch -and $rebuiltOnRetry) "matching route.failed skips normally and -Retry clears it and rebuilds"
}
finally { Remove-Item $box -Recurse -Force -ErrorAction SilentlyContinue }
if ($bad) { "$bad FAILED"; exit 1 }
'ALL PASS'
