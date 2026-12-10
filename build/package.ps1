<#
.SYNOPSIS
  Buduje paczki Dismantle do rozesłania: wersję przenośną (zip) i instalator (jeśli jest Inno Setup).

.DESCRIPTION
  Program jest publikowany jako jeden samodzielny plik Dismantle.exe z wbudowanym .NET,
  więc na innym komputerze nie trzeba niczego doinstalowywać.

  Wynik w folderze artifacts/:
    Dismantle-<wersja>-win-x64-portable.zip   — rozpakuj i uruchom Dismantle.exe
    Dismantle-<wersja>-setup.exe              — instalator (menu Start, autostart, odinstalowanie)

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
$publish = Join-Path $artifacts 'publish'

# Wersja: z parametru (np. z taga v1.2.0), a jeśli jej nie ma albo jest niepoprawna — z pliku projektu.
$Version = $Version -replace '^v', ''
if ($Version -notmatch '^\d+\.\d+\.\d+([-.][0-9A-Za-z.-]+)?$') {
    $Version = ([xml](Get-Content $project)).Project.PropertyGroup |
        ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1
}
Write-Host "Wersja: $Version" -ForegroundColor Cyan

# Świeżo zbudowane pliki bywają chwilę zablokowane (np. przez skanowanie antywirusa) — ponów kilka razy.
for ($i = 0; $i -lt 10 -and (Test-Path $artifacts); $i++) {
    try { Remove-Item -Recurse -Force $artifacts -ErrorAction Stop }
    catch { Start-Sleep -Milliseconds 500 }
}
if (Test-Path $artifacts) { throw "Nie można usunąć folderu $artifacts — zamknij programy, które go używają" }
New-Item -ItemType Directory -Force $artifacts | Out-Null

# 1. Jeden samodzielny plik exe (z .NET w środku). Bez kompresji wewnątrz exe — zip i instalator
#    i tak kompresują, a nieskompresowany exe zużywa znacznie mniej pamięci po uruchomieniu.
dotnet publish $project -c Release -r $Runtime --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none `
    -p:IncludeSourceRevisionInInformationalVersion=false `
    -p:Version=$Version `
    -o $publish
if ($LASTEXITCODE -ne 0) { throw "dotnet publish nie powiódł się" }

$exe = Join-Path $publish 'Dismantle.exe'
if (-not (Test-Path $exe)) { throw "Brak $exe po publikacji" }

# 2. Wersja przenośna (zip)
$portableDir = Join-Path $artifacts 'Dismantle'
New-Item -ItemType Directory -Force $portableDir | Out-Null
Copy-Item $exe $portableDir
Copy-Item (Join-Path $root 'README.md') $portableDir
$zip = Join-Path $artifacts "Dismantle-$Version-$Runtime-portable.zip"
Compress-Archive -Path (Join-Path $portableDir '*') -DestinationPath $zip
Remove-Item -Recurse -Force $portableDir

# 3. Instalator (Inno Setup 6)
$iscc = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $iscc) { $iscc = (Get-Command iscc -ErrorAction SilentlyContinue).Source }

if ($iscc) {
    & $iscc "/DAppVersion=$Version" "/DSourceExe=$exe" "/DRepoRoot=$root" "/O$artifacts" (Join-Path $PSScriptRoot 'installer.iss')
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup nie zbudował instalatora" }
}
else {
    Write-Warning "Nie znaleziono Inno Setup 6 — pomijam instalator (zip jest gotowy). Instalacja: winget install JRSoftware.InnoSetup"
}

Remove-Item -Recurse -Force $publish
Write-Host "`nGotowe:" -ForegroundColor Green
Get-ChildItem $artifacts | ForEach-Object { "  {0}  ({1:N1} MB)" -f $_.Name, ($_.Length / 1MB) }
