param(
    [string]$DotnetPath,
    [string]$WixPath,
    [string]$OpenRgbArchive,
    [string]$OpenRgbSourceArchive,
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version
)

$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot -Parent
$appProject = Join-Path $project 'src\RGBender'
$projectFile = Join-Path $appProject 'RGBender.csproj'
$artifacts = Join-Path $project 'artifacts'
$payload = Join-Path $artifacts 'win-x64'
$extract = Join-Path $artifacts 'engine-extract'
$downloads = Join-Path $artifacts 'downloads'

$localSettings = @{}
$dotenv = Join-Path $project '.env'
if (Test-Path -LiteralPath $dotenv -PathType Leaf) {
    foreach ($line in Get-Content -LiteralPath $dotenv) {
        if (!$line.Trim() -or $line.TrimStart().StartsWith('#')) { continue }
        if ($line -notmatch '^\s*(RGBENDER_[A-Z0-9_]+)\s*=(.*)$') { continue }
        $key, $value = $Matches[1], $Matches[2].Trim()
        if ($value.Length -ge 2 -and ($value.StartsWith('"') -and $value.EndsWith('"') -or
                $value.StartsWith("'") -and $value.EndsWith("'"))) {
            $value = $value.Substring(1, $value.Length - 2)
        }
        $localSettings[$key] = $value
    }
}

function Get-Setting([string]$ExplicitValue, [string]$Key, [string]$Fallback) {
    foreach ($value in $ExplicitValue, [Environment]::GetEnvironmentVariable($Key), $localSettings[$Key], $Fallback) {
        if (![string]::IsNullOrWhiteSpace($value)) { return $value }
    }
}

function Get-ProjectPath([string]$Path) {
    if ([IO.Path]::IsPathRooted($Path)) { return $Path }
    return Join-Path $project $Path
}

function Resolve-BuildTool([string]$Tool, [string]$Name) {
    $candidate = Get-ProjectPath $Tool
    if (Test-Path -LiteralPath $candidate -PathType Leaf) {
        return (Resolve-Path -LiteralPath $candidate).Path
    }
    $command = Get-Command -Name $Tool -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if (!$command) { throw "Cannot find $Name. Install it or configure its path in .env." }
    return $command.Source
}

function Assert-ArchiveHash([string]$Path, [string]$Hash) {
    if ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $Hash) {
        throw "Unexpected archive SHA-256 for $Path. Use the pinned OpenRGB 1.1 archive."
    }
}

function Get-OpenRgbArchive([string]$ConfiguredPath, [string]$FileName, [uri]$Url, [string]$Hash) {
    if ($ConfiguredPath) {
        $path = Get-ProjectPath $ConfiguredPath
        Assert-ArchiveHash $path $Hash
        return (Resolve-Path -LiteralPath $path).Path
    }

    $path = Join-Path $downloads $FileName
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) {
        New-Item -ItemType Directory -Path $downloads -Force | Out-Null
        $temporary = "$path.$([guid]::NewGuid()).tmp"
        try {
            Invoke-WebRequest -Uri $Url -OutFile $temporary -TimeoutSec 120 -UseBasicParsing
            Assert-ArchiveHash $temporary $Hash
            Move-Item -LiteralPath $temporary -Destination $path -Force
        }
        finally {
            if (Test-Path -LiteralPath $temporary -PathType Leaf) {
                Remove-Item -LiteralPath $temporary
            }
        }
    }
    Assert-ArchiveHash $path $Hash
    return $path
}

