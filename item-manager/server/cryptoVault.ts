import { createCipheriv, createDecipheriv, createHash, randomBytes } from 'node:crypto';
import fs from 'node:fs/promises';
import path from 'node:path';
import { inflateRawSync } from 'node:zlib';
import { InvalidOperationError, sha256 } from './fileTransactions.js';

const IFPK_MAGIC = Buffer.from('IFPK1', 'ascii');
const IFDT_MAGIC = Buffer.from('IFDT1', 'ascii');

export const REQUIRED_PAYLOAD_CORE_FILES = [
  'ItemForge/ItemForge.dll',
  'winhttp.dll',
  'doorstop_config.ini',
  'BepInEx/core/BepInEx.dll',
] as const;

const CRC32_TABLE = (() => {
  const table = new Uint32Array(256);
  for (let i = 0; i < 256; i++) {
    let c = i;
    for (let k = 0; k < 8; k++) {
      c = (c & 1) !== 0 ? 0xedb88320 ^ (c >>> 1) : c >>> 1;
    }
    table[i] = c >>> 0;
  }
  return table;
})();

function crc32(buf: Buffer): number {
  let c = 0xffffffff;
  for (let i = 0; i < buf.length; i++) {
    c = CRC32_TABLE[(c ^ buf[i]) & 0xff] ^ (c >>> 8);
  }
  return (c ^ 0xffffffff) >>> 0;
}

function sanitizeZipEntryPath(rawName: string): string {
  const normalized = rawName.replace(/\\/g, '/').replace(/^\/+/, '');
  if (!normalized) return '';
  if (/^[a-zA-Z]:/.test(normalized) || normalized.includes('\0')) {
    throw new InvalidOperationError(`安全护栏：载荷归档包含非法路径（${rawName}）`);
  }
  const parts = normalized.split('/').filter((seg) => seg.length > 0);
  if (parts.some((seg) => seg === '.' || seg === '..')) {
    throw new InvalidOperationError(`安全护栏：载荷归档包含目录穿越路径（${rawName}）`);
  }
  return parts.join('/');
}

/** 纯 Node.js 内存 ZIP 解包器（零 PowerShell 依赖，支持 Store/Deflate + CRC32 校验 + Zip-Slip 防护） */
export function parseZipEntries(zipBytes: Buffer): Map<string, Buffer> {
  if (zipBytes.length < 22) {
    throw new InvalidOperationError('载荷 ZIP 数据过短或已损坏');
  }
  let eocdOffset = -1;
  const minOffset = Math.max(0, zipBytes.length - 65557);
  for (let i = zipBytes.length - 22; i >= minOffset; i--) {
    if (zipBytes.readUInt32LE(i) === 0x06054b50) {
      eocdOffset = i;
      break;
    }
  }
  if (eocdOffset < 0) {
    throw new InvalidOperationError('载荷 ZIP 缺少 EOCD 目录尾记录');
  }

  const totalEntries = zipBytes.readUInt16LE(eocdOffset + 10);
  const cdSize = zipBytes.readUInt32LE(eocdOffset + 12);
  const cdOffset = zipBytes.readUInt32LE(eocdOffset + 16);
  if (cdOffset + cdSize > zipBytes.length) {
    throw new InvalidOperationError('载荷 ZIP 中央目录越界');
  }

  const entries = new Map<string, Buffer>();
  let ptr = cdOffset;
  for (let idx = 0; idx < totalEntries; idx++) {
    if (ptr + 46 > zipBytes.length || zipBytes.readUInt32LE(ptr) !== 0x02014b50) {
      throw new InvalidOperationError(`载荷 ZIP 中央目录项 #${idx} 头部损坏`);
    }
    const method = zipBytes.readUInt16LE(ptr + 10);
    const expectedCrc = zipBytes.readUInt32LE(ptr + 16);
    const compSize = zipBytes.readUInt32LE(ptr + 20);
    const uncompSize = zipBytes.readUInt32LE(ptr + 24);
    const nameLen = zipBytes.readUInt16LE(ptr + 28);
    const extraLen = zipBytes.readUInt16LE(ptr + 30);
    const commentLen = zipBytes.readUInt16LE(ptr + 32);
    const externalAttr = zipBytes.readUInt32LE(ptr + 38);
    const localHeaderOffset = zipBytes.readUInt32LE(ptr + 42);

    const rawName = zipBytes.subarray(ptr + 46, ptr + 46 + nameLen).toString('utf8');
    ptr += 46 + nameLen + extraLen + commentLen;

    const isDir = rawName.endsWith('/') || rawName.endsWith('\\') || (uncompSize === 0 && (externalAttr & 0x10) !== 0);
    if (isDir) continue;

    const safeRel = sanitizeZipEntryPath(rawName);
    if (!safeRel) continue;

    if (localHeaderOffset + 30 > zipBytes.length || zipBytes.readUInt32LE(localHeaderOffset) !== 0x04034b50) {
      throw new InvalidOperationError(`载荷 ZIP 文件头损坏：${safeRel}`);
    }
    const localNameLen = zipBytes.readUInt16LE(localHeaderOffset + 26);
    const localExtraLen = zipBytes.readUInt16LE(localHeaderOffset + 28);
    const dataStart = localHeaderOffset + 30 + localNameLen + localExtraLen;
    const dataEnd = dataStart + compSize;
    if (dataEnd > zipBytes.length) {
      throw new InvalidOperationError(`载荷 ZIP 文件数据越界：${safeRel}`);
    }

    const compressed = zipBytes.subarray(dataStart, dataEnd);
    let data: Buffer;
    if (method === 0) {
      data = Buffer.from(compressed);
    } else if (method === 8) {
      data = inflateRawSync(compressed);
    } else {
      throw new InvalidOperationError(`载荷 ZIP 使用了不支持的压缩方式 (${method})：${safeRel}`);
    }

    if (data.length !== uncompSize) {
      throw new InvalidOperationError(`载荷 ZIP 解压长度不匹配：${safeRel}`);
    }
    if (crc32(data) !== expectedCrc) {
      throw new InvalidOperationError(`载荷 ZIP CRC32 校验失败：${safeRel}`);
    }
    entries.set(safeRel, data);
  }
  return entries;
}

