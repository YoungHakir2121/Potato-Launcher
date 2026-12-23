[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Release',
    [switch] $NoRestore
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$testProject = Join-Path $repositoryRoot 'tests\PotatoLauncher.Tests\PotatoLauncher.Tests.csproj'
Set-Location $repositoryRoot

if ($NoRestore) {
    & dotnet test $testProject --configuration $Configuration --no-restore
} else {
    & dotnet test $testProject --configuration $Configuration
}

if ($LASTEXITCODE -ne 0) {
    throw "The current PotatoLauncher.Tests project failed with exit code $LASTEXITCODE."
}
