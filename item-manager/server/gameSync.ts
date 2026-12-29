import fs from 'node:fs/promises';
import os from 'node:os';
import { createHash } from 'node:crypto';
import path from 'node:path';
import {
  BUILTIN_ITEMS,
  ComboEffectStepSchema,
  EFFECT_METADATA,
  GameConfigPayloadSchema,
  GameItemPayloadSchema,
  ITEM_KINDS,
  MAX_CUSTOM_ENABLED_ITEMS,
  MAX_GAME_ITEM_SLOTS,
  NATIVE_GAME_ITEMS,
  BackupEntrySchema,
  type BackupEntry,
  type ComboEffectStep,
  type ForgeConfig,
  type GameItemPayload,
  type GameStatus,
  type ItemDefinition,
  type ItemKind,
  type SyncReceipt,
} from '../src/contracts/index.js';
import type { WorkspaceStorage } from './storage.js';
import { assertManagedPath, commitFileChanges, InvalidOperationError, MissingResourceError, OperationConflictError, readOptionalFile, sha256, withDirectoryLock, type FileChange } from './fileTransactions.js';
import { isPummelPartyRunningInDir } from './steamDetect.js';
import { decodeItemsIfDat, encodeItemsIfDat, readIfPkgOrZipEntries } from './cryptoVault.js';
import { PNG } from 'pngjs';

export interface GameSyncOptions {
  bundledDllPath: string;
  bundledIconsDir?: string;
  bundledPayloadDir?: string;
  bundledPayloadPkgPath?: string | null;
}

interface InstallManifestEntry {
  path: string;
  sha256: string;
  length: number;
  previousSha256: string | null;
  restorePath: string | null;
}

interface InstallManifest {
  format: 1;
  package: 'ItemForge';
  installedAt: string;
  files: InstallManifestEntry[];
}

async function assertDirectoryWritable(dir: string): Promise<void> {
  const probe = path.join(dir, `.itemforge-write-probe-${process.pid}-${Date.now()}.tmp`);
  try {
    await fs.writeFile(probe, 'ok');
    await fs.unlink(probe);
  } catch (error: unknown) {
    const code = (error as NodeJS.ErrnoException)?.code;
    if (code === 'EACCES' || code === 'EPERM' || code === 'EROFS') {
      throw new InvalidOperationError(
        `游戏目录缺少写入权限（例如安装在 Program Files）：${dir}。请右键以管理员身份运行 ItemForge Studio 后重试。`
      );
    }
    throw error;
  }
}

async function listFilesRecursive(root: string): Promise<string[]> {
  const out: string[] = [];
  const walk = async (dir: string) => {
    const entries = await fs.readdir(dir, { withFileTypes: true });
    for (const entry of entries) {
      const full = path.join(dir, entry.name);
      if (entry.isDirectory()) await walk(full);
      else if (entry.isFile()) out.push(full);
    }
  };
  await walk(root);
  return out;
}

interface RawGameItem {
  id?: number;
  name?: string;
  desc?: string;
  kind?: string;
  amount?: number;
  secondaryAmount?: number;
  target?: string;
  modelTemplate?: number;
  weaponSpaceItem?: boolean;
  dropWeight?: number;
  color?: string;
  enabled?: boolean;
  comboEffects?: ComboEffectStep[];
}

async function statSafe(target: string): Promise<{ exists: boolean; size: number }> {
  try {
    const s = await fs.stat(target);
    return { exists: true, size: s.size };
  } catch (error) {
    if ((error as NodeJS.ErrnoException).code === 'ENOENT') return { exists: false, size: 0 };
    throw error;
  }
}

async function hashSafe(target: string): Promise<string | null> {
  try {
    return createHash('sha256').update(await fs.readFile(target)).digest('hex');
  } catch (err: unknown) {
    if ((err as NodeJS.ErrnoException).code === 'ENOENT') return null;
    throw err;
  }
}

async function existsSafe(target: string): Promise<boolean> {
  try {
    await fs.access(target);
    return true;
  } catch (err: unknown) {
    if ((err as NodeJS.ErrnoException).code === 'ENOENT') return false;
    throw err;
  }
}

function parseJsonObject(raw: string, label: string): Record<string, unknown> {
  const parsed: unknown = JSON.parse(raw);
  if (!parsed || Array.isArray(parsed) || typeof parsed !== 'object') throw new Error(`${label} 顶层必须是 JSON 对象`);
  return parsed as Record<string, unknown>;
}

export function resolveGamePluginPaths(gamePath: string) {
  const normalized = path.resolve(gamePath.trim());
  const exePath = path.join(normalized, 'PummelParty.exe');
  const bepInExCore = path.join(normalized, 'BepInEx', 'core', 'BepInEx.dll');
  const winhttpPath = path.join(normalized, 'winhttp.dll');
  const pluginDir = path.join(normalized, 'BepInEx', 'plugins', 'ItemForge');
  const dllPath = path.join(pluginDir, 'ItemForge.dll');
  const itemsJsonPath = path.join(pluginDir, 'items.json');
  const itemsIfDatPath = path.join(pluginDir, 'items.ifdat');
  const configJsonPath = path.join(pluginDir, 'config.json');
  const iconsDir = path.join(pluginDir, 'icons');

  return {
    normalized,
    exePath,
    bepInExCore,
    winhttpPath,
    pluginDir,
    dllPath,
    itemsJsonPath,
    itemsIfDatPath,
    configJsonPath,
    iconsDir,
  };
}

export function toGameItemPayload(item: ItemDefinition): GameItemPayload {
  const combo = item.comboEffects && item.comboEffects.length > 0 ? item.comboEffects : undefined;
  return GameItemPayloadSchema.parse({
    id: item.id,
    name: item.name,
    desc: item.desc,
    kind: item.kind,
    amount: item.amount,
    secondaryAmount: item.secondaryAmount,
    target: item.target,
    modelTemplate: item.modelTemplate,
    weaponSpaceItem: item.weaponSpaceItem,
    dropWeight: item.dropWeight,
    color: item.color,
    enabled: item.enabled,
    ...(combo ? { comboEffects: combo } : {}),
  });
}

function normalizeComboForDiff(steps?: ComboEffectStep[]): string {
  if (!steps || steps.length === 0) return '[]';
  return JSON.stringify(
    steps.map((s) => ({
      kind: s.kind,
      amount: s.amount ?? 0,
      secondaryAmount: s.secondaryAmount ?? 0,
      target: s.target ?? 'auto',
      chance: s.chance ?? 100,
    }))
  );
}

async function detectDllVersionHint(dllPath: string): Promise<string> {
  try {
    const buf = await fs.readFile(dllPath);
    const utf16 = buf.toString('utf16le');
    const ascii = buf.toString('latin1');
    // 优先匹配编译后嵌入的精确版本号（支持 v1.1.0 及后续任意 x.y.z，兼容 UTF-16LE 与 ASCII 字符串表）
    const explicitMatch =
      utf16.match(/ItemForge v(\d+\.\d+\.\d+)/) ??
      ascii.match(/ItemForge v(\d+\.\d+\.\d+)/) ??
      ascii.match(/ItemForge\s+(\d+\.\d+\.\d+)/);
    if (explicitMatch) {
      return `v${explicitMatch[1]}（70效果底座 + 扩展玩法 + 联机同步 + 伴生存档）`;
    }
    const dynamicV5 = ascii.match(/5\.\d+\.\d+/);
    if (dynamicV5 && dynamicV5[0] !== '5.0.0') {
      return `v${dynamicV5[0]}（旧版，建议一键升级 v1.3.3）`;
    }
    if (ascii.includes('5.0.0')) return 'v5.0.0（旧版，建议一键升级 v1.3.3）';
    if (ascii.includes('4.5.0')) return 'v4.5.0（旧版，建议一键升级 v1.3.3）';
    if (ascii.includes('4.4.0')) return 'v4.4.0（旧版，建议一键升级 v1.3.3）';
    if (ascii.includes('4.3.0')) return 'v4.3.0（旧版，建议一键升级 v1.3.3）';
    if (ascii.includes('4.2.0')) return 'v4.2.0（旧版，建议一键升级 v1.3.3）';
    if (ascii.includes('4.1.0')) return 'v4.1.0（旧版，建议一键升级 v1.3.3）';
    if (ascii.includes('4.0.0')) return 'v4.0.0（旧版，建议一键升级 v1.3.3）';
    if (ascii.includes('3.4.0')) return 'v3.4.0（旧版，建议一键升级 v1.3.3）';
    if (ascii.includes('3.3.0')) return 'v3.3.0（旧版，建议一键升级 v1.3.3）';
    if (ascii.includes('3.2.0')) return 'v3.2.0（旧版，建议一键升级 v1.3.3）';
    if (ascii.includes('3.1.0')) return 'v3.1.0（旧版，建议一键升级 v1.3.3）';
    if (ascii.includes('3.0.0')) return 'v3.0.0（旧版，建议一键升级 v1.3.3）';
    if (ascii.includes('2.0.0')) return 'v2.0.0（旧版，建议一键升级 v1.3.3）';
    if (ascii.includes('1.3.3')) return 'v1.3.3（根治大富翁联机买地弹窗一帧秒关 + 工坊内存直读加密包与安装按钮自愈 + 36/36 Harmony + 149 项单测）';
    if (ascii.includes('1.3.2')) return 'v1.3.2（旧版，建议一键升级 v1.3.3）';
    if (ascii.includes('1.3.1')) return 'v1.3.1（旧版，建议一键升级 v1.3.3）';
    if (ascii.includes('1.3.0')) return 'v1.3.0（旧版，建议一键升级 v1.3.3）';
    if (ascii.includes('1.2.9')) return 'v1.2.9（旧版，建议一键升级 v1.3.3）';
    if (ascii.includes('1.2.8')) return 'v1.2.8（旧版，建议一键升级 v1.3.3）';
    if (ascii.includes('1.2.7')) return 'v1.2.7（旧版，建议一键升级 v1.3.3）';
    if (ascii.includes('1.2.6')) return 'v1.2.6（旧版，建议一键升级 v1.3.3）';
    if (ascii.includes('1.2.5')) return 'v1.2.5（旧版，建议一键升级 v1.3.3）';
    if (ascii.includes('1.2.4')) return 'v1.2.4（旧版，建议一键升级 v1.3.3）';
    if (ascii.includes('1.2.3')) return 'v1.2.3（旧版，建议一键升级 v1.3.3）';
    if (ascii.includes('1.2.2')) return 'v1.2.2（旧版，建议一键升级 v1.3.3）';
    if (ascii.includes('1.2.1')) return 'v1.2.1（旧版，建议一键升级 v1.3.3）';
    if (ascii.includes('1.2.0')) return 'v1.2.0（旧版，建议一键升级 v1.3.3）';
    if (ascii.includes('1.1.0')) return 'v1.1.0（旧版，建议一键升级 v1.3.3）';
    return '已安装（未知版本）';
  } catch {
    return '未安装';
  }
}

