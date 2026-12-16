<#
.SYNOPSIS
  TIM Kiosk ni shu kompyuterga o'rnatadi. Administrator nomidan, o'rnatish paketi papkasida ishga tushiring.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File install.ps1 -ServerUrl "https://kiosk.example.uz" -EnrollmentKey "<admin paneldan olingan kalit>"

.NOTES
  Cheklovlar faqat -KioskUser hisobiga qo'llanadi. Administrator hisobi bilan kirsangiz, kompyuter odatdagidek ishlaydi:
  biror narsa noto'g'ri sozlansa, shu yo'l bilan tuzatasiz.
#>
param(
    [Parameter(Mandatory = $true)][string]$ServerUrl,
    [string]$EnrollmentKey = '',
    [string]$KioskUser = 'kiosk',
    [securestring]$KioskPassword,
    [string]$UpdatePublicKeyFile = '',
    [string]$ServerCertificateSha256 = '',
    [switch]$AllowUnsignedUpdates,
    [string]$InstallDir = (Join-Path $env:ProgramFiles 'TimKiosk')
)
$ErrorActionPreference = 'Stop'
$serviceName = 'TimKioskAgent'
$dataDir = Join-Path $env:ProgramData 'TimKiosk'

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not ([Security.Principal.WindowsPrincipal]$identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Bu skriptni administrator nomidan ishga tushiring (PowerShell -> 'Run as administrator')."
}
foreach ($name in 'Agent', 'Shell', 'Updater') {
    if (-not (Test-Path (Join-Path $PSScriptRoot $name))) { throw "$name papkasi topilmadi. Skriptni o'rnatish paketi papkasida ishga tushiring." }
}
if ($ServerUrl -notmatch '^https?://') { throw "ServerUrl http:// yoki https:// bilan boshlanishi kerak." }
if ($ServerUrl -match '^http://') { Write-Warning "ServerUrl shifrlanmagan (http). Ishlab chiqarishda https ishlating." }

# 1. Kiosk foydalanuvchisi (oddiy, administrator bo'lmagan lokal hisob).
if (-not (Get-LocalUser -Name $KioskUser -ErrorAction SilentlyContinue)) {
    if (-not $KioskPassword) { $KioskPassword = Read-Host "'$KioskUser' hisobi uchun parol kiriting" -AsSecureString }
    New-LocalUser -Name $KioskUser -Password $KioskPassword -PasswordNeverExpires -UserMayNotChangePassword -Description 'TIM Kiosk foydalanuvchisi' | Out-Null
    # S-1-5-32-545 = Users guruhi (nomi Windows tiliga bog'liq, SID esa yo'q).
    Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $KioskUser
    Write-Host "Foydalanuvchi yaratildi: $KioskUser"
}
$isAdmin = Get-LocalGroupMember -SID 'S-1-5-32-544' -ErrorAction SilentlyContinue | Where-Object { $_.Name -like "*\$KioskUser" }
if ($isAdmin) { Write-Warning "'$KioskUser' Administrators guruhida. Kiosk foydalanuvchisi oddiy hisob bo'lishi kerak, aks holda cheklovlarni aylanib o'tadi." }

# 2. Eski versiya ishlab turgan bo'lsa, to'xtatamiz.
if (Get-Service -Name $serviceName -ErrorAction SilentlyContinue) {
    Stop-Service -Name $serviceName -Force -ErrorAction SilentlyContinue
    Get-Process -Name 'Kiosk.Agent', 'Kiosk.Shell' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
}

# 3. Dastur fayllari.
New-Item -ItemType Directory -Force $InstallDir | Out-Null
foreach ($name in 'Agent', 'Shell', 'Updater') {
    $target = Join-Path $InstallDir $name
    if (Test-Path $target) { Remove-Item $target -Recurse -Force }
    Copy-Item (Join-Path $PSScriptRoot $name) $target -Recurse
}
if (Test-Path (Join-Path $PSScriptRoot 'version.txt')) { Copy-Item (Join-Path $PSScriptRoot 'version.txt') $InstallDir -Force }

