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
$version = [string](@($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }) | Select-Object -First 1)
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

# Nothing that is shipped may name a folder of the machine that built it. The account name alone is not searched, because
# it can equal the publisher name in the version information.
$forbidden = @([System.IO.Path]::GetFullPath($root).TrimEnd('\'), $env:USERPROFILE) |
    Where-Object { -not [string]::IsNullOrWhiteSpace($_) -and $_.Length -ge 3 } | Select-Object -Unique
foreach ($file in Get-ChildItem -LiteralPath $publishDir -Recurse -File) {
    if ($file.Extension -eq ".pdb") { throw "A separate debug file must not be published: $($file.Name)" }
    $bytes = [System.IO.File]::ReadAllBytes($file.FullName)
    $texts = @([System.Text.Encoding]::UTF8.GetString($bytes), [System.Text.Encoding]::Unicode.GetString($bytes))
    foreach ($value in $forbidden) {
        foreach ($text in $texts) {
            if ($text.IndexOf($value, [System.StringComparison]::OrdinalIgnoreCase) -ge 0) { throw "$($file.Name) contains a local path or account name of this machine." }
        }
    }
}

# The machine-wide Inno Setup 7 (winget per-user install) is the only one used, unless -IsccPath names another.
if ([string]::IsNullOrWhiteSpace($IsccPath)) { $IsccPath = Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 7\ISCC.exe" }
if (-not (Test-Path -LiteralPath $IsccPath)) { throw "Inno Setup 7 compiler not found at $IsccPath. Install it with: winget install JRSoftware.InnoSetup.7" }

$installerBaseName = "NaxFolders-v$version-setup-win-x64"
& $IsccPath /Qp "/DAppVersion=$version" "/DNumericVersion=$numericVersion" "/DSourceDir=$publishDir" "/DOutputDir=$artifacts" "/DInstallerBaseName=$installerBaseName" "/DIconPath=$iconPath" $installerScript
if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed with exit code $LASTEXITCODE" }

Write-Host "Built installer: $(Join-Path $artifacts ($installerBaseName + '.exe'))"
