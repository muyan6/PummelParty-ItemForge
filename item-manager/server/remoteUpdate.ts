import fs from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { createHash } from 'node:crypto';
import { execFile, spawn } from 'node:child_process';
import { promisify } from 'node:util';
import {
  DEFAULT_COMMUNITY_CONFIG,
  RemoteReleaseManifestSchema,
  type RemoteReleaseManifest,
  type RemoteStatusResponse,
} from '../src/contracts/remote.js';
import { InvalidOperationError, sha256 } from './fileTransactions.js';
import { extractArchiveOrIfPkg } from './cryptoVault.js';

const execFileAsync = promisify(execFile);

export const LOCAL_APP_VERSION = '1.2.7';
export const LOCAL_MOD_VERSION = '1.2.7';
export const RELEASE_REPO_BASE = 'https://gitee.com/huasjj/pummel-toybox-release';
export const DEFAULT_MANIFEST_URL = `${RELEASE_REPO_BASE}/raw/master/latest.json`;
export const PUMMEL_PARTY_STEAM_APP_ID = '880940';

export { DEFAULT_COMMUNITY_CONFIG, RemoteReleaseManifestSchema };
export type { RemoteReleaseManifest, RemoteStatusResponse };

export function compareSemver(a: string, b: string): number {
  const pa = a.split('.').map((n) => Number(n) || 0);
  const pb = b.split('.').map((n) => Number(n) || 0);
  for (let i = 0; i < 3; i++) {
    if ((pa[i] ?? 0) !== (pb[i] ?? 0)) return (pa[i] ?? 0) > (pb[i] ?? 0) ? 1 : -1;
  }
  return 0;
}

export function hashPasscode(rawInput: string): string {
  return createHash('sha256').update(rawInput.trim(), 'utf8').digest('hex').toLowerCase();
}

export function assertTrustedReleaseUrl(rawUrl: string): URL {
  let parsed: URL;
  try {
    parsed = new URL(rawUrl);
  } catch {
    throw new InvalidOperationError(`非法下载地址：${rawUrl}`);
  }
  if (parsed.protocol !== 'https:') {
    throw new InvalidOperationError('安全护栏：仅允许 HTTPS 协议的官方发布直链');
  }
  const normalized = parsed.toString();
  const allowedPrefix = `${RELEASE_REPO_BASE}/`;
  if (!normalized.startsWith(allowedPrefix)) {
    throw new InvalidOperationError(`安全护栏：拒绝非官方发布仓下载地址（仅允许 ${allowedPrefix}...）`);
  }
  return parsed;
}

function isPrivateOrLocalHostname(hostname: string): boolean {
  const host = hostname.toLowerCase().replace(/^\[|\]$/g, '');
  if (
    host === 'localhost' ||
    host.endsWith('.localhost') ||
    host.endsWith('.local') ||
    host === '::1' ||
    host === '0.0.0.0' ||
    host.startsWith('fe80:') ||
    host.startsWith('fc') ||
    host.startsWith('fd')
  ) {
    return true;
  }
  const ipv4 = /^(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})$/.exec(host);
  if (ipv4) {
    const a = Number(ipv4[1]);
    const b = Number(ipv4[2]);
    if (a === 10 || a === 127 || a === 0) return true;
    if (a === 169 && b === 254) return true;
    if (a === 172 && b >= 16 && b <= 31) return true;
    if (a === 192 && b === 168) return true;
    if (a === 100 && b >= 64 && b <= 127) return true;
  }
  return false;
}

export function assertSafeRedirectHopUrl(rawUrl: string): URL {
  let parsed: URL;
  try {
    parsed = new URL(rawUrl);
  } catch {
    throw new InvalidOperationError(`安全护栏：非法重定向地址 ${rawUrl}`);
  }
  if (parsed.protocol !== 'https:') {
    throw new InvalidOperationError('安全护栏：下载跳转目标非 HTTPS，已中止');
  }
  if (parsed.username || parsed.password) {
    throw new InvalidOperationError('安全护栏：拒绝携带凭据的重定向地址');
  }
  if (isPrivateOrLocalHostname(parsed.hostname)) {
    throw new InvalidOperationError(`安全护栏：拒绝重定向到内网或本机地址 (${parsed.hostname})`);
  }
  return parsed;
}

