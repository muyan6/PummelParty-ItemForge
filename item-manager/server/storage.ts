import fs from 'node:fs/promises';
import path from 'node:path';
import {
  BUILTIN_ITEMS,
  ForgeConfigSchema,
  ItemDefinitionSchema,
  type ForgeConfig,
  type ItemDefinition,
  type WorkspaceUndoStatus,
} from '../src/contracts/index.js';
import { z } from 'zod';
import { PNG } from 'pngjs';
import { assertManagedPath, commitFileChanges, InvalidOperationError, readOptionalFile, withDirectoryLock, type FileChange } from './fileTransactions.js';

const WORKSPACE_SCHEMA_VERSION = 10;

const WorkspaceFileSchema = z.object({
  version: z.number().int().default(WORKSPACE_SCHEMA_VERSION),
  items: z.array(ItemDefinitionSchema),
  config: ForgeConfigSchema,
  lastSyncedAt: z.string().nullable().default(null),
});

const UndoFileSchema = z.object({
  createdAt: z.string(),
  reason: z.string(),
  workspace: WorkspaceFileSchema,
  icons: z.record(z.string().regex(/^\d+\.png$/), z.string()),
});

export type WorkspaceData = z.infer<typeof WorkspaceFileSchema>;

export interface StorageOptions {
  dataDir: string;
}

const DEFAULT_CONFIG: ForgeConfig = ForgeConfigSchema.parse({
  author: '春风肩上停',
  communityText: '反馈与新道具脑洞交流 QQ 群：903635610',
  creditSuffix: '',
  banner: true,
  sandboxEnabled: false,
  landlordModeEnabled: false,
  roamingShopEnabled: false,
  sfxVolume: 0.55,
  gamePath: '',
  autoBackup: true,
  communityVerifiedPasscodeHash: '',
});

export class WorkspaceStorage {
  readonly dataDir: string;
  readonly workspaceFile: string;
  readonly iconsDir: string;
  readonly backupsDir: string;
  private writeQueue: Promise<void> = Promise.resolve();
  private pendingIconChanges: Map<string, Buffer | null> | null = null;

  constructor(options: StorageOptions) {
    this.dataDir = path.resolve(options.dataDir);
    this.workspaceFile = path.join(this.dataDir, 'workspace.json');
    this.iconsDir = path.join(this.dataDir, 'icons');
    this.backupsDir = path.join(this.dataDir, 'backups');
  }

  async ensureDirs(): Promise<void> {
    for (const target of [this.iconsDir, this.backupsDir, this.workspaceFile]) await assertManagedPath(this.dataDir, target);
    await fs.mkdir(this.dataDir, { recursive: true });
    await fs.mkdir(this.iconsDir, { recursive: true });
    await fs.mkdir(this.backupsDir, { recursive: true });
  }

  /** 串行化写入锁 + 临时文件原子替换，防止并发损坏 JSON */
  private enqueueWrite<T>(fn: () => Promise<T>): Promise<T> {
    const result = this.writeQueue.then(fn, fn);
    this.writeQueue = result.then(
      () => undefined,
      () => undefined
    );
    return result;
  }

  async atomicWriteFile(targetPath: string, content: string | Buffer): Promise<number> {
    await fs.mkdir(path.dirname(targetPath), { recursive: true });
    const tmpPath = `${targetPath}.${process.pid}.${Date.now()}.${Math.random().toString(36).slice(2, 8)}.tmp`;
    const buf = typeof content === 'string' ? Buffer.from(content, 'utf8') : content;
    try {
      await fs.writeFile(tmpPath, buf);
      for (let attempt = 0; attempt < 5; attempt++) {
        try {
          await fs.rename(tmpPath, targetPath);
          return buf.byteLength;
        } catch (err: unknown) {
          const code = (err as NodeJS.ErrnoException)?.code;
          if ((code === 'EPERM' || code === 'EBUSY') && attempt < 4) {
            await new Promise((r) => setTimeout(r, 25 * (attempt + 1)));
            continue;
          }
          throw err;
        }
      }
      throw new Error(`原子替换重试耗尽：${targetPath}`);
    } catch (err) {
      try {
        await fs.unlink(tmpPath);
      } catch (cleanupError) {
        if ((cleanupError as NodeJS.ErrnoException).code !== 'ENOENT') {
          throw new AggregateError([err, cleanupError], `原子写入失败且临时文件清理失败：${tmpPath}`);
        }
      }
      throw err;
    }
  }

