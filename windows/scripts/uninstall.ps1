<#
.SYNOPSIS
  TIM Kiosk ni olib tashlaydi va kiosk foydalanuvchisidagi cheklovlarni qaytaradi. Administrator nomidan ishga tushiring.

.PARAMETER KeepData
  %ProgramData%\TimKiosk (token, sozlamalar, loglar) o'chirilmaydi.
#>
param(
    [string]$InstallDir = (Join-Path $env:ProgramFiles 'TimKiosk'),
    [switch]$KeepData
)
$ErrorActionPreference = 'Stop'
$serviceName = 'TimKioskAgent'
$dataDir = Join-Path $env:ProgramData 'TimKiosk'

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not ([Security.Principal.WindowsPrincipal]$identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Bu skriptni administrator nomidan ishga tushiring."
}

$kioskUser = 'kiosk'
$configPath = Join-Path $dataDir 'agent.json'
if (Test-Path $configPath) {
    $config = Get-Content $configPath -Raw | ConvertFrom-Json
    if ($config.kioskUser) { $kioskUser = $config.kioskUser }
}

# 0. Avtomatik kirish (faqat biz yoqqan bo'lsak, ya'ni kiosk hisobiga sozlangan bo'lsa) o'chiriladi.
if ($env:TIMKIOSK_GUI) { try { [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch { } }
$winlogon = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon'
$auto = Get-ItemProperty -Path $winlogon -ErrorAction SilentlyContinue
if ($auto -and $auto.AutoAdminLogon -eq '1' -and $auto.DefaultUserName -eq $kioskUser) {
    Set-ItemProperty -Path $winlogon -Name 'AutoAdminLogon' -Value '0' -Type String
    Write-Host "Avtomatik kirish o'chirildi."
}

# 1. Xizmat va jarayonlar.
if (Get-Service -Name $serviceName -ErrorAction SilentlyContinue) {
    Stop-Service -Name $serviceName -Force -ErrorAction SilentlyContinue
    & sc.exe delete $serviceName | Out-Null
}
Get-Process -Name 'Kiosk.Agent', 'Kiosk.Shell', 'Kiosk.Updater' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 2

# 2. O'chirish taqiqlarini olib tashlash.
$guardPath = Join-Path $dataDir 'delete-guard.json'
if (Test-Path $guardPath) {
    $guard = Get-Content $guardPath -Raw | ConvertFrom-Json
    foreach ($path in @($guard.paths)) {
        if ($path -and (Test-Path $path)) {
            & icacls.exe $path /remove:d $guard.user | Out-Null
            Write-Host "O'chirish taqiqi olib tashlandi: $path"
        }
    }
}

# Korzinka omborlari (X:\TimKiosk.Vault) o'chirilmaydi: ichida foydalanuvchi o'chirgan fayllar bo'lishi mumkin.
foreach ($drive in Get-PSDrive -PSProvider FileSystem -ErrorAction SilentlyContinue) {
    $vault = Join-Path $drive.Root 'TimKiosk.Vault'
    if (Test-Path -LiteralPath $vault) { Write-Warning "Korzinka ombori qoldirildi: $vault. Kerak bo'lmasa, qo'lda o'chiring." }
}

# 3. Kiosk foydalanuvchisining ro'yxatga olish kitobidagi cheklovlar va qobiq.
$sid = $null
try { $sid = (New-Object Security.Principal.NTAccount($kioskUser)).Translate([Security.Principal.SecurityIdentifier]).Value } catch { }
if ($sid) {
    $hive = "Registry::HKEY_USERS\$sid"
    $loaded = $false
    if (-not (Test-Path $hive)) {
        # Foydalanuvchi tizimga kirmagan: profil faylini vaqtincha yuklaymiz.
        $profilePath = (Get-CimInstance Win32_UserProfile -Filter "SID='$sid'" -ErrorAction SilentlyContinue).LocalPath
        if ($profilePath -and (Test-Path (Join-Path $profilePath 'NTUSER.DAT'))) {
            & reg.exe load "HKU\$sid" (Join-Path $profilePath 'NTUSER.DAT') | Out-Null
            $loaded = ($LASTEXITCODE -eq 0)
        }
    }
    if (Test-Path $hive) {
        $values = @{
            'Software\Microsoft\Windows\CurrentVersion\Policies\System'   = 'DisableTaskMgr', 'DisableRegistryTools', 'DisableChangePassword'
            'Software\Microsoft\Windows\CurrentVersion\Policies\Explorer' = 'NoRun', 'NoWinKeys', 'NoControlPanel', 'NoViewContextMenu', 'NoTrayContextMenu', 'NoFolderOptions'
            'Software\Policies\Microsoft\Windows\System'                  = 'DisableCMD'
            'Software\Microsoft\Windows NT\CurrentVersion\Winlogon'       = 'Shell'
        }
        foreach ($key in $values.Keys) {
            foreach ($name in $values[$key]) {
                Remove-ItemProperty -Path "$hive\$key" -Name $name -ErrorAction SilentlyContinue
            }
        }
        Write-Host "'$kioskUser' hisobidagi cheklovlar olib tashlandi. Keyingi kirishda Explorer ochiladi."
    } else {
        Write-Warning "'$kioskUser' profili topilmadi: cheklovlar qo'lda tekshirilsin."
    }
    if ($loaded) {
        [gc]::Collect()
        Start-Sleep -Seconds 1
        & reg.exe unload "HKU\$sid" | Out-Null
    }
}

# 4. Fayllar.
if (Test-Path $InstallDir) { Remove-Item $InstallDir -Recurse -Force }
if (-not $KeepData -and (Test-Path $dataDir)) { Remove-Item $dataDir -Recurse -Force }

Write-Host "TIM Kiosk olib tashlandi." -ForegroundColor Green
Write-Host "'$kioskUser' Windows hisobi o'chirilmadi. Kerak bo'lmasa: Remove-LocalUser -Name $kioskUser"
