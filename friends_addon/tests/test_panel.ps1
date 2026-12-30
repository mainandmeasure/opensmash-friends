# Run through tests/apart.py on its own desktop. No firewall, Steam or router access.
param([switch]$Window, [switch]$Flow, [switch]$Copy, [switch]$Finish, [switch]$Rules, [switch]$Tab)
$ErrorActionPreference = 'Stop'
$src = Split-Path $PSScriptRoot
$checks = 0
function Check($ok, $what) { if (!$ok) { throw $what }; $script:checks++; "PASS $what" }
. "$src\window.ps1"
if ($Flow) {
    $choice = @{ Text='Test'; Buttons=@('ALLOW','SKIP'); Default=0; After=-1 }
    function Read-Host { throw 'no input' }
    Check ((Read-SetupChoice $choice) -eq -1) 'failed input cancels'
    function Read-Host { '' }
    Check ((Read-SetupChoice $choice) -eq -1) 'empty input cancels'
}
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
    if ($file -in 'setup','firewall','restore') {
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
        $r.LocalPorts = '80, 39410-39420, 39422'
        Check ((Get-RulePlan $s @($r) 2 $false) -eq 'add') 'unrelated UDP block'
        foreach ($ports in '*', '', '80,39420-39421', '39421-39430', '80, 39421') {
            $r.LocalPorts = $ports
            Check ((Get-RulePlan $s @($r) 2 $false) -eq 'blocked') 'matching UDP block'
        }
        $r.ApplicationName = "$box\other.exe"
        Check ((Get-RulePlan $s @($r) 2 $false) -eq 'add') 'ignore other programs'
        $r.Name = $s.Name
        Check ((Get-RulePlan $s @($r) 2 $true) -eq 'conflict') 'never remove a changed rule'
    }
    Copy-Item -LiteralPath "$src\update.ps1" -Destination $folder
    [IO.File]::WriteAllText("$folder\friends.ps1",'param([switch]$Check,[switch]$NoStart); if ($env:OSF_SETUP -eq $PSScriptRoot -and ($Check -or $NoStart)) { exit 0 }; exit 1')
    $setup = @{ Folder=''; Notes=@() }
    Open-SetupWindow -Title 'Test' -Steps @('Find','Build') -Hidden
    if (!$Finish) { function Finish-Friends {} }
    if ($Rules) {
        function Get-FirewallHelper {
            { param($Folder,[switch]$Remove,[switch]$Apply)
                if (!$Remove) { throw 'wrong operation' }
                if ($Apply) { $setup.Applied = $true; 'ready' } else { 'change' }
            }
        }
        function Read-Host { throw 'no input' }
        Check ((Remove-FriendsRules $folder) -eq 'skipped' -and !$setup.Applied) 'input failure keeps rules'
        function Read-Host { $choice }
        foreach ($choice in '', 'no', 'y') {
            Check ((Remove-FriendsRules $folder) -eq 'skipped' -and !$setup.Applied) 'no explicit consent keeps rules'
        }
        $choice = 'YES'
        Check ((Remove-FriendsRules $folder) -eq 'ready' -and $setup.Applied) 'explicit removal consent'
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
        $stale = $policy.Rules[0].PSObject.Copy()
        $stale.Name = 'old game'
        $stale.ApplicationName = "$box\previous\ssbu.exe"
        $policy.Rules.Add($stale)
        $stray = $stale.PSObject.Copy()
        $stray.Name = 'old launcher'
        $stray.ApplicationName = "$box\OpenSmash.exe"
        $policy.Rules.Add($stray)
        Add-Member -InputObject $policy.Rules -MemberType ScriptMethod -Name Remove -Force -Value {
            param($name)
            for ($i=0; $i -lt $this.Count; $i++) { if ($this[$i].Name -eq $name) { $this.RemoveAt($i); break } }
        }
        Check ((Sync-FriendsFirewall $policy $specs $false $false) -eq 'change' -and $policy.Rules.Count -eq 4) 'scan sees both obsolete paths without writing'
        Check ((Sync-FriendsFirewall $policy $specs $false $true) -eq 'ready' -and $policy.Rules.Count -eq 2 -and
            @($policy.Rules | Where-Object ApplicationName -eq $specs[0].Path).Count -eq 1) 'one game rule and one companion after repair'
        ($policy.Rules | Where-Object ApplicationName -eq $specs[1].Path).Enabled = $false
        Check ((Sync-FriendsFirewall $policy $specs $false $false) -eq 'conflict') 'respect disabled rule'
    } elseif ($Finish) {
        function Get-ItemProperty { @{ SteamPath = $box } }
        [IO.File]::WriteAllText("$box\steam.exe",'')
        [IO.File]::WriteAllText("$folder\update.ps1",'exit 0')
        [IO.File]::WriteAllText("$folder\friends.ps1",'exit 0')
        [IO.File]::WriteAllText("$folder\steam.ps1","Set-Content '$box\steam-ran.txt' x; exit 0"); [IO.File]::WriteAllText("$folder\friends.ps1","Set-Content '$box\opened.txt' x; exit 0")
        Copy-Item -LiteralPath "$src\firewall.ps1" -Destination $folder
        $saved = Get-FirewallHelper $folder
        [IO.File]::WriteAllText("$folder\firewall.ps1",'throw "swapped"')
        Check ($saved -and !(Get-FirewallHelper $folder)) 'reject replaced firewall script'
        & {
            $spec = @(Get-FriendsRules $folder)[0]
            $rule = @{ Name=$spec.Name; Grouping='OpenSmash Friends'; ApplicationName=$spec.Path; Direction=1; Protocol=17; LocalPorts=$spec.Port; Action=1 }
            function New-Object { @{ Rules=@($rule); CurrentProfileTypes=2 } }
            function Start-Process($exe,$line) {
                $setup.Command = [Text.Encoding]::Unicode.GetString([Convert]::FromBase64String(($line -split ' ')[-1]))
                @{ ExitCode=1 }
            }
            Check ((& $saved -Folder $folder -Remove) -eq 'change' -and !$setup.Command) 'removal preflight never elevates'
            $null = & $saved -Folder $folder -Remove -Apply
            Check ($setup.Command.Contains($saved.ToString()) -and !$setup.Command.Contains('swapped')) 'elevate only the checked copy'
        }
        Finish-Friends $folder
        $env:OPENSMASH_FRIENDS_DIR = $box
        foreach ($value in '0','false','bad','') {
            [IO.File]::WriteAllText("$box\steam_sync.txt",$value)
            Add-Steam $folder
            Check (!(Test-Path "$box\steam-ran.txt")) "Steam disabled for [$value]"
        }
        [IO.File]::WriteAllText("$box\steam_sync.txt",'1')
        Add-Steam $folder
        Open-Friends $folder
        $log = Get-SetupLog
        Check ($setup.Notes -match 'Firewall access') 'unavailable network helper is kept in mind'
        Check ((Test-Path "$box\steam-ran.txt") -and (Test-Path "$box\opened.txt")) 'Steam and the start still happen after a firewall failure'
        Check (!($log | Where-Object { $_ -cmatch '^(ALLOW|SKIP|ADD TO STEAM|OPEN|CLOSE|INSTALL SDK)$' })) 'nothing was asked'
    } elseif ($Copy -or $Tab) {
        $zip = "$box\package"
        [void][IO.Directory]::CreateDirectory($zip)
        Copy-Item -LiteralPath "$folder\update.ps1" -Destination $zip
        [IO.File]::WriteAllText("$zip\report.ps1",'exit 0')
        $before = [IO.File]::ReadAllText("$folder\friends.ps1")
        if ($Tab) {
            [IO.File]::WriteAllText("$folder\state.json",'{"key":"test"}')
            [IO.File]::WriteAllText("$zip\friends.ps1",'param([switch]$Check,[switch]$NoStart); if ($Check) { exit 0 }; exit 2')
            & "$zip\update.ps1" -List | Out-Null
            & "$zip\update.ps1" -Panel $SetupSession -To $box | Out-Null
            Check ($LASTEXITCODE -eq 1 -and !$setup.Folder -and [IO.File]::ReadAllText("$folder\friends.ps1") -eq $before) 'missing previous tab rolls back'
            return
        }
        [IO.File]::WriteAllText("$zip\friends.ps1",'param([switch]$Check,[switch]$NoStart); if ($Check) { exit 0 }; exit 6')
        & "$zip\update.ps1" -List | Out-Null
        & "$zip\update.ps1" -Panel $SetupSession -To $box | Out-Null
        Check ($LASTEXITCODE -eq 1 -and !$setup.Folder -and [IO.File]::ReadAllText("$folder\friends.ps1") -eq $before) 'failed stand-in build rolls back'
        [IO.File]::WriteAllText("$zip\friends.ps1",$before + ' ')
        $env:OPENSMASH_FRIENDS_DIR = $box
        [void][IO.Directory]::CreateDirectory("$folder\app")
        [IO.File]::WriteAllText("$folder\app\built.txt",'test')
        function Start-Process { [pscustomobject]@{ HasExited=$true } }
        & "$zip\update.ps1" -List | Out-Null
        & "$zip\update.ps1" -Panel $SetupSession -To $box | Out-Null
        Check ($LASTEXITCODE -eq 1 -and !$setup.Folder -and [IO.File]::ReadAllText("$folder\friends.ps1") -eq $before) 'failed startup rolls back'
        function Start-Process {
            [IO.File]::WriteAllText("$box\started.txt",'test')
            if ($stopBuild) { $SetupSession.Closed.Set() }
            [pscustomobject]@{ HasExited=$false }
        }
        $stopBuild = $true
        & "$zip\update.ps1" -Panel $SetupSession -To $box | Out-Null
        Check ($LASTEXITCODE -eq 1 -and !$setup.Folder -and [IO.File]::ReadAllText("$folder\friends.ps1") -eq $before) 'stop before commit rolls back'
        $stopBuild = $false
        $SetupSession.Closed.Reset()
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