# 4. Ma'lumot papkasi: faqat SYSTEM va Administrators kira oladi (token va sozlamalar shu yerda).
New-Item -ItemType Directory -Force $dataDir | Out-Null
& icacls.exe $dataDir /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Ma'lumot papkasi huquqlarini o'rnatib bo'lmadi: $dataDir" }

# 5. Sozlamalar (mavjud agent.json dagi boshqa qiymatlar saqlanadi).
$configPath = Join-Path $dataDir 'agent.json'
$config = @{}
if (Test-Path $configPath) {
    (Get-Content $configPath -Raw | ConvertFrom-Json).PSObject.Properties | ForEach-Object { $config[$_.Name] = $_.Value }
}
$config['serverUrl'] = $ServerUrl.TrimEnd('/')
$config['kioskUser'] = $KioskUser
$config['serviceName'] = $serviceName
if ($UpdatePublicKeyFile) { $config['updatePublicKeyPem'] = (Get-Content $UpdatePublicKeyFile -Raw) }
if ($ServerCertificateSha256) { $config['serverCertificateSha256'] = $ServerCertificateSha256 }
if ($AllowUnsignedUpdates) { $config['allowUnsignedUpdates'] = $true }
[IO.File]::WriteAllText($configPath, ($config | ConvertTo-Json), (New-Object Text.UTF8Encoding($false)))
if (-not $config['updatePublicKeyPem'] -and -not $config['allowUnsignedUpdates']) {
    Write-Warning "Imzo kaliti berilmadi (-UpdatePublicKeyFile): avtomatik yangilanishlar o'rnatilmaydi."
}

if ($EnrollmentKey) {
    [IO.File]::WriteAllText((Join-Path $dataDir 'enroll.key'), $EnrollmentKey.Trim(), (New-Object Text.UTF8Encoding($false)))
} elseif (-not (Test-Path (Join-Path $dataDir 'device.token'))) {
    Write-Warning "EnrollmentKey berilmadi va kompyuter hali ro'yxatdan o'tmagan: agent serverga ulana olmaydi."
}

# 6. Xizmat: tizim bilan birga ishga tushadi, yiqilsa o'zi qayta turadi.
$exe = Join-Path $InstallDir 'Agent\Kiosk.Agent.exe'
if (-not (Get-Service -Name $serviceName -ErrorAction SilentlyContinue)) {
    New-Service -Name $serviceName -BinaryPathName "`"$exe`"" -DisplayName 'TIM Kiosk Agent' `
        -Description 'Kiosk rejimini nazorat qiladi va boshqaruv serveri bilan aloqa qiladi.' -StartupType Automatic | Out-Null
} else {
    & sc.exe config $serviceName binPath= "`"$exe`"" start= auto | Out-Null
}
& sc.exe failure $serviceName reset= 86400 actions= restart/5000/restart/5000/restart/60000 | Out-Null
Start-Service -Name $serviceName

Write-Host ''
Write-Host "O'rnatildi: $InstallDir" -ForegroundColor Green
Write-Host "Loglar:     $dataDir\logs"
Write-Host ''
Write-Host "Keyingi qadamlar:"
Write-Host "  1. Windows dan chiqib, '$KioskUser' hisobi bilan kiring. Birinchi kirishda kiosk oynasi bir necha soniyada ochiladi."
Write-Host "  2. Admin panelda kompyuter paydo bo'lganini tekshiring va unga nom, joylashuv bering."
Write-Host "  3. Xohlasangiz, '$KioskUser' uchun avtomatik kirishni yoqing (netplwiz yoki Sysinternals Autologon)."
Write-Host "  4. BIOS ga parol qo'ying va USB dan yuklashni o'chiring: aks holda cheklovlarni fleshkadan yuklab aylanib o'tish mumkin."
