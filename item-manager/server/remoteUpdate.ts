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
import { extractArchiveOrIfPkg, getMissingPayloadCoreFiles } from './cryptoVault.js';

const execFileAsync = promisify(execFile);

export const LOCAL_APP_VERSION = '1.3.3';
export const LOCAL_MOD_VERSION = '1.3.3';
export const RELEASE_REPO_BASE = 'https://gitee.com/huasjj/pummel-toybox-release';
export const GITHUB_RELEASE_REPO_BASE = 'https://github.com/muyan6/PummelParty-ItemForge';
export const GITHUB_LATEST_RELEASE_API = 'https://api.github.com/repos/muyan6/PummelParty-ItemForge/releases/latest';
export const TRUSTED_RELEASE_PREFIXES = [`${RELEASE_REPO_BASE}/`, `${GITHUB_RELEASE_REPO_BASE}/`] as const;
export const DEFAULT_MANIFEST_URL = `${RELEASE_REPO_BASE}/raw/master/latest.json`;
export const PUMMEL_PARTY_STEAM_APP_ID = '880940';

export { DEFAULT_COMMUNITY_CONFIG, RemoteReleaseManifestSchema };
export type { RemoteReleaseManifest, RemoteStatusResponse };

export function isTrustedReleaseUrl(rawUrl: string): boolean {
  try {
    const parsed = new URL(rawUrl);
    if (parsed.protocol !== 'https:') return false;
    const normalized = parsed.toString();
    return TRUSTED_RELEASE_PREFIXES.some((prefix) => normalized.startsWith(prefix));
  } catch {
    return false;
  }
}

