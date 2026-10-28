[CmdletBinding()]
param(
    [string]$IsccPath
)

$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "src\NaxFolders\NaxFolders.csproj"
$installerScript = Join-Path $root "installer\Nax-Folders.iss"
$iconPath = Join-Path $root "src\NaxFolders\Assets\AppIcon.ico"
$artifacts = Join-Path $root "artifacts"

[xml]$props = Get-Content -LiteralPath (Join-Path $root "Directory.Build.props")
$version = [string]$props.Project.PropertyGroup.Version
if ([string]::IsNullOrWhiteSpace($version)) { throw "The Version property is missing in Directory.Build.props." }
if ($version -notmatch '^(\d+)\.(\d+)\.(\d+)(?:-[0-9A-Za-z]+\.(\d+))?$') { throw "Unsupported version format: $version" }
$numericVersion = "$($Matches[1]).$($Matches[2]).$($Matches[3]).$(if ($Matches[4]) { $Matches[4] } else { 0 })"

$publishDir = Join-Path $artifacts "NaxFolders-v$version-win-x64"
if (Test-Path -LiteralPath $publishDir) {
    $resolvedPublishDir = [System.IO.Path]::GetFullPath($publishDir)
    $artifactRoot = [System.IO.Path]::GetFullPath($artifacts).TrimEnd('\') + '\'
    if (-not $resolvedPublishDir.StartsWith($artifactRoot, [System.StringComparison]::OrdinalIgnoreCase)) { throw "The publish directory must be inside $artifactRoot." }
    Remove-Item -LiteralPath $resolvedPublishDir -Recurse -Force
}
& dotnet publish $project -c Release -r win-x64 --self-contained false -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

# The machine-wide Inno Setup 7 (winget per-user install) is the only one used, unless -IsccPath names another.
if ([string]::IsNullOrWhiteSpace($IsccPath)) { $IsccPath = Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 7\ISCC.exe" }
if (-not (Test-Path -LiteralPath $IsccPath)) { throw "Inno Setup 7 compiler not found at $IsccPath. Install it with: winget install JRSoftware.InnoSetup.7" }

$installerBaseName = "NaxFolders-v$version-setup-win-x64"
& $IsccPath /Qp "/DAppVersion=$version" "/DNumericVersion=$numericVersion" "/DSourceDir=$publishDir" "/DOutputDir=$artifacts" "/DInstallerBaseName=$installerBaseName" "/DIconPath=$iconPath" $installerScript
if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed with exit code $LASTEXITCODE" }

Write-Host "Built installer: $(Join-Path $artifacts ($installerBaseName + '.exe'))"