export class GameSyncService {
  readonly storage: WorkspaceStorage;
  bundledDllPath: string;
  bundledIconsDir: string;
  bundledPayloadDir: string;
  bundledPayloadPkgPath: string | null;
  private cachedPkgKey: string | null = null;
  private cachedPkgEntries: Map<string, Buffer> | null = null;

  constructor(storage: WorkspaceStorage, options: GameSyncOptions) {
    this.storage = storage;
    this.bundledDllPath = path.resolve(options.bundledDllPath);
    this.bundledIconsDir = path.resolve(options.bundledIconsDir ?? path.join(path.dirname(this.bundledDllPath), 'icons'));
    this.bundledPayloadDir = path.resolve(options.bundledPayloadDir ?? path.resolve(this.bundledIconsDir, '..', '..'));
    this.bundledPayloadPkgPath = options.bundledPayloadPkgPath ? path.resolve(options.bundledPayloadPkgPath) : null;
  }

  /** 读取并缓存加密 .ifpkg 容器中的全部文件到内存（全程不向 %APPDATA% 落盘 winhttp.dll，彻底免疫杀软误杀缓存导致按钮变灰） */
  private async getInMemoryPkgEntries(): Promise<Map<string, Buffer> | null> {
    if (!this.bundledPayloadPkgPath) return null;
    try {
      const st = await fs.stat(this.bundledPayloadPkgPath);
      if (!st.isFile()) return null;
      const cacheKey = `${this.bundledPayloadPkgPath}:${st.size}:${st.mtimeMs}`;
      if (this.cachedPkgKey === cacheKey && this.cachedPkgEntries) {
        return this.cachedPkgEntries;
      }
      const raw = await fs.readFile(this.bundledPayloadPkgPath);
      const entries = readIfPkgOrZipEntries(raw);
      this.cachedPkgKey = cacheKey;
      this.cachedPkgEntries = entries;
      return entries;
    } catch {
      return null;
    }
  }

  /** 启动期校验内嵌 .ifpkg 可在内存中完整解密并含核心运行时 */
  async warmPayloadPackage(): Promise<void> {
    if (!this.bundledPayloadPkgPath) return;
    const entries = await this.getInMemoryPkgEntries();
    if (
      !entries ||
      !entries.has('ItemForge/ItemForge.dll') ||
      !entries.has('winhttp.dll') ||
      !entries.has('BepInEx/core/BepInEx.dll')
    ) {
      throw new MissingResourceError(`内置加密载荷包缺少核心组件：${this.bundledPayloadPkgPath}`);
    }
  }

  private async hasCompleteDiskPayload(): Promise<boolean> {
    return (
      (await existsSafe(path.join(this.bundledPayloadDir, 'winhttp.dll'))) &&
      (await existsSafe(path.join(this.bundledPayloadDir, 'BepInEx', 'core', 'BepInEx.dll'))) &&
      (await existsSafe(path.join(this.bundledPayloadDir, 'ItemForge', 'ItemForge.dll')))
    );
  }

  private async hasCompleteInMemoryPayload(): Promise<boolean> {
    const entries = await this.getInMemoryPkgEntries();
    return Boolean(
      entries &&
        entries.has('winhttp.dll') &&
        entries.has('BepInEx/core/BepInEx.dll') &&
        entries.has('ItemForge/ItemForge.dll')
    );
  }

  private async readBundledDllBytes(): Promise<Buffer | null> {
    const diskBytes = await readOptionalFile(this.bundledDllPath);
    if (diskBytes !== null) {
      return diskBytes;
    }
    const entries = await this.getInMemoryPkgEntries();
    return entries?.get('ItemForge/ItemForge.dll') ?? null;
  }

  /** 将热更新解压目录或加密 .ifpkg 切换为当前生效的 Mod DLL / 图标 / 载荷来源 */
  async setPayloadOverride(extractedDir: string, pkgPath?: string | null): Promise<void> {
    const resolved = path.resolve(extractedDir);
    const nextDll = path.join(resolved, 'ItemForge', 'ItemForge.dll');
    const diskDllBytes = await readOptionalFile(nextDll);
    let validDiskDll = Boolean(diskDllBytes && diskDllBytes.length >= 64 && diskDllBytes[0] === 0x4d && diskDllBytes[1] === 0x5a);

    if (pkgPath) {
      const resolvedPkg = path.resolve(pkgPath);
      const rawPkg = await readOptionalFile(resolvedPkg);
      if (rawPkg) {
        const entries = readIfPkgOrZipEntries(rawPkg);
        const memDll = entries.get('ItemForge/ItemForge.dll');
        if (memDll && memDll.length >= 64 && memDll[0] === 0x4d && memDll[1] === 0x5a) {
          this.bundledPayloadPkgPath = resolvedPkg;
          this.cachedPkgKey = null;
          this.cachedPkgEntries = entries;
          if (!validDiskDll) {
            this.bundledDllPath = nextDll;
            this.bundledIconsDir = path.join(resolved, 'ItemForge', 'icons');
            validDiskDll = true;
          }
        }
      }
    }

    if (!validDiskDll) {
      throw new InvalidOperationError(`热更包缺少合法的 ItemForge/ItemForge.dll：${resolved}`);
    }
    this.bundledDllPath = nextDll;
    this.bundledIconsDir = path.join(resolved, 'ItemForge', 'icons');
    const nextWinhttp = path.join(resolved, 'winhttp.dll');
    const nextBepCore = path.join(resolved, 'BepInEx', 'core', 'BepInEx.dll');
    if ((await existsSafe(nextWinhttp)) && (await existsSafe(nextBepCore))) {
      this.bundledPayloadDir = resolved;
    }
  }

  /** 是否为加固金库模式（完整载荷具备 BepInEx+ItemForge.dll，且不含明文 items.json 与默认裸 PNG） */
  private async isHardenedVaultPayload(): Promise<boolean> {
    if (await this.hasCompleteDiskPayload()) {
      const hasPlainItems = await existsSafe(path.join(this.bundledPayloadDir, 'ItemForge', 'items.json'));
      const hasPlainIcon = await existsSafe(path.join(this.bundledIconsDir, '900000001.png'));
      return !hasPlainItems && !hasPlainIcon;
    }
    const entries = await this.getInMemoryPkgEntries();
    if (
      entries &&
      entries.has('winhttp.dll') &&
      entries.has('BepInEx/core/BepInEx.dll') &&
      entries.has('ItemForge/ItemForge.dll')
    ) {
      return !entries.has('ItemForge/items.json') && !entries.has('ItemForge/icons/900000001.png');
    }
    return false;
  }

  /** 应用已下载校验通过的远端 Mod 热更包：切换内置载荷源，若游戏已安装 BepInEx 则原子更新 DLL + 同步刷新 .itemforge-manifest.json 与未自定义受管资产 */
  async applyRemoteModPayload(
    extractedDir: string,
    config: ForgeConfig,
    pkgPath?: string | null
  ): Promise<{ deployedToGame: boolean; targetPath: string | null; updatedFiles: number; message: string }> {
    await this.setPayloadOverride(extractedDir, pkgPath);
    if (!config.gamePath.trim()) {
      return {
        deployedToGame: false,
        targetPath: null,
        updatedFiles: 0,
        message: '新版 Mod 引擎已缓存到本地；完成游戏目录定位与一键安装时将自动使用最新版。',
      };
    }
    const paths = resolveGamePluginPaths(config.gamePath);
    const readyForDll =
      (await existsSafe(paths.exePath)) &&
      (await existsSafe(paths.bepInExCore)) &&
      (await existsSafe(paths.winhttpPath));
    if (!readyForDll) {
      return {
        deployedToGame: false,
        targetPath: null,
        updatedFiles: 0,
        message: '新版 Mod 引擎已缓存到本地；请先执行“一键完整安装 Mod”以部署最新版。',
      };
    }
    return withDirectoryLock(paths.normalized, '.itemforge-operation.lock', async () => {
      for (const target of [paths.pluginDir, paths.dllPath, paths.iconsDir]) {
        await assertManagedPath(paths.normalized, target);
      }
      await assertDirectoryWritable(paths.normalized);
      if (await isPummelPartyRunningInDir(paths.normalized)) {
        throw new OperationConflictError('检测到 Pummel Party 正在运行，请先退出游戏后再热更新 Mod。');
      }
      await fs.mkdir(paths.pluginDir, { recursive: true });
      await this.createBackupSnapshot(config.gamePath, '远程热更新前自动备份');

      const dllBuf = await this.readBundledDllBytes();
      if (!dllBuf) {
        throw new MissingResourceError(`热更包缺少合法的 ItemForge.dll：${this.bundledDllPath}`);
      }
      const changes: FileChange[] = [{ target: paths.dllPath, content: dllBuf }];
      const manifestUpdates = new Map<string, { sha256: string; length: number }>();
      manifestUpdates.set('bepinex\\plugins\\itemforge\\itemforge.dll', {
        sha256: sha256(dllBuf),
        length: dllBuf.byteLength,
      });

      // 同步热更包内的新增/更新内置图标，不覆盖用户工作区自定义图标
      const nextIconsDir = path.join(path.resolve(extractedDir), 'ItemForge', 'icons');
      if (await existsSafe(nextIconsDir)) {
        await fs.mkdir(paths.iconsDir, { recursive: true });
        const syncManifest = await this.readSyncManifest(paths.pluginDir).catch(() => ({ icons: [], customIcons: [] }));
        const customIconSet = new Set(syncManifest.customIcons);
        const iconEntries = await fs.readdir(nextIconsDir, { withFileTypes: true });
        for (const ent of iconEntries) {
          if (!ent.isFile() || !/^\d+\.png$/i.test(ent.name)) continue;
          if (customIconSet.has(ent.name)) continue;
          const iconBuf = await fs.readFile(path.join(nextIconsDir, ent.name));
          const targetIcon = path.join(paths.iconsDir, ent.name);
          await assertManagedPath(paths.normalized, targetIcon);
          changes.push({ target: targetIcon, content: iconBuf });
          manifestUpdates.set(`bepinex\\plugins\\itemforge\\icons\\${ent.name.toLowerCase()}`, {
            sha256: sha256(iconBuf),
            length: iconBuf.byteLength,
          });
        }
      }

      // 若游戏内 items.json 与 manifest 记录一致（用户未手工魔改），一并热更 items.json 避免新道具缺席
      const prevManifest = await this.readInstallManifest(paths.normalized);
      const nextItemsPath = path.join(path.resolve(extractedDir), 'ItemForge', 'items.json');
      const nextItemsBuf = await readOptionalFile(nextItemsPath);
      if (nextItemsBuf && prevManifest) {
        const itemsKey = 'bepinex\\plugins\\itemforge\\items.json';
        const prevItemsEntry = prevManifest.files.find((f) => f.path.toLowerCase() === itemsKey);
        const curItemsHash = await hashSafe(paths.itemsJsonPath);
        if (!prevItemsEntry || curItemsHash === null || curItemsHash === prevItemsEntry.sha256) {
          changes.push({ target: paths.itemsJsonPath, content: nextItemsBuf });
          manifestUpdates.set(itemsKey, { sha256: sha256(nextItemsBuf), length: nextItemsBuf.byteLength });
        }
      }

      // P0-07: 原子刷新 .itemforge-manifest.json 中已热更文件的 SHA-256，防止下次卸载/重装报 HTTP 409
      if (prevManifest) {
        const updatedManifest = this.patchInstallManifestEntries(prevManifest, manifestUpdates);
        changes.push({
          target: path.join(paths.normalized, '.itemforge-manifest.json'),
          content: JSON.stringify(updatedManifest, null, 2),
        });
      }

      await commitFileChanges(this.storage, paths.normalized, changes, '.itemforge-transaction.json');
      const updatedFiles = manifestUpdates.size;
      return {
        deployedToGame: true,
        targetPath: paths.dllPath,
        updatedFiles,
        message: `已热更新游戏内 Mod 引擎与受管资产（共 ${updatedFiles} 个文件，DLL ${(dllBuf.byteLength / 1024).toFixed(1)} KB），并同步更新归属清单，重启游戏即生效。`,
      };
    });
  }

