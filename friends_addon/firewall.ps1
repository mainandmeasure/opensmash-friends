# Check first without elevation. Only our two inbound UDP rules can be added or removed.
param([string]$Folder, [switch]$Apply, [switch]$Remove, [switch]$Elevated, [switch]$Background)
$ErrorActionPreference = 'Stop'

function Get-FriendsRules($folder) {
    $root = Split-Path -Parent $folder
    if (!(Test-Path -LiteralPath "$root\tools\install_opensmash.ps1")) { $root = "$root\downloads\OpenSmash" }
    $hash = [Security.Cryptography.SHA256]::Create()
    try { $tag = [BitConverter]::ToString($hash.ComputeHash([Text.Encoding]::UTF8.GetBytes($folder.ToUpperInvariant())), 0, 8) }
    finally { $hash.Dispose() }
    @{ Name = "OpenSmash Friends - Smash ($tag)"; Path = "$root\build\ssbu.exe"; Port = '39420' }
    @{ Name = "OpenSmash Friends - Friends ($tag)"; Path = "$folder\app\OpenSmash.Friends.exe"; Port = '39421' }
}

function Test-LocalPort([string]$ports, [int]$port) {
    if (!$ports) { return $true }
    foreach ($part in $ports.Split(',')) {
        if ($part.Trim() -in '*','Any') { return $true }
        if ($part -match '^\s*(\d{1,5})\s*(?:-\s*(\d{1,5}))?\s*$') {
            $first = [int]$Matches[1]
            $last = if ($Matches[2]) { [int]$Matches[2] } else { $first }
            if ($first -le $port -and $port -le $last) { return $true }
        }
    }
    $false
}

function Get-RulePlan($spec, $rules, $profiles, $remove) {
    $ours = @($rules | Where-Object { $_.Name -eq $spec.Name })
    $exact = @($rules | Where-Object {
        $_.ApplicationName -eq $spec.Path -and $_.Direction -eq 1 -and $_.Protocol -eq 17 -and
        $_.LocalPorts -eq $spec.Port -and $_.Action -eq 1
    })
    if ($remove) {
        if (!$ours) { return 'ready' }
        if ($ours.Count -eq 1 -and $ours[0] -in $exact -and $ours[0].Grouping -eq 'OpenSmash Friends') { return 'remove' }
        return 'conflict'
    }
    foreach ($rule in $rules) {
        if ($rule.ApplicationName -ne $spec.Path -or !$rule.Enabled -or $rule.Direction -ne 1 -or !($rule.Profiles -band $profiles)) { continue }
        if ($rule.Action -eq 0 -and ($rule.Protocol -eq 256 -or ($rule.Protocol -eq 17 -and (Test-LocalPort $rule.LocalPorts $spec.Port)))) { return 'blocked' }
    }
    foreach ($rule in $exact) {
        if ($rule.Enabled -and ($rule.Profiles -band $profiles) -eq $profiles -and $rule.RemoteAddresses -eq '*') { return 'ready' }
    }
    if ($ours) { return 'conflict' }
    'add'
}

function Sync-FriendsFirewall($policy, $specs, $remove, $write) {
    $all = @($policy.Rules)
    $game = $specs[0]
    # Only single-port inbound allows for the two game executable names are in scope.
    # COM removes by name, so a collision with an unrelated rule must block removal.
    if (!$remove) {
        $matchesGame = @($all | Where-Object {
            $_.Direction -eq 1 -and $_.Protocol -eq 17 -and $_.LocalPorts -eq '39420' -and $_.Action -eq 1 -and
            $_.ApplicationName -match '(?i)(^|[\\/])(ssbu|OpenSmash)\.exe$'
        })
        $canonical = @($matchesGame | Where-Object {
            $_.ApplicationName -eq $game.Path -and $_.Name -eq $game.Name -and $_.Grouping -eq 'OpenSmash Friends' -and
            $_.Enabled -and ($_.Profiles -band 7) -eq 7 -and $_.RemoteAddresses -eq '*'
        })
        if ($matchesGame.Count -gt 1 -or ($matchesGame.Count -and !$canonical)) {
            if ((Get-RulePlan $game $all $policy.CurrentProfileTypes $false) -eq 'blocked') { return 'blocked' }
            $names = @($matchesGame.Name | Sort-Object -Unique)
            if (@($all | Where-Object { $_.Name -in $names }).Count -ne $matchesGame.Count) { return 'conflict' }
            if (!$write) { return 'change' }
            foreach ($name in $names) {
                $count = @($matchesGame | Where-Object Name -eq $name).Count
                for ($i = 0; $i -lt $count; $i++) {
                    if (!@($policy.Rules | Where-Object Name -eq $name).Count) { break }
                    $null = $policy.Rules.Remove($name)
                }
            }
            $all = @($policy.Rules)
        }
    }
    $rules = @($all | Where-Object { $_.Name -in $specs.Name -or $_.ApplicationName -in $specs.Path })
    $result = 'ready'
    foreach ($spec in $specs) {
        $plan = Get-RulePlan $spec $rules $policy.CurrentProfileTypes $remove
        if ($plan -eq 'ready') { continue }
        if ($plan -in 'blocked','conflict') { return $plan }
        if (!$write) { $result = 'change'; continue }
        if ($plan -eq 'remove') { $policy.Rules.Remove($spec.Name); continue }
        if (!(Test-Path -LiteralPath $spec.Path -PathType Leaf)) { return 'missing' }
        $rule = New-Object -ComObject HNetCfg.FWRule
        $rule.Name = $spec.Name
        $rule.Grouping = 'OpenSmash Friends'
        $rule.ApplicationName = $spec.Path
        $rule.Protocol = 17
        $rule.LocalPorts = $spec.Port
        $rule.Direction = 1
        $rule.Profiles = 2147483647
        $rule.Action = 1
        $rule.Enabled = $true
        $policy.Rules.Add($rule)
    }
    $result
}

try {
    if (!$Folder) { return 'failed' }
    $specs = @(Get-FriendsRules $Folder)
    if (!$Remove -and ($specs | Where-Object { !(Test-Path -LiteralPath $_.Path -PathType Leaf) })) { return 'missing' }
    $policy = New-Object -ComObject HNetCfg.FwPolicy2
    $state = Sync-FriendsFirewall $policy $specs $Remove ($Elevated -or $Background)
    if ($Background) { return (Sync-FriendsFirewall $policy $specs $Remove $false) }
    if ($Elevated) { exit [int]($state -ne 'ready') }
    if ($state -ne 'change' -or !$Apply) { return $state }
    if ($MyInvocation.MyCommand.CommandType -ne 'Script') { return 'failed' }
    $source = $MyInvocation.MyCommand.Definition
    $command = "& { $Source`n} -Elevated -Folder '" + $Folder.Replace("'","''") + "'"
    if ($Remove) { $command += ' -Remove' }
    $argsLine = '-NoProfile -NonInteractive -EncodedCommand ' + [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($command))
    $p = Start-Process "$PSHOME\powershell.exe" $argsLine -Verb RunAs -WindowStyle Hidden -PassThru -Wait
    if ($p.ExitCode) { return 'failed' }
    Sync-FriendsFirewall (New-Object -ComObject HNetCfg.FwPolicy2) $specs $Remove $false
} catch { if ($Elevated) { exit 1 }; 'failed' }
