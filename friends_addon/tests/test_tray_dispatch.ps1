# Run only the final launch dispatch. Mock all starts, Wait-Reopen, and use an isolated slow shortcut hook.
param([string]$Source = (Join-Path $PSScriptRoot '..\friends.ps1'))
$ErrorActionPreference='Stop'
$sourceText=[IO.File]::ReadAllText((Resolve-Path $Source))
$null=[scriptblock]::Create($sourceText)
$start=$sourceText.LastIndexOf('if (-not $can) {   # (a tab')
if($start -lt 0){throw 'dispatch missing'}
$dispatch=[scriptblock]::Create($sourceText.Substring($start))
$addon=Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString())
$null=New-Item -ItemType Directory $addon
try {
    Set-Content -Path "$addon\shortcuts.ps1" -Value 'function Set-Shortcuts { $events.Add("scan"); Start-Sleep -Milliseconds 200; throw "slow shell" }'
    function Write-Log($message) { $events.Add('logged') }
    function Wait-Reopen { $events.Add('wait') }
    function Start-Sleep { param($Milliseconds) }
    function Get-CimInstance { [pscustomobject]@{ CommandLine = 'OpenSmash.exe' } }
    function Get-Process($Name,$ErrorAction) {
        if ($Name -eq 'OpenSmash.Friends' -and $warm) { [pscustomobject]@{Path=$app} }
        if ($Name -eq 'OpenSmash' -and $opened) {
            # Same-root launcher without a window while it starts. It must not be duplicated.
            $process = [pscustomobject]@{ Id = 123456; Path = "$root\OpenSmash.exe"; MainWindowHandle = [IntPtr]::Zero }
            $process | Add-Member ScriptMethod Refresh { }
            $process
        }
    }
    function Start-Process($FilePath,$ArgumentList,$WorkingDirectory,$WindowStyle) {
        $events.Add($FilePath)
        if($Play -and $FilePath -eq $tabbed -and $env:OSF_PLAY -ne '1'){throw 'Play lost'}
        if($automatic -and $FilePath -eq $app -and $ArgumentList -match '--show' -and $ArgumentList -notmatch '--reopen'){throw 'reopen flag missing'}
    }
    function Check($warm,$opened,$why,$Play,$automatic,$expected) {
        $events=New-Object 'System.Collections.Generic.List[string]'
        $app='companion'; $root=$addon; $tabbed='launcher'; $official='official'; $can=$true; $may='own'
        $env:OSF_PLAY=$null
        & $dispatch
        if(($events -join ',') -ne $expected){throw "got $($events -join ',') expected $expected"}
        "PASS $expected"
    }
    Check 1 0 '' 0 0 'wait,companion,wait,launcher'
    Check 1 1 '' 0 0 'wait'
    Check 1 1 '' 0 1 'wait'
    Check 0 0 '' 0 0 'wait,companion,wait,launcher,scan,logged'
    Check 0 0 '' 1 0 'wait,companion,wait,launcher,scan,logged'
    Check 1 0 'missing tab' 0 0 'wait,wait,companion'
    Check 1 0 'missing tab' 0 1 'wait,wait,companion'
    Check 0 0 'the OpenSmash update is not finished' 0 0 'wait,wait,companion,wait,official,scan,logged'
} finally {
    Remove-Item -LiteralPath "$addon\shortcuts.ps1"
    Remove-Item -LiteralPath $addon
}