  async listBackups(): Promise<BackupEntry[]> {
    await this.storage.ensureDirs();
    const entries = await fs.readdir(this.storage.backupsDir, { withFileTypes: true });
    const result: BackupEntry[] = [];
    for (const entry of entries) {
      if (!entry.isDirectory()) continue;
      const metaPath = path.join(this.storage.backupsDir, entry.name, 'meta.json');
      try {
        const raw = await fs.readFile(metaPath, 'utf8');
        const parsed = BackupEntrySchema.parse(JSON.parse(raw));
        if (parsed.id !== entry.name || !/^bak_[A-Za-z0-9_-]+$/.test(parsed.id)) continue;
        const backupDir = path.join(this.storage.backupsDir, entry.name);
        const hasManifest = await existsSafe(path.join(backupDir, 'manifest.json'));
        if (hasManifest) await this.readBackupChanges(backupDir, null);
        else if (!(await existsSafe(path.join(backupDir, 'items.json'))) && !(await existsSafe(path.join(backupDir, 'config.json')))) continue;
        result.push({ ...parsed, hasManifest });
      } catch (err: unknown) {
        console.warn(`[ItemForge] 忽略无效快照 ${entry.name}: ${(err as Error).message}`);
      }
    }
    return result.sort((a, b) => b.createdAt.localeCompare(a.createdAt));
  }

  async readGameItemsRaw(itemsJsonPath: string, itemsIfDatPath?: string): Promise<RawGameItem[]> {
    if (itemsIfDatPath && (await existsSafe(itemsIfDatPath))) {
      try {
        const rawBytes = await fs.readFile(itemsIfDatPath);
        const rawText = decodeItemsIfDat(rawBytes);
        const parsed: unknown = JSON.parse(rawText);
        if (!Array.isArray(parsed) || parsed.some((item) => !item || typeof item !== 'object' || !Number.isSafeInteger(item.id))) {
          throw new InvalidOperationError('游戏 items.ifdat 必须是含有效 id 的道具数组');
        }
        const ids = parsed.map((item: RawGameItem) => item.id);
        if (new Set(ids).size !== ids.length) throw new InvalidOperationError('游戏 items.ifdat 存在重复道具 ID');
        return parsed as RawGameItem[];
      } catch (err: unknown) {
        throw new Error(`游戏目录 items.ifdat 解密或解析失败: ${(err as Error).message}`);
      }
    }
    try {
      const raw = await fs.readFile(itemsJsonPath, 'utf8');
      const parsed: unknown = JSON.parse(raw);
      if (!Array.isArray(parsed) || parsed.some((item) => !item || typeof item !== 'object' || !Number.isSafeInteger(item.id))) {
        throw new InvalidOperationError('游戏 items.json 必须是含有效 id 的道具数组');
      }
      const ids = parsed.map((item: RawGameItem) => item.id);
      if (new Set(ids).size !== ids.length) throw new InvalidOperationError('游戏 items.json 存在重复道具 ID');
      return parsed as RawGameItem[];
    } catch (err: unknown) {
      const code = (err as NodeJS.ErrnoException)?.code;
      if (code === 'ENOENT') return [];
      throw new Error(`游戏目录 items.json 解析失败: ${(err as Error).message}`);
    }
  }

