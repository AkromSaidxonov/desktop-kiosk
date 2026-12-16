#!/usr/bin/env bash
# TIM Kiosk serverini Ubuntu ga o'rnatadi yoki yangilaydi (Node + PM2 + PostgreSQL).
# Ishga tushirish:  bash deploy/setup-ubuntu.sh
# Qayta ishga tushirish xavfsiz: .env mavjud bo'lsa unga tegilmaydi, faqat kod qayta yig'ilib, xizmat yangilanadi.
#
# Savollarsiz ishlatish uchun (ixtiyoriy): KIOSK_PORT, KIOSK_DATABASE_URL, KIOSK_ADMIN_USERNAME, KIOSK_ADMIN_PASSWORD
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
SERVER="$ROOT/server"
ADMIN="$ROOT/admin"
ENV_FILE="$SERVER/.env"
APP_NAME="tim-kiosk"

say() { printf '\n== %s\n' "$*"; }
fail() { printf '\n[XATO] %s\n' "$*" >&2; exit 1; }
random() { node -e "console.log(require('crypto').randomBytes($1).toString('$2'))"; }
port_busy() { command -v ss >/dev/null 2>&1 && ss -ltnH 2>/dev/null | awk '{print $4}' | grep -Eq "[:.]$1\$"; }

[ -f "$SERVER/package.json" ] && [ -f "$ADMIN/package.json" ] || fail "server/ va admin/ papkalari topilmadi. Skriptni loyiha ichidan ishga tushiring."
[ "$(id -u)" -ne 0 ] || echo "Ogohlantirish: root nomidan ishlayapsiz. PM2 ham root nomidan ishlaydi; alohida foydalanuvchi ishlatgan ma'qul."

# ---------- 1. Kerakli dasturlar ----------
say "1/5 Kerakli dasturlar tekshirilmoqda"
command -v node >/dev/null 2>&1 || fail "Node.js topilmadi. Node 20 yoki yangirog'ini o'rnating: https://nodejs.org/en/download (yoki nvm install 22)."
NODE_MAJOR="$(node -p 'process.versions.node.split(".")[0]')"
[ "$NODE_MAJOR" -ge 20 ] || fail "Node.js $(node -v) eski. Kamida 20 kerak (masalan: nvm install 22)."
command -v npm >/dev/null 2>&1 || fail "npm topilmadi."
echo "Node $(node -v), npm $(npm -v)"
if ! command -v pm2 >/dev/null 2>&1; then
  echo "PM2 topilmadi, o'rnatilmoqda (npm install -g pm2)..."
  npm install -g pm2 >/dev/null 2>&1 || sudo npm install -g pm2 || fail "PM2 o'rnatilmadi. Qo'lda o'rnating: sudo npm install -g pm2"
fi
echo "PM2 $(pm2 -v 2>/dev/null | tail -1)"

# ---------- 2. Sozlamalar (.env) ----------
say "2/5 Sozlamalar"
if [ -f "$ENV_FILE" ]; then
  echo "$ENV_FILE mavjud: o'zgartirilmaydi."
