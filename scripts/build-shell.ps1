[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release"
)

# Builds the Explorer module NaxFolders.Shell.dll with the installed Visual Studio Build Tools (x64). The C++ runtime is
# linked statically, so Explorer never needs a separate runtime DLL for it.

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$source = Join-Path $root "src\NaxFolders.Shell"
$output = Join-Path $source "bin\x64\$Configuration"

$vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
if (-not (Test-Path -LiteralPath $vswhere)) { throw "vswhere.exe was not found. Install the build tools with: winget install Microsoft.VisualStudio.BuildTools" }
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if ([string]::IsNullOrWhiteSpace($vs)) { throw "No Visual Studio installation with the C++ x64 tools was found." }
$vcvars = Join-Path $vs "VC\Auxiliary\Build\vcvars64.bat"

New-Item -ItemType Directory -Force -Path $output | Out-Null
$optimize = if ($Configuration -eq "Release") { "/O2 /MT" } else { "/Od /Zi /MTd" }
# vcvars looks for vswhere on the PATH; the installer folder is added so it finds the same one.
$vswhereFolder = Split-Path -Parent $vswhere
$command = "set `"PATH=$vswhereFolder;%PATH%`" && `"$vcvars`" >nul && cl /nologo /W4 /WX /EHsc /permissive- /std:c++20 /guard:cf $optimize /DUNICODE /D_UNICODE /LD " +
    "`"$source\NaxFolders.Shell.cpp`" /Fo`"$output\\`" /Fd`"$output\\`" /Fe`"$output\NaxFolders.Shell.dll`" /link /DLL /guard:cf /DYNAMICBASE /NXCOMPAT"
& cmd.exe /d /c $command
if ($LASTEXITCODE -ne 0) { throw "Building NaxFolders.Shell.dll failed with exit code $LASTEXITCODE." }
Write-Host "Built $(Join-Path $output 'NaxFolders.Shell.dll')"
