# Exercises the final start block from friends.ps1 without opening a real launcher.
$ErrorActionPreference = 'Stop'
$script = [IO.File]::ReadAllText((Join-Path (Split-Path $PSScriptRoot) 'friends.ps1'))
$from = $script.IndexOf('$launchOne = New-Object Threading.Mutex', [StringComparison]::Ordinal)
$to = $script.IndexOf('if ($repairLinks) {', $from, [StringComparison]::Ordinal)
if ($from -lt 0 -or $to -le $from) { throw 'The launcher start block moved.' }
$launch = [scriptblock]::Create($script.Substring($from, $to - $from))

$root = 'C:\isolated-single-launcher-test'
$p = [pscustomobject]@{ Id = 123456; Path = "$root\OpenSmash.Launcher\bin\Release\OpenSmash.exe"; MainWindowHandle = [IntPtr]::new(1) }
$p | Add-Member -MemberType ScriptMethod -Name Refresh -Value { }
$started = 0
$fakeRunning = $true
function Get-Process { param([string]$Name) if ($Name -eq 'OpenSmash' -and $fakeRunning) { $p } }
function Get-CimInstance { [pscustomobject]@{ CommandLine = 'OpenSmash.exe' } }
function Start-Process { param($FilePath, $ArgumentList, $WorkingDirectory) $script:started++ }
function Say { }
function Wait-Reopen { }

& $launch
if ($started -ne 0) { throw "Started $started extra launchers while one was live." }
'PASS an existing launcher blocks a new launch'

$fakeRunning = $false
$app = 'C:\isolated-single-launcher-test\OpenSmash.Friends.exe'
$addon = 'C:\isolated-single-launcher-test\friends_addon'
$tabbed = "$root\OpenSmash.Launcher\bin\Release\OpenSmash.exe"
$may = 'own'; $why = ''; $show = ''; $Play = $false
& $launch
if ($started -ne 2) { throw "Expected one companion and one launcher, saw $started starts." }
'PASS a cold start opens one companion and one launcher'
