import fs from 'node:fs/promises';
import path from 'node:path';
import { timingSafeEqual } from 'node:crypto';
import { Hono } from 'hono';
import { ZodError } from 'zod';
import {
  BUILTIN_ITEMS,
  BUILTIN_PRESETS,
  BatchItemActionSchema,
  ComboEffectStepSchema,
  CreateItemInputSchema,
  HexColorSchema,
  ITEM_KINDS,
  ItemDefinitionSchema,
  TargetModeSchema,
  UpdateConfigInputSchema,
  UpdateItemInputSchema,
  type ItemDefinition,
} from '../src/contracts/index.js';
import { z } from 'zod';
import { WorkspaceStorage } from './storage.js';
import { GameSyncService, resolveGamePluginPaths, toGameItemPayload } from './gameSync.js';
import { InvalidOperationError, MissingResourceError, OperationConflictError } from './fileTransactions.js';
import { resolveRuntimePaths } from './runtimePaths.js';
import { detectSteamPummelPartyDirs } from './steamDetect.js';
import { LOCAL_APP_VERSION, openExternalUrl, openSteamGame, RemoteUpdateService } from './remoteUpdate.js';

export interface EmbeddedDistEntry {
  mime: string;
  b64: string;
}

export interface AppDependencies {
  storage: WorkspaceStorage;
  gameSync: GameSyncService;
  remoteUpdate?: RemoteUpdateService;
  distDir?: string;
  embeddedDist?: Record<string, EmbeddedDistEntry>;
  sessionToken?: string;
}

function parseItemId(raw: string): number | null {
  if (!/^\d+$/.test(raw)) return null;
  const n = Number(raw);
  return Number.isSafeInteger(n) && n > 0 ? n : null;
}

class RequestValidationError extends Error {}

const ImportedGameItemSchema = z.object({
  id: z.number().int().safe().min(0).max(9999999999).optional(),
  kind: z.enum(ITEM_KINDS),
  name: z.string().trim().min(1).max(40).optional(),
  desc: z.string().trim().min(1).max(200).optional(),
  amount: z.number().int().min(0).max(999).optional(),
  secondaryAmount: z.number().int().min(0).max(999).optional(),
  target: TargetModeSchema.optional(),
  modelTemplate: z.number().int().min(-1).max(14).optional(),
  weaponSpaceItem: z.boolean().optional(),
  dropWeight: z.number().min(0.05).max(5).optional(),
  color: HexColorSchema.optional(),
  enabled: z.boolean().optional(),
  comboEffects: z.array(ComboEffectStepSchema).max(2).optional(),
}).passthrough();

const ImportedGameItemsSchema = z.array(ImportedGameItemSchema).min(1);

type ImportedGameItem = z.infer<typeof ImportedGameItemSchema>;

function validateImportedGameItems(rawItems: unknown[]): ImportedGameItem[] {
  const parsed = ImportedGameItemsSchema.safeParse(rawItems);
  if (!parsed.success) {
    const details = parsed.error.issues.map((issue) => `${issue.path.join('.') || 'items'}: ${issue.message}`);
    throw new RequestValidationError(`导入参数校验失败：${details.join('；')}`);
  }

  const seenIds = new Set<number>();
  for (const [index, rawItem] of parsed.data.entries()) {
    if (rawItem.id === undefined || rawItem.id < 1000) continue;
    if (seenIds.has(rawItem.id)) {
      throw new RequestValidationError(`导入参数校验失败：items.${index}.id 重复 (${rawItem.id})`);
    }
    seenIds.add(rawItem.id);
  }
  return parsed.data.map((item) => ({ ...item, id: item.id !== undefined && item.id >= 1000 ? item.id : undefined }));
}

function parseImportedItems(sources: ImportedGameItem[], gameSync: GameSyncService): ItemDefinition[] {
  const parsed = gameSync.parseImportedGameItems(sources);
  return parsed.map((item, index) =>
    ItemDefinitionSchema.parse({ ...item, id: sources[index].id ?? 900000100, updatedAt: new Date().toISOString() })
  );
}