if (!$Version) {
    $projectDefinition = [xml](Get-Content -LiteralPath $projectFile -Raw)
    $Version = $projectDefinition.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
}
$DotnetPath = Resolve-BuildTool (Get-Setting $DotnetPath 'RGBENDER_DOTNET' 'dotnet') '.NET SDK'
$WixPath = Resolve-BuildTool (Get-Setting $WixPath 'RGBENDER_WIX' 'wix') 'WiX'
$binary = @{
    ConfiguredPath = Get-Setting $OpenRgbArchive 'RGBENDER_OPENRGB_ARCHIVE'
    FileName = 'OpenRGB_1.1_x64.zip'
    Url = 'https://codeberg.org/OpenRGB/OpenRGB/releases/download/release_1.1/OpenRGB_1.1_Windows_64_8e16de2.zip'
    Hash = '63291726C6FC84EB479EF2EE752E97E1187F6CE9C49FD27EEE40DED588A8172A'
}
$source = @{
    ConfiguredPath = Get-Setting $OpenRgbSourceArchive 'RGBENDER_OPENRGB_SOURCE_ARCHIVE'
    FileName = 'OpenRGB-1.1-source.zip'
    Url = 'https://codeberg.org/OpenRGB/OpenRGB/archive/release_1.1.zip'
    Hash = '41787425923B7E1E9F314BC4F09B7E0C31DA5DB94C10858F37AE7366C31655D2'
}
$OpenRgbArchive = Get-OpenRgbArchive @binary
$OpenRgbSourceArchive = Get-OpenRgbArchive @source

Push-Location $project
try {
    & $DotnetPath publish $projectFile -c Release -r win-x64 --self-contained true -p:Version=$Version -o $payload --nologo -warnaserror
    if ($LASTEXITCODE -ne 0) { throw 'The RGBender build failed.' }
}
finally {
    Pop-Location
}

Expand-Archive -LiteralPath $OpenRgbArchive -DestinationPath $extract -Force
$backend = Join-Path $payload 'engine'
$upstream = Join-Path $extract 'OpenRGB Windows 64-bit'
New-Item -ItemType Directory -Path $backend -Force | Out-Null
Get-ChildItem -LiteralPath $upstream -Force | Copy-Item -Destination $backend -Recurse -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'engine-detectors.json') -Destination (Join-Path $backend 'detectors.json') -Force

$licenses = Join-Path $payload 'licenses'
New-Item -ItemType Directory -Path $licenses -Force | Out-Null
Copy-Item -LiteralPath $OpenRgbSourceArchive -Destination (Join-Path $licenses 'OpenRGB-1.1-source.zip') -Force
Copy-Item -LiteralPath (Join-Path $project 'LICENSE') -Destination (Join-Path $licenses 'RGBender-MIT.txt') -Force

Add-Type -AssemblyName System.IO.Compression
$zip = [IO.Compression.ZipFile]::OpenRead($OpenRgbSourceArchive)
try {
    $entry = $zip.GetEntry('openrgb/LICENSE')
    $reader = [IO.StreamReader]::new($entry.Open())
    try { [IO.File]::WriteAllText((Join-Path $licenses 'OpenRGB-GPL-2.0.txt'), $reader.ReadToEnd()) }
    finally { $reader.Dispose() }
}
finally { $zip.Dispose() }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'ThirdPartyNotices.txt') -Destination $licenses -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LibreHardwareMonitor-MPL-2.0.txt') -Destination $licenses -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'NAudio-MIT.txt') -Destination $licenses -Force

$previousDotnetRoot = $env:DOTNET_ROOT_X64
$previousRollForward = $env:DOTNET_ROLL_FORWARD
try {
    $env:DOTNET_ROOT_X64 = Split-Path $DotnetPath -Parent
    $env:DOTNET_ROLL_FORWARD = 'Major'
    $installer = Join-Path $artifacts "RGBender-$Version-win-x64.msi"
    & $WixPath build (Join-Path $PSScriptRoot 'RGBender.wxs') -arch x64 -d "ProductVersion=$Version" -b "payload=$payload" -b "branding=$(Join-Path $appProject 'Assets')" -o $installer
    if ($LASTEXITCODE -ne 0) { throw 'Windows Installer packaging failed.' }
}
finally {
    $env:DOTNET_ROOT_X64 = $previousDotnetRoot
    $env:DOTNET_ROLL_FORWARD = $previousRollForward
}

Get-Item -LiteralPath $installer
