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
        $setup.Why = 'Windows could not install the free .NET 8 SDK from Microsoft. Check your internet connection, then press TRY AGAIN.'
        Set-SetupText 'Getting a free part from Microsoft' 'The .NET 8 SDK. This can take a few minutes, and Windows may ask you to allow it.'
        try { & winget install --id Microsoft.DotNet.SDK.8 -e --silent --accept-package-agreements --accept-source-agreements | Out-Null }
        catch { $setup.Why = 'This Windows cannot install the free .NET 8 SDK by itself. Get it from dotnet.microsoft.com, then press TRY AGAIN.' }
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $run -Check | Out-Null
        if ($LASTEXITCODE) { return 1 }
    }
    if (Test-SetupClosed) { return 1 }
    Set-SetupText 'Setting up Friends' 'This can take a few minutes.'
    $setup.Why = 'Something went wrong while building Friends. Press TRY AGAIN; build.log in the Friends folder says what it was.'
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
    if ($status -eq 'change') {   # (Windows itself asks: that is the question)
        Set-SetupText 'Letting friends connect' 'Windows asks now: press Yes. It is for Smash and Friends only, on UDP ports 39420 and 39421.'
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

function Add-Steam($folder) {
    Set-SetupStep 3 -State doing
    $steam = (Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue).SteamPath
    if (!$steam -or !(Test-Path -LiteralPath "$steam\steam.exe")) { Set-SetupStep 3 -State skipped; return }
    Set-SetupText 'Adding Smash to Steam' 'Steam may close and open again once.'
    $how = @(if ($Placed) { '-Quiet' })   # (an update that installs itself never closes Steam)
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$folder\steam.ps1" @how | Out-Null
    # (not now, because a game runs or nobody is signed in: Friends looks again at every start)
    Set-SetupStep 3 -State $(if ($LASTEXITCODE) { 'skipped' } else { 'done' })
}

function Open-Friends($folder) {
    $bad = @($setup.Notes | Where-Object { $_ -match 'blocks' })
    if ($bad -and (Show-SetupEnd -Good $true -Text 'Almost there' -Small ($bad -join "`n") -Buttons @('OPEN','CLOSE')) -ne 0) { return }
    Set-SetupText 'All set' 'Opening your games.'
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$folder\friends.ps1" | Out-Null
    if ($LASTEXITCODE) { throw 'open' }
}

Open-SetupWindow -Title 'OpenSmash Friends' -Steps @('Finding OpenSmash','Setting up Friends','Checking your connection','Adding Smash to Steam')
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
    Add-Steam $setup.Folder
    Open-Friends $setup.Folder
    exit 0
} catch {
    foreach ($i in 0..3) { Set-SetupStep $i -State skipped }
    if ($setup.Folder) { $null = Show-SetupEnd -Good $false -Text 'Friends is installed' -Small 'Could not finish the last step. Try the desktop shortcut.'; exit 1 }
    # (every step looks first at what is there already: a second try goes on where this one stopped)
    if ((Show-SetupEnd -Good $false -Text 'Setup stopped' -Small $setup.Why -Buttons @('TRY AGAIN','CLOSE')) -eq 0 -and !(Test-SetupClosed) -and $SetupSession.Mode -ne 'Hidden') {
        Start-Process powershell.exe "-NoProfile -STA -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$PSScriptRoot\setup.ps1`"" -WindowStyle Hidden
    }
    exit 1
} finally { Close-SetupWindow }