  async getStatus(items: ItemDefinition[], config: ForgeConfig, lastSyncedAt: string | null): Promise<GameStatus> {
    const bundledDllBytes = await this.readBundledDllBytes();
    const bundledDllAvailable = bundledDllBytes !== null;
    const bundledDllSize = bundledDllBytes ? bundledDllBytes.byteLength : 0;
    const bundledPayloadAvailable = (await this.hasCompleteDiskPayload()) || (await this.hasCompleteInMemoryPayload());
    const backups = await this.listBackups();
    const enabledWorkspaceItems = items.filter((i) => i.enabled);

    if (!config.gamePath || !config.gamePath.trim()) {
      return {
        gamePath: '',
        gamePathValid: false,
        bepInExInstalled: false,
        pluginInstalled: false,
        pluginSize: 0,
        pluginVersionHint: '未配置路径',
        bundledDllAvailable,
        bundledDllSize,
        bundledPayloadAvailable,
        installManifestPresent: false,
        gameItemsCount: 0,
        gameEnabledCount: 0,
        workspaceTotalCount: items.length,
        workspaceEnabledCount: enabledWorkspaceItems.length,
        inSync: false,
        diff: { added: [], modified: [], removed: [], runtime: [], unchangedCount: 0 },
        synchronizationReady: false,
        backups,
        lastSyncedAt,
        degradedReason: '尚未设置 Pummel Party 游戏目录，请点击「自动识别游戏目录」或前往设置页填写。',
      };
    }

    const paths = resolveGamePluginPaths(config.gamePath);
    const [exeStat, bepStat, winhttpStat, dllStat, manifestPresent] = await Promise.all([
      statSafe(paths.exePath),
      statSafe(paths.bepInExCore),
      statSafe(paths.winhttpPath),
      statSafe(paths.dllPath),
      existsSafe(path.join(paths.normalized, '.itemforge-manifest.json')),
    ]);

    const versionHint = dllStat.exists ? await detectDllVersionHint(paths.dllPath) : '未安装';
    let gameItems: RawGameItem[] = [];
    let degradedReason: string | null = null;

    if (!exeStat.exists) {
      degradedReason = `未在指定目录找到 PummelParty.exe：${paths.normalized}`;
    } else if (!bepStat.exists) {
      degradedReason = bundledPayloadAvailable
        ? '游戏目录尚未安装 BepInEx 与 ItemForge 运行时，点击上方「一键完整安装 Mod」即可自动部署。'
        : '游戏目录尚未安装 BepInEx，请先运行 ItemForge-Pack/install.bat。';
    } else {
      try {
        gameItems = await this.readGameItemsRaw(paths.itemsJsonPath, paths.itemsIfDatPath);
        if (
          gameItems.length === 0 &&
          dllStat.exists &&
          (await this.isHardenedVaultPayload()) &&
          !(await existsSafe(paths.itemsIfDatPath)) &&
          !(await existsSafe(paths.itemsJsonPath))
        ) {
          gameItems = BUILTIN_ITEMS.map(toGameItemPayload);
        }
      } catch (err: unknown) {
        degradedReason = (err as Error).message;
      }
    }

    const activeGameItems = gameItems.filter((g) => g.enabled !== false && typeof g.id === 'number');
    const gameMap = new Map<number, RawGameItem>();
    for (const g of activeGameItems) {
      if (typeof g.id === 'number') gameMap.set(g.id, g);
    }

    const wsMap = new Map<number, ItemDefinition>();
    for (const w of enabledWorkspaceItems) wsMap.set(w.id, w);

    const added: GameStatus['diff']['added'] = [];
    const modified: GameStatus['diff']['modified'] = [];
    const removed: GameStatus['diff']['removed'] = [];
    const runtime: GameStatus['diff']['runtime'] = [];
    let unchangedCount = 0;

    for (const w of enabledWorkspaceItems) {
      const existing = gameMap.get(w.id);
      if (!existing) {
        added.push({ id: w.id, name: w.name, kind: w.kind, detail: '将新增注入' });
      } else {
        const changes: string[] = [];
        if ((existing.name ?? '') !== w.name) changes.push('名称');
        if ((existing.desc ?? '') !== w.desc) changes.push('描述');
        if ((existing.kind ?? '') !== w.kind) changes.push('效果');
        if ((existing.amount ?? 0) !== w.amount) changes.push('主数值');
        if ((existing.secondaryAmount ?? 0) !== w.secondaryAmount) changes.push('副数值');
        if ((existing.target ?? 'auto') !== w.target) changes.push('目标');
        if ((existing.modelTemplate ?? -1) !== w.modelTemplate) changes.push('3D模型');
        if (Boolean(existing.weaponSpaceItem) !== w.weaponSpaceItem) changes.push('掉落池');
        if ((existing.dropWeight ?? 1) !== w.dropWeight) changes.push('掉率权重');
        if ((existing.color ?? '').toLowerCase() !== w.color.toLowerCase()) changes.push('徽章色');
        if (normalizeComboForDiff(existing.comboEffects) !== normalizeComboForDiff(w.comboEffects)) changes.push('复合连招');
        if (changes.length > 0) {
          modified.push({ id: w.id, name: w.name, kind: w.kind, detail: `变更: ${changes.join(' / ')}` });
        } else {
          unchangedCount++;
        }
      }
    }

    for (const g of activeGameItems) {
      if (typeof g.id === 'number' && !wsMap.has(g.id)) {
        removed.push({
          id: g.id,
          name: g.name ?? `#${g.id}`,
          kind: g.kind ?? 'unknown',
          detail: '将从启用池移除',
        });
      }
    }

    if (!exeStat.exists) runtime.push({ id: -1, name: 'PummelParty.exe', kind: 'runtime', detail: `未在目录找到：${paths.exePath}` });
    if (!bepStat.exists) runtime.push({ id: -2, name: 'BepInEx/core/BepInEx.dll', kind: 'runtime', detail: 'BepInEx 核心缺失；插件无法加载。' });
    if (!winhttpStat.exists) runtime.push({ id: -3, name: 'winhttp.dll', kind: 'runtime', detail: 'Doorstop 启动代理缺失；BepInEx 无法从游戏启动。' });

    const bundledDllHash = bundledDllBytes ? sha256(bundledDllBytes) : null;
    const [installedDllHash, gameConfigRaw, gameIcons] = await Promise.all([
      hashSafe(paths.dllPath),
      fs.readFile(paths.configJsonPath, 'utf8').catch((err: unknown) => {
        if ((err as NodeJS.ErrnoException).code === 'ENOENT') return null;
        throw err;
      }),
      fs.readdir(paths.iconsDir).catch((err: unknown) => {
        if ((err as NodeJS.ErrnoException).code === 'ENOENT') return [];
        throw err;
      }),
    ]);

    if (!bundledDllAvailable) runtime.push({ id: -4, name: '内置 ItemForge.dll', kind: 'runtime', detail: '管理器内置 DLL 缺失。' });
    if (!dllStat.exists) runtime.push({ id: -5, name: 'ItemForge.dll', kind: 'runtime', detail: '游戏插件 DLL 未部署。' });
    else if (installedDllHash !== bundledDllHash) runtime.push({ id: -5, name: 'ItemForge.dll', kind: 'runtime', detail: '游戏 DLL 与管理器内置 DLL 的 SHA-256 不一致。' });

    const expectedConfig = GameConfigPayloadSchema.parse({
      author: config.author,
      communityText: config.communityText,
      creditSuffix: config.creditSuffix,
      banner: config.banner,
      sandboxEnabled: config.sandboxEnabled,
      landlordModeEnabled: config.landlordModeEnabled,
      roamingShopEnabled: config.roamingShopEnabled,
      sfxVolume: config.sfxVolume,
    });
    let configMatches = false;
    if (gameConfigRaw !== null) {
      try {
        const actualConfig = GameConfigPayloadSchema.parse(parseJsonObject(gameConfigRaw, '游戏 config.json'));
        configMatches = Object.entries(expectedConfig).every(([key, value]) => {
          const actual = actualConfig[key as keyof typeof actualConfig];
          if (typeof value === 'number' && typeof actual === 'number') {
            return Math.abs(value - actual) < 1e-4;
          }
          return actual === value;
        });
      } catch (error) {
        configMatches = false;
        runtime.push({ id: -7, name: 'config.json 解析', kind: 'runtime', detail: (error as Error).message });
      }
    }
    if (!configMatches) runtime.push({ id: -6, name: 'config.json', kind: 'runtime', detail: gameConfigRaw === null ? '游戏 config.json 尚未写入。' : '游戏 config.json 与工坊配置不一致。' });

    const workspaceIds = new Set(items.map((item) => item.id));
    const expectedIcons = new Map<string, { content: Buffer; custom: boolean }>();
    for (const item of enabledWorkspaceItems) {
      const iconName = `${item.id}.png`;
      const source = await this.resolveIcon(item.id);
      if (source) expectedIcons.set(iconName, source);
    }
    const gameIconSet = new Set(gameIcons.filter((file): file is string => /^\d+\.png$/i.test(file)));
    for (const [icon, source] of expectedIcons) {
      if (!gameIconSet.has(icon)) {
        runtime.push({ id: Number(icon.slice(0, -4)), name: icon, kind: 'runtime', detail: '源图标存在，但游戏目录缺少该 PNG。' });
      } else if (sha256(source.content) !== (await hashSafe(path.join(paths.iconsDir, icon)))) {
        runtime.push({ id: Number(icon.slice(0, -4)), name: icon, kind: 'runtime', detail: '游戏目录 PNG 与工作区源图标哈希不一致。' });
      }
    }
    let syncManifest: { icons: string[]; customIcons: string[] } = { icons: [], customIcons: [] };
    let manifestCorrupt = false;
    try {
      syncManifest = await this.readSyncManifest(paths.pluginDir);
    } catch (err: unknown) {
      manifestCorrupt = true;
      runtime.push({ id: -8, name: '图标归属清单损坏', kind: 'runtime', detail: `${(err as Error).message}；请点击「写入游戏」重建清单。` });
    }
    const managedNames = new Set([...syncManifest.icons, ...Array.from(workspaceIds, (id) => `${id}.png`)]);
    for (const icon of gameIconSet) {
      const id = Number(icon.slice(0, -4));
      if (managedNames.has(icon) && !expectedIcons.has(icon)) {
        runtime.push({ id, name: icon, kind: 'runtime', detail: '已禁用道具或恢复默认后的旧 PNG 仍留在游戏目录。' });
      }
    }
    const customNames = Array.from(expectedIcons).filter(([, source]) => source.custom).map(([name]) => name).sort();
    if (!manifestCorrupt && JSON.stringify(customNames) !== JSON.stringify([...syncManifest.customIcons].sort())) {
      runtime.push({ id: -8, name: '图标归属清单', kind: 'runtime', detail: '自定义 PNG 归属需同步，避免默认图着色覆盖自定义图片。' });
    }
    if (await existsSafe(path.join(paths.normalized, '.itemforge-transaction.json'))) {
      runtime.push({ id: -9, name: '未完成文件事务', kind: 'runtime', detail: '上次文件事务尚未完整恢复，恢复记录保留在游戏根目录。' });
    }
    if (enabledWorkspaceItems.length > MAX_CUSTOM_ENABLED_ITEMS) {
      runtime.push({
        id: -10,
        name: '游戏 64 槽位超限',
        kind: 'runtime',
        detail: `已启用 ${enabledWorkspaceItems.length} 件自定义道具，超过游戏上限 ${MAX_CUSTOM_ENABLED_ITEMS} 件（原版占 ${NATIVE_GAME_ITEMS} 槽，总上限 ${MAX_GAME_ITEM_SLOTS} 槽）；请关闭多余道具或切换精简预设后再同步。`,
      });
    }

    const synchronizationReady =
      exeStat.exists &&
      bepStat.exists &&
      winhttpStat.exists &&
      bundledDllAvailable &&
      dllStat.exists &&
      bundledDllHash !== null &&
      installedDllHash === bundledDllHash &&
      added.length === 0 &&
      modified.length === 0 &&
      removed.length === 0 &&
      runtime.length === 0 &&
      !degradedReason;

    return {
      gamePath: paths.normalized,
      gamePathValid: exeStat.exists,
      bepInExInstalled: bepStat.exists,
      pluginInstalled: dllStat.exists,
      pluginSize: dllStat.size,
      pluginVersionHint: versionHint,
      bundledDllAvailable,
      bundledDllSize,
      bundledPayloadAvailable,
      installManifestPresent: manifestPresent,
      gameItemsCount: gameItems.length,
      gameEnabledCount: activeGameItems.length,
      workspaceTotalCount: items.length,
      workspaceEnabledCount: enabledWorkspaceItems.length,
      inSync: synchronizationReady,
      diff: { added, modified, removed, runtime, unchangedCount },
      synchronizationReady,
      backups,
      lastSyncedAt,
      degradedReason: degradedReason ?? (runtime.length ? runtime.map((entry) => `${entry.name}：${entry.detail}`).join('；') : null),
    };
  }

  private async resolveIcon(id: number): Promise<{ content: Buffer; custom: boolean } | null> {
    let bundled = await readOptionalFile(path.join(this.bundledIconsDir, `${id}.png`));
    if (!bundled) {
      const memEntries = await this.getInMemoryPkgEntries();
      bundled = memEntries?.get(`ItemForge/icons/${id}.png`) ?? null;
    }
    const local = await readOptionalFile(this.storage.getIconPath(id));
    if (local) return { content: local, custom: bundled === null || !local.equals(bundled) };
    return bundled ? { content: bundled, custom: false } : null;
  }

  private async readSyncManifest(pluginDir: string): Promise<{ icons: string[]; customIcons: string[] }> {
    const raw = await readOptionalFile(path.join(pluginDir, '.itemforge-sync-manifest.json'));
    if (!raw) return { icons: [], customIcons: [] };
    const parsed = parseJsonObject(raw.toString('utf8'), '图标归属清单');
    const validate = (value: unknown): string[] => {
      if (!Array.isArray(value) || value.some((name) => typeof name !== 'string' || !/^\d+\.png$/.test(name))) {
        throw new InvalidOperationError('图标归属清单格式损坏');
      }
      return value;
    };
    return { icons: validate(parsed.icons), customIcons: parsed.customIcons === undefined ? [] : validate(parsed.customIcons) };
  }

  async createBackupSnapshot(gamePath: string, reason: string, managedItemIds: Iterable<number> = []): Promise<BackupEntry | null> {
    const paths = resolveGamePluginPaths(gamePath);
    for (const target of [paths.pluginDir, paths.iconsDir, paths.itemsJsonPath, paths.itemsIfDatPath, paths.configJsonPath, paths.dllPath]) await assertManagedPath(paths.normalized, target);
    const managedFiles = [
      { key: 'items.json', file: paths.itemsJsonPath },
      { key: 'items.ifdat', file: paths.itemsIfDatPath },
      { key: 'config.json', file: paths.configJsonPath },
      { key: 'ItemForge.dll', file: paths.dllPath },
      { key: '.itemforge-sync-manifest.json', file: path.join(paths.pluginDir, '.itemforge-sync-manifest.json') },
    ];
    const states: Array<{ key: string; file: string; existed: boolean; sha256: string | null; size: number }> = [];
    for (const managed of managedFiles) {
      const stat = await statSafe(managed.file);
      states.push({ key: managed.key, file: managed.file, existed: stat.exists, sha256: stat.exists ? await hashSafe(managed.file) : null, size: stat.size });
    }
    const iconEntries = await fs.readdir(paths.iconsDir).catch((err: unknown) => {
      if ((err as NodeJS.ErrnoException).code === 'ENOENT') return [];
      throw err;
    });
    const managedIconNames = new Set(iconEntries.filter((name) => /^\d+\.png$/i.test(name)));
    for (const id of managedItemIds) managedIconNames.add(`${id}.png`);
    for (const name of managedIconNames) {
      const file = path.join(paths.iconsDir, name);
      const stat = await statSafe(file);
      states.push({ key: `icons/${name}`, file, existed: stat.exists, sha256: stat.exists ? await hashSafe(file) : null, size: stat.size });
    }
    const now = new Date();
    const id = `bak_${now.toISOString().replace(/[:.]/g, '-')}_${Math.random().toString(36).slice(2, 8)}`;
    const targetDir = path.join(this.storage.backupsDir, id);
    await fs.mkdir(targetDir, { recursive: true });

    let itemsCount = 0;
    for (const state of states) {
      if (!state.existed) continue;
      const backupFile = path.join(targetDir, ...state.key.split('/'));
      await fs.mkdir(path.dirname(backupFile), { recursive: true });
      await fs.copyFile(state.file, backupFile);
      const actualHash = await hashSafe(backupFile);
      if (actualHash !== state.sha256) throw new Error(`快照 SHA-256 校验失败：${state.key}`);
      if (state.key === 'items.ifdat') {
        try {
          const parsed: unknown = JSON.parse(decodeItemsIfDat(await fs.readFile(backupFile)));
          if (Array.isArray(parsed)) itemsCount = parsed.length;
        } catch (err: unknown) {
          console.warn(`[ItemForge] 快照前 items.ifdat 解析异常，已保留原文件字节继续: ${(err as Error).message}`);
        }
      } else if (state.key === 'items.json' && itemsCount === 0) {
        try {
          const parsed: unknown = JSON.parse(await fs.readFile(backupFile, 'utf8'));
          if (Array.isArray(parsed)) itemsCount = parsed.length;
        } catch (err: unknown) {
          // P1-12: 原文件已逐字节校验落盘，损坏的旧 items.json 不应阻断用户通过重新同步修复游戏目录
          console.warn(`[ItemForge] 快照前 items.json 解析异常，已保留原文件字节继续: ${(err as Error).message}`);
          itemsCount = 0;
        }
      }
    }

    const meta: BackupEntry = {
      id,
      createdAt: now.toISOString(),
      reason,
      itemsCount,
      hasConfig: states.some((state) => state.key === 'config.json' && state.existed),
      hasManifest: true,
    };
    await this.storage.atomicWriteFile(path.join(targetDir, 'manifest.json'), JSON.stringify(states.map(({ key, existed, sha256, size }) => ({ key, existed, sha256, size })), null, 2));
    await this.storage.atomicWriteFile(path.join(targetDir, 'meta.json'), JSON.stringify(meta, null, 2));
    return meta;
  }