function mergeImportedGameItem(
  existing: ItemDefinition,
  incoming: ItemDefinition,
  source: ImportedGameItem,
  clearOmittedCombo = false
): ItemDefinition {
  const fields = [
    'name',
    'desc',
    'kind',
    'amount',
    'secondaryAmount',
    'target',
    'modelTemplate',
    'weaponSpaceItem',
    'dropWeight',
    'color',
    'enabled',
    'comboEffects',
  ] as const;
  const merged = { ...existing };
  for (const field of fields) {
    if (Object.hasOwn(source, field)) {
      // Validation guarantees the imported value has the corresponding field type.
      Object.assign(merged, { [field]: incoming[field] });
    }
  }
  // P0-14: 完整游戏载荷导入（含 name+desc 或来自游戏目录）省略空 comboEffects 时，必须显式清空旧连招；切换 kind 时同步分类与贴纸键
  if ((clearOmittedCombo || (Object.hasOwn(source, 'name') && Object.hasOwn(source, 'desc'))) && !Object.hasOwn(source, 'comboEffects')) {
    merged.comboEffects = [];
  }
  if (Object.hasOwn(source, 'kind') && source.kind !== existing.kind) {
    merged.category = incoming.category;
    merged.iconKey = incoming.iconKey;
  }
  return ItemDefinitionSchema.parse({ ...merged, updatedAt: new Date().toISOString() });
}

