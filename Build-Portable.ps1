[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$RuntimeDirectory,
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'artifacts\portable')
)

$ErrorActionPreference = 'Stop'
$runtime = (Resolve-Path -LiteralPath $RuntimeDirectory).ProviderPath
foreach ($component in 'python\python.exe', 'ffmpeg\ffmpeg.exe') {
    if (-not (Test-Path -LiteralPath (Join-Path $runtime $component) -PathType Leaf)) {
        throw "The supplied runtime is missing $component. Use the runtime directory from this version's original portable release."
    }
}

$destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path -LiteralPath $destination) {
    throw "Output already exists at $destination. Choose a new output directory."
}
$parent = Split-Path -Parent $destination
New-Item -ItemType Directory -Path $parent -Force | Out-Null
$staging = Join-Path $parent ('.wallpaperstudio-build-' + [Guid]::NewGuid().ToString('N'))
$buildOutput = Join-Path $staging 'build\bin'
$buildArtifacts = Join-Path $staging 'build\artifacts'
$portable = Join-Path $staging 'portable'
New-Item -ItemType Directory -Path $staging | Out-Null

try {
    $project = Join-Path $PSScriptRoot 'WallpaperStudioPortable.csproj'
    & dotnet build $project -c Release --artifacts-path $buildArtifacts --output $buildOutput
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet build returned exit code $LASTEXITCODE."
    }

    New-Item -ItemType Directory -Path $portable | Out-Null
    Copy-Item -LiteralPath (Join-Path $buildOutput 'WallpaperStudioPortable.exe') -Destination $portable
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'app.config') -Destination (Join-Path $portable 'WallpaperStudioPortable.exe.config')
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README-release.md') -Destination (Join-Path $portable 'README.md')
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'renderer') -Destination (Join-Path $portable 'renderer') -Recurse
    Copy-Item -LiteralPath $runtime -Destination (Join-Path $portable 'runtime') -Recurse
    [System.IO.Directory]::Move($portable, $destination)
    Write-Output "Portable folder created at $destination"
}
finally {
    $resolvedStaging = (Resolve-Path -LiteralPath $staging).ProviderPath
    if ($resolvedStaging -eq $staging -and (Split-Path -Leaf $staging) -match '^\.wallpaperstudio-build-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $resolvedStaging -Recurse -Force
    }
}
