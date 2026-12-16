# TIM Desktop Kiosk

Windows kompyuterlarini kiosk rejimida ishlatish va markazdan boshqarish tizimi. Planshet kioskining (`D:\tim-project\kiosk`) Windows versiyasi: o'sha g'oyalar (ruxsat etilgan dasturlar ro'yxati, PIN bilan administrator kirishi, masofadan buyruqlar), ustiga markaziy server va admin panel.

## Tarkibi

| Papka | Nima | Texnologiya |
|---|---|---|
| `server/` | API, agentlar uchun WebSocket, buyruqlar navbati, jadval, relizlar, audit | Node 20+, TypeScript, Fastify, PostgreSQL |
| `admin/` | Admin panel | React 18, TypeScript, Vite |
| `windows/src/Kiosk.Agent` | Har bir kioskdagi Windows xizmati (LocalSystem) | .NET 8 |
| `windows/src/Kiosk.Shell` | Kiosk oynasi (Explorer o'rnida ochiladi) | .NET 8, WPF |
| `windows/src/Kiosk.Updater` | Yangilashni o'rnatuvchi va orqaga qaytaruvchi | .NET 8 |
| `windows/src/Kiosk.Core` | Umumiy kod: shartnomalar, PIN, jarayon qoidalari, imzo tekshiruvi | .NET 8 |
| `tools/sign-release.mjs` | Yangilanish paketlarini imzolash | Node |

## Qanday ishlaydi

```
Admin panel (brauzer) ──HTTPS──▶ Server ◀──WSS (ulanishni agent ochadi)── Kiosk.Agent (xizmat)
                                   │                                          │ nomli kanal
                               PostgreSQL                                 Kiosk.Shell (foydalanuvchi oynasi)
```

- **Agent** serverga o'zi ulanadi, shuning uchun kiosk kompyuterida kiruvchi port ochilmaydi va NAT ortida ham ishlaydi. Aloqa uzilsa, oxirgi saqlangan siyosat bilan ishlashda davom etadi.
- **Siyosat** guruhga biriktiriladi: ruxsat etilgan dasturlar, himoyalangan papkalar, cheklovlar, PIN. Har bir kompyuter bitta guruhda.
- **Kiosk oynasiga ishonilmaydi**: u foydalanuvchi huquqida ishlaydi, faqat dastur identifikatorini yuboradi. Dastur yo'lini agent siyosatdan oladi, PIN ni ham agent tekshiradi.
- **Buyruqlar ro'yxati yopiq**: qayta yuklash, o'chirish, bekor qilish, bloklash, foydalanuvchini chiqarish, kioskni qayta ishga tushirish, xabar, dasturni yopish, hozir yangilash. Ixtiyoriy buyruq yoki skript ishga tushirish imkoni ataylab yo'q.
- **Oflayn kompyuterga buyruq** navbatda turadi va muddati o'tsa bekor bo'ladi (qayta yuklash uchun 10 daqiqa), kompyuter ertasi kuni kutilmaganda o'chib qolmasligi uchun.

## Cheklovlar qanday qo'yiladi

Hammasi Windows ning barcha nashrlarida (Home, Pro, Enterprise) ishlaydigan vositalar bilan qilingan va **faqat kiosk foydalanuvchisiga** ta'sir qiladi. Administrator hisobi bilan kirilsa, kompyuter odatdagidek ishlaydi.

| Talab | Qanday | Chegarasi |
|---|---|---|
| Faqat ruxsat etilgan dasturlar | Explorer o'rniga kiosk oynasi (foydalanuvchining Winlogon `Shell` qiymati); agent har 2 soniyada sessiyadagi jarayonlarni tekshirib, ro'yxatda yo'qlarini to'xtatadi | Ruxsatsiz dastur 2 soniyagacha ishlashi mumkin. Enterprise/Pro da qo'shimcha AppLocker qoidalari tavsiya etiladi |
| Tizim vositalari yopiq | Foydalanuvchi ro'yxatga olish kitobida Task Manager, cmd, regedit, Win tugmalari, Run, boshqaruv paneli o'chiriladi | Keyingi kirishdan to'liq kuchga kiradi |
| Fayl o'chirish: **korzinka** | Himoyalangan papkalardagi har bir faylga yashirin omborda (`X:\TimKiosk.Vault`) ikkinchi nom (NTFS hard link) yaratiladi. Foydalanuvchi o'chirsa, fayl diskda qoladi; admin panel → Korzinka orqali tiklanadi | Faqat lokal NTFS disk, ombor o'sha diskda. Qo'shimcha joy olmaydi. Fayl ichini joyida o'zgartirib saqlash saqlanib qolmaydi (ustidan yangi fayl yozilsa, eski versiya 7 kun saqlanadi) |
| Fayl o'chirish: **taqiq** | Himoyalangan papkalarga NTFS `Deny Delete` (icacls), ichidagilarga meros bo'ladi | Nomini o'zgartirish va ko'chirish ham yopiladi. Fayl ichini o'zgartirib saqlash yopilmaydi |
| Masofadan ekran | Kiosk oynasi ekranni JPEG kadrlar bilan serverga uzatadi, server ularni admin brauzeriga yetkazadi; boshqaruvda sichqoncha va klaviatura hodisalari teskari yo'nalishda ketadi | Faqat kiosk foydalanuvchisi sessiyasi; bloklangan ekran va UAC oynasi ko'rinmaydi; asosiy monitor; sekundiga 5-8 kadr |
| Avtomatik yangilanish | Agent paketni yuklaydi, SHA-256 va ECDSA imzoni tekshiradi; Updater o'rnatadi, xizmat ishga tushmasa eski versiyaga qaytaradi | Imzo kaliti berilmagan bo'lsa, yangilanish o'rnatilmaydi |

### Korzinka haqida

Guruh siyosatida «Himoyalangan papkalarda fayl o'chirish» → «Korzinkaga tushadi» tanlanadi. Saqlash muddati (standart 30 kun) va joy chegarasi (standart 10 GB) shu yerda. Muddat o'tgan yoki chegaradan oshgan fayllar butunlay o'chiriladi. Ombor papkasiga faqat SYSTEM va Administrators kira oladi, fayl nomlari tasodifiy. Kiosk ekranida foydalanuvchiga o'chirilgan fayllar saqlanishi haqida yozuv ko'rsatiladi.

### Masofadan ekran haqida

- Sessiyani faqat administrator admin paneldan ochadi; har bir tomon bir martalik chipta bilan ulanadi, sessiya 30 daqiqadan so'ng o'zi yopiladi va audit jurnaliga yoziladi (kim, qaysi kompyuter, qancha vaqt, ko'rish yoki boshqarish).
- Sessiya davomida kiosk ekranining yuqorisida «Administrator ekranni ko'rmoqda» yoki «…masofadan boshqarmoqda» yozuvi turadi.
- Guruh siyosatida uch holat: «Ko'rish va boshqarish», «Faqat ko'rish», «O'chirilgan».
- Server kadrlarni saqlamaydi, faqat uzatadi. Ishlab chiqarishda albatta HTTPS ishlating: aks holda ekran tasviri tarmoqda ochiq ketadi.

Jismoniy himoya dasturdan tashqarida: BIOS ga parol qo'ying, USB dan yuklashni o'chiring, iloji bo'lsa BitLocker yoqing.

## 0.2.0 da qo'shilganlar

- **Kompyuter sahifasi.** Ro'yxatdagi kompyuterga bosilganda uning sahifasi ochiladi: holat, buyruqlar, ekran, dasturlar, fayllar va suhbat shu yerda.
- **Dasturlar.** Yangi guruhda Excel, Word, PowerPoint, Chrome va Telegram darhol ruxsat etilgan (`excel.exe` kabi nom bilan: agent ularni kompyuterdan o'zi topadi; o'rnatilmagan dastur kiosk ekranida ko'rinmaydi). Agent kompyuterda o'rnatilgan dasturlar ro'yxatini yuboradi, administrator shu ro'yxatdan bitta kompyuterga alohida ruxsat beradi.
- **Fayllar.** Administrator kompyuterning barcha lokal disklarini ko'radi va fayllarni yuklab oladi (faqat o'qish; har bir yuklab olish jurnalga yoziladi). Server faylni saqlamaydi, agentdan brauzerga uzatadi.
- **Suhbat.** Xodim kiosk panelidagi «Suhbat» orqali administratorga yozadi; administrator kompyuter sahifasidan javob beradi.
- **Kiosk ko'rinishi.** Pastda panel (ochiq dasturlar orasida almashish, soat, suhbat, yordam), dasturlarning o'z belgilari, kompaniya nomi va logosi (guruh sozlamasida), xodim tanlaydigan fon rasmi.
- **O'rnatuvchi.** `kiosk-setup-X.exe` endi oyna: server manzili, kalit va parol shu oynada kiritiladi. «Avtomatik kirish» belgilansa, kompyuter yonganda kiosk hisobiga o'zi kiradi (parol Windows ning LSA maxfiy omborida saqlanadi).
- **Kompyuter qo'shish.** Kalit yaratilgach, ro'yxatda «Kutilmoqda» qatori turadi; kompyuter ulangach, o'rniga o'sha kompyuter chiqadi.
- **Masofaviy ekran.** Kiosk hisobi tizimga kirmagan bo'lsa, endi «Aloqa uzildi» emas, aniq sabab ko'rsatiladi. Ekran faqat kiosk hisobi kirgan paytda uzatiladi.

Telegram haqida: u odatda o'rnatgan foydalanuvchining profiliga tushadi. Kioskda ko'rinishi uchun uni `C:\Program Files\Telegram Desktop` ga o'rnating yoki xizmat rejimida kiosk hisobi ostida o'rnating.

## Ishga tushirish

### 1. Server

**Ubuntu serverga deploy (PM2):** Windows kompyuterida `deploy\pack-server.cmd` ni ishga tushiring, hosil bo'lgan `kiosk-server.tar.gz` ni serverga ko'chiring va serverda:

```bash
mkdir -p ~/tim-kiosk && tar -xzf ~/kiosk-server.tar.gz -C ~/tim-kiosk
bash ~/tim-kiosk/deploy/setup-ubuntu.sh
```

Skript port, baza manzili va admin parolini so'raydi, `server/.env` ni yozadi, admin panel va serverni yig'adi, PM2 da `tim-kiosk` nomi bilan ishga tushiradi. Yangilash uchun arxivni qayta ochib, skriptni yana ishga tushiring (`.env` saqlanadi).

**Qo'lda (ishlab chiqish uchun):**

```bash
cd server
cp .env.example .env        # qiymatlarni to'ldiring
npm install
npm run build && npm start  # yoki ishlab chiqishda: npm run dev
```

PostgreSQL da bo'sh baza kerak; jadvallar birinchi ishga tushishda o'zi yaratiladi. Birinchi administrator `.env` dagi `ADMIN_USERNAME` / `ADMIN_PASSWORD` bilan yaratiladi. Ishlab chiqarishda server oldiga HTTPS (masalan, nginx yoki Caddy) qo'ying: WebSocket ham shu orqali o'tadi.

### 2. Admin panel

```bash
cd admin
npm install
npm run build   # natija admin/dist; server uni ADMIN_STATIC_DIR orqali o'zi tarqatadi
npm run dev     # ishlab chiqishda: http://localhost:5173, /api so'rovlari 8080-portga yo'naltiriladi
```

### 3. Imzo kaliti (bir marta)

```bash
node tools/sign-release.mjs keygen ./keys
```

`release-private.pem` ni faqat reliz chiqaradigan kompyuterda saqlang (serverga ham, repoga ham qo'ymang). `release-public.pem` kiosklarga o'rnatishda beriladi. Shu tufayli server buzilgan taqdirda ham kiosklarga begona dastur yuborib bo'lmaydi.

### 4. Windows paketini yig'ish (.NET 8 SDK o'rnatilgan Windows kompyuterida)

```powershell
cd windows
dotnet run --project tests\Kiosk.SelfTest    # umumiy kod tekshiruvi
.\scripts\publish.ps1 -Version 1.0.0
```

Natija `windows\dist` da: `kiosk-setup-1.0.0.exe` (o'rnatuvchi), `kiosk-setup-1.0.0.zip` (xuddi shu paket, qo'lda o'rnatish uchun) va `kiosk-1.0.0.zip` (yangilanish uchun). `-FrameworkDependent` bilan paket ancha kichik bo'ladi, lekin kiosklarda ".NET 8 Desktop Runtime" o'rnatilgan bo'lishi kerak.

### 5. Kioskga o'rnatish

1. Admin panel → Kompyuterlar → «Kompyuter Qo'shish» → kalit oling.
2. Kiosk kompyuteriga `kiosk-setup-*.exe` ni (yoniga `release-public.pem` ni) ko'chiring va ikki marta bosing: administrator huquqini so'raydi, keyin oynada server manzili, kalit va kiosk hisobi parolini kiritasiz. Parametr bilan ham bo'ladi: `kiosk-setup-1.0.0.exe /server=https://kiosk.example.uz /key=<kalit>`; olib tashlash: `/uninstall`.

   Yoki qo'lda: `kiosk-setup-*.zip` ni oching va administrator PowerShell da:

```powershell
powershell -ExecutionPolicy Bypass -File install.ps1 -ServerUrl "https://kiosk.example.uz" `
  -EnrollmentKey "<kalit>" -UpdatePublicKeyFile release-public.pem
```

3. Windows dan chiqib, `kiosk` hisobi bilan kiring.

Olib tashlash: `uninstall.ps1` (cheklovlar va o'chirish taqiqlarini ham qaytaradi).

### 6. Yangi versiya chiqarish

```powershell
.\scripts\publish.ps1 -Version 1.1.0
node ..\tools\sign-release.mjs sign dist\kiosk-1.1.0.zip ..\keys\release-private.pem
```

Admin panel → Yangilanishlar → «Versiya Yuklash»: avval **Sinov** kanaliga yuklang (kanali «Sinov» bo'lgan guruhdagi kompyuterlar o'rnatadi), tekshirib bo'lgach **Asosiy** kanalga.

## Tekshirilgan va tekshirilmagan

Bu kod Linux muhitida yozilgan, shuning uchun:

- **Tekshirilgan:** server (18 ta integratsiya testi, haqiqiy PostgreSQL bilan, jumladan masofaviy ekran relesi va korzinka); admin panel (tip tekshiruvi, build, brauzerda simulyatsiya qilingan agentlar bilan); `Kiosk.Core` (o'z-o'zini tekshirish dasturi: PIN, jarayon qoidalari, imzo, korzinka ombori haqiqiy hard linklar bilan 20 ta ssenariyda); masofaviy ekranning tarmoq qismi (`RemoteLink.cs`) soxta kadrlar bilan server va admin panel orqali uchidan uchigacha; agent va updater manbalari xatosiz kompilyatsiya bo'ladi.
- **Tekshirilmagan:** WPF oynasi (`Kiosk.Shell`: `MainWindow`, `ScreenCapture`, `RemoteIndicator`) bu yerda kompilyatsiya qilinmagan; ekranni tasvirga olish va `SendInput`, agentning Windows API chaqiruvlari, korzinkaning NTFS dagi ishlashi, `install.ps1` / `uninstall.ps1` / `publish.ps1` haqiqiy Windows da ishga tushirilmagan. Birinchi marta virtual mashinada yoki sinov kompyuterida o'rnating.

## Keyingi qadamlar uchun g'oyalar

- Enterprise/Pro kompyuterlar uchun AppLocker qoidalarini siyosatdan avtomatik yaratish.
- Masofaviy ekranda bir nechta monitor, faqat o'zgargan qismni yuborish va buferni (clipboard) uzatish.
- Korzinkada fayl ichini o'zgartirishdan ham himoya (kichik fayllardan davriy haqiqiy nusxa).
- Admin panelda bir nechta administrator va rollar.
- MSI o'rnatuvchi (WiX) va kod imzolash sertifikati.
