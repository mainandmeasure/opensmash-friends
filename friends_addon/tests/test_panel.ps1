# Run through tests/apart.py on its own desktop. No firewall, Steam or router access.
param([switch]$Window, [switch]$Flow, [switch]$Copy, [switch]$Finish, [switch]$Rules)
$ErrorActionPreference = 'Stop'
$src = Split-Path $PSScriptRoot
$checks = 0
function Check($ok, $what) { if (!$ok) { throw $what }; $script:checks++; "PASS $what" }
. "$src\window.ps1"
if ($Window) {
    Open-SetupWindow -Title 'OpenSmash Friends' -Steps @('Finding OpenSmash','Setting up Friends','Checking your connection')
    Check ($SetupSession.Mode -eq 'Window') 'WPF window on isolated desktop'
    Set-SetupStep 0 -State done
    Set-SetupText 'Checking Windows Firewall'
    Check ((Ask-Setup -Question 'Play from your Steam library?' -Buttons @('ADD TO STEAM','SKIP') -Default 1 -After 1) -eq 1) 'button and timer'
    Close-SetupWindow
    exit 0
}
foreach ($file in 'setup','firewall','update','restore','window','friends') {
    $errors = $null
    $tree = [Management.Automation.Language.Parser]::ParseFile("$src\$file.ps1",[ref]$null,[ref]$errors)
    if (!$Flow -or $errors) { Check (!$errors) "$file parses" }
    if ($file -in 'setup','firewall') {
        foreach ($fn in $tree.EndBlock.Statements | Where-Object { $_ -is [Management.Automation.Language.FunctionDefinitionAst] }) {
            . ([scriptblock]::Create($fn.Extent.Text))
        }
    }
}
$box = Join-Path $env:TEMP ("setup checks " + [guid]::NewGuid().ToString('N'))
$folder = "$box\friends_addon"
try {
    [void][IO.Directory]::CreateDirectory($folder)
    [void][IO.Directory]::CreateDirectory("$box\tools")
    [IO.File]::WriteAllText("$box\tools\install_opensmash.ps1",'')
    [IO.File]::WriteAllText("$box\OpenSmash.exe",'')
    if (!$Flow -and !$Copy -and !$Finish) {
        $specs = @(Get-FriendsRules $folder)
        Check ($specs.Count -eq 2 -and $specs[0].Path -eq "$box\build\ssbu.exe" -and $specs[0].Port -eq '39420' -and $specs[1].Path -eq "$folder\app\OpenSmash.Friends.exe" -and $specs[1].Port -eq '39421') 'only game and companion ports'
        $s = $specs[1]
        $r = [pscustomobject]@{ Name=$s.Name; Grouping='OpenSmash Friends'; ApplicationName=$s.Path; Direction=1; Protocol=17; LocalPorts=$s.Port; Action=1; Enabled=$true; Profiles=7; RemoteAddresses='*' }
        Check ((Get-RulePlan $s @() 2 $false) -eq 'add') 'missing rule'
        Check ((Get-RulePlan $s @($r) 2 $false) -eq 'ready') 'no elevation for existing allow'
        Check ((Get-RulePlan $s @($r) 2 $true) -eq 'remove') 'remove owned rule'
        $r.Name = 'Other'
        Check ((Get-RulePlan $s @($r) 2 $true) -eq 'ready') 'keep other rules'
        $r.Action = 0
        Check ((Get-RulePlan $s @($r) 2 $false) -eq 'blocked') 'do not override blocks'
        $r.ApplicationName = "$box\other.exe"
        Check ((Get-RulePlan $s @($r) 2 $false) -eq 'add') 'ignore other programs'
        $r.Name = $s.Name
        Check ((Get-RulePlan $s @($r) 2 $true) -eq 'conflict') 'never remove a changed rule'
    }
    Copy-Item -LiteralPath "$src\update.ps1" -Destination $folder
    [IO.File]::WriteAllText("$folder\friends.ps1",'param([switch]$Check,[switch]$NoStart); if ($env:OSF_SETUP -eq $PSScriptRoot -and ($Check -or $NoStart)) { exit 0 }; exit 1')
    $setup = @{ Folder=''; Notes=@() }
    Open-SetupWindow -Title 'Test' -Steps @('Find','Build') -Hidden
    if ($Rules) {
        $specs = @(Get-FriendsRules $folder)
        foreach ($spec in $specs) {
            if (![IO.Path]::GetFullPath($spec.Path).StartsWith("$box\", 'OrdinalIgnoreCase')) { throw 'outside test folder' }
            [void][IO.Directory]::CreateDirectory((Split-Path $spec.Path))
            [IO.File]::WriteAllText($spec.Path,'')
        }
        function New-Object($ComObject) {
            if ($ComObject -ne 'HNetCfg.FWRule') { throw 'unexpected object' }
            [pscustomobject]@{ Name=''; Grouping=''; ApplicationName=''; Protocol=0; LocalPorts=''; Direction=0; Profiles=0; Action=0; Enabled=$false; RemoteAddresses='*' }
        }
        $policy = @{ Rules=[Collections.Generic.List[object]]::new(); CurrentProfileTypes=2 }
        Check ((Sync-FriendsFirewall $policy $specs $false $false) -eq 'change' -and !$policy.Rules.Count) 'read-only preflight'
        Check ((Sync-FriendsFirewall $policy $specs $false $true) -eq 'ready' -and $policy.Rules.Count -eq 2) 'both stand-in rules created'
        Check ((Sync-FriendsFirewall $policy $specs $false $false) -eq 'ready') 'second setup needs no prompt'
        $policy.Rules[0].Enabled = $false
        Check ((Sync-FriendsFirewall $policy $specs $false $false) -eq 'conflict') 'respect disabled rule'
    } elseif ($Finish) {
        function Get-ItemProperty { @{ SteamPath = $box } }
        [IO.File]::WriteAllText("$box\steam.exe",'')
        [IO.File]::WriteAllText("$folder\update.ps1",'exit 0')
        [IO.File]::WriteAllText("$folder\friends.ps1",'exit 0')
        [IO.File]::WriteAllText("$folder\steam.ps1",'exit 0')
        [IO.File]::WriteAllText("$folder\firewall.ps1",'param([switch]$Apply); if ($Apply) { "failed" } else { "change" }')
        Finish-Friends $folder
        $log = Get-SetupLog
        Check ($log -contains 'ALLOW' -and $setup.Notes -match 'Firewall access') 'declined elevation is explained'
        Check ($log -contains 'ADD TO STEAM' -and $setup.Notes -contains 'Added to Steam.') 'Steam still offered after firewall failure'
        Check ($log -contains 'OPEN' -and $log -contains 'CLOSE') 'setup still finishes'
    } elseif ($Copy) {
        $zip = "$box\package"
        [void][IO.Directory]::CreateDirectory($zip)
        Copy-Item -LiteralPath "$folder\update.ps1" -Destination $zip
        [IO.File]::WriteAllText("$zip\report.ps1",'exit 0')
        $before = [IO.File]::ReadAllText("$folder\friends.ps1")
        [IO.File]::WriteAllText("$zip\friends.ps1",'param([switch]$Check,[switch]$NoStart); if ($Check) { exit 0 }; exit 6')
        & "$zip\update.ps1" -List | Out-Null
        & "$zip\update.ps1" -Panel $SetupSession -To $box | Out-Null
        Check ($LASTEXITCODE -eq 1 -and !$setup.Folder -and [IO.File]::ReadAllText("$folder\friends.ps1") -eq $before) 'failed stand-in build rolls back'
        [IO.File]::WriteAllText("$zip\friends.ps1",$before + ' ')
        & "$zip\update.ps1" -List | Out-Null
        & "$zip\update.ps1" -Panel $SetupSession -To $box | Out-Null
        Check ($LASTEXITCODE -eq 0 -and $setup.Folder -eq $folder -and !$env:OSF_SETUP -and [IO.File]::ReadAllText("$folder\friends.ps1") -eq ($before + ' ')) 'stand-in build from another folder'
    } else {
        & "$folder\update.ps1" -Panel $SetupSession -To $box | Out-Null
        Check ($LASTEXITCODE -eq 0 -and $setup.Folder -eq $folder -and !$env:OSF_SETUP) 'in-place setup with a stand-in build and lock handoff'
    }
    Close-SetupWindow
} finally { if (Test-Path -LiteralPath $box) { Remove-Item -LiteralPath $box -Recurse -Force } }
"$checks checks"
