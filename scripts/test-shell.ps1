[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$output = Join-Path $root 'tests\NaxFolders.Shell.Tests\bin'
New-Item -ItemType Directory -Force -Path $output | Out-Null
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path -LiteralPath $vswhere)) { throw 'vswhere.exe was not found. Install the build tools with: winget install Microsoft.VisualStudio.BuildTools' }
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if ([string]::IsNullOrWhiteSpace($vs)) { throw 'The installed C++ x64 build tools were not found.' }
$vcvars = Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat'
$source = Join-Path $root 'tests\NaxFolders.Shell.Tests\RedrawTests.cpp'
$manifest = Join-Path $root 'src\NaxFolders\app.manifest'
# vcvars looks for vswhere on the PATH; the installer folder is added so it finds the same one.
$vswhereFolder = Split-Path -Parent $vswhere
$command = "set `"PATH=$vswhereFolder;%PATH%`" && `"$vcvars`" >nul && cl /nologo /W4 /WX /EHsc /permissive- /std:c++20 /MT /DUNICODE /D_UNICODE `"$source`" /Fo`"$output\\`" /Fe`"$output\RedrawTests.exe`" /link /DYNAMICBASE /NXCOMPAT /MANIFEST:EMBED /MANIFESTINPUT:`"$manifest`""
& cmd.exe /d /c $command
if ($LASTEXITCODE -ne 0) { throw "Native test build failed: $LASTEXITCODE" }
& (Join-Path $output 'RedrawTests.exe')
if ($LASTEXITCODE -ne 0) { throw "Native redraw tests failed: $LASTEXITCODE" }
