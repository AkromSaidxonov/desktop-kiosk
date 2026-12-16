import { createHash, pbkdf2, randomBytes, scrypt, timingSafeEqual } from 'node:crypto';
import { promisify } from 'node:util';

const scryptAsync = promisify(scrypt) as (pw: string, salt: Buffer, len: number) => Promise<Buffer>;
const pbkdf2Async = promisify(pbkdf2);

/** Administrator paroli: scrypt, "salt:hash" (base64). */
export async function hashPassword(password: string): Promise<string> {
  const salt = randomBytes(16);
  const hash = await scryptAsync(password, salt, 64);
  return `${salt.toString('base64')}:${hash.toString('base64')}`;
}

export async function verifyPassword(password: string, stored: string): Promise<boolean> {
  const [saltB64, hashB64] = stored.split(':');
  if (!saltB64 || !hashB64) return false;
  const expected = Buffer.from(hashB64, 'base64');
  const actual = await scryptAsync(password, Buffer.from(saltB64, 'base64'), expected.length);
  return timingSafeEqual(actual, expected);
}

/** Qurilma tokeni va ro'yxatdan o'tkazish kaliti uchun tasodifiy satr. */
export function newToken(): string {
  return randomBytes(32).toString('base64url');
}

/** Tokenlar bazada faqat SHA-256 xeshi ko'rinishida saqlanadi. */
export function hashToken(token: string): string {
  return createHash('sha256').update(token).digest('hex');
}

export const PIN_ITERATIONS = 120_000;

/**
 * Kioskdan chiqish PIN kodi: PBKDF2-HMAC-SHA256, 120 000 iteratsiya, "salt:hash" (base64).
 * Planshet kioskidagi format bilan bir xil; agent PIN ni shu xesh bo'yicha oflayn tekshiradi.
 */
export async function hashPin(pin: string): Promise<string> {
  const salt = randomBytes(16);
  const hash = await pbkdf2Async(pin, salt, PIN_ITERATIONS, 32, 'sha256');
  return `${salt.toString('base64')}:${hash.toString('base64')}`;
}

export function compareSemver(a: string, b: string): number {
  const pa = a.split('.').map(Number);
  const pb = b.split('.').map(Number);
  for (let i = 0; i < 3; i++) {
    const d = (pa[i] ?? 0) - (pb[i] ?? 0);
    if (d !== 0) return d;
  }
  return 0;
}
