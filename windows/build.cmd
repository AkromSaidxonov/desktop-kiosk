@echo off
rem TIM Kiosk: to'liq build. Ikki marta bosing yoki: build.cmd 1.0.0
rem Natija: dist\ papkasi va build-log.txt (xato chiqsa, shu faylni Claude ga ko'rsating).
setlocal
cd /d "%~dp0"
set "VERSION=%~1"
if "%VERSION%"=="" set "VERSION=0.2.1"
set "LOG=%~dp0build-log.txt"

echo TIM Kiosk build %VERSION% - %DATE% %TIME% > "%LOG%"

where dotnet >nul 2>&1
if errorlevel 1 (
  echo [XATO] dotnet topilmadi. .NET 8 SDK ni o'rnating: https://dotnet.microsoft.com/download/dotnet/8.0
  echo [XATO] dotnet topilmadi >> "%LOG%"
  if not defined KIOSK_NOPAUSE pause
  exit /b 1
)
echo --- dotnet --list-sdks >> "%LOG%"
dotnet --list-sdks >> "%LOG%" 2>&1
dotnet --list-sdks 2>nul | findstr /r /c:"^[89]\." /c:"^[1-9][0-9]\." >nul
if not "%ERRORLEVEL%"=="0" (
  echo.
  echo [XATO] .NET SDK topilmadi. Kompyuterda faqat .NET runtime bor, build uchun SDK kerak.
  echo.
  echo O'rnatish, ikki yo'ldan biri:
  echo   1. Shu oynada yozing:  winget install Microsoft.DotNet.SDK.8
  echo   2. Yoki yuklab oling:  https://dotnet.microsoft.com/download/dotnet/8.0   ^(SDK, Windows x64^)
  echo.
  echo O'rnatgach, bu oynani yoping va build.cmd ni qayta ishga tushiring.
  echo [XATO] .NET SDK topilmadi >> "%LOG%"
  if not defined KIOSK_NOPAUSE pause
  exit /b 1
)

echo [1/3] Kompilyatsiya...
echo --- [1/3] dotnet build >> "%LOG%"
dotnet build KioskDesktop.sln -c Release -nologo >> "%LOG%" 2>&1
if not "%ERRORLEVEL%"=="0" goto fail

echo [2/3] Testlar...
echo --- [2/3] Kiosk.SelfTest >> "%LOG%"
dotnet run --project tests\Kiosk.SelfTest -c Release >> "%LOG%" 2>&1
if not "%ERRORLEVEL%"=="0" goto fail

echo [3/3] Paket yig'ilmoqda (bir necha daqiqa)...
echo --- [3/3] publish.ps1 >> "%LOG%"
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\publish.ps1 -Version %VERSION% >> "%LOG%" 2>&1
if not "%ERRORLEVEL%"=="0" goto fail

echo [TAYYOR] >> "%LOG%"
echo.
echo TAYYOR. Paketlar: %~dp0dist
echo   kiosk-setup-%VERSION%.exe  - O'RNATUVCHI: kiosk kompyuterida ikki marta bosing
echo   kiosk-setup-%VERSION%.zip  - xuddi shu paket, qo'lda o'rnatish uchun ^(install.ps1^)
echo   kiosk-%VERSION%.zip        - admin panelga yuklanadigan yangilanish
if not defined KIOSK_NOPAUSE pause
exit /b 0

:fail
echo [XATO] >> "%LOG%"
echo.
echo XATO chiqdi. Tafsilot: %LOG%
echo Shu faylni o'zgartirmasdan qoldiring va Claude ga "build xato berdi" deb yozing.
if not defined KIOSK_NOPAUSE pause
exit /b 1