export function assertTrustedExternalUrl(rawUrl: string): string {
  if (/[\u0000-\u001f\u007f"<>`\r\n]/.test(rawUrl)) {
    throw new InvalidOperationError('非法外部链接：包含不安全字符');
  }
  let parsed: URL;
  try {
    parsed = new URL(rawUrl);
  } catch {
    throw new InvalidOperationError('非法外部链接');
  }
  if (parsed.protocol !== 'https:') {
    throw new InvalidOperationError('仅允许打开 HTTPS 链接');
  }
  const allowedHosts = new Set(['qm.qq.com', 'gitee.com']);
  if (!allowedHosts.has(parsed.hostname.toLowerCase())) {
    throw new InvalidOperationError(`不支持打开未授权域名：${parsed.hostname}`);
  }
  const normalized = parsed.toString();
  if (/[\u0000-\u001f\u007f"<>`\r\n]/.test(normalized)) {
    throw new InvalidOperationError('非法外部链接：规范化后包含不安全字符');
  }
  return normalized;
}

export async function openExternalUrl(rawUrl: string): Promise<void> {
  const safeUrl = assertTrustedExternalUrl(rawUrl);
  if (process.platform === 'win32') {
    // 禁止经由 cmd.exe /c start，避免 & | % 等元字符截断合法查询参数或触发命令注入
    await execFileAsync('rundll32.exe', ['url.dll,FileProtocolHandler', safeUrl], {
      timeout: 5000,
      windowsHide: true,
    });
    return;
  }
  throw new InvalidOperationError('当前平台不支持自动打开外部链接');
}

export async function openSteamGame(): Promise<void> {
  if (process.platform === 'win32') {
    await execFileAsync('rundll32.exe', ['url.dll,FileProtocolHandler', `steam://rungameid/${PUMMEL_PARTY_STEAM_APP_ID}`], {
      timeout: 5000,
      windowsHide: true,
    });
    return;
  }
  throw new InvalidOperationError('当前平台不支持自动唤起 Steam');
}

export class RemoteUpdateService {
  readonly manifestUrl: string;
  readonly cacheRootDir: string;
  private cachedManifest: RemoteReleaseManifest | null = null;
  private cachedModVersion: string = LOCAL_MOD_VERSION;
  private persistedLoaded = false;
  private activeExtractedDir: string | null = null;
  private readonly fetchImpl: typeof fetch;

  constructor(options: { dataDir: string; manifestUrl?: string; fetchImpl?: typeof fetch }) {
    this.manifestUrl = options.manifestUrl || process.env.ITEMFORGE_MANIFEST_URL || DEFAULT_MANIFEST_URL;
    this.cacheRootDir = path.join(path.resolve(options.dataDir), 'remote-updates');
    this.fetchImpl = options.fetchImpl ?? fetch;
  }

  private get activeModMetaPath(): string {
    return path.join(this.cacheRootDir, 'active-mod.json');
  }

  async loadPersistedModState(): Promise<{ modVersion: string; extractedDir: string } | null> {
    if (this.persistedLoaded) {
      return this.activeExtractedDir ? { modVersion: this.cachedModVersion, extractedDir: this.activeExtractedDir } : null;
    }
    this.persistedLoaded = true;
    try {
      const raw = await fs.readFile(this.activeModMetaPath, 'utf8');
      const parsed = JSON.parse(raw) as { modVersion?: string; extractedDir?: string };
      if (
        typeof parsed.modVersion === 'string' &&
        /^\d+\.\d+\.\d+$/.test(parsed.modVersion) &&
        typeof parsed.extractedDir === 'string' &&
        compareSemver(parsed.modVersion, LOCAL_MOD_VERSION) > 0
      ) {
        const dllPath = path.join(parsed.extractedDir, 'ItemForge', 'ItemForge.dll');
        await fs.access(dllPath);
        this.cachedModVersion = parsed.modVersion;
        this.activeExtractedDir = parsed.extractedDir;
        return { modVersion: parsed.modVersion, extractedDir: parsed.extractedDir };
      }
    } catch {
      // No persisted hot-update state yet
    }
    return null;
  }

  async restorePersistedModOverride(applyOverride: (extractedDir: string) => Promise<void>): Promise<void> {
    const persisted = await this.loadPersistedModState();
    if (persisted) {
      try {
        await applyOverride(persisted.extractedDir);
      } catch (err: unknown) {
        console.warn(`[ItemForge] 忽略失效的热更缓存：${(err as Error).message}`);
      }
    }
  }

  getActiveCommunity(manifest: RemoteReleaseManifest | null = this.cachedManifest) {
    return {
      qqGroup: manifest?.community?.qqGroup || DEFAULT_COMMUNITY_CONFIG.qqGroup,
      joinUrl: manifest?.community?.joinUrl || DEFAULT_COMMUNITY_CONFIG.joinUrl,
      passcodeSha256: (manifest?.community?.passcodeSha256 || DEFAULT_COMMUNITY_CONFIG.passcodeSha256).toLowerCase(),
      notice: manifest?.community?.notice || DEFAULT_COMMUNITY_CONFIG.notice,
    };
  }

  async checkStatus(verifiedPasscodeHash: string): Promise<RemoteStatusResponse> {
    await this.loadPersistedModState();
    let remoteManifest: RemoteReleaseManifest | null = null;
    let remoteError: string | null = null;

    try {
      const res = await this.fetchWithSafeRedirects(this.manifestUrl, 5000);
      if (!res.ok) {
        remoteError = `远端清单暂不可用 (HTTP ${res.status})`;
      } else {
        const json: unknown = await res.json();
        const parsed = RemoteReleaseManifestSchema.safeParse(json);
        if (parsed.success) {
          remoteManifest = parsed.data;
          this.cachedManifest = parsed.data;
        } else {
          remoteError = '远端 latest.json 格式校验未通过';
        }
      }
    } catch (err: unknown) {
      remoteError = `离线或无法连接发布仓：${(err as Error).message}`;
    }

    const community = this.getActiveCommunity(remoteManifest);
    const normalizedVerified = (verifiedPasscodeHash || '').trim().toLowerCase();
    const communityVerified = normalizedVerified.length === 64 && normalizedVerified === community.passcodeSha256;

    const hasAppUpdate = Boolean(
      remoteManifest &&
        compareSemver(remoteManifest.appVersion, LOCAL_APP_VERSION) > 0 &&
        remoteManifest.appDownloadUrl.startsWith(`${RELEASE_REPO_BASE}/`) &&
        /^[a-fA-F0-9]{64}$/.test(remoteManifest.appSha256)
    );
    const hasModUpdate = Boolean(
      remoteManifest &&
        compareSemver(remoteManifest.modVersion, this.cachedModVersion) > 0 &&
        remoteManifest.payloadDownloadUrl.startsWith(`${RELEASE_REPO_BASE}/`) &&
        /^[a-fA-F0-9]{64}$/.test(remoteManifest.payloadSha256)
    );

    return {
      localAppVersion: LOCAL_APP_VERSION,
      localModVersion: this.cachedModVersion,
      remoteChecked: remoteManifest !== null,
      remoteError,
      remoteManifest,
      hasAppUpdate,
      hasModUpdate,
      community,
      communityVerified,
    };
  }

  verifyPasscode(passcode: string): { ok: boolean; hash: string } {
    const clean = passcode.trim();
    if (!clean) throw new InvalidOperationError('请输入群公告里的暗号');
    const candidateHash = hashPasscode(clean);
    const expectedHash = this.getActiveCommunity().passcodeSha256;
    return { ok: candidateHash === expectedHash, hash: candidateHash };
  }

  private async fetchWithSafeRedirects(initialUrl: string, timeoutMs: number, maxRedirects = 5): Promise<Response> {
    let currentUrl = initialUrl;
    for (let hop = 0; hop <= maxRedirects; hop++) {
      const res = await this.fetchImpl(currentUrl, {
        redirect: 'manual',
        signal: AbortSignal.timeout(timeoutMs),
        headers: { 'User-Agent': `ItemForgeStudio/${LOCAL_APP_VERSION}` },
      });
      if (res.status >= 300 && res.status < 400) {
        const location = res.headers.get('location');
        if (!location) {
          throw new InvalidOperationError(`远端重定向缺少目标地址 (HTTP ${res.status})`);
        }
        const nextUrl = new URL(location, currentUrl).toString();
        assertSafeRedirectHopUrl(nextUrl);
        currentUrl = nextUrl;
        continue;
      }
      const finalUrl = res.url || currentUrl;
      if (finalUrl) {
        assertSafeRedirectHopUrl(finalUrl);
      }
      return res;
    }
    throw new InvalidOperationError(`安全护栏：重定向次数过多（超过 ${maxRedirects} 跳），已中止`);
  }

  private async downloadVerifiedFile(url: string, expectedSha256: string, destPath: string): Promise<Buffer> {
    assertTrustedReleaseUrl(url);
    if (!/^[a-fA-F0-9]{64}$/.test(expectedSha256)) {
      throw new InvalidOperationError('缺少有效的 64 位 SHA-256 校验值，已拒绝下载执行');
    }
    const res = await this.fetchWithSafeRedirects(url, 60000);
    if (!res.ok) throw new InvalidOperationError(`远端下载失败 (HTTP ${res.status})`);
    const buf = Buffer.from(await res.arrayBuffer());
    const actualHash = sha256(buf);
    if (actualHash.toLowerCase() !== expectedSha256.toLowerCase()) {
      throw new InvalidOperationError(`SHA-256 校验失败（期望 ${expectedSha256.slice(0, 12)}…，实际 ${actualHash.slice(0, 12)}…），已拒绝应用`);
    }
    await fs.mkdir(path.dirname(destPath), { recursive: true });
    await fs.writeFile(destPath, buf);
    return buf;
  }

  /** 下载并校验 Mod 资产热更包 (加密 .ifpkg 或兼容 .zip)，内存解密校验后解压至本地热更目录 */
  async downloadModPayloadUpdate(): Promise<{ modVersion: string; extractedDir: string; dllPath: string }> {
    const manifest = this.cachedManifest;
    if (!manifest) throw new InvalidOperationError('尚未获取到远端版本清单，请先点击检查更新');
    if (compareSemver(manifest.modVersion, this.cachedModVersion) <= 0) {
      throw new InvalidOperationError(`当前 Mod 已是最新版 (v${this.cachedModVersion})`);
    }
    const isEncrypted = manifest.payloadDownloadUrl.toLowerCase().endsWith('.ifpkg');
    const pkgPath = path.join(this.cacheRootDir, `ItemForge-Payload_${manifest.modVersion}.${isEncrypted ? 'ifpkg' : 'zip'}`);
    const extractDir = path.join(this.cacheRootDir, `payload_${manifest.modVersion}`);
    const downloadedBuf = await this.downloadVerifiedFile(manifest.payloadDownloadUrl, manifest.payloadSha256, pkgPath);
    await extractArchiveOrIfPkg(downloadedBuf, extractDir);
    const dllPath = path.join(extractDir, 'ItemForge', 'ItemForge.dll');
    await fs.access(dllPath);
    this.cachedModVersion = manifest.modVersion;
    this.activeExtractedDir = extractDir;
    await fs.mkdir(this.cacheRootDir, { recursive: true });
    await fs.writeFile(
      this.activeModMetaPath,
      JSON.stringify({ modVersion: manifest.modVersion, extractedDir: extractDir, updatedAt: new Date().toISOString() }, null, 2),
      'utf8'
    );
    return { modVersion: manifest.modVersion, extractedDir: extractDir, dllPath };
  }

  /** 下载并校验新版主程序安装器 (.exe)，通过系统外壳脱钩拉起覆盖安装（脱离旧客户端进程树） */
  async downloadAndLaunchAppUpdate(): Promise<{ appVersion: string; installerPath: string }> {
    const manifest = this.cachedManifest;
    if (!manifest) throw new InvalidOperationError('尚未获取到远端版本清单，请先点击检查更新');
    if (compareSemver(manifest.appVersion, LOCAL_APP_VERSION) <= 0) {
      throw new InvalidOperationError(`当前客户端已是最新版 (v${LOCAL_APP_VERSION})`);
    }
    const installerPath = path.join(os.tmpdir(), `ItemForgeStudio_${manifest.appVersion}_x64-setup.exe`);
    await this.downloadVerifiedFile(manifest.appDownloadUrl, manifest.appSha256, installerPath);
    if (process.platform === 'win32') {
      const child = spawn('explorer.exe', [installerPath], { detached: true, stdio: 'ignore' });
      child.unref();
    } else {
      const child = spawn(installerPath, [], { detached: true, stdio: 'ignore' });
      child.unref();
    }
    return { appVersion: manifest.appVersion, installerPath };
  }
}