/** 内存解密并读取 .ifpkg 或 .zip 全部文件条目（全程零明文落盘，免疫杀软误杀缓存目录） */
export function readIfPkgOrZipEntries(sourceBuffer: Buffer): Map<string, Buffer> {
  const zipBytes = isIfPkgBuffer(sourceBuffer) ? decryptIfPkg(sourceBuffer) : sourceBuffer;
  return parseZipEntries(zipBytes);
}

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

/** 检查已解压载荷目录缺失的关键运行时文件（防止杀软单删 winhttp.dll 后缓存误命中） */
export async function getMissingPayloadCoreFiles(dir: string): Promise<string[]> {
  const missing: string[] = [];
  for (const rel of REQUIRED_PAYLOAD_CORE_FILES) {
    try {
      await fs.access(path.join(dir, ...rel.split('/')));
    } catch {
      missing.push(rel);
    }
  }
  return missing;
}

/** 将 .ifpkg 或普通 .zip 解压到目标目录（纯 Node.js 解包，不依赖 PowerShell Expand-Archive） */
export async function extractArchiveOrIfPkg(sourceBuffer: Buffer, destDir: string): Promise<void> {
  const entries = readIfPkgOrZipEntries(sourceBuffer);
  await fs.rm(destDir, { recursive: true, force: true });
  await fs.mkdir(destDir, { recursive: true });
  for (const [relPosix, data] of entries.entries()) {
    const outPath = path.join(destDir, ...relPosix.split('/'));
    await fs.mkdir(path.dirname(outPath), { recursive: true });
    await fs.writeFile(outPath, data);
  }
}

/** 打包态按哈希缓存解包加密 resources/payload.ifpkg 至私有运行缓存目录（完整核验全部核心文件，缺项自动自愈重解） */
export async function ensureUnpackedBundledPayload(pkgPath: string, dataDir: string): Promise<string> {
  const raw = await fs.readFile(pkgPath);
  const pkgHash = sha256(raw);
  const cacheDir = path.join(dataDir, '.runtime-payload');
  const markerPath = path.join(dataDir, '.runtime-payload.sha256');
  try {
    const existing = (await fs.readFile(markerPath, 'utf8')).trim();
    if (existing === pkgHash) {
      const missing = await getMissingPayloadCoreFiles(cacheDir);
      if (missing.length === 0) {
        return cacheDir;
      }
    }
  } catch {
    // Cache miss or stale; unpack cleanly below.
  }
  await extractArchiveOrIfPkg(raw, cacheDir);
  await fs.writeFile(markerPath, pkgHash, 'utf8');
  return cacheDir;
}
