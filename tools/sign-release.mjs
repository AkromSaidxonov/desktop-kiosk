#!/usr/bin/env node
// Yangilanish paketlarini imzolash (ECDSA P-256, SHA-256, DER).
//
//   node tools/sign-release.mjs keygen <papka>
//       release-private.pem va release-public.pem yaratadi.
//       Shaxsiy kalitni serverga ham, repoga ham qo'ymang: faqat reliz chiqaradigan kompyuterda saqlang.
//       Ochiq kalit matni har bir kiosk kompyuteridagi agent.json -> UpdatePublicKeyPem ga yoziladi
//       (install.ps1 -UpdatePublicKeyFile parametri).
//
//   node tools/sign-release.mjs sign <paket.zip> <release-private.pem>
//       Imzoni chiqaradi; uni admin paneldagi "Versiya Yuklash" oynasiga qo'ying.
//
//   node tools/sign-release.mjs verify <paket.zip> <imzo> <release-public.pem>
import { createPrivateKey, createPublicKey, generateKeyPairSync, sign, verify } from 'node:crypto';
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import path from 'node:path';

const [command, ...args] = process.argv.slice(2);

function fail(message) {
  console.error(message);
  process.exit(1);
}

if (command === 'keygen') {
  const dir = args[0] ?? '.';
  mkdirSync(dir, { recursive: true });
  const privatePath = path.join(dir, 'release-private.pem');
  const publicPath = path.join(dir, 'release-public.pem');
  if (existsSync(privatePath)) fail(`${privatePath} allaqachon bor. Ustidan yozilmadi.`);
  const { privateKey, publicKey } = generateKeyPairSync('ec', { namedCurve: 'prime256v1' });
  writeFileSync(privatePath, privateKey.export({ type: 'pkcs8', format: 'pem' }), { mode: 0o600 });
  writeFileSync(publicPath, publicKey.export({ type: 'spki', format: 'pem' }));
  console.log(`Yaratildi:\n  ${privatePath}  (maxfiy saqlang)\n  ${publicPath}`);
} else if (command === 'sign') {
  const [file, keyPath] = args;
  if (!file || !keyPath) fail('Foydalanish: sign <paket.zip> <release-private.pem>');
  const signature = sign('sha256', readFileSync(file), createPrivateKey(readFileSync(keyPath)));
  console.log(signature.toString('base64'));
} else if (command === 'verify') {
  const [file, signature, keyPath] = args;
  if (!file || !signature || !keyPath) fail('Foydalanish: verify <paket.zip> <imzo> <release-public.pem>');
  const ok = verify('sha256', readFileSync(file), createPublicKey(readFileSync(keyPath)), Buffer.from(signature, 'base64'));
  console.log(ok ? 'Imzo to‘g‘ri.' : 'Imzo NOTO‘G‘RI.');
  process.exit(ok ? 0 : 1);
} else {
  fail('Buyruqlar: keygen <papka> | sign <paket.zip> <private.pem> | verify <paket.zip> <imzo> <public.pem>');
}
