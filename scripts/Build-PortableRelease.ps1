param(
    [string]$DotnetExe = "",
    [string]$OutputDir = "",
    [string]$ZipPath = ""
)

$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot

if (-not $DotnetExe) {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) {
        $DotnetExe = $cmd.Source
    } elseif (Test-Path "C:\Users\ADMIN\Documents\Codex\2026-11-30\hi\work\dotnet10-parts\dotnet.exe") {
        $DotnetExe = "C:\Users\ADMIN\Documents\Codex\2026-11-30\hi\work\dotnet10-parts\dotnet.exe"
    } else {
        throw "Could not find dotnet.exe. Pass -DotnetExe <path>."
    }
}

if (-not $OutputDir) { $OutputDir = Join-Path $repo "Aurelia.App\bin\Aurelia-GlassUI" }
if (-not $ZipPath) { $ZipPath = Join-Path $repo "dist\Aurelia-Portable-win-x64.zip" }

Stop-Process -Name "Aurelia.App" -ErrorAction SilentlyContinue

Write-Host "Publishing Aurelia (Release x64)..."
& $DotnetExe publish (Join-Path $repo "Aurelia.App\Aurelia.App.csproj") `
    -c Release -m:1 --no-restore --self-contained false `
    -p:Platform=x64 `
    -p:AppHostDotNetSearch=AppRelative `
    -p:AppHostRelativeDotNet=dotnet-runtime `
    -p:DebugType=None `
    -o $OutputDir
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$relBin = Join-Path $repo "Aurelia.App\bin\x64\Release\net10.0-windows10.0.19041.0\win-x64"
Copy-Item `
    (Join-Path $relBin "App.xbf"), `
    (Join-Path $relBin "MainWindow.xbf"), `
    (Join-Path $relBin "TrayPopoverWindow.xbf"), `
    (Join-Path $relBin "EqualizerResponseGraph.xbf"), `
    (Join-Path $relBin "Aurelia.App.pri") `
    -Destination $OutputDir -Force

$distDir = Split-Path -Parent $ZipPath
New-Item -ItemType Directory -Path $distDir -Force | Out-Null
if (Test-Path $ZipPath) { Remove-Item $ZipPath -Force }

Write-Host "Packaging portable ZIP -> $ZipPath ..."
Compress-Archive -Path (Join-Path $OutputDir "*") -DestinationPath $ZipPath -CompressionLevel Optimal
$sizeMb = [Math]::Round((Get-Item $ZipPath).Length / 1MB, 1)
Write-Host "Done! Portable package ready: $ZipPath ($sizeMb MB)"
