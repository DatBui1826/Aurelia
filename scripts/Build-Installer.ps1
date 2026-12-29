param(
    [string]$DotnetExe = "",
    [string]$IsccExe = "",
    [switch]$SkipPublish
)

$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot

if (-not $SkipPublish) {
    & (Join-Path $PSScriptRoot "Build-PortableRelease.ps1") -DotnetExe $DotnetExe
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

if (-not $IsccExe) {
    $candidates = @(
        "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
        "C:\Program Files\Inno Setup 6\ISCC.exe",
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    )
    $IsccExe = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $IsccExe) {
        $cmd = Get-Command iscc -ErrorAction SilentlyContinue
        if ($cmd) { $IsccExe = $cmd.Source }
    }
}

if (-not $IsccExe -or -not (Test-Path $IsccExe)) {
    throw "Could not find Inno Setup compiler (ISCC.exe). Install via: winget install JRSoftware.InnoSetup"
}

$issPath = Join-Path $PSScriptRoot "Aurelia.iss"
Write-Host "Compiling Windows installer with $IsccExe ..."
& $IsccExe $issPath
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$exe = Get-ChildItem (Join-Path $repo "dist") -Filter "Aurelia-Setup-*.exe" | Sort-Object LastWriteTime -Descending | Select-Object -First 1
if ($exe) {
    $sizeMb = [Math]::Round($exe.Length / 1MB, 1)
    Write-Host "Done! Windows Installer ready: $($exe.FullName) ($sizeMb MB)"
}
