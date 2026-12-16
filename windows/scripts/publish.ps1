<#
.SYNOPSIS
  Reliz paketlarini yig'adi (ishlab chiquvchi kompyuterida, .NET 8 SDK kerak).

.EXAMPLE
  .\scripts\publish.ps1 -Version 1.0.0
  Natija: dist\kiosk-setup-1.0.0.exe  (o'rnatuvchi: ikki marta bosiladi)
          dist\kiosk-setup-1.0.0.zip  (xuddi shu paket, install.ps1 bilan qo'lda o'rnatish uchun)
          dist\kiosk-1.0.0.zip        (admin panelga yuklanadigan yangilanish paketi)

.PARAMETER FrameworkDependent
  Paket bir necha MB bo'ladi, lekin har bir kiosk kompyuterida ".NET 8 Desktop Runtime" o'rnatilgan bo'lishi kerak.
  Berilmasa, .NET paket ichiga qo'shiladi (hech narsa o'rnatish shart emas, paket kattaroq).
#>
param(
    [Parameter(Mandatory = $true)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [string]$Output = '',
    [switch]$FrameworkDependent
)
$ErrorActionPreference = 'Stop'
# Windows PowerShell 5.1 da param() ichida $PSScriptRoot bo'sh bo'lishi mumkin, shuning uchun shu yerda aniqlanadi.
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$root = (Resolve-Path (Join-Path $here '..')).Path
if (-not $Output) { $Output = Join-Path $root 'dist' }
if (-not (dotnet --list-sdks 2>$null | Select-String '^(8|9|[1-9]\d)\.')) { throw '.NET 8 SDK topilmadi (faqat runtime bor). SDK ni o''rnating: https://dotnet.microsoft.com/download/dotnet/8.0' }
$stage = Join-Path $Output "kiosk-$Version"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force $stage | Out-Null
$Output = (Resolve-Path $Output).Path
$stage = Join-Path $Output "kiosk-$Version"

$selfContained = if ($FrameworkDependent) { 'false' } else { 'true' }
foreach ($name in 'Agent', 'Shell', 'Updater') {
    Write-Host "Yig'ilmoqda: Kiosk.$name" -ForegroundColor Cyan
    dotnet publish (Join-Path $root "src\Kiosk.$name") -c Release -r win-x64 --self-contained $selfContained `
        -p:Version=$Version -p:DebugType=none -o (Join-Path $stage $name)
    if ($LASTEXITCODE -ne 0) { throw "Kiosk.$name yig'ilmadi" }
}
Set-Content -Path (Join-Path $stage 'version.txt') -Value $Version -NoNewline

# Yangilanish paketi: faqat dastur fayllari.
$updateZip = Join-Path $Output "kiosk-$Version.zip"
if (Test-Path $updateZip) { Remove-Item $updateZip -Force }
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $updateZip

# O'rnatish paketi: dastur fayllari + skriptlar.
Copy-Item (Join-Path $here 'install.ps1'), (Join-Path $here 'uninstall.ps1') $stage
$setupZip = Join-Path $Output "kiosk-setup-$Version.zip"
if (Test-Path $setupZip) { Remove-Item $setupZip -Force }
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $setupZip

# O'rnatuvchi exe: o'rnatish paketi ichiga joylangan bitta fayl (ikki marta bosib o'rnatiladi).
Write-Host "Yig'ilmoqda: o'rnatuvchi (exe)" -ForegroundColor Cyan
$setupOut = Join-Path $Output 'setup-build'
if (Test-Path $setupOut) { Remove-Item $setupOut -Recurse -Force }
dotnet publish (Join-Path $root 'src\Kiosk.Setup') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:Version=$Version -p:DebugType=none "-p:PayloadZip=$setupZip" -o $setupOut
if ($LASTEXITCODE -ne 0) { throw "O'rnatuvchi yig'ilmadi" }
$setupExe = Join-Path $Output "kiosk-setup-$Version.exe"
Copy-Item (Join-Path $setupOut 'Kiosk.Setup.exe') $setupExe -Force
Remove-Item $setupOut -Recurse -Force
if ((Get-Item $setupExe).Length -lt (Get-Item $setupZip).Length) { throw "O'rnatuvchi ichiga paket qo'shilmadi: $setupExe" }

$hash = (Get-FileHash $updateZip -Algorithm SHA256).Hash.ToLower()
Write-Host ''
Write-Host "Tayyor:" -ForegroundColor Green
Write-Host "  O'rnatuvchi (exe):  $setupExe"
Write-Host "  O'rnatish paketi:   $setupZip"
Write-Host "  Yangilanish paketi: $updateZip"
Write-Host "  SHA-256:            $hash"
Write-Host ''
Write-Host "Keyingi qadam: paketni imzolang va imzoni admin paneldagi 'Versiya Yuklash' oynasiga qo'ying:"
Write-Host "  node ..\tools\sign-release.mjs sign `"$updateZip`" <release-private.pem>"
