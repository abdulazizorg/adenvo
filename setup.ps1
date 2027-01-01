<#
.SYNOPSIS
  Sets up Adenvo Frame for development on Windows: checks the tools, restores, builds and tests.

.DESCRIPTION
  1. Checks for the .NET 10 SDK, FFmpeg and ffprobe.
  2. Offers to install whatever is missing with winget (nothing is installed without your consent).
  3. Restores, builds and tests the solution.
  Optionally creates the self-contained release folder and starts the app.

.PARAMETER Yes
  Install missing tools without asking. This also accepts their winget package agreements.

.PARAMETER CheckOnly
  Only report which tools are present. Installs and builds nothing.

.PARAMETER SkipTests
  Build without running the test suites.

.PARAMETER Publish
  Also create dist\AdenvoFrame-win-x64 (self-contained, no .NET needed on the target PC).

.PARAMETER Run
  Start the editor when everything else has succeeded.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\setup.ps1

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\setup.ps1 -Publish -Run
#>
[CmdletBinding()]
param(
    [switch]$Yes,
    [switch]$CheckOnly,
    [switch]$SkipTests,
    [switch]$Publish,
    [switch]$Run
)

$ErrorActionPreference = 'Stop'
# Avalonia's build tasks send anonymous telemetry unless this is set (docs/DEPENDENCIES.md).
$env:AVALONIA_TELEMETRY_OPTOUT = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

function Write-Step([string]$Text) { Write-Host "`n==> $Text" -ForegroundColor Cyan }

function Update-SessionPath {
    # Tools installed a moment ago are on the stored PATH but not on this session's copy.
    $known = $env:PATH -split ';'
    $stored = (@('Machine', 'User') | ForEach-Object { [Environment]::GetEnvironmentVariable('Path', $_) }) -join ';'
    foreach ($dir in ($stored -split ';')) {
        if ($dir -and $known -notcontains $dir) { $env:PATH += ";$dir" }
    }
}

function Test-DotNetSdk {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { return $false }
    return [bool](& dotnet --list-sdks | Where-Object { $_ -match '^10\.' })
}

function Test-FFmpeg {
    # Same order as src/Adenvo.Frame.Media/Ffmpeg/FfmpegTools.cs.
    $dir = $env:ADENVO_FFMPEG_DIR
    if ($dir -and (Test-Path (Join-Path $dir 'ffmpeg.exe')) -and (Test-Path (Join-Path $dir 'ffprobe.exe'))) { return $true }
    return [bool]((Get-Command ffmpeg.exe -ErrorAction SilentlyContinue) -and (Get-Command ffprobe.exe -ErrorAction SilentlyContinue))
}

function Install-Tool([string]$Name, [string]$PackageId) {
    if (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
        throw "$Name is missing and winget is not available. Install it manually; see docs/BUILDING.md."
    }
    if (-not $Yes) {
        $answer = Read-Host "$Name is missing. Install '$PackageId' with winget and accept its license? [y/N]"
        if ($answer -notmatch '^(y|yes)$') { throw "$Name is required. Install it and run setup.ps1 again." }
    }
    & winget install --id $PackageId --exact --source winget --accept-package-agreements --accept-source-agreements --disable-interactivity
    $code = $LASTEXITCODE
    Update-SessionPath
    if ($code -ne 0) { Write-Warning "winget returned exit code $code for $PackageId." }
}

function Invoke-DotNet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($args[0]) failed with exit code $LASTEXITCODE." }
}

Push-Location $PSScriptRoot
try {
    Write-Step 'Checking required tools'
    Update-SessionPath
    $tools = @(
        @{ Name = '.NET 10 SDK'; Package = 'Microsoft.DotNet.SDK.10'; Test = { Test-DotNetSdk } },
        @{ Name = 'FFmpeg and ffprobe'; Package = 'Gyan.FFmpeg'; Test = { Test-FFmpeg } }
    )
    $missing = 0
    foreach ($tool in $tools) {
        if (& $tool.Test) { Write-Host "  found    $($tool.Name)"; continue }
        Write-Host "  missing  $($tool.Name)" -ForegroundColor Yellow
        if ($CheckOnly) { $missing++; continue }
        Install-Tool $tool.Name $tool.Package
        if (-not (& $tool.Test)) { throw "$($tool.Name) is still not available. Open a new terminal and run setup.ps1 again." }
        Write-Host "  ready    $($tool.Name)"
    }
    if ($CheckOnly) { exit $missing }

    # One build node and no shared compiler keep memory use low enough for 8 GB machines.
    Write-Step 'Building'
    Invoke-DotNet build Adenvo.Frame.slnx '-m:1' '-p:UseSharedCompilation=false'

    if (-not $SkipTests) {
        # The suites run one after another: both render video and would compete for memory.
        Write-Step 'Running engine and media tests'
        Invoke-DotNet test tests/Adenvo.Frame.Tests/Adenvo.Frame.Tests.csproj --no-build
        Write-Step 'Running UI tests (headless)'
        Invoke-DotNet test tests/Adenvo.Frame.UiTests/Adenvo.Frame.UiTests.csproj --no-build
    }

    if ($Publish) {
        Write-Step 'Creating the release folder'
        Invoke-DotNet publish src/Adenvo.Frame.App/Adenvo.Frame.App.csproj -c Release -r win-x64 --self-contained true -o dist/AdenvoFrame-win-x64 '-m:1' '-p:UseSharedCompilation=false'
        Write-Host "  Release: $(Join-Path $PSScriptRoot 'dist\AdenvoFrame-win-x64\AdenvoFrame.exe')"
    }

    Write-Step 'Setup finished'
    if ($Run) { Invoke-DotNet run --project src/Adenvo.Frame.App --no-build }
    else { Write-Host '  Start the editor with: dotnet run --project src/Adenvo.Frame.App' }
}
finally { Pop-Location }
