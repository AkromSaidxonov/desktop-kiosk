#!/usr/bin/env node
// Yangi versiyani imzolaydi va serverga yuklaydi: shundan keyin kiosklar o'zi yangilanadi.
//
//   node tools/publish-release.mjs <versiya> <server manzili> [--channel stable|test] [--user admin] [--notes "matn"]
//   Masalan:  node tools/publish-release.mjs 0.2.2 http://192.168.10.138:5050
//
// Paket windows/dist/kiosk-<versiya>.zip dan olinadi (build.cmd yig'adi). Imzo kaliti keys/release-private.pem;
// bo'lmasa yaratiladi. Parol so'raladi (yoki KIOSK_ADMIN_PASSWORD muhit o'zgaruvchisidan olinadi).
import { spawnSync } from 'node:child_process';
import { copyFileSync, existsSync, openAsBlob, statSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const signTool = path.join(root, 'tools', 'sign-release.mjs');

function fail(message) {
  console.error(`\n[XATO] ${message}`);
  process.exit(1);
}

const positional = [];
const flags = {};
const argv = process.argv.slice(2);
for (let i = 0; i < argv.length; i++) {
  if (argv[i].startsWith('--')) flags[argv[i].slice(2)] = argv[++i] ?? '';
  else positional.push(argv[i]);
}
const [version, serverArg] = positional;
if (!/^\d+\.\d+\.\d+$/.test(version ?? '')) fail('Versiya 1.2.3 ko‘rinishida bo‘lishi kerak. Masalan: node tools/publish-release.mjs 0.2.2 http://192.168.10.138:5050');
if (!/^https?:\/\/\S+$/.test(serverArg ?? '')) fail('Server manzili http:// yoki https:// bilan boshlanishi kerak.');
const server = serverArg.replace(/\/+$/, '');
const channel = flags.channel ?? 'stable';
if (!['stable', 'test'].includes(channel)) fail('--channel faqat stable yoki test bo‘lishi mumkin.');
const user = flags.user ?? 'admin';

const zip = path.join(root, 'windows', 'dist', `kiosk-${version}.zip`);
if (!existsSync(zip)) fail(`Paket topilmadi: ${zip}\nAvval yig'ing: windows\\build.cmd ${version}`);

// 1. Imzo kaliti (bir marta yaratiladi).
const keysDir = path.join(root, 'keys');
const privateKey = path.join(keysDir, 'release-private.pem');
const publicKey = path.join(keysDir, 'release-public.pem');
let newKey = false;
if (!existsSync(privateKey)) {
  const made = spawnSync(process.execPath, [signTool, 'keygen', keysDir], { encoding: 'utf8' });
  if (made.status !== 0) fail(`Kalit yaratilmadi: ${made.stderr || made.stdout}`);
  newKey = true;
  console.log(`Imzo kaliti yaratildi: ${keysDir}`);
}
// Ochiq kalit o'rnatuvchi yonida tursa, kiosk-setup uni o'zi topadi.
try {
  copyFileSync(publicKey, path.join(root, 'windows', 'dist', 'release-public.pem'));
} catch {
  // Ochiq kalitni nusxalab bo'lmasa ham yuklash davom etadi.
}

// 2. Imzolash.
const signed = spawnSync(process.execPath, [signTool, 'sign', zip, privateKey], { encoding: 'utf8' });
if (signed.status !== 0) fail(`Imzolanmadi: ${signed.stderr || signed.stdout}`);
const signature = signed.stdout.trim().split(/\s+/).pop();
if (!signature) fail('Imzo bo‘sh chiqdi.');
console.log(`Imzolandi: kiosk-${version}.zip (${(statSync(zip).size / 1048576).toFixed(0)} MB)`);

// 3. Parol.
async function askPassword() {
  if (process.env.KIOSK_ADMIN_PASSWORD) return process.env.KIOSK_ADMIN_PASSWORD;
  if (!process.stdin.isTTY) fail('Parol berilmadi (KIOSK_ADMIN_PASSWORD).');
  process.stdout.write(`Admin panel paroli (${user}): `);
  return new Promise((resolve) => {
    let value = '';
    process.stdin.setRawMode(true);
    process.stdin.resume();
    process.stdin.setEncoding('utf8');
    const onData = (chunk) => {
      for (const ch of chunk) {
        if (ch === '\r' || ch === '\n') {
          process.stdin.setRawMode(false);
          process.stdin.pause();
          process.stdin.off('data', onData);
          process.stdout.write('\n');
          resolve(value);
          return;
        }
        if (ch === '\u0003') process.exit(1);
        if (ch === '\u007f' || ch === '\b') value = value.slice(0, -1);
        else value += ch;
      }
    };
    process.stdin.on('data', onData);
  });
}

async function json(res) {
  const text = await res.text();
  try {
    return text ? JSON.parse(text) : {};
  } catch {
    return { error: text.slice(0, 200) };
  }
}

// 4. Kirish va yuklash.
const password = await askPassword();
let res;
try {
  res = await fetch(`${server}/api/auth/login`, {
    method: 'POST',
    headers: { 'content-type': 'application/json' },
    body: JSON.stringify({ username: user, password }),
  });
} catch (err) {
  fail(`Serverga ulanib bo‘lmadi (${server}): ${err.cause?.message ?? err.message}`);
}
const login = await json(res);
if (!res.ok) fail(login.error ?? `Kirish rad etildi (${res.status})`);

const form = new FormData();
form.append('version', version);
form.append('channel', channel);
form.append('signature', signature);
form.append('notes', flags.notes ?? '');
form.append('file', await openAsBlob(zip), `kiosk-${version}.zip`);
console.log('Serverga yuklanmoqda...');
res = await fetch(`${server}/api/releases`, { method: 'POST', headers: { authorization: `Bearer ${login.token}` }, body: form });
const release = await json(res);
if (!res.ok) fail(release.error ?? `Yuklanmadi (${res.status})`);

console.log(`\n[TAYYOR] ${version} versiya "${channel}" kanaliga chiqarildi.`);
console.log('Online kiosklar bir necha daqiqada o‘zi yangilanadi; offline bo‘lganlari ulanganda yangilanadi.');
if (newKey) {
  console.log('\nDIQQAT: imzo kaliti hozir yaratildi. Kiosklar faqat shu kalitning ochiq qismi bilan o‘rnatilgan bo‘lsa yangilanadi.');
  console.log('Hozir ishlab turgan kiosklarni BIR MARTA qayta o‘rnating: windows\\dist ichidagi kiosk-setup va release-public.pem ni birga ko‘chiring.');
  console.log('Keyingi versiyalar uchun qayta o‘rnatish kerak bo‘lmaydi. keys\\release-private.pem ni yo‘qotmang va hech kimga bermang.');
}
