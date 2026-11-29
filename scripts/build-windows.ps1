<#
.SYNOPSIS
    Builds, tests, publishes (self-contained win-x64), and optionally packages the Inno Setup installer for BlackboxDiag.
.DESCRIPTION
    Run on Windows 10 / 11 (x64) with .NET 8 SDK installed.
#>

param(
    [switch]$SkipTests,
    [switch]$BuildInstaller
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot

Write-Host "=== BlackboxDiag Build Pipeline (.NET 8 win-x64) ===" -ForegroundColor Cyan

Push-Location $RepoRoot
try {
    Write-Host "[1/4] Restoring NuGet packages..." -ForegroundColor Yellow
    dotnet restore BlackboxDiag.sln

    Write-Host "[2/4] Building Release (x64)..." -ForegroundColor Yellow
    dotnet build BlackboxDiag.sln -c Release -p:Platform=x64 --no-restore

    if (-not $SkipTests) {
        Write-Host "[3/4] Running xUnit Test Suite..." -ForegroundColor Yellow
        dotnet test tests/BlackboxDiag.Tests/BlackboxDiag.Tests.csproj -c Release -p:Platform=x64 --no-build
    }

    Write-Host "[4/4] Publishing Self-Contained win-x64 App..." -ForegroundColor Yellow
    $PublishDir = Join-Path $RepoRoot "dist\publish\win-x64"
    dotnet publish src/BlackboxDiag.App/BlackboxDiag.App.csproj `
        -c Release `
        -r win-x64 `
        --self-contained true `
        -p:PublishSingleFile=false `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -o $PublishDir

    Write-Host "Published binary ready at: $PublishDir\BlackboxDiag.exe" -ForegroundColor Green

    if ($BuildInstaller) {
        $Iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
        if (Test-Path $Iscc) {
            Write-Host "Packaging Inno Setup Installer..." -ForegroundColor Yellow
            & $Iscc (Join-Path $RepoRoot "installer\BlackboxDiag.iss")
            Write-Host "Installer created in dist\installer\" -ForegroundColor Green
        } else {
            Write-Warning "Inno Setup 6 (ISCC.exe) not found at '$Iscc'. Install Inno Setup 6 to build the installer."
        }
    }
}
finally {
    Pop-Location
}
