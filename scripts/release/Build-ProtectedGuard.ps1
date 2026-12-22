[CmdletBinding()]
param([switch]$TestFixtures, [switch]$CheckInstalled, [switch]$ExpectBusy)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if ($ExpectBusy -and !$CheckInstalled) { throw '-ExpectBusy requires -CheckInstalled.' }
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vc = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$vc) { throw 'Protected Setup needs MSVC x86/x64 build tools and the Windows SDK.' }
$build = New-Item -ItemType Directory -Force -Path (Join-Path $root 'obj\Production\ProtectedSetup')
Push-Location -LiteralPath $build.FullName
try {
    $init = 'call "' + $vc + '\VC\Auxiliary\Build\vcvars32.bat" >nul && cl /nologo /std:c++17 /W4 /WX /O2 /MT /EHsc /guard:cf '
    & $env:ComSpec /d /c ($init + '/LD ..\..\..\installer\ProtectedUpgrade.cpp /link /GUARD:CF /EXPORT:CheckProtectedInstall=_CheckProtectedInstall@4')
    if ($LASTEXITCODE) { throw 'Protected Setup preflight build failed.' }
    if ($TestFixtures -or $CheckInstalled) {
        & $env:ComSpec /d /c ($init + '..\..\..\tests\ProtectedUpgradeTests.cpp /link /GUARD:CF')
        if ($LASTEXITCODE) { throw 'Protected Setup fixture build failed.' }
        $arguments = @(if ($CheckInstalled) {
            (Join-Path $build.FullName 'ProtectedUpgrade.dll')
            (Join-Path $env:ProgramW6432 'Amon View Protected')
            if ($ExpectBusy) { '--expect-busy' }
        })
        & .\ProtectedUpgradeTests.exe @arguments
        if ($LASTEXITCODE) { throw 'Protected Setup preflight check failed.' }
    }
} finally { Pop-Location }
