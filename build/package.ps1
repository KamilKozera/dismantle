<#
.SYNOPSIS
  Builds Dismantle release packages: a portable zip and an installer (if Inno Setup is installed).

.DESCRIPTION
  The app is published self-contained (with .NET inside), so nothing has to be installed on the
  target PC. It is published as a folder, not a single file: a single-file exe has to unpack and
  verify itself on every start (~1 s), the folder version starts in ~0.07 s.

  Output in artifacts/:
    Dismantle-<version>-win-x64-portable.zip   - unzip anywhere and run Dismantle\Dismantle.exe
    Dismantle-<version>-setup.exe              - installer (Start menu, autostart, uninstall)

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File build/package.ps1
  powershell -ExecutionPolicy Bypass -File build/package.ps1 -Version 1.2.0
#>
param(
    [string]$Version = '',
    [string]$Runtime = 'win-x64'
)
$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot
$project = Join-Path $root 'src\Dismantle\Dismantle.csproj'
$artifacts = Join-Path $root 'artifacts'
$publish = Join-Path $artifacts 'Dismantle'

# Version: from the parameter (e.g. from the tag v1.2.0), otherwise from the project file.
$Version = $Version -replace '^v', ''
if ($Version -notmatch '^\d+\.\d+\.\d+([-.][0-9A-Za-z.-]+)?$') {
    $Version = ([xml](Get-Content $project)).Project.PropertyGroup |
        ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1
}
Write-Host "Version: $Version" -ForegroundColor Cyan

# Freshly built files can be locked for a moment (e.g. by an antivirus scan) - retry a few times.
for ($i = 0; $i -lt 20 -and (Test-Path $artifacts); $i++) {
    try { Remove-Item -Recurse -Force $artifacts -ErrorAction Stop }
    catch { Start-Sleep -Milliseconds 500 }
}
if (Test-Path $artifacts) { throw "Cannot delete $artifacts - close programs that use it" }
New-Item -ItemType Directory -Force $artifacts | Out-Null

# 1. Self-contained folder (.NET inside, no installation needed on the target PC)
dotnet publish $project -c Release -r $Runtime --self-contained true `
    -p:DebugType=none `
    -p:IncludeSourceRevisionInInformationalVersion=false `
    -p:Version=$Version `
    -o $publish
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

$exe = Join-Path $publish 'Dismantle.exe'
if (-not (Test-Path $exe)) { throw "Missing $exe after publishing" }
Copy-Item (Join-Path $root 'README.md') $publish
if (Test-Path (Join-Path $root 'LICENSE')) { Copy-Item (Join-Path $root 'LICENSE') (Join-Path $publish 'LICENSE.txt') }

# 2. Portable version (zip with a Dismantle folder inside)
$zip = Join-Path $artifacts "Dismantle-$Version-$Runtime-portable.zip"
Compress-Archive -Path $publish -DestinationPath $zip -CompressionLevel Optimal

# 3. Installer (Inno Setup 6.3+)
$iscc = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $iscc) { $iscc = (Get-Command iscc -ErrorAction SilentlyContinue).Source }

if ($iscc) {
    & $iscc "/DAppVersion=$Version" "/DPublishDir=$publish" "/DRepoRoot=$root" "/O$artifacts" (Join-Path $PSScriptRoot 'installer.iss')
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed to build the installer" }
}
else {
    Write-Warning "Inno Setup 6 not found - skipping the installer (the zip is ready). Install it with: winget install JRSoftware.InnoSetup"
}

Remove-Item -Recurse -Force $publish
Write-Host "`nDone:" -ForegroundColor Green
Get-ChildItem $artifacts | ForEach-Object { "  {0}  ({1:N1} MB)" -f $_.Name, ($_.Length / 1MB) }
