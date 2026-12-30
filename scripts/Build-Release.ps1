[CmdletBinding()]
param(
    [ValidateSet('Both', 'Installer', 'Portable')]
    [string] $Package = 'Both',
    [string] $Version = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
Set-Location $repositoryRoot

$solution = Join-Path $repositoryRoot 'PotatoLauncher.sln'
$appProject = Join-Path $repositoryRoot 'src\PotatoLauncher.App\PotatoLauncher.App.csproj'
$testProject = Join-Path $repositoryRoot 'tests\PotatoLauncher.Tests\PotatoLauncher.Tests.csproj'
$publishDirectory = Join-Path $repositoryRoot 'artifacts\publish\win-x64'
$portableDirectory = Join-Path $repositoryRoot 'artifacts\portable\win-x64'
$installerDirectory = Join-Path $repositoryRoot 'artifacts\installer'
$runtimeIdentifier = 'win-x64'
$configuration = 'Release'

function Invoke-DotNet {
    param([Parameter(ValueFromRemainingArguments = $true)][string[]] $Arguments)
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet $($Arguments -join ' ') failed with exit code $LASTEXITCODE."
    }
}

if ([string]::IsNullOrWhiteSpace($Version)) {
    $versionOutput = & dotnet msbuild $appProject '-getProperty:Version'
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace(($versionOutput -join '').Trim())) {
        throw 'Could not read the application version from Directory.Build.props.'
    }
    $Version = ($versionOutput -join '').Trim()
}
if ($Version -notmatch '^\d+\.\d+\.\d+([.-][0-9A-Za-z.-]+)?$') {
    throw "Invalid application version '$Version'. Use a semantic version such as 2.0.0."
}

Write-Host "Building Potato Launcher $Version for $runtimeIdentifier" -ForegroundColor Cyan
Write-Host 'The WPF application is src/PotatoLauncher.App/PotatoLauncher.App.csproj.' -ForegroundColor DarkGray

Invoke-DotNet restore $solution
Invoke-DotNet build $solution --configuration $configuration --no-restore "-p:Version=$Version"
Invoke-DotNet test $testProject --configuration $configuration --no-build --no-restore --logger 'console;verbosity=normal'

# Restore the app with its Windows runtime pack before publishing self-contained.
Invoke-DotNet restore $appProject --runtime $runtimeIdentifier '-p:SelfContained=true' "-p:Version=$Version"

if (Test-Path $publishDirectory) {
    Remove-Item $publishDirectory -Recurse -Force
}
New-Item -ItemType Directory -Path $publishDirectory -Force | Out-Null

Invoke-DotNet publish $appProject --configuration $configuration --runtime $runtimeIdentifier --self-contained true --no-restore --output $publishDirectory '-p:PublishSingleFile=false' '-p:PublishTrimmed=false' "-p:Version=$Version"

$requiredFiles = @(
    'PotatoLauncher.exe',
    'PotatoLauncher.dll',
    'PotatoLauncher.deps.json',
    'PotatoLauncher.runtimeconfig.json',
    'PresentationFramework.dll',
    'PresentationCore.dll',
    'WindowsBase.dll'
)
foreach ($file in $requiredFiles) {
    if (!(Test-Path (Join-Path $publishDirectory $file) -PathType Leaf)) {
        throw "Self-contained WPF publish is incomplete: missing $file in $publishDirectory."
    }
}

$artifacts = [Collections.Generic.List[string]]::new()

if ($Package -in @('Both', 'Portable')) {
    if (Test-Path $portableDirectory) {
        Remove-Item $portableDirectory -Recurse -Force
    }
    New-Item -ItemType Directory -Path $portableDirectory -Force | Out-Null
    Copy-Item (Join-Path $publishDirectory '*') $portableDirectory -Recurse -Force
    Set-Content -Path (Join-Path $portableDirectory 'portable.flag') -Value 'Portable mode enabled' -Encoding ascii
    New-Item -ItemType Directory -Path (Join-Path $portableDirectory 'data') -Force | Out-Null
    Set-Content -Path (Join-Path $portableDirectory 'data\.keep') -Value 'Portable data directory' -Encoding ascii

    $portableZip = Join-Path $repositoryRoot "artifacts\PotatoLauncher-$Version-Portable-$runtimeIdentifier.zip"
    if (Test-Path $portableZip) { Remove-Item $portableZip -Force }
    Compress-Archive -Path (Join-Path $portableDirectory '*') -DestinationPath $portableZip -CompressionLevel Optimal
    if (!(Test-Path $portableZip -PathType Leaf)) {
        throw 'Portable ZIP was not created.'
    }
    $artifacts.Add($portableZip)
}

if ($Package -in @('Both', 'Installer')) {
    $programFilesX86 = [Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFilesX86)
    $programFiles = [Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFiles)
    $isccCandidates = @(
        (Join-Path $programFilesX86 'Inno Setup 6\ISCC.exe'),
        (Join-Path $programFiles 'Inno Setup 6\ISCC.exe')
    ) | Where-Object { ![string]::IsNullOrWhiteSpace($_) -and (Test-Path $_ -PathType Leaf) }

    $iscc = $isccCandidates | Select-Object -First 1
    if (!$iscc) {
        throw 'Inno Setup 6 compiler (ISCC.exe) was not found. Install Inno Setup 6, then rerun build-installer.bat.'
    }

    New-Item -ItemType Directory -Path $installerDirectory -Force | Out-Null
    & $iscc "/DMyAppVersion=$Version" "/DSourceRoot=$repositoryRoot" (Join-Path $repositoryRoot 'packaging\installer\PotatoLauncher-Setup.iss')
    if ($LASTEXITCODE -ne 0) {
        throw "Inno Setup failed with exit code $LASTEXITCODE."
    }

    $installer = Join-Path $installerDirectory "PotatoLauncher-$Version-Setup-$runtimeIdentifier.exe"
    if (!(Test-Path $installer -PathType Leaf)) {
        throw "Inno Setup completed without producing the expected installer: $installer"
    }
    $artifacts.Add($installer)
}

$artifactRoot = [IO.Path]::GetFullPath((Join-Path $repositoryRoot 'artifacts'))
$artifactRootPrefix = $artifactRoot + [IO.Path]::DirectorySeparatorChar
$checksumFile = Join-Path $artifactRoot 'SHA256SUMS.txt'
$checksumLines = foreach ($artifact in $artifacts) {
    $fullArtifactPath = [IO.Path]::GetFullPath($artifact)
    if (!$fullArtifactPath.StartsWith($artifactRootPrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Cannot create a relative checksum entry for an artifact outside ${artifactRoot}: ${fullArtifactPath}"
    }
    $relativeArtifactPath = $fullArtifactPath.Substring($artifactRootPrefix.Length).Replace('\', '/')
    $hash = Get-FileHash -LiteralPath $fullArtifactPath -Algorithm SHA256
    "$($hash.Hash.ToLowerInvariant())  $relativeArtifactPath"
}
$checksumLines | Set-Content -LiteralPath $checksumFile -Encoding ascii

Write-Host ''
Write-Host "Build and test succeeded: Potato Launcher $Version" -ForegroundColor Green
Write-Host "Publish output: $publishDirectory"
foreach ($artifact in $artifacts) {
    Write-Host "Artifact: $artifact"
}
Write-Host "Checksums: $checksumFile"