  private async readWorkspaceRaw(): Promise<WorkspaceData | null> {
    try {
      const raw = await fs.readFile(this.workspaceFile, 'utf8');
      const json = JSON.parse(raw) as { version?: number; config?: unknown; items?: unknown[]; lastSyncedAt?: string | null };
      // 若为旧版数据，保留用户 config 与自定义非内置道具，并将内置池平滑升级到 v8 零同质化 40 件神装库
      if (!json || (json.version ?? 0) < WORKSPACE_SCHEMA_VERSION) {
        return null;
      }
      const parsed = WorkspaceFileSchema.parse(json);
      const existingIcons = new Set<string>(await this.listIconFiles());
      const items = parsed.items.map((item) => ({
        ...item,
        hasCustomIcon: existingIcons.has(`${item.id}.png`),
      }));
      return { ...parsed, items };
    } catch (err: unknown) {
      const code = (err as NodeJS.ErrnoException)?.code;
      if (code === 'ENOENT') return null;
      // P1-09: 损坏的 workspace.json 自动隔离留档并重建默认库，严禁永久 500 锁死工坊
      const stamp = new Date().toISOString().replace(/[:.]/g, '-');
      const quarantinePath = `${this.workspaceFile}.corrupt.${stamp}.bak`;
      try {
        await fs.rename(this.workspaceFile, quarantinePath);
        console.warn(`[ItemForge] 检测到损坏的 workspace.json，已隔离至 ${quarantinePath} 并将自动重建默认库: ${(err as Error).message}`);
      } catch (renameErr: unknown) {
        console.warn(`[ItemForge] 隔离损坏 workspace.json 失败: ${(renameErr as Error).message}`);
      }
      return null;
    }
  }

  private async readLegacyPreserved(): Promise<{
    config: ForgeConfig;
    customItems: ItemDefinition[];
    builtInOverrides: Map<number, ItemDefinition>;
  }> {
    const builtInOverrides = new Map<number, ItemDefinition>();
    try {
      const raw = await fs.readFile(this.workspaceFile, 'utf8');
      const json = JSON.parse(raw) as { config?: unknown; items?: unknown[] };
      const cfg = json?.config ? ForgeConfigSchema.safeParse(json.config) : null;
      const customItems: ItemDefinition[] = [];
      if (Array.isArray(json?.items)) {
        for (const entry of json.items) {
          const parsed = ItemDefinitionSchema.safeParse(entry);
          if (!parsed.success) continue;
          if (!parsed.data.builtIn) customItems.push(parsed.data);
          else builtInOverrides.set(parsed.data.id, parsed.data);
        }
      }
      return {
        config: cfg?.success ? cfg.data : { ...DEFAULT_CONFIG },
        customItems,
        builtInOverrides,
      };
    } catch (err: unknown) {
      if ((err as NodeJS.ErrnoException)?.code !== 'ENOENT') {
        console.warn(`[ItemForge] 旧工作区迁移读取失败，将回退默认库: ${(err as Error).message}`);
      }
      return { config: { ...DEFAULT_CONFIG }, customItems: [], builtInOverrides };
    }
  }