  async syncToGame(items: ItemDefinition[], config: ForgeConfig): Promise<SyncReceipt> {
    if (!config.gamePath.trim()) throw new InvalidOperationError('游戏目录未配置，无法同步');
    if (!(await existsSafe(resolveGamePluginPaths(config.gamePath).exePath))) throw new InvalidOperationError('目标目录缺少 PummelParty.exe，拒绝写入');
    return withDirectoryLock(resolveGamePluginPaths(config.gamePath).normalized, '.itemforge-operation.lock', () => this.syncUnlocked(items, config));
  }

  private async syncUnlocked(items: ItemDefinition[], config: ForgeConfig): Promise<SyncReceipt> {
    if (!config.gamePath.trim()) {
      throw new InvalidOperationError('游戏目录未配置，无法同步');
    }
    const paths = resolveGamePluginPaths(config.gamePath);
    const exeStat = await statSafe(paths.exePath);
    if (!exeStat.exists) {
      throw new InvalidOperationError(`目标目录缺少 PummelParty.exe，拒绝写入：${paths.normalized}`);
    }
    await assertDirectoryWritable(paths.normalized);

    for (const target of [paths.pluginDir, paths.iconsDir, paths.itemsJsonPath, paths.itemsIfDatPath, paths.configJsonPath, paths.dllPath]) await assertManagedPath(paths.normalized, target);
    await fs.mkdir(paths.pluginDir, { recursive: true });
    await fs.mkdir(paths.iconsDir, { recursive: true });

    const enabledItems = items.filter((i) => i.enabled);
    if (enabledItems.length > MAX_CUSTOM_ENABLED_ITEMS) {
      throw new InvalidOperationError(
        `当前已启用 ${enabledItems.length} 件自定义道具，超过游戏 ${MAX_GAME_ITEM_SLOTS} 槽位硬上限（原版占 ${NATIVE_GAME_ITEMS} 槽，自定义最多启用 ${MAX_CUSTOM_ENABLED_ITEMS} 件）；请关闭多余道具或切换精简预设后再同步。`
      );
    }
    const gamePayloads = enabledItems.map(toGameItemPayload);
    const itemsSerialized = JSON.stringify(gamePayloads, null, 2);
    const hardened = await this.isHardenedVaultPayload();

    const gameConfig = GameConfigPayloadSchema.parse({
      author: config.author,
      communityText: config.communityText,
      creditSuffix: config.creditSuffix,
      banner: config.banner,
      sandboxEnabled: config.sandboxEnabled,
      landlordModeEnabled: config.landlordModeEnabled,
      roamingShopEnabled: config.roamingShopEnabled,
      sfxVolume: config.sfxVolume,
    });
    const configSerialized = JSON.stringify(gameConfig, null, 2);

    const changes: FileChange[] = hardened
      ? [
          { target: paths.itemsIfDatPath, content: encodeItemsIfDat(itemsSerialized) },
          { target: paths.configJsonPath, content: configSerialized },
          ...((await existsSafe(paths.itemsJsonPath)) ? [{ target: paths.itemsJsonPath, content: null as Buffer | string | null }] : []),
        ]
      : [
          { target: paths.itemsJsonPath, content: itemsSerialized },
          { target: paths.configJsonPath, content: configSerialized },
        ];
    const expectedIcons = new Map<string, { content: Buffer; custom: boolean }>();
    for (const item of enabledItems) {
      const source = await this.resolveIcon(item.id);
      if (source) {
        const name = `${item.id}.png`;
        expectedIcons.set(name, source);
        changes.push({ target: path.join(paths.iconsDir, name), content: source.content });
      }
    }
    let previousManifest: { icons: string[]; customIcons: string[] } = { icons: [], customIcons: [] };
    try {
      previousManifest = await this.readSyncManifest(paths.pluginDir);
    } catch (err: unknown) {
      console.warn(`[ItemForge] 忽略损坏的旧图标清单并重建: ${(err as Error).message}`);
    }
    const deployedIcons = await fs.readdir(paths.iconsDir);
    const ownedIcons = new Set([...previousManifest.icons, ...items.map((item) => `${item.id}.png`)]);
    for (const entry of deployedIcons) {
      if (ownedIcons.has(entry) && !expectedIcons.has(entry)) changes.push({ target: path.join(paths.iconsDir, entry), content: null });
    }

    const syncManifestPath = path.join(paths.pluginDir, '.itemforge-sync-manifest.json');
    const managedIconManifest = JSON.stringify({
      format: 1,
      updatedAt: new Date().toISOString(),
      icons: Array.from(expectedIcons.keys()).sort(),
      customIcons: Array.from(expectedIcons).filter(([, source]) => source.custom).map(([name]) => name).sort(),
    }, null, 2);
    changes.push({ target: syncManifestPath, content: managedIconManifest });
    let backupId: string | null = null;
    if (config.autoBackup) {
      const snapshotIds = new Set([...items.map((item) => item.id), ...Array.from(ownedIcons, (name) => Number(name.slice(0, -4)))]);
      backupId = (await this.createBackupSnapshot(config.gamePath, '同步前自动备份', snapshotIds))?.id ?? null;
    }
    await commitFileChanges(this.storage, paths.normalized, changes, '.itemforge-transaction.json');
    const status = await this.getStatus(items, config, null);
    return {
      ok: true,
      syncedAt: new Date().toISOString(),
      itemsPath: hardened ? paths.itemsIfDatPath : paths.itemsJsonPath,
      configPath: paths.configJsonPath,
      enabledCount: enabledItems.length,
      iconsCopied: expectedIcons.size,
      backupId,
      bytesWritten: changes.reduce((total, change) => total + (change.content === null ? 0 : Buffer.byteLength(change.content)), 0),
      readyForGameLaunch: status.synchronizationReady,
      runtimeLoaded: false,
      degradedReasons: status.degradedReason ? [status.degradedReason] : [],
    };
  }

  async deployBundledDll(config: ForgeConfig): Promise<{ ok: boolean; targetPath: string; size: number; backedUp: boolean }> {
    if (!config.gamePath.trim()) throw new InvalidOperationError('游戏目录未配置');
    return withDirectoryLock(resolveGamePluginPaths(config.gamePath).normalized, '.itemforge-operation.lock', () => this.deployUnlocked(config));
  }

  private async deployUnlocked(config: ForgeConfig): Promise<{ ok: boolean; targetPath: string; size: number; backedUp: boolean }> {
    const paths = resolveGamePluginPaths(config.gamePath);
    for (const target of [paths.pluginDir, paths.dllPath, paths.iconsDir]) await assertManagedPath(paths.normalized, target);
    const exeStat = await statSafe(paths.exePath);
    if (!exeStat.exists) {
      throw new InvalidOperationError(`目标目录缺少 PummelParty.exe：${paths.normalized}`);
    }
    await assertDirectoryWritable(paths.normalized);
    if (await isPummelPartyRunningInDir(paths.normalized)) {
      throw new OperationConflictError('检测到 Pummel Party 正在运行，请先退出游戏后再部署插件 DLL。');
    }
    if (!(await existsSafe(paths.bepInExCore))) {
      throw new InvalidOperationError('目标目录缺少 BepInEx/core/BepInEx.dll，拒绝部署插件；请先安装完整 ItemForge 包。');
    }
    if (!(await existsSafe(paths.winhttpPath))) {
      throw new InvalidOperationError('目标目录缺少 Doorstop winhttp.dll，拒绝部署插件；请先安装完整 ItemForge 包。');
    }
    const dllBuf = await this.readBundledDllBytes();
    if (!dllBuf) {
      throw new MissingResourceError(`未找到编译好的插件文件：${this.bundledDllPath}`);
    }

    await fs.mkdir(paths.pluginDir, { recursive: true });
    const backup = await this.createBackupSnapshot(config.gamePath, '部署插件前自动备份');
    const changes: FileChange[] = [{ target: paths.dllPath, content: dllBuf }];
    // P0-07: 同步更新 .itemforge-manifest.json 内 ItemForge.dll 的哈希记录，保证后续卸载/升级不报 409
    const prevManifest = await this.readInstallManifest(paths.normalized);
    if (prevManifest) {
      const updates = new Map<string, { sha256: string; length: number }>();
      updates.set('bepinex\\plugins\\itemforge\\itemforge.dll', {
        sha256: sha256(dllBuf),
        length: dllBuf.byteLength,
      });
      changes.push({
        target: path.join(paths.normalized, '.itemforge-manifest.json'),
        content: JSON.stringify(this.patchInstallManifestEntries(prevManifest, updates), null, 2),
      });
    }
    await commitFileChanges(this.storage, paths.normalized, changes, '.itemforge-transaction.json');
    return { ok: true, targetPath: paths.dllPath, size: dllBuf.byteLength, backedUp: backup !== null };
  }

