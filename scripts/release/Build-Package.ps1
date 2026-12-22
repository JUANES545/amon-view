[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PublishDirectory,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$CompilerPath,
    [switch]$ProtectedInstall
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$app = [IO.Path]::GetFullPath($PublishDirectory)
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw 'Packaging requires a new output directory' }
if ($output.StartsWith($app + '\', [StringComparison]::OrdinalIgnoreCase) -or $output -eq $app) {
    throw 'Package output must be outside the published application'
}
$info = Get-Content -LiteralPath (Join-Path $app 'build-info.json') -Raw | ConvertFrom-Json
if ($info.version -notmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$' -or
    $info.sourceSha -notmatch '^[a-f0-9]{40}$' -or $info.runtime -ne 'win-x64' -or
    $info.selfContained -ne $true -or $info.product -cne 'Amon View' -or
    $info.engine -cne 'amon_engine.dll' -or $info.engineContract -ne 2 -or $info.updateChannel -cne 'manual' -or
    $info.sourceSha -cne (git -C $root rev-parse HEAD) -or $info.sourceTree -cne (git -C $root rev-parse 'HEAD^{tree}') -or
    (git -C $root status --porcelain)) { throw 'Expected a production publish from the clean current commit.' }
foreach ($file in @('MissionView.exe', 'MissionView.dll', 'MissionView.deps.json',
        'MissionView.runtimeconfig.json', 'LICENSE', 'THIRD-PARTY-NOTICES.txt', 'coreclr.dll', 'amon_engine.dll')) {
    if (-not (Test-Path -LiteralPath (Join-Path $app $file) -PathType Leaf)) { throw "Missing $file" }
}
$version = $info.version
$runtime = (Get-Content -LiteralPath (Join-Path $app 'MissionView.runtimeconfig.json') -Raw | ConvertFrom-Json).runtimeOptions
if ($runtime.framework -or $runtime.frameworks -or 'Microsoft.NETCore.App' -notin $runtime.includedFrameworks.name -or
    'Microsoft.WindowsDesktop.App' -notin $runtime.includedFrameworks.name) { throw 'Expected a self-contained desktop runtime.' }
$exeInfo = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $app 'MissionView.exe'))
if ($exeInfo.FileVersion -ne "$version.0" -or $exeInfo.ProductVersion -cne "$version+$($info.sourceSha)" -or
    (Get-FileHash (Join-Path $app $info.engine)).Hash -ne $info.engineSha256) {
    throw 'EXE version does not match the publish manifest'
}
dotnet run --file (Join-Path $PSScriptRoot 'InspectBuild.cs') -- --production $app
if (Get-ChildItem -LiteralPath $app -Recurse -File | Where-Object {
    $_.Name -eq 'settings.json' -or $_.Name -like 'desktop-labels.sqlite*' -or $_.Extension -eq '.pdb' -or
    $_.Name -like 'WindowScatter.*' -or $_.Name -match 'diagnostic.*\.json$|^amon_navigation\.dll$|\.instructions\.md$'
}) { throw 'Publish directory contains local state or debug files' }
if (-not $CompilerPath) {
    $compiler = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($compiler) { $CompilerPath = $compiler.Source }
    elseif (Test-Path -LiteralPath "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe") {
        $CompilerPath = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
    } elseif (Test-Path -LiteralPath "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") {
        $CompilerPath = "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    } else { throw 'Inno Setup 6.3+ is required. Install it through an approved process, then rerun.' }
}
if (-not (Test-Path -LiteralPath $CompilerPath -PathType Leaf)) { throw 'ISCC.exe was not found' }
New-Item -ItemType Directory -Path $output | Out-Null
$variant = if ($ProtectedInstall) { '-Protected' } else { '' }
$defines = @()
if ($ProtectedInstall) {
    if ([version]$version -le [version]'1.2.14') { throw 'The protected upgrade must be newer than 1.2.14.' }
    # The in-place upgrade must replace the entire pinned payload, leaving no obsolete binaries.
    $names = [Collections.Generic.List[string]]::new()
    foreach ($file in Get-ChildItem -LiteralPath $app -Recurse -File -Force) {
        $names.Add([IO.Path]::GetRelativePath($app, $file.FullName) + "`n")
    }
    $names.Sort([StringComparer]::Ordinal)
    $digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::Unicode.GetBytes(($names -join ''))))
    if ($digest -cne '2ADC3856C05E3C1BCC21F40EA4B8F7642D335905EDA2569B97F32CDD4B89222E') {
        throw 'Protected payload paths changed. Review the upgrade inventory before packaging.'
    }
    & (Join-Path $PSScriptRoot 'Build-ProtectedGuard.ps1')
    $guard = Join-Path $root 'obj\Production\ProtectedSetup\ProtectedUpgrade.dll'
    $guardHash = (Get-FileHash -LiteralPath $guard).Hash
    $defines = @('/DProtectedInstall=1', "/DGuardPath=$guard")
}
& $CompilerPath @defines "/DAppVersion=$version" "/DPublishDir=$app" "/DOutputDir=$output" `
    (Join-Path $root 'installer\MissionView.iss')
if ($LASTEXITCODE) { throw "Inno Setup compilation failed ($LASTEXITCODE)" }
$setup = Join-Path $output "MissionView-$version$variant-Setup.exe"
if (-not (Test-Path -LiteralPath $setup -PathType Leaf)) { throw 'Compiler did not produce the expected installer' }
$setupInfo = [Diagnostics.FileVersionInfo]::GetVersionInfo($setup)
$setupVersion = @($setupInfo.FileMajorPart, $setupInfo.FileMinorPart,
    $setupInfo.FileBuildPart, $setupInfo.FilePrivatePart) -join '.'
if ($setupVersion -ne "$version.0") {
    throw 'Installer version does not match the app'
}
# Keep the compiler's local paths outside the four public release assets.
$inventory = "$output.inno-files.tsv"
if (Test-Path -LiteralPath $inventory) { throw "Refusing to overwrite $inventory" }
Move-Item -LiteralPath (Join-Path $output 'InnoFiles.tsv') -Destination $inventory
$expected = @{}
foreach ($file in Get-ChildItem -LiteralPath $app -File -Recurse) { $expected[$file.FullName] = $file.Length }
if ($ProtectedInstall) { $expected[$guard] = (Get-Item -LiteralPath $guard).Length }
foreach ($entry in Import-Csv -LiteralPath $inventory -Delimiter "`t") {
    $source = [IO.Path]::GetFullPath($entry.SourceFilename) -replace '^\\\\\?\\',''
    if (!$expected.ContainsKey($source) -or [int64]$entry.OriginalSize -ne $expected[$source] -or
        (Get-FileHash -LiteralPath $source).Hash -ne $entry.SHA256Sum) { throw "Unexpected or changed embedded file: $source" }
    $expected.Remove($source)
}
if ($expected.Count) { throw "Inno omitted $($expected.Count) payload files." }
[IO.Compression.ZipFile]::CreateFromDirectory($app, (Join-Path $output "MissionView-$version-win-x64.zip"),
    [IO.Compression.CompressionLevel]::Optimal, $false)