  private async readOrSeedUnlocked(): Promise<WorkspaceData> {
    const existing = await this.readWorkspaceRaw();
    if (existing) return existing;
    const legacy = await this.readLegacyPreserved();
    const existingIcons = new Set<string>(await this.listIconFiles());
    const builtInIds = new Set(BUILTIN_ITEMS.map((item) => item.id));
    const mergedBuiltIns = BUILTIN_ITEMS.map((item) => {
      const prev = legacy.builtInOverrides.get(item.id);
      if (prev && prev.kind === item.kind) {
        return {
          ...item,
          name: prev.name,
          desc: prev.desc,
          amount: prev.amount,
          secondaryAmount: prev.secondaryAmount,
          target: prev.target,
          modelTemplate: prev.modelTemplate,
          weaponSpaceItem: prev.weaponSpaceItem,
          dropWeight: prev.dropWeight,
          color: prev.color,
          enabled: prev.enabled,
          tags: prev.tags,
          comboEffects: prev.comboEffects,
          hasCustomIcon: existingIcons.has(`${item.id}.png`),
        };
      }
      return {
        ...item,
        hasCustomIcon: existingIcons.has(`${item.id}.png`),
      };
    });
    const usedIds = new Set(builtInIds);
    const mergedCustoms: ItemDefinition[] = [];
    for (const custom of legacy.customItems) {
      let nextId = custom.id;
      if (usedIds.has(nextId)) {
        nextId = this.nextAvailableId([...mergedBuiltIns, ...mergedCustoms]);
      }
      usedIds.add(nextId);
      mergedCustoms.push({
        ...custom,
        id: nextId,
        hasCustomIcon: existingIcons.has(`${nextId}.png`),
      });
    }
    const mergedItems = [...mergedBuiltIns, ...mergedCustoms];
    const seeded: WorkspaceData = {
      version: WORKSPACE_SCHEMA_VERSION,
      items: mergedItems,
      config: legacy.config,
      lastSyncedAt: null,
    };
    await this.atomicWriteFile(this.workspaceFile, JSON.stringify(seeded, null, 2));
    return seeded;
  }

  async readWorkspace(): Promise<WorkspaceData> {
    await this.ensureDirs();
    const existing = await this.readWorkspaceRaw();
    if (existing) return existing;

    // 串行化冷启动初始化，避免多并发 GET 在 Windows 上触发 rename EPERM 竞争
    return this.enqueueWrite(() => withDirectoryLock(this.dataDir, '.workspace-operation.lock', () => this.readOrSeedUnlocked()));
  }

  async mutateWorkspace<T>(mutator: (data: WorkspaceData) => Promise<T> | T, undoReason?: string): Promise<T> {
    return this.enqueueWrite(() => withDirectoryLock(this.dataDir, '.workspace-operation.lock', async () => {
      await this.ensureDirs();
      const data = await this.readOrSeedUnlocked();
      const beforeSerialized = JSON.stringify(data);
      const before = undoReason ? JSON.parse(beforeSerialized) as WorkspaceData : null;
      const icons: Record<string, string> = {};
      if (undoReason) for (const name of await this.listIconFiles()) icons[name] = (await fs.readFile(path.join(this.iconsDir, name))).toString('base64');
      this.pendingIconChanges = new Map();
      let result: T;
      let stagedIcons: Map<string, Buffer | null>;
      try {
        result = await mutator(data);
        stagedIcons = this.pendingIconChanges;
      } finally {
        this.pendingIconChanges = null;
      }
      const validated = WorkspaceFileSchema.parse(data);
      if (JSON.stringify(validated) === beforeSerialized && stagedIcons.size === 0) return result;
      const serialized = JSON.stringify(validated, null, 2);
      const changes: FileChange[] = Array.from(stagedIcons, ([target, content]) => ({ target, content }));
      if (before && undoReason) changes.push({ target: path.join(this.dataDir, 'undo.json'), content: JSON.stringify({ createdAt: new Date().toISOString(), reason: undoReason, workspace: before, icons }, null, 2) });
      changes.push({ target: this.workspaceFile, content: serialized });
      await commitFileChanges(this, this.dataDir, changes, '.workspace-transaction.json');
      return result;
    }));
  }

  async getUndoStatus(): Promise<WorkspaceUndoStatus> {
    const raw = await readOptionalFile(path.join(this.dataDir, 'undo.json'));
    if (!raw) return { available: false, createdAt: null, reason: null };
    try {
      const snapshot = UndoFileSchema.parse(JSON.parse(raw.toString('utf8')));
      return { available: true, createdAt: snapshot.createdAt, reason: snapshot.reason };
    } catch (err: unknown) {
      // P1-11: 损坏的 undo.json 不应拖垮整个 Web 工坊首屏加载
      console.warn(`[ItemForge] 忽略损坏的撤销快照 undo.json: ${(err as Error).message}`);
      return { available: false, createdAt: null, reason: null };
    }
  }