else
  PORT="${KIOSK_PORT:-}"
  while [ -z "$PORT" ]; do
    read -r -p "Server porti [8080]: " PORT
    PORT="${PORT:-8080}"
    if ! [[ "$PORT" =~ ^[0-9]+$ ]] || [ "$PORT" -lt 1 ] || [ "$PORT" -gt 65535 ]; then echo "  Port 1..65535 oralig'idagi son bo'lishi kerak."; PORT=""; continue; fi
    if port_busy "$PORT"; then echo "  $PORT-port band (boshqa dastur ishlatmoqda). Boshqasini tanlang, masalan 8088."; PORT=""; fi
  done

  DATABASE_URL="${KIOSK_DATABASE_URL:-}"
  if [ -z "$DATABASE_URL" ]; then
    echo "PostgreSQL ulanish manzili, masalan: postgres://kiosk:parol@localhost:5432/kiosk"
    read -r -p "Manzil (bo'sh qoldirsangiz 'kiosk' bazasi va foydalanuvchisi yaratiladi, sudo kerak): " DATABASE_URL
  fi
  if [ -z "$DATABASE_URL" ]; then
    psql_admin() { sudo -u postgres psql -v ON_ERROR_STOP=1 -qtA "$@"; }
    [ "$(psql_admin -c "SELECT 1 FROM pg_roles WHERE rolname='kiosk'")" != "1" ] \
      || fail "PostgreSQL da 'kiosk' foydalanuvchisi allaqachon bor. Uning ulanish manzilini kiriting yoki boshqa foydalanuvchi yarating."
    DB_PASS="$(random 18 hex)"
    psql_admin -c "CREATE ROLE kiosk LOGIN PASSWORD '$DB_PASS'" >/dev/null
    [ "$(psql_admin -c "SELECT 1 FROM pg_database WHERE datname='kiosk'")" = "1" ] || sudo -u postgres createdb -O kiosk kiosk
    DATABASE_URL="postgres://kiosk:$DB_PASS@localhost:5432/kiosk"
    echo "Baza yaratildi: kiosk (foydalanuvchi: kiosk)."
  fi

  ADMIN_USERNAME="${KIOSK_ADMIN_USERNAME:-admin}"
  ADMIN_PASSWORD="${KIOSK_ADMIN_PASSWORD:-}"
  while [ -z "$ADMIN_PASSWORD" ]; do
    read -r -s -p "Admin panel paroli ('$ADMIN_USERNAME' uchun, kamida 8 belgi): " ADMIN_PASSWORD; echo
    if [ "${#ADMIN_PASSWORD}" -lt 8 ]; then echo "  Parol juda qisqa."; ADMIN_PASSWORD=""; continue; fi
    read -r -s -p "Parolni takrorlang: " AGAIN; echo
    if [ "$ADMIN_PASSWORD" != "$AGAIN" ]; then echo "  Parollar mos kelmadi."; ADMIN_PASSWORD=""; fi
  done
  case "$ADMIN_PASSWORD$DATABASE_URL" in *$'\n'*) fail "Qiymatlarda yangi qator bo'lmasligi kerak." ;; esac

  umask 077
  {
    echo "PORT=$PORT"
    echo "HOST=0.0.0.0"
    echo "DATABASE_URL=$DATABASE_URL"
    echo "JWT_SECRET=$(random 48 base64url)"
    echo "ADMIN_USERNAME=$ADMIN_USERNAME"
    printf 'ADMIN_PASSWORD=%s\n' "$ADMIN_PASSWORD"
    echo "RELEASES_DIR=./data/releases"
    echo "ADMIN_STATIC_DIR=../admin/dist"
    echo "TRUST_PROXY=false"
    echo "CORS_ORIGIN="
    echo "TZ=Asia/Tashkent"
  } > "$ENV_FILE"
  chmod 600 "$ENV_FILE"
  echo "Yozildi: $ENV_FILE (faqat siz o'qiy olasiz)."
fi
PORT="$(grep -E '^PORT=' "$ENV_FILE" | tail -1 | cut -d= -f2 | tr -d '[:space:]')"
PORT="${PORT:-8080}"

# ---------- 3. Admin panel ----------
say "3/5 Admin panel yig'ilmoqda"
(cd "$ADMIN" && npm ci --no-audit --no-fund && npm run build)

# ---------- 4. Server ----------
say "4/5 Server yig'ilmoqda"
(cd "$SERVER" && npm ci --no-audit --no-fund && npm run build)
mkdir -p "$SERVER/data/releases"

# ---------- 5. Ishga tushirish ----------
say "5/5 PM2 da ishga tushirilmoqda"
(cd "$SERVER" && pm2 startOrReload ecosystem.config.cjs --update-env)
pm2 save >/dev/null

OK=""
for _ in $(seq 1 20); do
  if curl -fsS -o /dev/null "http://127.0.0.1:$PORT/api/health" 2>/dev/null; then OK=1; break; fi
  sleep 1
done
if [ -z "$OK" ]; then
  pm2 logs "$APP_NAME" --lines 40 --nostream || true
  fail "Server $PORT-portda javob bermadi. Yuqoridagi logni o'qing (ko'pincha sabab: baza manzili yoki paroli noto'g'ri)."
fi

IPS="$(hostname -I 2>/dev/null || true)"
echo
echo "[TAYYOR] Server ishlayapti."
for ip in $IPS; do case "$ip" in *:*) ;; *) echo "  Admin panel:  http://$ip:$PORT" ;; esac; done
echo "  Kiosk o'rnatuvchisiga beriladigan manzil ham shu (masalan /server=http://<IP>:$PORT)."
echo
echo "Yana ikki ish (bir marta):"
echo "  1. Server o'chib yonganda o'zi ishga tushishi uchun:  pm2 startup   (u ko'rsatgan sudo buyrug'ini bajaring)"
if command -v ufw >/dev/null 2>&1; then echo "  2. Xavfsizlik devori yoqilgan bo'lsa portni oching:   sudo ufw allow $PORT/tcp"; fi
echo
echo "Foydali buyruqlar:  pm2 status | pm2 logs $APP_NAME | pm2 restart $APP_NAME"
