# Run from either checkout. A paired build can pass one shared source directory.
[CmdletBinding()]
param(
    [string]$SharedSource = $PSScriptRoot,
    [switch]$NoRestore
)
$ErrorActionPreference = 'Stop'
$appRoot = Split-Path -Parent $PSScriptRoot
$project = @(Get-ChildItem -LiteralPath $appRoot -Filter *.csproj -File)
if ($project.Count -ne 1) { throw "Expected one application project in $appRoot" }
$name = $project[0].BaseName
$source = (Resolve-Path -LiteralPath $SharedSource).Path
if ($source -ne $PSScriptRoot) {
    # Standalone builds must compile the same sources as paired builds.
    $shared = Get-ChildItem -LiteralPath $source -File | ForEach-Object { $_.Name + (Get-FileHash -LiteralPath $_.FullName).Hash }
    $local = Get-ChildItem -LiteralPath $PSScriptRoot -File | ForEach-Object { $_.Name + (Get-FileHash -LiteralPath $_.FullName).Hash }
    if (Compare-Object $local $shared) { throw 'The shared Windows sources have diverged. Reconcile both Shared directories.' }
}
$dist = Join-Path (Split-Path -Parent $appRoot) 'dist'
$version = ([xml](Get-Content -LiteralPath $project[0].FullName -Raw)).Project.PropertyGroup.Version
$release = Join-Path $dist "$name-win-x64-$version"
if (Test-Path -LiteralPath $release) {
    $release += '-' + (Get-Date -Format 'yyyyMMdd-HHmmssfff')
}
$folder = New-Item -Path $release -ItemType Directory -ErrorAction Stop
$flags = @('-p:Platform=x64', "-p:DesktopSharedDir=$source", '-p:DebugType=None', '-c', 'Release')
if ($NoRestore) { $flags += '--no-restore' }
dotnet publish $project[0].FullName @flags -o $folder.FullName
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }

$required = @("$name.exe", "$name.dll", 'App.ico', 'LICENSE.txt', 'coreclr.dll', 'Microsoft.UI.Xaml.dll', "$name.pri", 'App.xbf', 'MainWindow.xbf')
$required += 'MacTheme.xbf'
if ($name -eq 'HomeManager') { $required += 'libmp3lame.64.dll','THIRD-PARTY.txt','Assets\HomeSpeakerIconSource.png','Assets\HomeSpeakerLogo.png' }
foreach ($file in $required) {
    if (!(Test-Path -LiteralPath (Join-Path $release $file) -PathType Leaf)) { throw "Missing runtime file $file" }
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = "$release.zip"
[IO.Compression.ZipFile]::CreateFromDirectory($release, $zip, [IO.Compression.CompressionLevel]::Fastest, $true)
$sha = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath "$zip.sha256" -Value "$sha  $([IO.Path]::GetFileName($zip))" -Encoding Ascii
Write-Output "Executable $(Join-Path $release "$name.exe")"
Write-Output "Archive $zip"
Write-Output "SHA256 $sha"
