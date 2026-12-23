# report.ps1 [-To <file>]: writes what a setup that did not work said, for the one who helps. Install.cmd runs it after a
# failure; it only writes that one file on this PC. No names, addresses, codes or folders of the player are in it.
param($To = (Join-Path $PSScriptRoot 'Friends-report.txt'))
$ErrorActionPreference = 'SilentlyContinue'
$env:PSModulePath = "$env:ProgramFiles\WindowsPowerShell\Modules;$env:SystemRoot\system32\WindowsPowerShell\v1.0\Modules"
function Get-Clean($t) {
    $t = $t -replace '(?i)\b[a-z][a-z0-9+.-]*://\S+', '(link)' -replace '[\w.+-]+@[\w-]+\.[\w.-]+', '(mail)' -replace '(?i)(?:(?<![a-z])[a-z]:[\\/]|\\\\[^\\/\s])(?:[^"<>|*?:\r\n]|:(?=[\\/]))*', '(folder)'
    $t = $t -replace '\b\d{1,3}(\.\d{1,3}){3}(:\d{1,5})?\b', '(address)' -replace '(?i)(?<![\w:])(?!\d{1,2}:\d{2}:\d{2}(?![\w:]))(?:[0-9a-f]{0,4}:){2,7}[0-9a-f]{0,4}(?![\w:])', '(address)' -replace '(?i)(?<![0-9a-z])[0-9a-z]{5}-[0-9a-z]{5}(?![0-9a-z])', '(code)' -replace '\d{9,}', '(number)'
    foreach ($n in $env:USERNAME, $env:COMPUTERNAME) { if ("$n".Length -gt 1) { $t = $t -replace ('(?i)(?<!\w)' + [regex]::Escape($n) + '(?!\w)'), '(name)' } }
    if ($t.Length -gt 300) { $t.Substring(0, 300) + '...' } else { $t }
}
$out = New-Object Collections.Generic.List[string]
$out.Add('OpenSmash Friends: a setup that did not work, ' + [DateTime]::UtcNow.ToString('yyyy-MM-dd HH:mm') + ' UTC')
$out.Add('Friends ' + (Get-Content "$PSScriptRoot\version.txt" -TotalCount 1) + ', Windows ' + [Environment]::OSVersion.Version + ', PowerShell ' + $PSVersionTable.PSVersion)
$dotnet = Get-Command dotnet -CommandType Application | Select-Object -First 1
$out.Add('.NET SDKs: ' + $(if ($dotnet) { (@(& $dotnet.Source --list-sdks) | ForEach-Object { "$_".Split(' ')[0] }) -join ', ' } else { 'none' }))
foreach ($p in 'OpenSmash', 'ssbu', 'OpenSmash.Friends') { if (Get-Process $p) { $out.Add("$p is open") } }
$root = Split-Path $PSScriptRoot
$out.Add('OpenSmash ' + $(if (Test-Path "$root\OpenSmash.exe") { "is in the folder above, version $(Get-Content "$root\version.txt" -TotalCount 1)" } else { 'is not in the folder above' }))
$drive = Get-PSDrive ($PSScriptRoot.Substring(0, 1)); if ($drive) { $out.Add('Free on this drive: ' + [int]($drive.Free / 1GB) + ' GB') }
$out.Add(''); $out.Add('friends.log, its end:')
Get-Content "$PSScriptRoot\friends.log" -Tail 25 | ForEach-Object { $out.Add('  ' + (Get-Clean "$_")) }
$bad = @(Get-Content "$PSScriptRoot\build.log" | Where-Object { $_ -match '\berror\b' } | ForEach-Object { Get-Clean "$_" } | Select-Object -Unique -First 15)
if ($bad) { $out.Add(''); $out.Add('build.log, its errors:'); $bad | ForEach-Object { $out.Add('  ' + $_) } }
try { [IO.File]::WriteAllLines($To, $out); "A report is in $To : send that file to the friend who gave you this. No names or addresses are in it." } catch { exit 1 }