export function createApp(deps: AppDependencies): Hono {
  const app = new Hono();
  const { storage, gameSync } = deps;
  const remoteUpdate = deps.remoteUpdate ?? new RemoteUpdateService({ dataDir: storage.dataDir });
  const sessionToken = (deps.sessionToken ?? process.env.ITEMFORGE_SESSION_TOKEN ?? '').trim();

  // RISK-04 + R-05: 本地服务防跨站 CSRF 门禁 + 桌面壳会话令牌强校验（杜绝外部网页/DNS Rebinding 调用写接口）
  app.use('/api/*', async (c, next) => {
    if (c.req.method !== 'GET' && c.req.method !== 'HEAD' && c.req.method !== 'OPTIONS') {
      const origin = c.req.header('origin');
      if (origin && !/^https?:\/\/(127\.0\.0\.1|localhost)(:\d+)?$/i.test(origin)) {
        return c.json({ error: '拒绝跨源写请求' }, 403);
      }
      if (sessionToken) {
        const provided = (c.req.header('x-itemforge-token') ?? '').trim();
        const a = Buffer.from(provided, 'utf8');
        const b = Buffer.from(sessionToken, 'utf8');
        if (a.length !== b.length || !timingSafeEqual(a, b)) {
          return c.json({ error: '缺少或无效的会话令牌（X-ItemForge-Token）' }, 403);
        }
      }
    }
    return next();
  });

  app.onError((err, c) => {
    if (err instanceof ZodError) {
      return c.json(
        {
          error: '参数校验失败',
          details: err.issues.map((i) => `${i.path.join('.') || 'body'}: ${i.message}`),
        },
        400
      );
    }
    if (err instanceof RequestValidationError || err instanceof SyntaxError) {
      return c.json({ error: err.message || '请求 JSON 格式错误' }, 400);
    }
    if (err instanceof InvalidOperationError) return c.json({ error: err.message }, 400);
    if (err instanceof MissingResourceError) return c.json({ error: err.message }, 404);
    if (err instanceof OperationConflictError) return c.json({ error: err.message }, 409);
    console.error('[API Error]', err);
    return c.json({ error: err.message || '服务器内部错误' }, 500);
  });

  app.get('/api/health', (c) =>
    c.json({ ok: true, service: 'pummel-party-item-manager', version: LOCAL_APP_VERSION, time: new Date().toISOString() })
  );

  // ======================== 道具列表与 CRUD ========================
  app.get('/api/items', async (c) => {
    const ws = await storage.readWorkspace();
    return c.json({ items: ws.items, total: ws.items.length, enabledCount: ws.items.filter((i) => i.enabled).length });
  });

  app.post('/api/items', async (c) => {
    const body = await c.req.json();
    const input = CreateItemInputSchema.parse(body);

    const created = await storage.mutateWorkspace((ws) => {
      const assignedId = input.id ?? storage.nextAvailableId(ws.items);
      if (ws.items.some((i) => i.id === assignedId)) {
        throw new OperationConflictError(`道具 ID ${assignedId} 已存在，请更换其他 ID`);
      }
      const item: ItemDefinition = {
        ...input,
        id: assignedId,
        builtIn: false,
        hasCustomIcon: false,
        updatedAt: new Date().toISOString(),
      };
      ws.items.unshift(item);
      return item;
    });

    return c.json({ item: created }, 201);
  });

  app.patch('/api/items/:id', async (c) => {
    const id = parseItemId(c.req.param('id'));
    if (!id) return c.json({ error: '无效的道具 ID' }, 400);

    const body = await c.req.json();
    const patch = UpdateItemInputSchema.parse(body);

    const updated = await storage.mutateWorkspace((ws) => {
      const idx = ws.items.findIndex((i) => i.id === id);
      if (idx === -1) return null;
      const next: ItemDefinition = ItemDefinitionSchema.parse({
        ...ws.items[idx],
        ...patch,
        updatedAt: new Date().toISOString(),
      });
      ws.items[idx] = next;
      return next;
    });

    if (!updated) return c.json({ error: `未找到道具 #${id}` }, 404);
    return c.json({ item: updated });
  });

  app.delete('/api/items/:id', async (c) => {
    const id = parseItemId(c.req.param('id'));
    if (!id) return c.json({ error: '无效的道具 ID' }, 400);

    const result = await storage.mutateWorkspace(async (ws) => {
      const target = ws.items.find((i) => i.id === id);
      if (!target) return { status: 404 as const, message: `未找到道具 #${id}` };
      if (target.builtIn) {
        return { status: 400 as const, message: '内嵌道具不可删除，可以关闭开关将其禁用' };
      }
      ws.items = ws.items.filter((i) => i.id !== id);
      await storage.deleteCustomIcon(id);
      return { status: 200 as const, deleted: target };
    }, `删除道具 #${id}`);

    if (result.status !== 200) {
      return c.json({ error: result.message }, result.status);
    }
    return c.json({ ok: true, deletedId: id });
  });

  app.post('/api/items/:id/duplicate', async (c) => {
    const id = parseItemId(c.req.param('id'));
    if (!id) return c.json({ error: '无效的道具 ID' }, 400);

    const cloned = await storage.mutateWorkspace((ws) => {
      const src = ws.items.find((i) => i.id === id);
      if (!src) return null;
      const nextId = storage.nextAvailableId(ws.items);
      const copy: ItemDefinition = {
        ...src,
        id: nextId,
        name: `${src.name} (改)`.slice(0, 40),
        builtIn: false,
        hasCustomIcon: false,
        tags: Array.from(new Set([...src.tags.filter((t) => t !== '经典'), '自定义'])).slice(0, 6),
        updatedAt: new Date().toISOString(),
      };
      ws.items.unshift(copy);
      return copy;
    });

    if (!cloned) return c.json({ error: `未找到道具 #${id}` }, 404);
    return c.json({ item: cloned }, 201);
  });

  app.post('/api/items/:id/reset', async (c) => {
    const id = parseItemId(c.req.param('id'));
    if (!id) return c.json({ error: '无效的道具 ID' }, 400);
    const factory = BUILTIN_ITEMS.find((i) => i.id === id);
    if (!factory) return c.json({ error: '仅内嵌道具支持恢复出厂默认值' }, 400);

    const restored = await storage.mutateWorkspace(async (ws) => {
      const idx = ws.items.findIndex((i) => i.id === id);
      const next: ItemDefinition = { ...factory, updatedAt: new Date().toISOString() };
      if (idx === -1) ws.items.push(next);
      else ws.items[idx] = next;
      await storage.deleteCustomIcon(id);
      return next;
    }, `恢复道具 #${id} 出厂设置`);

    return c.json({ item: restored });
  });

  // ======================== 自定义 PNG 图标 ========================
  app.get('/api/items/:id/icon', async (c) => {
    const id = parseItemId(c.req.param('id'));
    if (!id) return c.json({ error: '无效的道具 ID' }, 400);
    const iconPath = storage.getIconPath(id);
    try {
      const buf = await fs.readFile(iconPath);
      return new Response(buf, {
        status: 200,
        headers: {
          'Content-Type': 'image/png',
          'Cache-Control': 'no-cache',
        },
      });
    } catch (error) {
      if ((error as NodeJS.ErrnoException).code !== 'ENOENT') throw error;
      return c.json({ error: '该道具未上传自定义图标' }, 404);
    }
  });

  app.post('/api/items/:id/icon', async (c) => {
    const id = parseItemId(c.req.param('id'));
    if (!id) return c.json({ error: '无效的道具 ID' }, 400);

    const body = (await c.req.json()) as { dataUrl?: string };
    if (!body?.dataUrl || typeof body.dataUrl !== 'string') {
      return c.json({ error: '缺少图片数据 dataUrl' }, 400);
    }

    // P1-13: 允许 image/png、application/octet-stream 或空 MIME（兼容 Windows 剪贴板/未关联扩展名上传），最终以二进制 PNG 魔数 + IHDR 尺寸为唯一权威校验
    const match = body.dataUrl.match(/^data:(?:image\/png|application\/octet-stream|);base64,([A-Za-z0-9+/=]+)$/i);
    if (!match) {
      return c.json({ error: '仅支持 PNG 格式的 base64 图片' }, 400);
    }
    const buf = Buffer.from(match[1], 'base64');
    let updated: ItemDefinition | null;
    try {
      updated = await storage.mutateWorkspace(async (ws) => {
        const target = ws.items.find((i) => i.id === id);
        if (!target) return null;
        await storage.saveCustomIcon(id, buf);
        target.hasCustomIcon = true;
        target.updatedAt = new Date().toISOString();
        return target;
      });
    } catch (err: unknown) {
      if ((err as Error).message === '仅支持标准 PNG 图片文件' || (err as Error).message === '图标文件大小不能超过 2 MB' || (err as Error).message.startsWith('PNG 解码失败：') || (err as Error).message.startsWith('PNG 图标尺寸必须')) {
        return c.json({ error: (err as Error).message }, 400);
      }
      throw err;
    }
    if (!updated) return c.json({ error: `未找到道具 #${id}` }, 404);
    return c.json({ ok: true, item: updated });
  });

  app.delete('/api/items/:id/icon', async (c) => {
    const id = parseItemId(c.req.param('id'));
    if (!id) return c.json({ error: '无效的道具 ID' }, 400);
    const updated = await storage.mutateWorkspace(async (ws) => {
      const target = ws.items.find((item) => item.id === id);
      if (!target) return null;
      await storage.deleteCustomIcon(id);
      target.hasCustomIcon = false;
      target.updatedAt = new Date().toISOString();
      return target;
    });
    if (!updated) return c.json({ error: '未找到道具 #' + id }, 404);
    return c.json({ ok: true, item: updated });
  });

  // ======================== 批量操作 / 重置 / 导入导出 ========================
  app.post('/api/items/batch', async (c) => {
    const body = await c.req.json();
    const { action, ids } = BatchItemActionSchema.parse(body);
    const idSet = new Set(ids);

    const summary = await storage.mutateWorkspace(async (ws) => {
      let affected = 0;
      const now = new Date().toISOString();

      if (action === 'enable' || action === 'disable') {
        const nextEnabled = action === 'enable';
        for (const item of ws.items) {
          if (idSet.has(item.id) && item.enabled !== nextEnabled) {
            item.enabled = nextEnabled;
            item.updatedAt = now;
            affected++;
          }
        }
      } else if (action === 'delete') {
        const removed = ws.items.filter((item) => idSet.has(item.id) && !item.builtIn);
        const before = ws.items.length;
        ws.items = ws.items.filter((i) => !(idSet.has(i.id) && !i.builtIn));
        for (const item of removed) await storage.deleteCustomIcon(item.id);
        affected = before - ws.items.length;
      }

      return { affected, total: ws.items.length, enabledCount: ws.items.filter((i) => i.enabled).length };
    }, action === 'delete' ? `批量删除 ${ids.length} 件自创道具` : undefined);

    return c.json({ ok: true, ...summary });
  });

  app.post('/api/items/reset-all', async (c) => {
    const now = new Date().toISOString();
    const result = await storage.mutateWorkspace(async (ws) => {
      const customItems = ws.items.filter((item) => !item.builtIn);
      const factoryItems = BUILTIN_ITEMS.map((item) => ({ ...item, hasCustomIcon: false, updatedAt: now }));
      for (const item of factoryItems) await storage.deleteCustomIcon(item.id);
      ws.items = [...customItems, ...factoryItems];
      return { total: ws.items.length, enabledCount: ws.items.filter((item) => item.enabled).length };
    }, '全部内置道具恢复出厂');
    return c.json({ ok: true, ...result });
  });

  app.post('/api/items/import', async (c) => {
    const body = await c.req.json();
    const rawList = Array.isArray(body) ? body : Array.isArray(body?.items) ? body.items : null;
    if (!rawList) {
      return c.json({ error: '导入格式错误：需要 JSON 数组或 { items: [...] }' }, 400);
    }
    const sources = validateImportedGameItems(rawList);
    const parsed = parseImportedItems(sources, gameSync);

    const summary = await storage.mutateWorkspace((ws) => {
      let added = 0;
      let updated = 0;
      for (const [index, incoming] of parsed.entries()) {
        const source = sources[index];
        const id = sources[index].id ?? storage.nextAvailableId(ws.items);
        const existingIdx = ws.items.findIndex((i) => i.id === id);
        if (existingIdx !== -1) {
          ws.items[existingIdx] = mergeImportedGameItem(ws.items[existingIdx], incoming, source);
          updated++;
        } else {
          ws.items.unshift(ItemDefinitionSchema.parse({ ...incoming, id }));
          added++;
        }
      }
      return { added, updated, total: ws.items.length };
    }, '导入道具 JSON');

    return c.json({ ok: true, ...summary });
  });

  app.get('/api/items/export', async (c) => {
    const scope = c.req.query('scope') ?? 'enabled';
    const ws = await storage.readWorkspace();
    const selected = scope === 'all' ? ws.items : ws.items.filter((i) => i.enabled);
    const payload = selected.map(toGameItemPayload);
    return c.json({ scope, count: payload.length, items: payload });
  });

  // ======================== 预设方案 ========================
  app.get('/api/presets', (c) => c.json({ presets: BUILTIN_PRESETS }));

  app.post('/api/presets/:presetId/apply', async (c) => {
    const presetId = c.req.param('presetId');
    const preset = BUILTIN_PRESETS.find((p) => p.id === presetId);
    if (!preset) return c.json({ error: `未找到预设方案：${presetId}` }, 404);

    const activeSet = new Set(preset.itemIds);
    const now = new Date().toISOString();

    const summary = await storage.mutateWorkspace(
      (ws) => {
        for (const item of ws.items) {
          item.enabled = activeSet.has(item.id);
          item.updatedAt = now;
        }
        return {
          presetId: preset.id,
          presetName: preset.name,
          enabledCount: ws.items.filter((i) => i.enabled).length,
        };
      },
      `应用玩法套牌：${preset.name}`
    );

    return c.json({ ok: true, ...summary });
  });

  // ======================== 插件配置（四点一线闭环） ========================
  app.get('/api/config', async (c) => {
    const ws = await storage.readWorkspace();
    return c.json({ config: ws.config });
  });

  app.get('/api/workspace/undo', async (c) => c.json(await storage.getUndoStatus()));
  app.post('/api/workspace/undo', async (c) => {
    await storage.undoWorkspaceChanges();
    return c.json({ ok: true });
  });

  app.patch('/api/config', async (c) => {
    const body = await c.req.json();
    const patch = UpdateConfigInputSchema.parse(body);

    const updated = await storage.mutateWorkspace((ws) => {
      ws.config = { ...ws.config, ...patch };
      return ws.config;
    });

    return c.json({ config: updated });
  });

  // ======================== 游戏同步 / 插件升级 / 回滚 ========================
  app.get('/api/game/status', async (c) => {
    const ws = await storage.readWorkspace();
    const status = await gameSync.getStatus(ws.items, ws.config, ws.lastSyncedAt);
    return c.json({ status });
  });

  app.post('/api/game/sync', async (c) => {
    const ws = await storage.readWorkspace();
    const receipt = await gameSync.syncToGame(ws.items, ws.config);
    await storage.mutateWorkspace((draft) => {
      draft.lastSyncedAt = receipt.syncedAt;
    });
    return c.json({ receipt });
  });

  app.post('/api/game/import-from-game', async (c) => {
    const ws = await storage.readWorkspace();
    // P1-12: 校验已配置合法游戏目录，杜绝空 gamePath 回退到 process.cwd()
    if (!ws.config.gamePath || !ws.config.gamePath.trim()) {
      return c.json({ error: '游戏目录未配置，无法从游戏导入' }, 400);
    }
    const paths = resolveGamePluginPaths(ws.config.gamePath);
    try {
      await fs.access(paths.exePath);
    } catch {
      return c.json({ error: `目标目录缺少 PummelParty.exe：${paths.normalized}` }, 400);
    }
    const rawItems = await gameSync.readGameItemsRaw(paths.itemsJsonPath, paths.itemsIfDatPath);
    if (rawItems.length === 0) {
      return c.json({ error: '游戏目录道具文件（items.ifdat / items.json）为空或不存在' }, 404);
    }
    const sources = validateImportedGameItems(rawItems);
    const parsed = parseImportedItems(sources, gameSync);
    const summary = await storage.mutateWorkspace((draft) => {
      let added = 0;
      let updated = 0;
      for (const [index, incoming] of parsed.entries()) {
        const source = sources[index];
        const id = sources[index].id ?? storage.nextAvailableId(draft.items);
        const idx = draft.items.findIndex((i) => i.id === id);
        if (idx !== -1) {
          draft.items[idx] = mergeImportedGameItem(draft.items[idx], incoming, source, true);
          updated++;
        } else {
          draft.items.unshift(ItemDefinitionSchema.parse({ ...incoming, id }));
          added++;
        }
      }
      return { added, updated, total: draft.items.length };
    }, '从游戏目录导入道具');
    return c.json({ ok: true, sourcePath: paths.itemsIfDatPath, ...summary });
  });

  app.post('/api/game/deploy-dll', async (c) => {
    const ws = await storage.readWorkspace();
    const receipt = await gameSync.deployBundledDll(ws.config);
    return c.json({ receipt });
  });

  app.post('/api/game/detect', async (c) => {
    const detected = await detectSteamPummelPartyDirs();
    return c.json({ detected, recommended: detected[0] ?? null });
  });

  app.post('/api/game/install-full', async (c) => {
    let force = false;
    try {
      const body = (await c.req.json()) as { force?: boolean } | null;
      force = Boolean(body?.force);
    } catch {
      // Optional JSON body
    }
    const ws = await storage.readWorkspace();
    const receipt = await gameSync.installFullMod(ws.config, { force, syncItems: ws.items });
    if (receipt.autoSynced) {
      await storage.mutateWorkspace((draft) => {
        draft.lastSyncedAt = new Date().toISOString();
      });
    }
    return c.json({ receipt });
  });

  app.post('/api/game/uninstall-full', async (c) => {
    let force = false;
    try {
      const body = (await c.req.json()) as { force?: boolean } | null;
      force = Boolean(body?.force);
    } catch {
      // Optional JSON body
    }
    const ws = await storage.readWorkspace();
    const receipt = await gameSync.uninstallFullMod(ws.config, { force });
    return c.json({ receipt });
  });

  app.post('/api/game/rollback/:backupId', async (c) => {
    const backupId = c.req.param('backupId');
    if (!/^bak_[A-Za-z0-9_-]+$/.test(backupId)) {
      return c.json({ error: '非法的备份 ID' }, 400);
    }
    const ws = await storage.readWorkspace();
    const receipt = await gameSync.rollbackBackup(ws.config, backupId);
    return c.json({ receipt });
  });

  app.get('/api/diagnostics/export', async (c) => {
    const ws = await storage.readWorkspace();
    const report = await gameSync.exportDiagnosticsReport(ws.config, ws.items, ws.lastSyncedAt);
    if (c.req.query('download') === '1') {
      return c.body(report.content, 200, {
        'Content-Type': 'text/plain; charset=utf-8',
        'Content-Disposition': `attachment; filename="${report.filename}"`,
      });
    }
    return c.json(report);
  });

  // ======================== 远端双层热更新与 Q 群暗号校验 ========================
  app.get('/api/remote/status', async (c) => {
    const ws = await storage.readWorkspace();
    const status = await remoteUpdate.checkStatus(ws.config.communityVerifiedPasscodeHash);
    return c.json({ status });
  });

  app.post('/api/remote/verify-passcode', async (c) => {
    const body = await c.req.json();
    const input = z.object({ passcode: z.string().trim().min(1, '请输入群公告暗号').max(128) }).parse(body);
    const result = remoteUpdate.verifyPasscode(input.passcode);
    if (!result.ok) {
      return c.json({ ok: false, verified: false, error: '暗号不正确，请查看 QQ 群公告中的最新暗号' }, 400);
    }
    await storage.mutateWorkspace((draft) => {
      draft.config.communityVerifiedPasscodeHash = result.hash;
    });
    return c.json({ ok: true, verified: true });
  });

  app.post('/api/remote/open-join-url', async (c) => {
    const { joinUrl } = remoteUpdate.getActiveCommunity();
    await openExternalUrl(joinUrl);
    return c.json({ ok: true, url: joinUrl });
  });

  app.post('/api/remote/launch-steam', async (c) => {
    await openSteamGame();
    return c.json({ ok: true });
  });

  app.post('/api/remote/apply-mod-update', async (c) => {
    const dl = await remoteUpdate.downloadModPayloadUpdate();
    const ws = await storage.readWorkspace();
    const deploy = await gameSync.applyRemoteModPayload(dl.extractedDir, ws.config, dl.pkgPath);
    return c.json({ ok: true, modVersion: dl.modVersion, ...deploy });
  });

  app.post('/api/remote/apply-app-update', async (c) => {
    const result = await remoteUpdate.downloadAndLaunchAppUpdate();
    return c.json({ ok: true, ...result });
  });

  // 生产模式优先从内存内嵌资产托管前端（零磁盘 dist/ 源码暴露），开发模式回退到 distDir
  const embeddedDist =
    deps.embeddedDist ??
    (globalThis as { __ITEMFORGE_EMBEDDED_DIST__?: Record<string, EmbeddedDistEntry> }).__ITEMFORGE_EMBEDDED_DIST__;
  const distDir = path.resolve(deps.distDir ?? resolveRuntimePaths().distDir);

  const serveHtmlWithToken = (data: Buffer, headers: Record<string, string>) => {
    if (sessionToken) {
      const html = data.toString('utf8');
      const metaTag = `<meta name="itemforge-token" content="${sessionToken}" />`;
      const injected = html.includes('</head>') ? html.replace('</head>', `  ${metaTag}\n  </head>`) : `${metaTag}\n${html}`;
      headers['Cache-Control'] = 'no-store';
      return new Response(injected, { status: 200, headers });
    }
    return new Response(new Uint8Array(data), { status: 200, headers });
  };

  app.get('*', async (c, next) => {
    if (c.req.path.startsWith('/api/')) return next();
    const cleanRel = c.req.path === '/' ? 'index.html' : c.req.path.replace(/^\/+/, '');
    if (cleanRel.includes('..') || cleanRel.includes('\\')) return c.text('Forbidden', 403);

    if (embeddedDist) {
      const entry = embeddedDist[cleanRel] ?? embeddedDist['index.html'];
      if (!entry) return c.text('Embedded frontend assets missing.', 404);
      const data = Buffer.from(entry.b64, 'base64');
      const headers: Record<string, string> = { 'Content-Type': entry.mime };
      if (entry.mime.startsWith('text/html')) return serveHtmlWithToken(data, headers);
      return new Response(new Uint8Array(data), { status: 200, headers });
    }

    const resolved = path.resolve(distDir, cleanRel);
    if (resolved !== distDir && !resolved.startsWith(distDir + path.sep)) return c.text('Forbidden', 403);

    const tryServe = async (filePath: string) => {
      const data = await fs.readFile(filePath);
      const ext = path.extname(filePath).toLowerCase();
      const mimeMap: Record<string, string> = {
        '.html': 'text/html; charset=utf-8',
        '.js': 'application/javascript; charset=utf-8',
        '.css': 'text/css; charset=utf-8',
        '.svg': 'image/svg+xml',
        '.png': 'image/png',
        '.json': 'application/json',
        '.ico': 'image/x-icon',
      };
      const headers: Record<string, string> = {
        'Content-Type': mimeMap[ext] ?? 'application/octet-stream',
      };
      if (ext === '.html') return serveHtmlWithToken(data, headers);
      return new Response(data, { status: 200, headers });
    };

    try {
      return await tryServe(resolved);
    } catch {
      try {
        return await tryServe(path.join(distDir, 'index.html'));
      } catch {
        return c.text('Frontend dist not built yet. Run vite dev server on :5178 or pnpm build.', 404);
      }
    }
  });

  return app;
}
