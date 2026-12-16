@echo off
rem TIM Kiosk: yangi versiyani yig'adi, imzolaydi va serverga yuklaydi. Shundan keyin kiosklar o'zi yangilanadi.
rem Ishlatish: release.cmd   (versiya va server manzilini so'raydi)   yoki   release.cmd 0.2.2 http://192.168.10.138:5050
setlocal
cd /d "%~dp0"
set "VERSION=%~1"
set "SERVER=%~2"
set "SAVED=%~dp0release-server.txt"

where node >nul 2>&1
if not "%ERRORLEVEL%"=="0" (
  echo [XATO] Node.js topilmadi. O'rnating: https://nodejs.org
  pause
  exit /b 1
)

if "%VERSION%"=="" set /p "VERSION=Yangi versiya (avvalgisidan katta, masalan 0.2.2): "
if "%VERSION%"=="" (
  echo [XATO] Versiya kiritilmadi.
  pause
  exit /b 1
)
if "%SERVER%"=="" if exist "%SAVED%" set /p SERVER=<"%SAVED%"
if "%SERVER%"=="" set /p "SERVER=Server manzili (masalan http://192.168.10.138:5050): "
if "%SERVER%"=="" (
  echo [XATO] Server manzili kiritilmadi.
  pause
  exit /b 1
)
>"%SAVED%" echo %SERVER%

echo.
echo === 1/2 Yig'ish: %VERSION% ===
set "KIOSK_NOPAUSE=1"
call "%~dp0build.cmd" %VERSION%
if not "%ERRORLEVEL%"=="0" (
  echo.
  echo Yig'ishda xato chiqdi, versiya serverga yuklanmadi.
  pause
  exit /b 1
)

echo.
echo === 2/2 Imzolash va serverga yuklash: %SERVER% ===
node "%~dp0..\tools\publish-release.mjs" %VERSION% %SERVER%
if not "%ERRORLEVEL%"=="0" (
  pause
  exit /b 1
)
pause
exit /b 0
