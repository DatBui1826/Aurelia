[CmdletBinding()]
param(
    [string] $DotNetPath = 'dotnet.exe',
    [string] $OutputDirectory,
    [string] $SamplesDirectory,
    [switch] $NoRestore
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repo 'Aurelia.App/Aurelia.App.csproj'
$dotnet = (Get-Command $DotNetPath -CommandType Application -ErrorAction Stop).Source
$tar = (Get-Command 'tar.exe' -CommandType Application -ErrorAction Stop).Source
$sdkRoot = Split-Path -Parent $dotnet

$sdkInfo = & $dotnet --info
if ($LASTEXITCODE -ne 0 -or !($sdkInfo -match '^\s*RID:\s*win-x64\s*$')) {
    throw 'Use a Windows x64 installation of the .NET 10 SDK.'
}
$sdkVersion = & $dotnet --version
if ($LASTEXITCODE -ne 0) {
    throw 'Could not read the .NET SDK version.'
}

$shared = Join-Path $sdkRoot 'shared'
$fxr = Join-Path $sdkRoot 'host/fxr'
$core = Join-Path $shared 'Microsoft.NETCore.App'
$aspnet = Join-Path $shared 'Microsoft.AspNetCore.App'
$runtime = Get-ChildItem -LiteralPath $core -Directory | Where-Object {
    $_.Name -match '^10\.0\.\d+$' -and
        (Test-Path -LiteralPath (Join-Path $aspnet $_.Name) -PathType Container) -and
        (Test-Path -LiteralPath (Join-Path $fxr "$($_.Name)/hostfxr.dll") -PathType Leaf)
} | Sort-Object { [version] $_.Name } -Descending | Select-Object -First 1
if (!$runtime) {
    throw 'Matching .NET 10 and ASP.NET Core 10 x64 runtimes are required in the selected SDK installation.'
}

$samples = @()
if ($SamplesDirectory) {
    $sampleRoot = (Resolve-Path -LiteralPath $SamplesDirectory).Path
    foreach ($name in @('Aurelia-beta-24-96.flac', 'Aurelia-beta-24-96.lrc')) {
        $sample = Join-Path $sampleRoot $name
        if (!(Test-Path -LiteralPath $sample -PathType Leaf)) {
            throw "Missing sample file $name."
        }
        $samples += $sample
    }
    foreach ($name in @('test-44100.flac', 'test-96000.wav')) {
        $sample = Join-Path $sampleRoot $name
        if (Test-Path -LiteralPath $sample -PathType Leaf) {
            $samples += $sample
        }
    }
}

$sourceCommit = $null
$sourceModified = $null
$git = Get-Command 'git.exe' -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
if ($git -and (Test-Path -LiteralPath (Join-Path $repo '.git'))) {
    $sourceCommit = & $git.Source --no-optional-locks -C $repo rev-parse --verify --quiet HEAD
    if ($LASTEXITCODE -eq 0) {
        $sourceStatus = & $git.Source --no-optional-locks -C $repo status --porcelain=v1 --untracked-files=normal
        if ($LASTEXITCODE -eq 0) {
            $sourceModified = [bool] $sourceStatus
        }
    }
}

if (!$OutputDirectory) {
    $OutputDirectory = Join-Path $repo 'Aurelia.App/bin/beta'
}

$outputPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$output = [IO.Directory]::CreateDirectory($outputPath)
$stage = $output.CreateSubdirectory('.aurelia-beta-' + [guid]::NewGuid().ToString('N'))
$bundleName = 'Aurelia-Beta-Windows-x64'
$archive = Join-Path $output.FullName "$bundleName.zip"

try {
    $bundle = $stage.CreateSubdirectory($bundleName)
    $app = $bundle.CreateSubdirectory('Aurelia')
    $publishArguments = @(
        'publish', $project, '-c', 'Release', '-m:1', '--self-contained', 'false', '-p:Platform=x64',
        '-p:AppHostDotNetSearch=AppRelative', '-p:AppHostRelativeDotNet=dotnet-runtime',
        '-p:DebugType=None', '-o', $app.FullName
    )
    if ($NoRestore) {
        $publishArguments += '--no-restore'
    }

    & $dotnet @publishArguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE."
    }

    # WinUI can leave generated resources in TargetDir instead of copying them to PublishDir.
    $resources = @('App.xbf', 'MainWindow.xbf', 'EqualizerResponseGraph.xbf', 'Aurelia.App.pri')
    $missing = $resources | Where-Object { !(Test-Path -LiteralPath (Join-Path $app.FullName $_) -PathType Leaf) }
    if ($missing) {
        $targetDir = & $dotnet msbuild $project -nologo -p:Configuration=Release -p:Platform=x64 -getProperty:TargetDir
        if ($LASTEXITCODE -ne 0 -or !$targetDir) {
            throw 'Could not find generated WinUI resources.'
        }
        foreach ($resource in $missing) {
            Copy-Item -LiteralPath (Join-Path $targetDir $resource) -Destination $app.FullName
        }
    }

    $runtimeRoot = $app.CreateSubdirectory('dotnet-runtime')
    $fxrDestination = $runtimeRoot.CreateSubdirectory('host/fxr')
    $coreDestination = $runtimeRoot.CreateSubdirectory('shared/Microsoft.NETCore.App')
    $aspnetDestination = $runtimeRoot.CreateSubdirectory('shared/Microsoft.AspNetCore.App')
    Copy-Item -LiteralPath (Join-Path $fxr $runtime.Name) -Destination $fxrDestination.FullName -Recurse
    Copy-Item -LiteralPath $runtime.FullName -Destination $coreDestination.FullName -Recurse
    Copy-Item -LiteralPath (Join-Path $aspnet $runtime.Name) -Destination $aspnetDestination.FullName -Recurse
    $notices = @((Join-Path $sdkRoot 'LICENSE.txt'), (Join-Path $sdkRoot 'ThirdPartyNotices.txt'))
    Copy-Item -LiteralPath $notices -Destination $runtimeRoot.FullName

    foreach ($document in @('BAT-DAU.txt', 'KIEM-THU.md')) {
        Copy-Item -LiteralPath (Join-Path $repo "docs/$document") -Destination $bundle.FullName
    }
    $buildInfo = [ordered] @{
        platform = 'win-x64'
        sourceCommit = $sourceCommit
        sourceModified = $sourceModified
        dotnetSdk = $sdkVersion
        dotnetRuntime = $runtime.Name
        includesSamples = $samples.Count -gt 0
    }
    [IO.File]::WriteAllText((Join-Path $bundle.FullName 'THONG-TIN-BAN-DUNG.json'), ($buildInfo | ConvertTo-Json))
    if ($samples.Count -gt 0) {
        $media = $bundle.CreateSubdirectory('Mau-thu')
        Copy-Item -LiteralPath $samples -Destination $media.FullName
    }

    $temporaryArchive = Join-Path $stage.FullName "$bundleName.zip"
    & $tar -a -c -f $temporaryArchive -C $stage.FullName $bundleName
    if ($LASTEXITCODE -ne 0) {
        throw "ZIP creation failed with exit code $LASTEXITCODE."
    }
    Move-Item -LiteralPath $temporaryArchive -Destination $archive -Force
    Get-FileHash -LiteralPath $archive -Algorithm SHA256
}
finally {
    $resolvedStage = Get-Item -LiteralPath $stage.FullName
    if ($resolvedStage.Parent.FullName -eq $output.FullName -and
        $resolvedStage.Name -match '^\.aurelia-beta-[a-f0-9]{32}$' -and
        !($resolvedStage.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $resolvedStage.FullName -Recurse -Force
    }
}