if ($ProtectedInstall) {
    if ((Get-FileHash -LiteralPath $guard).Hash -ne $guardHash) { throw 'Protected preflight changed during packaging.' }
    $info | Add-Member -NotePropertyName preflightSha256 -NotePropertyValue $guardHash
    $info | Add-Member -NotePropertyName installScope -NotePropertyValue 'protected-machine'
    $info | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $output 'release-manifest.json') -Encoding utf8
} else {
    Copy-Item -LiteralPath (Join-Path $app 'build-info.json') -Destination (Join-Path $output 'release-manifest.json')
}
$lines = Get-ChildItem -LiteralPath $output -File | Sort-Object Name | ForEach-Object {
    (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + $_.Name
}
[IO.File]::WriteAllLines((Join-Path $output 'SHA256SUMS.txt'), [string[]]$lines)
& node -e "const m=JSON.parse(require('node:fs').readFileSync(process.argv[3])); require(process.argv[1]).validateAssets(process.argv[2], {...m, sha:m.sourceSha}, process.argv[4]==='True')" `
    (Join-Path $PSScriptRoot 'release.cjs') $output (Join-Path $output 'release-manifest.json') $ProtectedInstall.IsPresent.ToString()
if ($LASTEXITCODE) { throw 'Release asset verification failed' }
Write-Output "Packaged and checksummed release: $output"
