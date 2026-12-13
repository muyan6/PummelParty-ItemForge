import { createCipheriv, createDecipheriv, createHash, randomBytes } from 'node:crypto';
import fs from 'node:fs/promises';
import path from 'node:path';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { InvalidOperationError, sha256 } from './fileTransactions.js';

const execFileAsync = promisify(execFile);

const IFPK_MAGIC = Buffer.from('IFPK1', 'ascii');
const IFDT_MAGIC = Buffer.from('IFDT1', 'ascii');

/** 派生 AES-256-GCM 载荷容器密钥（编译进混淆后 Node SEA，无明文落盘） */
function derivePkgKey(): Buffer {
  const p1 = Buffer.from([0x49, 0x46, 0x50, 0x4b, 0x73, 0x2a, 0x91, 0xe4]);
  const p2 = Buffer.from([0x18, 0xc7, 0x5d, 0x0b, 0xfa, 0x62, 0x39, 0x8e]);
  const p3 = Buffer.from('ItemForge::v121::VaultKey', 'utf8');
  return createHash('sha256').update(Buffer.concat([p1, p3, p2])).digest();
}

/** 加密 Zip 字节流为 AES-256-GCM 容器 (.ifpkg) */
export function encryptIfPkg(plainZip: Buffer): Buffer {
  const key = derivePkgKey();
  const iv = randomBytes(12);
  const cipher = createCipheriv('aes-256-gcm', key, iv);
  const enc = Buffer.concat([cipher.update(plainZip), cipher.final()]);
  const tag = cipher.getAuthTag();
  return Buffer.concat([IFPK_MAGIC, iv, tag, enc]);
}

/** 解密并校验 AES-256-GCM 容器 (.ifpkg) -> 原始 Zip 字节流 */
export function decryptIfPkg(pkgBuf: Buffer): Buffer {
  if (pkgBuf.length < 34 || !pkgBuf.subarray(0, 5).equals(IFPK_MAGIC)) {
    throw new InvalidOperationError('加密载荷包头部校验失败（非合法 IFPK1 容器）');
  }
  const iv = pkgBuf.subarray(5, 17);
  const tag = pkgBuf.subarray(17, 33);
  const ciphertext = pkgBuf.subarray(33);
  try {
    const decipher = createDecipheriv('aes-256-gcm', derivePkgKey(), iv);
    decipher.setAuthTag(tag);
    return Buffer.concat([decipher.update(ciphertext), decipher.final()]);
  } catch {
    throw new InvalidOperationError('加密载荷包完整性校验失败（文件可能已被篡改或损坏）');
  }
}

export function isIfPkgBuffer(buf: Buffer): boolean {
  return buf.length >= 34 && buf.subarray(0, 5).equals(IFPK_MAGIC);
}

/** 与 C# ItemForge.Vault.cs:ForgeAssetVault.DeriveKeyStream 比特级一致的 XOR+SHA256 流 */
function deriveIfDatStream(salt: Buffer, length: number): Buffer {
  const k1 = Buffer.from([0x49, 0x46, 0x56, 0x31, 0x9a, 0x3c, 0x7e, 0x51]);
  const k2 = Buffer.from([0xb2, 0x68, 0x1d, 0xe4, 0x55, 0x8f, 0x20, 0xc9]);
  const seed = Buffer.concat([k1, salt, k2]);
  const out = Buffer.allocUnsafe(length);
  const blockInput = Buffer.allocUnsafe(seed.length + 4);
  seed.copy(blockInput, 0);
  let offset = 0;
  let counter = 0;
  while (offset < length) {
    blockInput.writeUInt32LE(counter, seed.length);
    const hash = createHash('sha256').update(blockInput).digest();
    const take = Math.min(hash.length, length - offset);
    hash.copy(out, offset, 0, take);
    offset += take;
    counter++;
  }
  return out;
}

/** 编码 items JSON 为游戏端加密文件 items.ifdat（魔数 IFDT1 + 16 字节盐 + XOR-SHA256 密文） */
export function encodeItemsIfDat(jsonText: string): Buffer {
  const plain = Buffer.from(jsonText, 'utf8');
  const salt = randomBytes(16);
  const ks = deriveIfDatStream(salt, plain.length);
  const enc = Buffer.allocUnsafe(plain.length);
  for (let i = 0; i < plain.length; i++) enc[i] = plain[i] ^ ks[i];
  return Buffer.concat([IFDT_MAGIC, salt, enc]);
}

/** 解码游戏端加密文件 items.ifdat -> UTF-8 JSON 文本 */
export function decodeItemsIfDat(raw: Buffer): string {
  if (raw.length < 22 || !raw.subarray(0, 5).equals(IFDT_MAGIC)) {
    throw new InvalidOperationError('items.ifdat 头部校验失败（非合法 IFDT1 文件）');
  }
  const salt = raw.subarray(5, 21);
  const enc = raw.subarray(21);
  const ks = deriveIfDatStream(salt, enc.length);
  const plain = Buffer.allocUnsafe(enc.length);
  for (let i = 0; i < enc.length; i++) plain[i] = enc[i] ^ ks[i];
  return plain.toString('utf8');
}

/** 将 .ifpkg 或普通 .zip 解压到目标目录（全程零明文滞留安装包目录） */
export async function extractArchiveOrIfPkg(sourceBuffer: Buffer, destDir: string): Promise<void> {
  const zipBytes = isIfPkgBuffer(sourceBuffer) ? decryptIfPkg(sourceBuffer) : sourceBuffer;
  await fs.rm(destDir, { recursive: true, force: true });
  await fs.mkdir(destDir, { recursive: true });
  const tmpZip = path.join(path.dirname(destDir), `.tmp-extract-${process.pid}-${Date.now()}.zip`);
  try {
    await fs.writeFile(tmpZip, zipBytes);
    await execFileAsync(
      'powershell.exe',
      [
        '-NoLogo',
        '-NoProfile',
        '-NonInteractive',
        '-Command',
        `Expand-Archive -LiteralPath '${tmpZip.replace(/'/g, "''")}' -DestinationPath '${destDir.replace(/'/g, "''")}' -Force`,
      ],
      { timeout: 30000, windowsHide: true }
    );
  } finally {
    await fs.rm(tmpZip, { force: true }).catch(() => {});
  }
}

/** 打包态启动时按哈希缓存解包加密 resources/payload.ifpkg 至私有运行缓存目录 */
export async function ensureUnpackedBundledPayload(pkgPath: string, dataDir: string): Promise<string> {
  const raw = await fs.readFile(pkgPath);
  const pkgHash = sha256(raw);
  const cacheDir = path.join(dataDir, '.runtime-payload');
  const markerPath = path.join(dataDir, '.runtime-payload.sha256');
  const dllCheck = path.join(cacheDir, 'ItemForge', 'ItemForge.dll');
  try {
    const existing = (await fs.readFile(markerPath, 'utf8')).trim();
    if (existing === pkgHash) {
      await fs.access(dllCheck);
      return cacheDir;
    }
  } catch {
    // Cache miss or stale; unpack cleanly below.
  }
  await extractArchiveOrIfPkg(raw, cacheDir);
  await fs.writeFile(markerPath, pkgHash, 'utf8');
  return cacheDir;
}
