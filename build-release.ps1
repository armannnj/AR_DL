param(
    [string]$Version = "1.1.0"
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$DistDir = Join-Path $RepoRoot "dist"
$PublishDir = Join-Path $DistDir "publish-win-x64"

if (Test-Path $DistDir) { Remove-Item -Recurse -Force $DistDir }
New-Item -ItemType Directory -Force -Path $PublishDir | Out-Null

Write-Host "==> 1. Publishing AR_DL self-contained (win-x64)..." -ForegroundColor Cyan
dotnet publish (Join-Path $RepoRoot "AR_DL\AR_DL.csproj") `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=false `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $PublishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

# Ensure BrowserExtensions are fresh inside publish dir
$pubExt = Join-Path $PublishDir "BrowserExtensions"
if (Test-Path $pubExt) { Remove-Item -Recurse -Force $pubExt }
Copy-Item -Recurse -Force (Join-Path $RepoRoot "AR_DL\BrowserExtensions") $pubExt

Write-Host "==> 2. Creating Portable ZIP..." -ForegroundColor Cyan
$PortableZip = Join-Path $DistDir "AR_DL-Portable-v$Version-win-x64.zip"
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($PublishDir, $PortableZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

Write-Host "==> 3. Packaging Chrome/Edge and Firefox Extensions..." -ForegroundColor Cyan
function New-PosixZip([string]$SourceDir, [string]$DestZip) {
    if (Test-Path $DestZip) { Remove-Item -Force $DestZip }
    $zip = [System.IO.Compression.ZipFile]::Open($DestZip, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        $baseLen = (Resolve-Path $SourceDir).Path.TrimEnd('\','/').Length + 1
        foreach ($file in Get-ChildItem -Path $SourceDir -Recurse -File) {
            $entryName = $file.FullName.Substring($baseLen).Replace('\', '/')
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file.FullName, $entryName, [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
    } finally {
        $zip.Dispose()
    }
}

$ChromeZip = Join-Path $DistDir "AR_DL-Chrome-Edge-Extension-v$Version.zip"
$FirefoxZip = Join-Path $DistDir "AR_DL-Firefox-Extension-v$Version.zip"
$FirefoxXpi = Join-Path $DistDir "AR_DL-Firefox-Extension-v$Version.xpi"

New-PosixZip (Join-Path $RepoRoot "AR_DL\BrowserExtensions\Chrome") $ChromeZip
New-PosixZip (Join-Path $RepoRoot "AR_DL\BrowserExtensions\Firefox") $FirefoxZip
Copy-Item $FirefoxZip $FirefoxXpi -Force

Write-Host "==> 4. Compiling Windows Graphical Setup Installer (.exe)..." -ForegroundColor Cyan
$Csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$SetupExe = Join-Path $DistDir "AR_DL-Setup-v$Version-win-x64.exe"
$AppIcon = Join-Path $RepoRoot "AR_DL\Assets\app-icon.ico"
$AppLogo = Join-Path $RepoRoot "AR_DL\Assets\app-logo.png"
& $Csc `
    /nologo `
    /target:winexe `
    /optimize+ `
    /platform:anycpu `
    "/win32icon:$AppIcon" `
    /out:$SetupExe `
    /r:System.dll `
    /r:System.Core.dll `
    /r:System.Drawing.dll `
    /r:System.Windows.Forms.dll `
    /r:System.IO.Compression.dll `
    /r:System.IO.Compression.FileSystem.dll `
    /r:Microsoft.CSharp.dll `
    "/resource:$PortableZip,AR_DL.payload.zip" `
    "/resource:$AppLogo,AR_DL.logo.png" `
    (Join-Path $RepoRoot "installer\SetupWizard.cs")
if ($LASTEXITCODE -ne 0) { throw "Setup installer compilation failed" }

Write-Host "==> 5. Generating SHA256SUMS.txt..." -ForegroundColor Cyan
$ReleaseFiles = @($SetupExe, $PortableZip, $ChromeZip, $FirefoxXpi, $FirefoxZip)
$HashLines = foreach ($f in $ReleaseFiles) {
    $h = (Get-FileHash $f -Algorithm SHA256).Hash.ToLowerInvariant()
    "$h  $(Split-Path -Leaf $f)"
}
$ShaFile = Join-Path $DistDir "SHA256SUMS.txt"
Set-Content -Path $ShaFile -Value $HashLines -Encoding UTF8

Write-Host "`nRelease artifacts ready in $DistDir :" -ForegroundColor Green
Get-ChildItem $DistDir -File | Select-Object Name, @{N='SizeMB';E={[math]::Round($_.Length/1MB,2)}} | Format-Table -AutoSize