export function formatNetworkError(err: unknown): string {
  if (err instanceof InvalidOperationError) return err.message;
  const codes: string[] = [];
  const messages: string[] = [];
  const visited = new Set<unknown>();
  let cur: unknown = err;
  while (cur && typeof cur === 'object' && !visited.has(cur)) {
    visited.add(cur);
    const rec = cur as { code?: unknown; name?: unknown; message?: unknown; cause?: unknown; errors?: unknown[] };
    if (typeof rec.code === 'string' && rec.code) codes.push(rec.code);
    if (typeof rec.name === 'string' && rec.name && rec.name !== 'Error' && rec.name !== 'TypeError') {
      codes.push(rec.name);
    }
    if (typeof rec.message === 'string' && rec.message.trim()) {
      messages.push(rec.message.trim());
    }
    if (Array.isArray(rec.errors) && rec.errors.length > 0) {
      cur = rec.errors[0];
      continue;
    }
    cur = rec.cause;
  }
  const codeText = codes.join(' ');
  const detailMsg = messages.find((m) => m.toLowerCase() !== 'fetch failed') || messages[0] || String(err);
  const codeTag = codes[0] ? ` [${codes[0]}]` : '';

  if (/TimeoutError|AbortError|UND_ERR_CONNECT_TIMEOUT|ETIMEDOUT|timed out/i.test(`${codeText} ${detailMsg}`)) {
    return `连接超时（网络波动或系统代理拦截）${codeTag}`;
  }
  if (/ENOTFOUND|EAI_AGAIN|NameResolutionFailure/i.test(`${codeText} ${detailMsg}`)) {
    return `域名解析失败（请检查网络或 DNS 设置）${codeTag}`;
  }
  if (/ECONNREFUSED/i.test(`${codeText} ${detailMsg}`)) {
    return `连接被拒绝（请检查代理软件或防火墙规则）${codeTag}`;
  }
  if (/ECONNRESET|EPIPE|UND_ERR_SOCKET|socket hang up/i.test(`${codeText} ${detailMsg}`)) {
    return `连接被重置或拦截（请检查加速器/代理节点）${codeTag}`;
  }
  if (/CERT_|UNABLE_TO_VERIFY|SELF_SIGNED|ERR_TLS|SSL|TrustFailure/i.test(`${codeText} ${detailMsg}`)) {
    return `HTTPS 证书校验异常（可能被代理或安全软件拦截）${codeTag}`;
  }
  return `${detailMsg}${codeTag}`;
}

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
  if (!TRUSTED_RELEASE_PREFIXES.some((prefix) => normalized.startsWith(prefix))) {
    throw new InvalidOperationError(`安全护栏：拒绝非官方发布仓下载地址（仅允许 ${RELEASE_REPO_BASE}/ 或 ${GITHUB_RELEASE_REPO_BASE}/）`);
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
  const allowedHosts = new Set(['qm.qq.com', 'gitee.com', 'github.com']);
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

export interface NativeHttpResult {
  status: number;
  body: Buffer;
}

export type NativeFetchFallback = (url: string, timeoutMs: number, maxRedirects: number) => Promise<NativeHttpResult>;

/**
 * Windows 原生 .NET HttpClient 兜底：天然继承系统代理 / PAC / Windows 根证书库与 IPv4/IPv6 回落，
 * 并保持与 assertSafeRedirectHopUrl 等价的逐跳 HTTPS 与内网 SSRF 拦截。
 */
export async function windowsNativeHttpGet(url: string, timeoutMs: number, maxRedirects = 5): Promise<NativeHttpResult> {
  assertSafeRedirectHopUrl(url);
  const tmpFile = path.join(os.tmpdir(), `if-net-${process.pid}-${Date.now()}-${Math.random().toString(36).slice(2, 8)}.bin`);
  const psScript = `
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
try { [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor 12288 } catch {}
Add-Type -AssemblyName System.Net.Http

function Assert-SafeHop([string]$u) {
  $uri = [Uri]$u
  if ($uri.Scheme -ne 'https') { throw 'SECURITY:REDIRECT_NON_HTTPS' }
  if (-not [string]::IsNullOrEmpty($uri.UserInfo)) { throw 'SECURITY:REDIRECT_USERINFO' }
  $h = $uri.DnsSafeHost.ToLowerInvariant().Trim('[', ']')
  if ($h -eq 'localhost' -or $h.EndsWith('.localhost') -or $h.EndsWith('.local') -or $h -eq '::1' -or $h -eq '0.0.0.0' -or $h.StartsWith('fe80:') -or $h.StartsWith('fc') -or $h.StartsWith('fd')) {
    throw "SECURITY:REDIRECT_PRIVATE:$h"
  }
  if ($h -match '^(\\d{1,3})\\.(\\d{1,3})\\.(\\d{1,3})\\.(\\d{1,3})$') {
    $a = [int]$matches[1]; $b = [int]$matches[2]
    if ($a -eq 10 -or $a -eq 127 -or $a -eq 0 -or ($a -eq 169 -and $b -eq 254) -or ($a -eq 172 -and $b -ge 16 -and $b -le 31) -or ($a -eq 192 -and $b -eq 168) -or ($a -eq 100 -and $b -ge 64 -and $b -le 127)) {
      throw "SECURITY:REDIRECT_PRIVATE:$h"
    }
  }
}

$cur = $env:IF_FETCH_URL
$outPath = $env:IF_FETCH_OUT
$timeoutMs = [int]$env:IF_FETCH_TIMEOUT_MS
$maxHops = [int]$env:IF_FETCH_MAX_HOPS
$ua = $env:IF_FETCH_UA

$handler = New-Object System.Net.Http.HttpClientHandler
$handler.AllowAutoRedirect = $false
$handler.UseProxy = $true
$handler.Proxy = [System.Net.WebRequest]::GetSystemWebProxy()
$handler.Proxy.Credentials = [System.Net.CredentialCache]::DefaultCredentials
$client = New-Object System.Net.Http.HttpClient($handler)
$client.Timeout = [TimeSpan]::FromMilliseconds($timeoutMs)
$client.DefaultRequestHeaders.UserAgent.ParseAdd($ua)

try {
  for ($hop = 0; $hop -le $maxHops; $hop++) {
    Assert-SafeHop $cur
    $resp = $client.GetAsync($cur, [System.Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
    $code = [int]$resp.StatusCode
    if ($code -ge 300 -and $code -lt 400) {
      $loc = $resp.Headers.Location
      if (-not $loc) { throw "REDIRECT_NO_LOCATION:$code" }
      $nextUri = New-Object System.Uri(([Uri]$cur), $loc)
      $cur = $nextUri.AbsoluteUri
      $resp.Dispose()
      continue
    }
    $bytes = $resp.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
    [IO.File]::WriteAllBytes($outPath, $bytes)
    $resp.Dispose()
    Write-Output "STATUS=$code"
    exit 0
  }
  throw "SECURITY:REDIRECT_TOO_MANY:$maxHops"
} finally {
  $client.Dispose()
  $handler.Dispose()
}
`.trim();

  const encoded = Buffer.from(psScript, 'utf16le').toString('base64');
  try {
    const { stdout } = await execFileAsync(
      'powershell.exe',
      ['-NoLogo', '-NoProfile', '-NonInteractive', '-EncodedCommand', encoded],
      {
        timeout: timeoutMs + 5000,
        windowsHide: true,
        env: {
          ...process.env,
          IF_FETCH_URL: url,
          IF_FETCH_OUT: tmpFile,
          IF_FETCH_TIMEOUT_MS: String(timeoutMs),
          IF_FETCH_MAX_HOPS: String(maxRedirects),
          IF_FETCH_UA: `ItemForgeStudio/${LOCAL_APP_VERSION}`,
        },
      }
    );
    const match = /STATUS=(\d{3})/.exec(stdout || '');
    if (!match) {
      throw new Error('Windows 原生网络栈未返回有效 HTTP 状态码');
    }
    const status = Number(match[1]);
    const body = await fs.readFile(tmpFile);
    return { status, body };
  } catch (err: unknown) {
    const stderr = (err as { stderr?: string }).stderr || '';
    const msg = `${(err as Error).message || ''} ${stderr}`;
    if (msg.includes('SECURITY:REDIRECT_NON_HTTPS')) {
      throw new InvalidOperationError('安全护栏：下载跳转目标非 HTTPS，已中止');
    }
    if (msg.includes('SECURITY:REDIRECT_USERINFO')) {
      throw new InvalidOperationError('安全护栏：拒绝携带凭据的重定向地址');
    }
    if (msg.includes('SECURITY:REDIRECT_PRIVATE:')) {
      throw new InvalidOperationError('安全护栏：拒绝重定向到内网或本机地址');
    }
    if (msg.includes('SECURITY:REDIRECT_TOO_MANY:')) {
      throw new InvalidOperationError(`安全护栏：重定向次数过多（超过 ${maxRedirects} 跳），已中止`);
    }
    throw err;
  } finally {
    await fs.rm(tmpFile, { force: true }).catch(() => {});
  }
}

export class RemoteUpdateService {
  readonly manifestUrl: string;
  readonly cacheRootDir: string;
  private cachedManifest: RemoteReleaseManifest | null = null;
  private cachedModVersion: string = LOCAL_MOD_VERSION;
  private persistedLoaded = false;
  private activeExtractedDir: string | null = null;
  private activePkgPath: string | null = null;
  private readonly fetchImpl: typeof fetch;
  private readonly nativeFallback: NativeFetchFallback | null;
  private readonly enableGithubFallback: boolean;

  constructor(options: {
    dataDir: string;
    manifestUrl?: string;
    fetchImpl?: typeof fetch;
    nativeFallback?: NativeFetchFallback | null;
    enableGithubFallback?: boolean;
  }) {
    this.manifestUrl = options.manifestUrl || process.env.ITEMFORGE_MANIFEST_URL || DEFAULT_MANIFEST_URL;
    this.cacheRootDir = path.join(path.resolve(options.dataDir), 'remote-updates');
    this.fetchImpl = options.fetchImpl ?? fetch;
    // 测试注入了 mock fetch 时默认不触发真实 powershell 兜底，除非显式传入 nativeFallback
    this.nativeFallback =
      options.nativeFallback !== undefined
        ? options.nativeFallback
        : options.fetchImpl
          ? null
          : process.platform === 'win32'
            ? windowsNativeHttpGet
            : null;
    this.enableGithubFallback =
      options.enableGithubFallback !== undefined
        ? options.enableGithubFallback
        : this.manifestUrl === DEFAULT_MANIFEST_URL;
  }

  private get activeModMetaPath(): string {
    return path.join(this.cacheRootDir, 'active-mod.json');
  }

  async loadPersistedModState(): Promise<{ modVersion: string; extractedDir: string; pkgPath: string | null } | null> {
    if (this.persistedLoaded) {
      return this.activeExtractedDir
        ? { modVersion: this.cachedModVersion, extractedDir: this.activeExtractedDir, pkgPath: this.activePkgPath }
        : null;
    }
    this.persistedLoaded = true;
    try {
      const raw = await fs.readFile(this.activeModMetaPath, 'utf8');
      const parsed = JSON.parse(raw) as { modVersion?: string; extractedDir?: string; pkgPath?: string };
      if (
        typeof parsed.modVersion === 'string' &&
        /^\d+\.\d+\.\d+$/.test(parsed.modVersion) &&
        typeof parsed.extractedDir === 'string' &&
        compareSemver(parsed.modVersion, LOCAL_MOD_VERSION) > 0
      ) {
        const candidatePkg =
          typeof parsed.pkgPath === 'string' && parsed.pkgPath.trim()
            ? parsed.pkgPath
            : path.join(this.cacheRootDir, `ItemForge-Payload_${parsed.modVersion}.ifpkg`);
        let verifiedPkg: string | null = null;
        try {
          await fs.access(candidatePkg);
          verifiedPkg = candidatePkg;
        } catch {
          // Fallback to extractedDir check only
        }
        const missingCore = await getMissingPayloadCoreFiles(parsed.extractedDir);
        if (missingCore.length === 0 || verifiedPkg !== null) {
          this.cachedModVersion = parsed.modVersion;
          this.activeExtractedDir = parsed.extractedDir;
          this.activePkgPath = verifiedPkg;
          return { modVersion: parsed.modVersion, extractedDir: parsed.extractedDir, pkgPath: verifiedPkg };
        }
      }
    } catch {
      // No persisted hot-update state yet
    }
    return null;
  }

  async restorePersistedModOverride(
    applyOverride: (extractedDir: string, pkgPath?: string | null) => Promise<void>
  ): Promise<void> {
    const persisted = await this.loadPersistedModState();
    if (persisted) {
      try {
        await applyOverride(persisted.extractedDir, persisted.pkgPath);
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

  private async fetchManifestFromGithubFallback(): Promise<RemoteReleaseManifest | null> {
    const res = await this.fetchBufferResilient(GITHUB_LATEST_RELEASE_API, 10000);
    if (res.status < 200 || res.status >= 300) return null;
    const rel = JSON.parse(res.body.toString('utf8')) as {
      tag_name?: string;
      published_at?: string;
      body?: string;
      assets?: Array<{ name?: string; browser_download_url?: string }>;
    };
    const verMatch = /^v?(\d+\.\d+\.\d+)$/.exec((rel.tag_name || '').trim());
    if (!verMatch) return null;
    const ver = verMatch[1];
    const assets = Array.isArray(rel.assets) ? rel.assets : [];
    const exeName = `ItemForgeStudio_${ver}_x64-setup.exe`;
    const pkgName = `ItemForge-Payload_${ver}.ifpkg`;
    const sumsAsset = assets.find((a) => a.name === 'SHA256SUMS.txt' && typeof a.browser_download_url === 'string');
    const exeAsset = assets.find((a) => a.name === exeName && typeof a.browser_download_url === 'string');
    const pkgAsset = assets.find((a) => a.name === pkgName && typeof a.browser_download_url === 'string');
    if (!sumsAsset?.browser_download_url) return null;

    const sumsRes = await this.fetchBufferResilient(sumsAsset.browser_download_url, 10000);
    if (sumsRes.status < 200 || sumsRes.status >= 300) return null;
    const sumsMap = new Map<string, string>();
    for (const line of sumsRes.body.toString('utf8').split(/\r?\n/)) {
      const m = /^([a-fA-F0-9]{64})\s+\*?(.+?)\s*$/.exec(line.trim());
      if (m) sumsMap.set(m[2], m[1].toLowerCase());
    }

    const appSha = sumsMap.get(exeName) || '';
    const pkgSha = sumsMap.get(pkgName) || '';
    const changelogLines = (rel.body || '')
      .split(/\r?\n/)
      .map((l) => l.replace(/^[-*•]\s*/, '').trim())
      .filter((l) => l.length > 0 && !l.startsWith('#'))
      .slice(0, 6);

    const parsed = RemoteReleaseManifestSchema.safeParse({
      appVersion: ver,
      modVersion: ver,
      releasedAt: (rel.published_at || '').slice(0, 10),
      changelog: changelogLines.length > 0 ? changelogLines : [`ItemForge Studio v${ver}（来自 GitHub 备用发布源）`],
      appDownloadUrl: exeAsset?.browser_download_url || '',
      appSha256: appSha,
      payloadDownloadUrl: pkgAsset?.browser_download_url || '',
      payloadSha256: pkgSha,
      forceUpdate: true,
    });
    return parsed.success ? parsed.data : null;
  }

  async checkStatus(verifiedPasscodeHash: string): Promise<RemoteStatusResponse> {
    await this.loadPersistedModState();
    let remoteManifest: RemoteReleaseManifest | null = null;
    let remoteError: string | null = null;

    try {
      const res = await this.fetchBufferResilient(this.manifestUrl, 10000);
      if (res.status < 200 || res.status >= 300) {
        remoteError = `远端清单暂不可用 (HTTP ${res.status})`;
      } else {
        const json: unknown = JSON.parse(res.body.toString('utf8'));
        const parsed = RemoteReleaseManifestSchema.safeParse(json);
        if (parsed.success) {
          remoteManifest = parsed.data;
          this.cachedManifest = parsed.data;
        } else {
          remoteError = '远端 latest.json 格式校验未通过';
        }
      }
    } catch (err: unknown) {
      remoteError = `离线或无法连接发布仓：${formatNetworkError(err)}`;
    }

    // 主源（Gitee）不可达时，自动静默尝试 GitHub 官方 Release 备用源（兼容海外节点或 Gitee 局域拦截）
    if (!remoteManifest && this.enableGithubFallback) {
      try {
        const fallbackManifest = await this.fetchManifestFromGithubFallback();
        if (fallbackManifest) {
          remoteManifest = fallbackManifest;
          this.cachedManifest = fallbackManifest;
          remoteError = null;
        }
      } catch {
        // 保留主源错误详情给用户排查
      }
    }

    const community = this.getActiveCommunity(remoteManifest);
    const normalizedVerified = (verifiedPasscodeHash || '').trim().toLowerCase();
    const communityVerified = normalizedVerified.length === 64 && normalizedVerified === community.passcodeSha256;

    const hasAppUpdate = Boolean(
      remoteManifest &&
        compareSemver(remoteManifest.appVersion, LOCAL_APP_VERSION) > 0 &&
        isTrustedReleaseUrl(remoteManifest.appDownloadUrl) &&
        /^[a-fA-F0-9]{64}$/.test(remoteManifest.appSha256)
    );
    const hasModUpdate = Boolean(
      remoteManifest &&
        compareSemver(remoteManifest.modVersion, this.cachedModVersion) > 0 &&
        isTrustedReleaseUrl(remoteManifest.payloadDownloadUrl) &&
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

  private async fetchBufferResilient(url: string, timeoutMs: number, maxRedirects = 5): Promise<NativeHttpResult> {
    let lastErr: unknown = null;
    try {
      const res = await this.fetchWithSafeRedirects(url, timeoutMs, maxRedirects);
      const body = Buffer.from(await res.arrayBuffer());
      return { status: res.status, body };
    } catch (err: unknown) {
      if (err instanceof InvalidOperationError) throw err;
      lastErr = err;
    }

    if (this.nativeFallback) {
      try {
        return await this.nativeFallback(url, timeoutMs, maxRedirects);
      } catch (nativeErr: unknown) {
        if (nativeErr instanceof InvalidOperationError) throw nativeErr;
        // 原生栈也失败时，保留首次 Node fetch 错误（通常错误码更清晰）
      }
    }
    throw lastErr;
  }

  private deriveMirrorReleaseUrl(primaryUrl: string): string | null {
    const giteePrefix = `${RELEASE_REPO_BASE}/releases/download/`;
    const githubPrefix = `${GITHUB_RELEASE_REPO_BASE}/releases/download/`;
    if (primaryUrl.startsWith(giteePrefix)) {
      return `${githubPrefix}${primaryUrl.slice(giteePrefix.length)}`;
    }
    if (primaryUrl.startsWith(githubPrefix)) {
      return `${giteePrefix}${primaryUrl.slice(githubPrefix.length)}`;
    }
    return null;
  }

  private async downloadVerifiedFile(url: string, expectedSha256: string, destPath: string): Promise<Buffer> {
    assertTrustedReleaseUrl(url);
    if (!/^[a-fA-F0-9]{64}$/.test(expectedSha256)) {
      throw new InvalidOperationError('缺少有效的 64 位 SHA-256 校验值，已拒绝下载执行');
    }

    let res: NativeHttpResult;
    try {
      res = await this.fetchBufferResilient(url, 60000);
      if (res.status < 200 || res.status >= 300) {
        throw new Error(`HTTP ${res.status}`);
      }
    } catch (primaryErr: unknown) {
      if (primaryErr instanceof InvalidOperationError) throw primaryErr;
      const mirrorUrl = this.enableGithubFallback ? this.deriveMirrorReleaseUrl(url) : null;
      if (!mirrorUrl) {
        throw new InvalidOperationError(`远端下载失败：${formatNetworkError(primaryErr)}`);
      }
      assertTrustedReleaseUrl(mirrorUrl);
      try {
        res = await this.fetchBufferResilient(mirrorUrl, 60000);
        if (res.status < 200 || res.status >= 300) {
          throw new InvalidOperationError(`远端下载失败 (主源: ${formatNetworkError(primaryErr)}；备用源 HTTP ${res.status})`);
        }
      } catch (mirrorErr: unknown) {
        if (mirrorErr instanceof InvalidOperationError) throw mirrorErr;
        throw new InvalidOperationError(`远端下载失败：${formatNetworkError(primaryErr)}`);
      }
    }

    const buf = res.body;
    const actualHash = sha256(buf);
    if (actualHash.toLowerCase() !== expectedSha256.toLowerCase()) {
      throw new InvalidOperationError(`SHA-256 校验失败（期望 ${expectedSha256.slice(0, 12)}…，实际 ${actualHash.slice(0, 12)}…），已拒绝应用`);
    }
    await fs.mkdir(path.dirname(destPath), { recursive: true });
    await fs.writeFile(destPath, buf);
    return buf;
  }

  /** 下载并校验 Mod 资产热更包 (加密 .ifpkg 或兼容 .zip)，内存解密校验后解压至本地热更目录 */
  async downloadModPayloadUpdate(): Promise<{ modVersion: string; extractedDir: string; dllPath: string; pkgPath: string }> {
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
    this.activePkgPath = pkgPath;
    await fs.mkdir(this.cacheRootDir, { recursive: true });
    await fs.writeFile(
      this.activeModMetaPath,
      JSON.stringify({ modVersion: manifest.modVersion, extractedDir: extractDir, pkgPath, updatedAt: new Date().toISOString() }, null, 2),
      'utf8'
    );
    return { modVersion: manifest.modVersion, extractedDir: extractDir, dllPath, pkgPath };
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
