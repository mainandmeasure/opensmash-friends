param([switch]$Placed)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\window.ps1"
$setup = @{ Folder = ''; Notes = @(); Why = 'Check that the ZIP is fully extracted and OpenSmash is installed.' }

function Build-Friends($folder) {
    Set-SetupStep 0 -State done
    Set-SetupStep 1 -State doing
    $run = "$folder\friends.ps1"
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $run -Check | Out-Null
    if ($LASTEXITCODE) {
        $setup.Why = 'Install the .NET 8 SDK, then run setup again.'
        if ((Ask-Setup -Question 'Friends needs the free .NET 8 SDK.' -Small 'Windows can install it from Microsoft.' -Buttons @('INSTALL SDK','CANCEL')) -ne 0) { return 1 }
        Set-SetupText 'Installing the .NET 8 SDK'
        & winget install --id Microsoft.DotNet.SDK.8 -e --silent --accept-package-agreements --accept-source-agreements | Out-Null
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $run -Check | Out-Null
        if ($LASTEXITCODE) { return 1 }
    }
    if (Test-SetupClosed) { return 1 }
    Set-SetupText 'Setting up Friends' 'This can take a few minutes.'
    $setup.Why = 'Check build.log in the Friends folder and run setup again.'
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $run -NoStart | Out-Null
    if (Test-SetupClosed) { return 1 }
    if ($LASTEXITCODE -eq 2) { $setup.Notes += 'Some features will be tried again next time.' }
    elseif ($LASTEXITCODE) {
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$folder\report.ps1" | Out-Null
        return 1
    }
    & "$folder\update.ps1" -Keep -Panel $SetupSession -MissingTab:($LASTEXITCODE -eq 2) | Out-Null
    if ($LASTEXITCODE) { return 1 }
    $setup.Folder = $folder
    return 0
}

function Finish-Friends($folder) {
    Set-SetupStep 1 -State done
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$folder\update.ps1" -Shortcut | Out-Null
    if ($LASTEXITCODE) { $setup.Notes += 'Could not make the desktop shortcut.' }
    Set-SetupStep 2 -State doing
    Set-SetupText 'Checking Windows Firewall' 'Friends asks your router to open the ports when you start it.'
    $helper = Get-FirewallHelper $folder
    $status = if ($helper) { & $helper -Folder $folder } else { 'failed' }
    if ($status -eq 'change' -and (Ask-Setup -Question 'Let friends connect to this PC?' -Small 'Windows needs permission for Smash and Friends only, on UDP ports 39420 and 39421.' -Buttons @('ALLOW','SKIP')) -eq 0) {
        $status = & $helper -Folder $folder -Apply
    }
    if ($status -ne 'ready') {
        $setup.Notes += switch ($status) {
            'blocked' { 'Windows Firewall blocks Smash or Friends. Check the blocked apps in Windows Firewall.' }
            'missing' { 'Finish installing Smash, then run setup again to set up Windows Firewall.' }
            default { 'Firewall access is not confirmed. Allow Smash and Friends in Windows Firewall or run setup again.' }
        }
        Set-SetupStep 2 -State skipped
    } else { Set-SetupStep 2 -State done }
}

function Offer-Shortcuts($folder) {
    $steam = (Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue).SteamPath
    if ($steam -and (Test-Path -LiteralPath "$steam\steam.exe") -and (Ask-Setup -Question 'Play from your Steam library?' -Small 'Steam may close and reopen once. Finish any game first.' -Buttons @('ADD TO STEAM','SKIP')) -eq 0) {
        Set-SetupText 'Adding Friends to Steam'
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$folder\steam.ps1" | Out-Null
        if ($LASTEXITCODE) { $setup.Notes += 'Could not add to Steam. Sign in, close any game and run setup again.' }
        else { $setup.Notes += 'Added to Steam.' }
    }
    $setup.Notes += 'Friends opens router ports at startup. Check Settings for the result.'
    if ((Show-SetupEnd -Good $true -Text 'Friends is installed' -Small ($setup.Notes -join "`n") -Buttons @('OPEN','CLOSE')) -eq 0) {
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$folder\friends.ps1" | Out-Null
        if ($LASTEXITCODE) { throw 'open' }
    }
}

Open-SetupWindow -Title 'OpenSmash Friends' -Steps @('Finding OpenSmash','Setting up Friends','Checking your connection')
try {
    Set-SetupStep 0 -State doing
    Set-SetupText 'Finding OpenSmash'
    if ($Placed) {
        if ($env:OSF_SETUP -ne $PSScriptRoot) { exit 1 }
        & "$PSScriptRoot\update.ps1" -Panel $SetupSession -Close | Out-Null
        if ($LASTEXITCODE) { throw 'close' }
        $code = Build-Friends $PSScriptRoot
        if (!$code) { Finish-Friends $PSScriptRoot }
    } else {
        & "$PSScriptRoot\update.ps1" -Panel $SetupSession | Out-Null
        $code = $LASTEXITCODE
    }
    if ($code -ne 0 -or !$setup.Folder) { throw 'setup' }
    Offer-Shortcuts $setup.Folder
    exit 0
} catch {
    foreach ($i in 0..2) { Set-SetupStep $i -State skipped }
    if ($setup.Folder) { $null = Show-SetupEnd -Good $false -Text 'Friends is installed' -Small 'Could not finish the last step. Try the desktop shortcut.'; exit 1 }
    $null = Show-SetupEnd -Good $false -Text 'Setup stopped' -Small $setup.Why
    exit 1
} finally { Close-SetupWindow }
