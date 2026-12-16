@echo off
rem Serverga ko'chiriladigan arxivni yig'adi: kiosk-server.tar.gz (server, admin panel, deploy skripti).
rem node_modules, build natijalari, .env va kalitlar arxivga kirmaydi.
setlocal
cd /d "%~dp0.."
set "OUT=%CD%\kiosk-server.tar.gz"
if exist "%OUT%" del "%OUT%"

where tar >nul 2>&1
if not "%ERRORLEVEL%"=="0" (
  echo [XATO] tar topilmadi. Windows 10 ^(1803^) yoki yangirog'i kerak.
  pause
  exit /b 1
)

tar -czf "%OUT%" --exclude=node_modules --exclude=dist --exclude=data --exclude=.env --exclude=*.pem server admin deploy
if not "%ERRORLEVEL%"=="0" (
  echo [XATO] Arxiv yig'ilmadi.
  pause
  exit /b 1
)

echo.
echo TAYYOR: %OUT%
echo.
echo Keyingi qadamlar:
echo   1. Faylni serverga ko'chiring:   scp "%OUT%" foydalanuvchi@SERVER_IP:~/
echo   2. Serverda:
echo        mkdir -p ~/tim-kiosk ^&^& tar -xzf ~/kiosk-server.tar.gz -C ~/tim-kiosk
echo        bash ~/tim-kiosk/deploy/setup-ubuntu.sh
pause