  async undoWorkspaceChanges(): Promise<void> {
    await this.enqueueWrite(() => withDirectoryLock(this.dataDir, '.workspace-operation.lock', async () => {
      const undoPath = path.join(this.dataDir, 'undo.json');
      const raw = await readOptionalFile(undoPath);
      if (!raw) throw new InvalidOperationError('没有可撤销的工作区操作');
      const snapshot = UndoFileSchema.parse(JSON.parse(raw.toString('utf8')));
      const names = new Set([...await this.listIconFiles(), ...Object.keys(snapshot.icons)]);
      const changes: FileChange[] = [
        { target: this.workspaceFile, content: JSON.stringify(snapshot.workspace, null, 2) },
        ...Array.from(names, (name) => ({ target: path.join(this.iconsDir, name), content: Object.hasOwn(snapshot.icons, name) ? Buffer.from(snapshot.icons[name], 'base64') : null })),
        { target: undoPath, content: null },
      ];
      await commitFileChanges(this, this.dataDir, changes, '.workspace-transaction.json');
    }));
  }

  getIconPath(id: number): string {
    const safeId = Math.floor(id);
    if (!Number.isSafeInteger(safeId) || safeId <= 0) {
      throw new Error('非法的道具 ID');
    }
    const target = path.resolve(this.iconsDir, `${safeId}.png`);
    if (!target.startsWith(this.iconsDir + path.sep)) {
      throw new Error('图标路径越界');
    }
    return target;
  }

  async listIconFiles(): Promise<string[]> {
    try {
      const entries = await fs.readdir(this.iconsDir);
      return entries.filter((f) => /^\d+\.png$/.test(f));
    } catch (err: unknown) {
      const code = (err as NodeJS.ErrnoException)?.code;
      if (code === 'ENOENT') return [];
      throw err;
    }
  }

  async saveCustomIcon(id: number, pngBuffer: Buffer): Promise<string> {
    // 校验 PNG 魔数 89 50 4E 47 0D 0A 1A 0A
    const pngMagic = Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]);
    if (pngBuffer.length < 8 || !pngBuffer.subarray(0, 8).equals(pngMagic)) {
      throw new Error('仅支持标准 PNG 图片文件');
    }
    if (pngBuffer.length > 2 * 1024 * 1024) {
      throw new Error('图标文件大小不能超过 2 MB');
    }
    // Check IHDR before decoding, so a tiny compressed input cannot allocate huge images.
    if (pngBuffer.length < 33 || pngBuffer.toString('ascii', 12, 16) !== 'IHDR') throw new Error('PNG 解码失败：缺少完整 IHDR');
    const width = pngBuffer.readUInt32BE(16);
    const height = pngBuffer.readUInt32BE(20);
    if (width < 1 || height < 1 || width > 2048 || height > 2048 || width * height > 4_194_304) {
      throw new Error('PNG 图标尺寸必须在 1–2048 像素之间，且总像素不得超过 4194304');
    }
    let decoded: PNG;
    try {
      decoded = PNG.sync.read(pngBuffer, { checkCRC: true, skipRescale: true });
    } catch (err: unknown) {
      throw new Error(`PNG 解码失败：${(err as Error).message}`);
    }
    if (decoded.width < 1 || decoded.height < 1 || decoded.width > 2048 || decoded.height > 2048 || decoded.width * decoded.height > 4_194_304) {
      throw new Error('PNG 图标尺寸必须在 1–2048 像素之间，且总像素不得超过 4194304');
    }
    const target = this.getIconPath(id);
    if (this.pendingIconChanges) this.pendingIconChanges.set(target, pngBuffer);
    else await this.atomicWriteFile(target, pngBuffer);
    return target;
  }

  async deleteCustomIcon(id: number): Promise<void> {
    const target = this.getIconPath(id);
    if (this.pendingIconChanges) {
      this.pendingIconChanges.set(target, null);
      return;
    }
    try {
      await fs.unlink(target);
    } catch (err: unknown) {
      const code = (err as NodeJS.ErrnoException)?.code;
      if (code !== 'ENOENT') throw err;
    }
  }

  nextAvailableId(items: ItemDefinition[]): number {
    const maxId = items.reduce((max, item) => (item.id > max ? item.id : max), 900000100);
    if (maxId >= 9999999999) throw new InvalidOperationError('道具 ID 空间已耗尽，请指定未使用的有效 ID');
    return maxId + 1;
  }
}
