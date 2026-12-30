param([switch]$Placed, [string]$To)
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
    Set-SetupText 'Checking your connection' 'Checking the router and Windows Firewall.'
    $status = 'Windows Firewall access unconfirmed'
    try {
        $psi = New-Object Diagnostics.ProcessStartInfo
        $psi.FileName = "$folder\app\OpenSmash.Friends.exe"
        $psi.Arguments = '--network'
        $psi.CreateNoWindow = $true
        $psi.UseShellExecute = $false
        $psi.RedirectStandardOutput = $true
        $process = [Diagnostics.Process]::Start($psi)
        try {
            if ($process.WaitForExit(90000)) { $status = $process.StandardOutput.ReadToEnd().Trim() }
        } finally { $process.Dispose() }
    } catch {}
    Set-SetupText 'Checking your connection' $status
    if ($status -in 'Configured','Already configured','Already configured (existing manual port forward)') {
        Set-SetupStep 2 -State done
    } else {
        $setup.Notes += $status
        Set-SetupStep 2 -State skipped
    }
}

function Add-Steam($folder) {
    Set-SetupStep 3 -State doing
    $dir = $env:OPENSMASH_FRIENDS_DIR
    if (!$dir) { $dir = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'OpenSmashFriends' }
    try {
        $value = [IO.File]::ReadAllText((Join-Path $dir 'steam_sync.txt')).Trim()
        if ($value -notin '1','true') { Set-SetupStep 3 -State skipped; return }
    } catch [IO.FileNotFoundException], [IO.DirectoryNotFoundException] {
        # First install uses the default.
    } catch { Set-SetupStep 3 -State skipped; return }
    $steam = (Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue).SteamPath
    if (!$steam -or !(Test-Path -LiteralPath "$steam\steam.exe")) { Set-SetupStep 3 -State skipped; return }
    Set-SetupText 'Adding Smash to Steam' 'If Steam is open, this step will wait until later.'
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$folder\steam.ps1" -Quiet | Out-Null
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

Open-SetupWindow -Title 'Lumina Play' -Steps @('Finding OpenSmash','Setting up Lumina Play','Checking your connection','Adding Smash to Steam')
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
        $updArgs = @{ Panel = $SetupSession }
        if ($To) { $updArgs.To = $To }
        & "$PSScriptRoot\update.ps1" @updArgs | Out-Null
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
    if (!$To -and (Show-SetupEnd -Good $false -Text 'Setup stopped' -Small $setup.Why -Buttons @('TRY AGAIN','CLOSE')) -eq 0 -and !(Test-SetupClosed) -and $SetupSession.Mode -ne 'Hidden') {
        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = 'powershell.exe'
        $psi.Arguments = "-NoProfile -STA -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$PSScriptRoot\setup.ps1`""
        $psi.UseShellExecute = $false
        $psi.CreateNoWindow = $true
        $retryProc = [System.Diagnostics.Process]::Start($psi)
        if ($retryProc) { $retryProc.Dispose() }
    }
    exit 1
} finally { Close-SetupWindow }