  private assertOwnedInstallRelPath(relPath: string): string {
    if (typeof relPath !== 'string' || !relPath.trim()) {
      throw new InvalidOperationError('归属清单包含空路径条目');
    }
    const normalized = relPath.replace(/\//g, '\\');
    if (
      normalized.startsWith('\\') ||
      /^[a-zA-Z]:/.test(normalized) ||
      normalized.split('\\').some((seg) => seg === '' || seg === '.' || seg === '..')
    ) {
      throw new InvalidOperationError(`安全护栏：归属清单包含非法路径或目录穿越（${relPath}）`);
    }
    const lower = normalized.toLowerCase();
    const ownedExact = new Set(['winhttp.dll', 'doorstop_config.ini', '.doorstop_version', 'changelog.txt']);
    const ownedPrefix = [
      'bepinex\\core\\',
      'bepinex\\config\\',
      'bepinex\\plugins\\itemforge\\',
      'pummelparty_data\\streamingassets\\workshoptemplates\\',
    ];
    const allowed = ownedExact.has(lower) || ownedPrefix.some((prefix) => lower.startsWith(prefix));
    if (!allowed) {
      throw new InvalidOperationError(`安全护栏：归属清单包含越权非受管路径（${relPath}），已拒绝操作`);
    }
    return normalized;
  }

  private assertValidRestorePath(restorePath: string): string {
    if (typeof restorePath !== 'string') {
      throw new InvalidOperationError('归属清单 restorePath 字段类型无效');
    }
    const normalized = restorePath.replace(/\//g, '\\');
    if (!/^\.itemforge-restore\\[a-fA-F0-9]{64}$/.test(normalized)) {
      throw new InvalidOperationError(`安全护栏：归属清单包含非法 restorePath（${restorePath}）`);
    }
    return normalized;
  }

  private patchInstallManifestEntries(
    manifest: InstallManifest,
    updates: Map<string, { sha256: string; length: number }>
  ): InstallManifest {
    const nextFiles: InstallManifestEntry[] = manifest.files.map((entry) => {
      const hit = updates.get(entry.path.replace(/\//g, '\\').toLowerCase());
      if (!hit) return entry;
      return { ...entry, sha256: hit.sha256, length: hit.length };
    });
    const existingKeys = new Set(nextFiles.map((e) => e.path.replace(/\//g, '\\').toLowerCase()));
    for (const [lowerKey, meta] of updates.entries()) {
      if (existingKeys.has(lowerKey)) continue;
      const canonical = lowerKey
        .replace(/^bepinex\\plugins\\itemforge\\/, 'BepInEx\\plugins\\ItemForge\\');
      nextFiles.push({
        path: canonical,
        sha256: meta.sha256,
        length: meta.length,
        previousSha256: null,
        restorePath: null,
      });
    }
    return { ...manifest, installedAt: new Date().toISOString(), files: nextFiles };
  }

  private async readInstallManifest(root: string): Promise<InstallManifest | null> {
    const manifestPath = path.join(root, '.itemforge-manifest.json');
    const raw = await readOptionalFile(manifestPath);
    if (!raw) return null;
    const parsed = parseJsonObject(raw.toString('utf8'), '.itemforge-manifest.json') as Partial<InstallManifest>;
    if (parsed.package !== 'ItemForge' || parsed.format !== 1 || !Array.isArray(parsed.files)) {
      throw new InvalidOperationError(`无法识别的 .itemforge-manifest.json：${manifestPath}`);
    }
    // P0-06: 强校验每条 manifest 路径归属与 restorePath 隔离，彻底阻断恶意清单删除 PummelParty.exe 或越权读取宿主机文件
    const validatedFiles: InstallManifestEntry[] = [];
    for (const entry of parsed.files) {
      if (!entry || typeof entry !== 'object') {
        throw new InvalidOperationError(`归属清单包含损坏条目：${manifestPath}`);
      }
      const safePath = this.assertOwnedInstallRelPath(entry.path);
      const safeRestore = entry.restorePath ? this.assertValidRestorePath(entry.restorePath) : null;
      validatedFiles.push({
        ...entry,
        path: safePath,
        restorePath: safeRestore,
      });
    }
    return { ...(parsed as InstallManifest), files: validatedFiles };
  }

  private async readBundledPayloadEntries(): Promise<Array<{ relTarget: string; bytes: Buffer; hash: string }>> {
    const out: Array<{ relTarget: string; bytes: Buffer; hash: string }> = [];
    const validateAndPush = (relWin: string, bytes: Buffer) => {
      if (bytes.length === 0) throw new InvalidOperationError(`内置载荷存在空文件：${relWin}`);
      if (relWin.toLowerCase().endsWith('.dll') && (bytes.length < 64 || bytes[0] !== 0x4d || bytes[1] !== 0x5a)) {
        throw new InvalidOperationError(`内置载荷 PE 文件头无效：${relWin}`);
      }
      if (relWin.startsWith('ItemForge\\icons\\') && relWin.toLowerCase().endsWith('.png')) {
        const png = PNG.sync.read(bytes);
        if (png.width !== 128 || png.height !== 128) {
          throw new InvalidOperationError(`内置载荷图标尺寸非 128x128：${relWin}`);
        }
      }
      let relTarget: string;
      if (relWin.startsWith('ItemForge\\')) relTarget = 'BepInEx\\plugins\\ItemForge\\' + relWin.slice('ItemForge\\'.length);
      else if (relWin.startsWith('WorkshopTemplates\\')) relTarget = 'PummelParty_Data\\StreamingAssets\\WorkshopTemplates\\' + relWin.slice('WorkshopTemplates\\'.length);
      else relTarget = relWin;
      out.push({ relTarget, bytes, hash: sha256(bytes) });
    };

    if (await this.hasCompleteDiskPayload()) {
      const allFiles = (await listFilesRecursive(this.bundledPayloadDir)).sort();
      for (const full of allFiles) {
        const rel = path.relative(this.bundledPayloadDir, full).replace(/\//g, '\\');
        validateAndPush(rel, await fs.readFile(full));
      }
      return out;
    }

    const memEntries = await this.getInMemoryPkgEntries();
    if (
      memEntries &&
      memEntries.has('winhttp.dll') &&
      memEntries.has('BepInEx/core/BepInEx.dll') &&
      memEntries.has('ItemForge/ItemForge.dll')
    ) {
      const sortedKeys = Array.from(memEntries.keys()).sort();
      for (const relPosix of sortedKeys) {
        const bytes = memEntries.get(relPosix)!;
        validateAndPush(relPosix.replace(/\//g, '\\'), bytes);
      }
      return out;
    }

    throw new MissingResourceError(
      `缺少内置完整安装包载荷（已检查目录 ${this.bundledPayloadDir}${this.bundledPayloadPkgPath ? ` 与加密包 ${this.bundledPayloadPkgPath}` : ''}）；若曾被杀毒软件拦截，请将安装目录加入白名单后重新安装。`
    );
  }

  /** 一键完整安装 BepInEx + Doorstop + ItemForge 完整载荷，并自动同步当前工作区道具与设置（一步到位直接就绪） */
  async installFullMod(
    config: ForgeConfig,
    options?: { force?: boolean; syncItems?: ItemDefinition[] }
  ): Promise<{ ok: boolean; installedFiles: number; targetRoot: string; autoSynced: boolean }> {
    if (!config.gamePath.trim()) throw new InvalidOperationError('游戏目录未配置，无法安装');
    const paths = resolveGamePluginPaths(config.gamePath);
    if (!(await existsSafe(paths.exePath))) {
      throw new InvalidOperationError(`目标目录缺少 PummelParty.exe，拒绝安装：${paths.normalized}`);
    }
    await assertDirectoryWritable(paths.normalized);
    if (await isPummelPartyRunningInDir(paths.normalized)) {
      throw new OperationConflictError('检测到 Pummel Party 正在运行，请先退出游戏后再安装。');
    }
    return withDirectoryLock(paths.normalized, '.itemforge-operation.lock', async () => {
      const payloadEntries = await this.readBundledPayloadEntries();
      const prevManifest = await this.readInstallManifest(paths.normalized);
      const prevMap = new Map<string, InstallManifestEntry>();
      if (prevManifest) {
        for (const entry of prevManifest.files) {
          prevMap.set(entry.path.toLowerCase(), entry);
          if (!options?.force) {
            const abs = path.join(paths.normalized, entry.path);
            const curHash = await hashSafe(abs);
            if (curHash !== null && curHash !== entry.sha256) {
              throw new OperationConflictError(`已安装文件被修改（${entry.path}）；请使用强制覆盖升级选项继续。`);
            }
          }
        }
      }

      const changes: FileChange[] = [];
      const manifestFiles: InstallManifestEntry[] = [];
      const newRelSet = new Set<string>();
      const restoreBackupSet = new Set<string>();

      for (const entry of payloadEntries) {
        newRelSet.add(entry.relTarget.toLowerCase());
        const targetAbs = path.join(paths.normalized, entry.relTarget);
        await assertManagedPath(paths.normalized, targetAbs);
        const prev = prevMap.get(entry.relTarget.toLowerCase());
        let previousSha256: string | null = prev?.previousSha256 ?? null;
        let restorePath: string | null = prev?.restorePath ?? null;
        if (!prev) {
          const existingBytes = await readOptionalFile(targetAbs);
          if (existingBytes) {
            previousSha256 = sha256(existingBytes);
            restorePath = `.itemforge-restore\\${previousSha256}`;
            const backupAbs = path.join(paths.pluginDir, restorePath);
            if (!restoreBackupSet.has(restorePath)) {
              restoreBackupSet.add(restorePath);
              changes.push({ target: backupAbs, content: existingBytes });
            }
          }
        }
        changes.push({ target: targetAbs, content: entry.bytes });
        manifestFiles.push({
          path: entry.relTarget,
          sha256: entry.hash,
          length: entry.bytes.length,
          previousSha256,
          restorePath,
        });
      }

      if (prevManifest) {
        for (const old of prevManifest.files) {
          if (newRelSet.has(old.path.toLowerCase())) continue;
          const oldAbs = path.join(paths.normalized, old.path);
          if (old.previousSha256 && old.restorePath) {
            const backupBytes = await readOptionalFile(path.join(paths.pluginDir, old.restorePath));
            if (backupBytes) changes.push({ target: oldAbs, content: backupBytes });
          } else {
            changes.push({ target: oldAbs, content: null });
          }
        }
      }

      // 一步到位闭环：在安装底座的同时直接同步当前工作区的道具载荷、当前设置与自定义图标，装完即 inSync=true
      let autoSynced = false;
      const syncItems = options?.syncItems;
      if (syncItems && syncItems.length > 0) {
        const enabledItems = syncItems.filter((i) => i.enabled);
        if (enabledItems.length <= MAX_CUSTOM_ENABLED_ITEMS) {
          const hardened = await this.isHardenedVaultPayload();
          const itemsSerialized = JSON.stringify(enabledItems.map(toGameItemPayload), null, 2);
          const gameConfig = GameConfigPayloadSchema.parse({
            author: config.author,
            communityText: config.communityText,
            creditSuffix: config.creditSuffix,
            banner: config.banner,
            sandboxEnabled: config.sandboxEnabled,
            landlordModeEnabled: config.landlordModeEnabled,
            roamingShopEnabled: config.roamingShopEnabled,
            sfxVolume: config.sfxVolume,
          });
          const configBuf = Buffer.from(JSON.stringify(gameConfig, null, 2), 'utf8');
          const upsertManagedFile = (targetAbs: string, relTarget: string, contentBuf: Buffer) => {
            const idx = changes.findIndex((c) => c.target.toLowerCase() === targetAbs.toLowerCase());
            if (idx >= 0) changes[idx] = { target: targetAbs, content: contentBuf };
            else changes.push({ target: targetAbs, content: contentBuf });
            const mIdx = manifestFiles.findIndex((f) => f.path.toLowerCase() === relTarget.toLowerCase());
            if (mIdx >= 0) {
              manifestFiles[mIdx] = {
                ...manifestFiles[mIdx],
                sha256: sha256(contentBuf),
                length: contentBuf.byteLength,
              };
            }
          };

          upsertManagedFile(paths.configJsonPath, 'BepInEx\\plugins\\ItemForge\\config.json', configBuf);
          if (hardened) {
            const ifdatBuf = encodeItemsIfDat(itemsSerialized);
            changes.push({ target: paths.itemsIfDatPath, content: ifdatBuf });
            if (await existsSafe(paths.itemsJsonPath)) {
              changes.push({ target: paths.itemsJsonPath, content: null });
            }
          } else {
            const itemsBuf = Buffer.from(itemsSerialized, 'utf8');
            upsertManagedFile(paths.itemsJsonPath, 'BepInEx\\plugins\\ItemForge\\items.json', itemsBuf);
          }

          const syncedIcons: string[] = [];
          const customIcons: string[] = [];
          for (const item of enabledItems) {
            const source = await this.resolveIcon(item.id);
            if (source) {
              const name = `${item.id}.png`;
              syncedIcons.push(name);
              if (source.custom) customIcons.push(name);
              upsertManagedFile(
                path.join(paths.iconsDir, name),
                `BepInEx\\plugins\\ItemForge\\icons\\${name}`,
                source.content
              );
            }
          }
          changes.push({
            target: path.join(paths.pluginDir, '.itemforge-sync-manifest.json'),
            content: JSON.stringify(
              {
                format: 1,
                updatedAt: new Date().toISOString(),
                icons: syncedIcons.sort(),
                customIcons: customIcons.sort(),
              },
              null,
              2
            ),
          });
          autoSynced = true;
        }
      }

      const newManifest: InstallManifest = {
        format: 1,
        package: 'ItemForge',
        installedAt: new Date().toISOString(),
        files: manifestFiles,
      };
      changes.push({
        target: path.join(paths.normalized, '.itemforge-manifest.json'),
        content: JSON.stringify(newManifest, null, 2),
      });

      await commitFileChanges(this.storage, paths.normalized, changes, '.itemforge-transaction.json');

      // 落盘后即刻复核 3 个核心文件是否仍在磁盘，若 Windows 安全中心/杀毒软件在写入瞬间静默隔离了 winhttp.dll，第一时间给明确排障指引
      const missingAfterWrite: string[] = [];
      if (!(await existsSafe(paths.winhttpPath))) missingAfterWrite.push('winhttp.dll');
      if (!(await existsSafe(paths.bepInExCore))) missingAfterWrite.push('BepInEx\\core\\BepInEx.dll');
      if (!(await existsSafe(paths.dllPath))) missingAfterWrite.push('BepInEx\\plugins\\ItemForge\\ItemForge.dll');
      if (missingAfterWrite.length > 0) {
        throw new InvalidOperationError(
          `写入后检测到 ${missingAfterWrite.join('、')} 被系统实时拦截或删除（通常是 Windows 安全中心 / 杀毒软件误杀 Doorstop 代理 DLL）。请打开「Windows 安全中心 → 病毒和威胁防护 → 保护历史记录」还原文件，并将游戏目录（${paths.normalized}）加入排除项后重试一键安装。`
        );
      }

      return { ok: true, installedFiles: payloadEntries.length, targetRoot: paths.normalized, autoSynced };
    });
  }

  /** 安全卸载 ItemForge（遵循 .itemforge-manifest.json 归属，保留其他插件与用户存档） */
  async uninstallFullMod(config: ForgeConfig, options?: { force?: boolean }): Promise<{ ok: boolean; removed: number; restored: number; retained: number }> {
    if (!config.gamePath.trim()) throw new InvalidOperationError('游戏目录未配置，无法卸载');
    const paths = resolveGamePluginPaths(config.gamePath);
    if (!(await existsSafe(paths.exePath))) {
      throw new InvalidOperationError(`目标目录缺少 PummelParty.exe：${paths.normalized}`);
    }
    await assertDirectoryWritable(paths.normalized);
    if (await isPummelPartyRunningInDir(paths.normalized)) {
      throw new OperationConflictError('检测到 Pummel Party 正在运行，请先退出游戏后再卸载。');
    }
    return withDirectoryLock(paths.normalized, '.itemforge-operation.lock', async () => {
      const manifest = await this.readInstallManifest(paths.normalized);
      if (!manifest) {
        throw new InvalidOperationError('未找到 .itemforge-manifest.json 归属清单，拒绝盲删共享 BepInEx 目录。');
      }
      if (!options?.force) {
        const modified: string[] = [];
        for (const entry of manifest.files) {
          const curHash = await hashSafe(path.join(paths.normalized, entry.path));
          if (curHash !== null && curHash !== entry.sha256) modified.push(entry.path);
        }
        if (modified.length > 0) {
          throw new OperationConflictError(`检测到已修改文件（${modified.slice(0, 3).join(', ')} 等 ${modified.length} 项），请开启强制卸载后重试。`);
        }
      }

      const pluginsRoot = path.join(paths.normalized, 'BepInEx', 'plugins');
      const ownPrefix = (paths.pluginDir + path.sep).toLowerCase();
      let hasForeignPlugins = false;
      if (await existsSafe(pluginsRoot)) {
        const allPluginFiles = await listFilesRecursive(pluginsRoot);
        hasForeignPlugins = allPluginFiles.some(
          (f) => f.toLowerCase().endsWith('.dll') && !f.toLowerCase().startsWith(ownPrefix)
        );
      }

      const changes: FileChange[] = [];
      let removed = 0;
      let restored = 0;
      let retained = 0;
      const backupPaths = new Set<string>();

      for (const entry of manifest.files) {
        const abs = path.join(paths.normalized, entry.path);
        const sharedRuntime =
          /^BepInEx\\core\\/i.test(entry.path) ||
          ['winhttp.dll', 'doorstop_config.ini', '.doorstop_version'].includes(entry.path.toLowerCase());
        if (entry.previousSha256 && entry.restorePath) {
          const backupAbs = path.join(paths.pluginDir, entry.restorePath);
          const origBytes = await readOptionalFile(backupAbs);
          if (!origBytes || sha256(origBytes) !== entry.previousSha256) {
            throw new InvalidOperationError(`原文件备份缺失或校验失败：${entry.path}`);
          }
          changes.push({ target: abs, content: origBytes });
          backupPaths.add(backupAbs);
          restored++;
        } else if (sharedRuntime && hasForeignPlugins) {
          retained++;
        } else {
          changes.push({ target: abs, content: null });
          removed++;
        }
      }
      for (const bp of backupPaths) changes.push({ target: bp, content: null });
      // P1-07: 一并清理 ItemForge 运行期伴生存档、加密道具数据与同步清单，避免卸载后残留孤儿文件
      const runtimeLeftovers = [
        path.join(paths.pluginDir, 'turn-saves.json'),
        path.join(paths.pluginDir, 'diagnostics.log'),
        path.join(paths.pluginDir, '.itemforge-sync-manifest.json'),
        paths.itemsIfDatPath,
      ];
      const scheduledTargets = new Set(changes.map((c) => c.target.toLowerCase()));
      for (const leftover of runtimeLeftovers) {
        if (!scheduledTargets.has(leftover.toLowerCase()) && (await existsSafe(leftover))) {
          changes.push({ target: leftover, content: null });
        }
      }
      changes.push({ target: path.join(paths.normalized, '.itemforge-manifest.json'), content: null });

      await commitFileChanges(this.storage, paths.normalized, changes, '.itemforge-transaction.json');
      return { ok: true, removed, restored, retained };
    });
  }

  private async readBackupChanges(backupDir: string, gamePath: string | null): Promise<FileChange[]> {
    const manifestPath = path.join(backupDir, 'manifest.json');
    const manifestRaw = await readOptionalFile(manifestPath);
    let entries: Array<{ key: string; existed: boolean; sha256: string | null; size: number }>;
    if (manifestRaw) {
      const parsed: unknown = JSON.parse(manifestRaw.toString('utf8'));
      if (!Array.isArray(parsed) || !parsed.length) throw new InvalidOperationError('备份清单为空或损坏');
      entries = parsed;
    } else {
      entries = [];
      for (const key of ['items.json', 'config.json']) {
        const content = await readOptionalFile(path.join(backupDir, key));
        if (content) entries.push({ key, existed: true, sha256: sha256(content), size: content.length });
      }
    }
    if (!entries.length) throw new MissingResourceError('快照不存在或缺少可恢复文件');
    const seen = new Set<string>();
    const changes: FileChange[] = [];
    for (const entry of entries) {
      if (!entry || typeof entry.key !== 'string' || !/^(items\.json|items\.ifdat|config\.json|ItemForge\.dll|\.itemforge-sync-manifest\.json|icons\/\d+\.png)$/.test(entry.key) || typeof entry.existed !== 'boolean' || !Number.isSafeInteger(entry.size) || entry.size < 0 || seen.has(entry.key)) {
        throw new InvalidOperationError('备份清单含非法或重复受管路径');
      }
      seen.add(entry.key);
      const content = entry.existed ? await readOptionalFile(path.join(backupDir, ...entry.key.split('/'))) : null;
      if (entry.existed && (!content || entry.size !== content.length || entry.sha256 !== sha256(content))) {
        throw new InvalidOperationError('快照内容缺失或 SHA-256 校验失败：' + entry.key);
      }
      if (!entry.existed && (entry.sha256 !== null || entry.size !== 0)) throw new InvalidOperationError('不存在文件的快照字段不一致');
      const pluginDir = gamePath ? resolveGamePluginPaths(gamePath).pluginDir : backupDir;
      changes.push({ target: path.join(pluginDir, ...entry.key.split('/')), content });
    }
    return changes;
  }

  async rollbackBackup(config: ForgeConfig, backupId: string): Promise<{ ok: boolean; restoredItems: boolean; restoredConfig: boolean; restoredDll: boolean }> {
    if (!/^bak_[A-Za-z0-9_-]+$/.test(backupId)) throw new InvalidOperationError('非法的备份 ID');
    if (!config.gamePath.trim()) throw new InvalidOperationError('游戏目录未配置');
    const paths = resolveGamePluginPaths(config.gamePath);
    if (!(await existsSafe(paths.exePath))) throw new InvalidOperationError('目标目录缺少 PummelParty.exe');
    // P1-11: 回滚快照同样校验写权限与游戏运行态，禁止热覆盖正在被锁定的 ItemForge.dll
    await assertDirectoryWritable(paths.normalized);
    if (await isPummelPartyRunningInDir(paths.normalized)) {
      throw new OperationConflictError('检测到 Pummel Party 正在运行，请先退出游戏后再回滚快照。');
    }
    return withDirectoryLock(paths.normalized, '.itemforge-operation.lock', async () => {
      const backupDir = path.join(this.storage.backupsDir, backupId);
      const changes = await this.readBackupChanges(backupDir, config.gamePath);
      let priorManifest: { icons: string[]; customIcons: string[] } = { icons: [], customIcons: [] };
      try {
        priorManifest = await this.readSyncManifest(paths.pluginDir);
      } catch (err: unknown) {
        console.warn(`[ItemForge] 回滚前忽略损坏的旧图标清单: ${(err as Error).message}`);
      }
      const represented = new Set(changes.map((change) => change.target));
      for (const name of priorManifest.icons) {
        const target = path.join(paths.iconsDir, name);
        if (!represented.has(target)) changes.push({ target, content: null });
      }
      await commitFileChanges(this.storage, paths.normalized, changes, '.itemforge-transaction.json');
      return {
        ok: true,
        restoredItems: changes.some((change) => change.target === paths.itemsJsonPath || change.target === paths.itemsIfDatPath),
        restoredConfig: changes.some((change) => change.target === paths.configJsonPath),
        restoredDll: changes.some((change) => change.target === paths.dllPath),
      };
    });
  }

  parseImportedGameItems(rawList: unknown[]): ItemDefinition[] {
    const validKinds = new Set<string>(ITEM_KINDS);
    const now = new Date().toISOString();
    const out: ItemDefinition[] = [];

    for (const entry of rawList) {
      if (!entry || typeof entry !== 'object') continue;
      const r = entry as Record<string, unknown>;
      if (typeof r.kind !== 'string' || !validKinds.has(r.kind)) throw new InvalidOperationError(`未知导入效果：${String(r.kind)}`);
      const rawKind = r.kind as ItemKind;
      const meta = EFFECT_METADATA[rawKind];
      const idNum = typeof r.id === 'number' && Number.isInteger(r.id) && r.id >= 1000 ? r.id : 0;
      const name = typeof r.name === 'string' && r.name.trim() ? r.name.trim().slice(0, 40) : '导入道具';
      const desc = typeof r.desc === 'string' && r.desc.trim() ? r.desc.trim().slice(0, 200) : meta.summary;
      const amount = typeof r.amount === 'number' && Number.isFinite(r.amount) ? Math.max(0, Math.min(999, Math.round(r.amount))) : 3;
      const secondaryAmount =
        typeof r.secondaryAmount === 'number' && Number.isFinite(r.secondaryAmount)
          ? Math.max(0, Math.min(999, Math.round(r.secondaryAmount)))
          : 0;
      const color =
        typeof r.color === 'string' && /^#[0-9A-Fa-f]{6}$/.test(r.color) ? r.color : meta.defaultColor;
      const target =
        typeof r.target === 'string' &&
        ['manual', 'auto', 'leader', 'richest', 'poorest', 'lowest_hp', 'highest_hp', 'random', 'self'].includes(r.target)
          ? (r.target as ItemDefinition['target'])
          : 'auto';
      const modelTemplate =
        typeof r.modelTemplate === 'number' && Number.isInteger(r.modelTemplate) && r.modelTemplate >= -1 && r.modelTemplate <= 14
          ? r.modelTemplate
          : meta.defaultModelId;

      const weaponSpaceItem = Boolean(r.weaponSpaceItem);
      const dropWeight =
        typeof r.dropWeight === 'number' && Number.isFinite(r.dropWeight)
          ? Math.max(0.05, Math.min(5, r.dropWeight))
          : 1;
      let comboEffects: ComboEffectStep[] = [];
      if (Array.isArray(r.comboEffects) && r.comboEffects.length > 0) {
        const parsedCombo = ComboEffectStepSchema.array().max(2).safeParse(r.comboEffects);
        if (!parsedCombo.success) {
          throw new InvalidOperationError(`导入道具复合效果非法：${parsedCombo.error.issues.map((i) => i.message).join('；')}`);
        }
        comboEffects = parsedCombo.data;
      }

      out.push({
        id: idNum,
        name,
        desc,
        kind: rawKind,
        amount,
        secondaryAmount,
        target,
        modelTemplate,
        category: meta.category,
        rarity: 'rare',
        weaponSpaceItem,
        dropWeight,
        color,
        iconKey: meta.defaultIconKey,
        hasCustomIcon: false,
        enabled: r.enabled !== false,
        builtIn: false,
        tags: comboEffects.length > 0 ? ['导入', '复合连招'] : ['导入'],
        comboEffects,
        updatedAt: now,
      });
    }
    return out;
  }

  /** 一键汇总卡死诊断报告（Mod 飞行黑匣子 diagnostics.log + BepInEx/LogOutput.log + Unity Player.log，自动脱敏本机用户名路径） */
  async exportDiagnosticsReport(
    config: ForgeConfig,
    items: ItemDefinition[],
    lastSyncedAt: string | null = null,
    options?: { unityPlayerLogPath?: string }
  ): Promise<{
    filename: string;
    content: string;
    sources: Array<{ name: string; found: boolean; lines: number }>;
  }> {
    const now = new Date();
    const pad = (n: number) => String(n).padStart(2, '0');
    const stamp = `${now.getFullYear()}${pad(now.getMonth() + 1)}${pad(now.getDate())}-${pad(now.getHours())}${pad(now.getMinutes())}${pad(now.getSeconds())}`;
    const filename = `ItemForge-Diagnostics-${stamp}.txt`;

    const homeDir = os.homedir();
    const homeEscaped = homeDir.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
    const homeRegex = homeDir ? new RegExp(homeEscaped, 'gi') : null;
    const redact = (text: string): string => {
      let out = text;
      if (homeRegex) out = out.replace(homeRegex, '%USERPROFILE%');
      out = out.replace(/([A-Za-z]:\\Users\\)[^\\/\r\n]+/gi, '$1<USER>');
      return out;
    };

    const readTailLines = async (filePath: string, maxLines: number): Promise<{ found: boolean; lines: number; text: string }> => {
      try {
        const raw = await fs.readFile(filePath, 'utf8');
        const allLines = raw.replace(/\r\n/g, '\n').split('\n');
        const tail = allLines.length > maxLines ? allLines.slice(-maxLines) : allLines;
        return { found: true, lines: tail.length, text: redact(tail.join('\n').trim()) };
      } catch {
        return { found: false, lines: 0, text: '(未找到该日志文件)' };
      }
    };

    const status = await this.getStatus(items, config, lastSyncedAt);
    const paths = config.gamePath ? resolveGamePluginPaths(config.gamePath) : null;
    const modDiagPath = paths ? path.join(paths.pluginDir, 'diagnostics.log') : '';
    const bepLogPath = paths ? path.join(paths.normalized, 'BepInEx', 'LogOutput.log') : '';
    const playerLogPath =
      options?.unityPlayerLogPath ??
      path.join(homeDir, 'AppData', 'LocalLow', 'Rebuilt Games', 'Pummel Party', 'Player.log');

    const [modDiag, bepLog, playerLog] = await Promise.all([
      modDiagPath ? readTailLines(modDiagPath, 400) : Promise.resolve({ found: false, lines: 0, text: '(尚未配置有效游戏目录)' }),
      bepLogPath ? readTailLines(bepLogPath, 250) : Promise.resolve({ found: false, lines: 0, text: '(尚未配置有效游戏目录)' }),
      readTailLines(playerLogPath, 200),
    ]);

    const safeConfig = {
      banner: config.banner,
      sandboxEnabled: config.sandboxEnabled,
      landlordModeEnabled: config.landlordModeEnabled,
      roamingShopEnabled: config.roamingShopEnabled,
      sfxVolume: config.sfxVolume,
      autoBackup: config.autoBackup,
      gamePathConfigured: Boolean(config.gamePath),
    };

    const sections = [
      '================ ItemForge Studio 卡死与异常诊断报告 ================',
      `生成时间: ${now.toISOString()}`,
      `运行平台: ${process.platform} ${process.arch} | Node ${process.version}`,
      `游戏目录有效: ${status.gamePathValid} | BepInEx: ${status.bepInExInstalled} | Plugin: ${status.pluginInstalled}`,
      `DLL 版本提示: ${status.pluginVersionHint || '未知'} | 已装大小: ${status.pluginSize} B | 内置大小: ${status.bundledDllSize} B`,
      `道具统计: 工作区启用 ${status.workspaceEnabledCount} 件 / 游戏已装 ${status.gameItemsCount} 件 / 同步就绪 ${status.inSync}`,
      `降级告警: ${status.degradedReason ?? '无'}`,
      `工坊配置(已脱敏): ${JSON.stringify(safeConfig)}`,
      '',
      '---------------- [1/3] Mod 飞行黑匣子 (BepInEx/plugins/ItemForge/diagnostics.log) ----------------',
      modDiag.text,
      '',
      '---------------- [2/3] BepInEx 日志尾部 (BepInEx/LogOutput.log) ----------------',
      bepLog.text,
      '',
      '---------------- [3/3] Unity 引擎日志尾部 (Player.log) ----------------',
      playerLog.text,
      '',
      '================ 报告结束（可直接发群或附在 GitHub Issue） ================',
    ];

    return {
      filename,
      content: sections.join('\n'),
      sources: [
        { name: 'ItemForge/diagnostics.log', found: modDiag.found, lines: modDiag.lines },
        { name: 'BepInEx/LogOutput.log', found: bepLog.found, lines: bepLog.lines },
        { name: 'Unity Player.log', found: playerLog.found, lines: playerLog.lines },
      ],
    };
  }
}
