<#
.SYNOPSIS
    Builds self contained mod2hb releases: one single file executable per platform,
    with no .NET runtime needed on the target machine.

.EXAMPLE
    .\build-release.ps1
    .\build-release.ps1 -Runtimes win-x64 -SkipTests
#>
[CmdletBinding()]
param(
    [string[]]$Runtimes = @('win-x64', 'linux-x64', 'osx-arm64'),
    [string]$OutputDirectory = 'release',
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$project = Join-Path $root 'src\Mod2Heartbeat.Cli\Mod2Heartbeat.Cli.csproj'
$props = Join-Path $root 'src\Directory.Build.props'
$version = ([xml](Get-Content $props)).Project.PropertyGroup.Version | Where-Object { $_ }
$output = Join-Path $root $OutputDirectory

if (-not $SkipTests) {
    Write-Host 'Running tests...' -ForegroundColor Cyan
    dotnet test (Join-Path $root 'src') -c Release --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed, no release was built.' }
}

if (Test-Path $output) { Remove-Item $output -Recurse -Force }
New-Item -ItemType Directory -Path $output | Out-Null

foreach ($rid in $Runtimes) {
    Write-Host "Publishing $rid..." -ForegroundColor Cyan
    $stage = Join-Path $output "mod2hb-$version-$rid"

    dotnet publish $project `
        -c Release `
        -r $rid `
        --self-contained true `
        -p:PublishSingleFile=true `
        -p:DebugType=none `
        -o $stage `
        --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "Publishing $rid failed." }

    Copy-Item (Join-Path $root 'README.md') $stage

    $archive = "$stage.zip"
    Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $archive -CompressionLevel Optimal
    $size = [math]::Round((Get-Item $archive).Length / 1MB, 1)
    Write-Host "  $([IO.Path]::GetFileName($archive)) ($size MB)" -ForegroundColor Green
}

Write-Host "`nReleases are in $output" -ForegroundColor Cyan
