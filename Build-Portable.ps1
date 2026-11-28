param(
    [Parameter(Mandatory = $true)] [string]$FfmpegDirectory
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$dist = Join-Path $root 'dist'
$releaseName = 'WallpaperStudio-2.1'
$stage = Join-Path $dist $releaseName
$archivePath = Join-Path $dist "$releaseName-win-x64.zip"
$encoderFiles = @('ffmpeg.exe', 'LICENSE', 'README.txt')
foreach ($name in $encoderFiles) {
    if (!(Test-Path -LiteralPath (Join-Path $FfmpegDirectory $name) -PathType Leaf)) {
        throw "Missing FFmpeg artifact: $name"
    }
}
if (Test-Path -LiteralPath $stage) {
    throw "Build into an empty release directory. Existing directory: $stage"
}

$project = Join-Path $root 'WallpaperStudio.csproj'
& dotnet build $project -c Release '-p:AssemblyName=WallpaperStudioPortable' '-p:DebugType=none' -o $stage -v minimal
if ($LASTEXITCODE -ne 0) { throw 'WallpaperStudio build failed.' }

$encoderOutput = Join-Path $stage 'runtime\ffmpeg'
$licenseOutput = Join-Path $stage 'licenses'
New-Item -ItemType Directory -Path $encoderOutput, $licenseOutput | Out-Null
foreach ($name in $encoderFiles) {
    Copy-Item -LiteralPath (Join-Path $FfmpegDirectory $name) -Destination $encoderOutput
}
Copy-Item -LiteralPath (Join-Path $root 'licenses\LICENSE-WPE2M') -Destination $licenseOutput
Copy-Item -LiteralPath (Join-Path $root 'README.md') -Destination $stage

Add-Type -AssemblyName System.IO.Compression.FileSystem
$temporaryArchive = Join-Path $dist ('.wallpaper-' + [Guid]::NewGuid().ToString('N') + '.zip')
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $temporaryArchive, [IO.Compression.CompressionLevel]::Fastest, $true)
$archive = [IO.Compression.ZipFile]::OpenRead($temporaryArchive)
try {
    $expected = @('WallpaperStudioPortable.exe', 'README.md', 'runtime/ffmpeg/ffmpeg.exe', 'runtime/ffmpeg/LICENSE', 'runtime/ffmpeg/README.txt', 'licenses/LICENSE-WPE2M')
    $names = @($archive.Entries | ForEach-Object { $_.FullName.Replace('\', '/') })
    foreach ($name in $expected) {
        if ($names -notcontains "$releaseName/$name") { throw "Missing release artifact: $name" }
    }
    if ($names -match '(?i)(\.py[cw]?$|(^|/)python[^/]*)') {
        throw 'The archive contains a Python file or runtime.'
    }
}
finally { $archive.Dispose() }
if (Test-Path -LiteralPath $archivePath) { throw "Release archive already exists: $archivePath" }
Move-Item -LiteralPath $temporaryArchive -Destination $archivePath
Get-Item -LiteralPath $archivePath | Select-Object FullName, Length
