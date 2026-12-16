# Build a per-user setup from a verified portable ZIP. No network access required.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Archive,
    [string]$Compiler,
    [string]$SharedSource = $PSScriptRoot
)
$ErrorActionPreference = 'Stop'
$windows = Split-Path -Parent $PSScriptRoot
$projects = @(Get-ChildItem -LiteralPath $windows -Filter *.csproj -File)
if ($projects.Count -ne 1) { throw 'Expected one Windows desktop project.' }
$id = $projects[0].BaseName
[xml]$project = Get-Content -LiteralPath $projects[0].FullName -Raw
$title = $project.Project.PropertyGroup.Product
$version = $project.Project.PropertyGroup.Version
$repo = switch ($id) {
    'Clearspace' { 'clearspace' }
    'HomeManager' { 'google-home-for-macos' }
    default { throw "Unknown desktop app $id" }
}
if ($version -notmatch '^\d+\.\d+\.\d+$' -or $title -notmatch '^[A-Za-z ]+$') { throw 'Check project metadata.' }
if (!$Compiler) {
    $Compiler = (Get-Command ISCC.exe -ErrorAction SilentlyContinue | Select-Object -First 1).Source
    if (!$Compiler) {
        $Compiler = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
            "$env:USERPROFILE\AppData\Local\Programs\Inno Setup 6\ISCC.exe",
            "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe") |
            Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
    }
}
if (!$Compiler -or !(Test-Path -LiteralPath $Compiler -PathType Leaf)) { throw 'Supply the path to ISCC.exe with -Compiler.' }
$script = Join-Path $SharedSource 'Setup.iss'
foreach ($file in 'Setup.iss','New-Installer.ps1') {
    if ((Get-FileHash (Join-Path $PSScriptRoot $file)).Hash -ne (Get-FileHash (Join-Path $SharedSource $file)).Hash) {
        throw "Shared installer sources differ in $file"
    }
}
$zip = Get-Item -LiteralPath $Archive
$hash = (Get-Content -LiteralPath "$($zip.FullName).sha256" -Raw).Trim().Split(' ')[0]
if ((Get-FileHash -LiteralPath $zip.FullName).Hash -ne $hash) { throw 'Portable build checksum mismatch.' }
$dist = Join-Path (Split-Path -Parent $windows) 'dist'
$work = Join-Path $windows ("obj\installer-" + [Guid]::NewGuid().ToString('N'))
$payload = Join-Path $work $zip.BaseName
Add-Type -AssemblyName System.IO.Compression.FileSystem
try {
    [IO.Compression.ZipFile]::ExtractToDirectory($zip.FullName, $work)
    $exe = Get-Item -LiteralPath (Join-Path $payload "$id.exe")
    if ($exe.VersionInfo.FileVersion -ne "$version.0") { throw 'Portable build and project versions differ.' }
    $required = @('App.ico','LICENSE.txt','coreclr.dll','Microsoft.UI.Xaml.dll','App.xbf','MainWindow.xbf',"$id.pri","$id.dll")
    $required += 'MacTheme.xbf'
    if ($id -eq 'HomeManager') { $required += 'THIRD-PARTY.txt','libmp3lame.64.dll','Assets\HomeSpeakerIconSource.png','Assets\HomeSpeakerLogo.png' }
    foreach ($file in $required) {
        if (!(Test-Path -LiteralPath (Join-Path $payload $file) -PathType Leaf)) { throw "Missing $file" }
    }
    & $Compiler /Q "/O$work" "/DProductId=$id" "/DProductTitle=$title" "/DAppRelease=$version" "/DRepository=$repo" "/DPayload=$payload" $script
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed ($LASTEXITCODE)." }
    $setup = "$id-Setup-$version-x64.exe"
    $target = Join-Path $dist $setup
    Copy-Item -LiteralPath (Join-Path $work $setup) -Destination $target
    $sha = (Get-FileHash -LiteralPath $target).Hash.ToLowerInvariant()
    Set-Content -LiteralPath "$target.sha256" -Value "$sha  $setup" -Encoding Ascii
    Write-Output "$target  $sha"
} finally {
    # Only remove the unique staging folder created by this invocation.
    if (Test-Path -LiteralPath $work) {
        $actual = (Resolve-Path -LiteralPath $work).Path
        if ($actual -eq $work -and (Split-Path -Parent $actual) -eq (Join-Path $windows 'obj') -and
            (Split-Path -Leaf $actual) -match '^installer-[a-f0-9]{32}$' -and
            !((Get-Item -LiteralPath $actual).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            Remove-Item -LiteralPath $actual -Recurse -Force
        }
    }
}
