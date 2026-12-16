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
    # Grafik o'rnatuvchi parolni buyruq satrida emas, TIMKIOSK_KIOSK_PASSWORD muhit o'zgaruvchisida beradi.
    [switch]$PasswordFromEnv,
    # Kompyuter yonganda kiosk hisobiga parolsiz, avtomatik kiriladi (parol Windows ning himoyalangan omborida saqlanadi).
    [switch]$AutoLogon,
    [string]$UpdatePublicKeyFile = '',
    [string]$ServerCertificateSha256 = '',
    [switch]$AllowUnsignedUpdates,
    [string]$InstallDir = (Join-Path $env:ProgramFiles 'TimKiosk')
)
$ErrorActionPreference = 'Stop'
$serviceName = 'TimKioskAgent'
$dataDir = Join-Path $env:ProgramData 'TimKiosk'
if ($env:TIMKIOSK_GUI) { try { [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch { } }

$plainPassword = $null
if ($PasswordFromEnv) {
    $plainPassword = $env:TIMKIOSK_KIOSK_PASSWORD
    if (-not $plainPassword) { throw "Parol berilmadi (TIMKIOSK_KIOSK_PASSWORD bo'sh)." }
    $KioskPassword = ConvertTo-SecureString $plainPassword -AsPlainText -Force
}
if ($AutoLogon -and -not $KioskPassword) { throw "-AutoLogon uchun kiosk hisobi paroli kerak (-KioskPassword yoki -PasswordFromEnv)." }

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
} elseif ($KioskPassword) {
    # Hisob avvaldan bor: parol yangilanadi (avtomatik kirish shu parol bilan ishlaydi).
    Set-LocalUser -Name $KioskUser -Password $KioskPassword
    Write-Host "Foydalanuvchi paroli yangilandi: $KioskUser"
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

# 5a. Avtomatik kirish: parol registrda ochiq emas, LSA maxfiy omborida saqlanadi (Sysinternals Autologon kabi).
if ($AutoLogon) {
    if (-not $plainPassword) {
        $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($KioskPassword)
        try { $plainPassword = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
    }
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
public static class TimKioskLsa
{
    [StructLayout(LayoutKind.Sequential)]
    private struct LSA_UNICODE_STRING { public ushort Length; public ushort MaximumLength; public IntPtr Buffer; }
    [StructLayout(LayoutKind.Sequential)]
    private struct LSA_OBJECT_ATTRIBUTES { public int Length; public IntPtr RootDirectory; public IntPtr ObjectName; public uint Attributes; public IntPtr SecurityDescriptor; public IntPtr SecurityQualityOfService; }
    [DllImport("advapi32.dll")]
    private static extern uint LsaOpenPolicy(IntPtr systemName, ref LSA_OBJECT_ATTRIBUTES attributes, uint access, out IntPtr policy);
    [DllImport("advapi32.dll")]
    private static extern uint LsaStorePrivateData(IntPtr policy, ref LSA_UNICODE_STRING keyName, ref LSA_UNICODE_STRING data);
    [DllImport("advapi32.dll")]
    private static extern uint LsaClose(IntPtr handle);
    [DllImport("advapi32.dll")]
    private static extern int LsaNtStatusToWinError(uint status);
    private static LSA_UNICODE_STRING Make(string value)
    {
        var s = new LSA_UNICODE_STRING();
        s.Buffer = Marshal.StringToHGlobalUni(value);
        s.Length = (ushort)(value.Length * 2);
        s.MaximumLength = (ushort)(value.Length * 2 + 2);
        return s;
    }
    public static void Store(string key, string value)
    {
        var attributes = new LSA_OBJECT_ATTRIBUTES();
        attributes.Length = Marshal.SizeOf(typeof(LSA_OBJECT_ATTRIBUTES));
        IntPtr policy;
        uint status = LsaOpenPolicy(IntPtr.Zero, ref attributes, 0x20 /* POLICY_CREATE_SECRET */, out policy);
        if (status != 0) throw new Win32Exception(LsaNtStatusToWinError(status));
        var k = Make(key);
        var v = Make(value);
        try
        {
            status = LsaStorePrivateData(policy, ref k, ref v);
            if (status != 0) throw new Win32Exception(LsaNtStatusToWinError(status));
        }
        finally
        {
            Marshal.FreeHGlobal(k.Buffer);
            Marshal.FreeHGlobal(v.Buffer);
            LsaClose(policy);
        }
    }
}
'@
    [TimKioskLsa]::Store('DefaultPassword', $plainPassword)
    $winlogon = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon'
    Set-ItemProperty -Path $winlogon -Name 'AutoAdminLogon' -Value '1' -Type String
    Set-ItemProperty -Path $winlogon -Name 'DefaultUserName' -Value $KioskUser -Type String
    Set-ItemProperty -Path $winlogon -Name 'DefaultDomainName' -Value $env:COMPUTERNAME -Type String
    Remove-ItemProperty -Path $winlogon -Name 'DefaultPassword', 'AutoLogonCount' -ErrorAction SilentlyContinue
    $config['autoLogon'] = $true
    [IO.File]::WriteAllText($configPath, ($config | ConvertTo-Json), (New-Object Text.UTF8Encoding($false)))
    Write-Host "Avtomatik kirish yoqildi: kompyuter yonganda '$KioskUser' hisobiga o'zi kiradi."
}
$plainPassword = $null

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
if ($AutoLogon) { Write-Host "  1. Kompyuterni qayta yuklang: '$KioskUser' hisobiga o'zi kiradi va kiosk oynasi ochiladi." }
else { Write-Host "  1. Windows dan chiqib, '$KioskUser' hisobi bilan kiring. Birinchi kirishda kiosk oynasi bir necha soniyada ochiladi." }
Write-Host "  2. Admin panelda kompyuter paydo bo'lganini tekshiring va unga nom, joylashuv bering."
if (-not $AutoLogon) { Write-Host "  3. Avtomatik kirish kerak bo'lsa, o'rnatuvchini -AutoLogon bilan qayta ishga tushiring." }
Write-Host "  4. BIOS ga parol qo'ying va USB dan yuklashni o'chiring: aks holda cheklovlarni fleshkadan yuklab aylanib o'tish mumkin."
