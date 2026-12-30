param(
    [Parameter(Mandatory = $true)][string]$Package,
    [Parameter(Mandatory = $true)][string]$Output
)
$ErrorActionPreference = 'Stop'

$packagePath = (Resolve-Path -LiteralPath $Package).Path
$outputPath = [IO.Path]::GetFullPath($Output)
if (-not [IO.Path]::GetExtension($outputPath).Equals('.exe', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'The setup output must be an .exe file.'
}
if (Test-Path -LiteralPath $outputPath) { throw "Refusing to overwrite an existing setup: $outputPath" }
$outputDirectory = Split-Path -Parent $outputPath
if (-not (Test-Path -LiteralPath $outputDirectory -PathType Container)) { throw "Output folder does not exist: $outputDirectory" }

$compiler = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { $compiler = Join-Path $env:SystemRoot 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path -LiteralPath $compiler)) { throw 'The Windows .NET Framework C# compiler is required to build the setup executable.' }

$work = Join-Path ([IO.Path]::GetTempPath()) ('OpenSmashFriendsSetup-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $work
$source = Join-Path $PSScriptRoot 'LuminaPlaySetup.cs'
if (-not (Test-Path -LiteralPath $source)) { throw "Missing setup wizard source: $source" }
$iconPath = Join-Path (Split-Path -Parent $PSScriptRoot) 'friends_addon\companion\LuminaPlay.ico'

try {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    Add-Type -AssemblyName System.IO.Compression
    $art = Join-Path $work 'LuminaCovers.zip'
    $cache = Join-Path $env:LOCALAPPDATA 'OpenSmashFriends\covers\auto'
    $archive = [IO.Compression.ZipFile]::Open($art,[IO.Compression.ZipArchiveMode]::Create)
    $count = 0
    $bundledBytes = [long]0
    $maxCoverBytes = 120MB   # Keep LuminaPlaySetup.exe lean & well under GitHub Releases' 2 GB asset limit (app auto-fetches any remaining covers on demand)
    try {
        if (Test-Path -LiteralPath $cache -PathType Container) {
            foreach ($image in Get-ChildItem -LiteralPath $cache -File | Sort-Object LastWriteTimeUtc -Descending) {
                if ($image.Name -cnotmatch '^(?:[a-f0-9]{24}|hero_[a-f0-9]{16})\.(jpg|png)$' -or $image.Length -lt 64 -or $image.Length -gt 4MB -or ($image.Attributes -band [IO.FileAttributes]::ReparsePoint)) { continue }
                if (($bundledBytes + $image.Length) -gt $maxCoverBytes) { break }
                $header = [IO.File]::OpenRead($image.FullName)
                try { $magic = $header.ReadByte()*256 + $header.ReadByte() } finally { $header.Dispose() }
                if ($magic -notin 0xFFD8,0x8950) { continue }
                $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,$image.FullName,$image.Name,[IO.Compression.CompressionLevel]::NoCompression)
                $bundledBytes += $image.Length
                $count++
            }
        }
    } finally { $archive.Dispose() }
    Write-Output "Bundled $count automatic covers"
    $arguments = @(
        '/nologo',
        '/optimize+',
        '/target:winexe',
        "/out:$outputPath",
        '/reference:System.Drawing.dll',
        '/reference:System.Windows.Forms.dll',
        '/reference:System.IO.Compression.dll',
        '/reference:System.IO.Compression.FileSystem.dll',
        "/resource:$art,LuminaCovers.zip",
        "/resource:$packagePath,OpenSmash_FriendsAddon.zip"
    )
    if (Test-Path -LiteralPath $iconPath) { $arguments += "/win32icon:$iconPath" }
    $arguments += $source
    & $compiler @arguments
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $outputPath) -or (Get-Item -LiteralPath $outputPath).Length -lt 4096) {
        throw "C# setup bootstrap compilation failed with exit code $LASTEXITCODE."
    }
    $digest = (Get-FileHash -LiteralPath $outputPath -Algorithm SHA256).Hash
    Write-Output "Built $outputPath"
    Write-Output "SHA256 $digest"
}
finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
