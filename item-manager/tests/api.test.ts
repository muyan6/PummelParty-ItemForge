import fs from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { BUILTIN_ITEMS, BUILTIN_PRESETS, EFFECT_METADATA, ITEM_KINDS } from '../src/contracts/index.js';
import { createApp } from '../server/app.js';
import { WorkspaceStorage } from '../server/storage.js';
import { GameSyncService } from '../server/gameSync.js';
import {
  decodeItemsIfDat,
  decryptIfPkg,
  encodeItemsIfDat,
  encryptIfPkg,
  ensureUnpackedBundledPayload,
  getMissingPayloadCoreFiles,
  isIfPkgBuffer,
  readIfPkgOrZipEntries,
} from '../server/cryptoVault.js';
import {
  GITHUB_LATEST_RELEASE_API,
  GITHUB_RELEASE_REPO_BASE,
  LOCAL_APP_VERSION,
  RemoteUpdateService,
  assertSafeRedirectHopUrl,
  assertTrustedExternalUrl,
  assertTrustedReleaseUrl,
  compareSemver,
  formatNetworkError,
  hashPasscode,
  RELEASE_REPO_BASE,
} from '../server/remoteUpdate.js';

// 最小合法 1x1 透明 PNG
const VALID_PNG_BASE64 =
  'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=';

describe('ItemForge Studio Backend API & Contracts', () => {
  let tmpRoot: string;
  let dataDir: string;
  let fakeGameDir: string;
  let fakeDllPath: string;
  let storage: WorkspaceStorage;
  let app: ReturnType<typeof createApp>;

  beforeEach(async () => {
    tmpRoot = await fs.mkdtemp(path.join(os.tmpdir(), 'itemforge-test-'));
    dataDir = path.join(tmpRoot, 'data');
    fakeGameDir = path.join(tmpRoot, 'PummelParty');
    fakeDllPath = path.join(tmpRoot, 'bundled', 'ItemForge.dll');

    await fs.mkdir(path.join(fakeGameDir, 'BepInEx', 'core'), { recursive: true });
    await fs.mkdir(path.join(fakeGameDir, 'BepInEx', 'plugins', 'ItemForge'), { recursive: true });
    await fs.mkdir(path.dirname(fakeDllPath), { recursive: true });

    await fs.writeFile(path.join(fakeGameDir, 'PummelParty.exe'), 'FAKE_EXE');
    await fs.writeFile(path.join(fakeGameDir, 'BepInEx', 'core', 'BepInEx.dll'), 'FAKE_BEP');
    await fs.writeFile(path.join(fakeGameDir, 'winhttp.dll'), 'FAKE_DOORSTOP');
    await fs.writeFile(
      path.join(fakeGameDir, 'BepInEx', 'plugins', 'ItemForge', 'ItemForge.dll'),
      'FAKE_DLL_1.1.0'
    );
    await fs.writeFile(
      path.join(fakeGameDir, 'BepInEx', 'plugins', 'ItemForge', 'items.json'),
      JSON.stringify([
        { id: 900000001, name: '医疗增幅器', desc: '旧描述', kind: 'heal', amount: 3 },
      ])
    );
    await fs.writeFile(fakeDllPath, 'FAKE_DLL_5.0.0_UPGRADED');

    storage = new WorkspaceStorage({ dataDir });
    const gameSync = new GameSyncService(storage, { bundledDllPath: fakeDllPath });
    app = createApp({ storage, gameSync });

    // 将配置指向测试用游戏目录
    const cfgRes = await app.request('/api/config', {
      method: 'PATCH',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ gamePath: fakeGameDir }),
    });
    expect(cfgRes.status).toBe(200);
  });

  afterEach(async () => {
    vi.restoreAllMocks();
    if (!path.resolve(tmpRoot).startsWith(path.join(os.tmpdir(), 'itemforge-test-'))) throw new Error('测试清理路径越界');
    await fs.rm(tmpRoot, { recursive: true, force: true });
  });

  it('内嵌 48 个零同质化道具：所有 id 与 kind 均唯一且覆盖有效原生元数据', () => {
    expect(BUILTIN_ITEMS.length).toBe(48);
    const idSet = new Set(BUILTIN_ITEMS.map((i) => i.id));
    expect(idSet.size).toBe(BUILTIN_ITEMS.length);

    // 严格防同质化回归断言：每件内置道具都必须是独立机制（kind 零重复）
    const kindSet = new Set(BUILTIN_ITEMS.map((i) => i.kind));
    expect(kindSet.size).toBe(BUILTIN_ITEMS.length);

    // 武器库专属池与掉落权重分级校验（v5.0: 10 件武器库核武 + 38 件常规/小游戏池）
    const weaponPool = BUILTIN_ITEMS.filter((i) => i.weaponSpaceItem);
    const normalPool = BUILTIN_ITEMS.filter((i) => !i.weaponSpaceItem);
    expect(weaponPool.length).toBe(14);
    expect(normalPool.length).toBe(34);
    expect(BUILTIN_ITEMS.find((i) => i.id === 900000040)?.dropWeight).toBe(0.2);

    for (const item of BUILTIN_ITEMS) {
      expect(ITEM_KINDS).toContain(item.kind);
      expect(EFFECT_METADATA[item.kind]).toBeDefined();
      expect(item.dropWeight).toBeGreaterThanOrEqual(0.05);
      expect(item.dropWeight).toBeLessThanOrEqual(5);
    }
    expect(BUILTIN_PRESETS.length).toBeGreaterThanOrEqual(7);
  });

  it('支持道具增删改、复制、恢复出厂与禁止删除内嵌道具', async () => {
    // 1. 读取初始 42 道具
    const listRes = await app.request('/api/items');
    expect(listRes.status).toBe(200);
    const listJson = (await listRes.json()) as { items: Array<{ id: number }>; total: number };
    expect(listJson.total).toBe(BUILTIN_ITEMS.length);

    // 2. 新建自定义道具
    const createRes = await app.request('/api/items', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        name: '超级变鸡炮',
        desc: '把榜一变成大公鸡 16 秒',
        kind: 'chicken_curse',
        amount: 6,
        secondaryAmount: 16,
        target: 'leader',
        modelTemplate: 3,
        category: 'prank',
        rarity: 'legendary',
        color: '#FF4D3D',
        iconKey: 'chicken',
        enabled: true,
        tags: ['测试'],
      }),
    });
    expect(createRes.status).toBe(201);
    const created = ((await createRes.json()) as { item: { id: number; name: string } }).item;
    expect(created.id).toBeGreaterThan(900000100);

    // 3. 修改该道具
    const patchRes = await app.request(`/api/items/${created.id}`, {
      method: 'PATCH',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ amount: 11, enabled: false }),
    });
    expect(patchRes.status).toBe(200);
    const patched = ((await patchRes.json()) as { item: { amount: number; enabled: boolean } }).item;
    expect(patched.amount).toBe(11);
    expect(patched.enabled).toBe(false);

    // 4. 禁止删除内嵌道具
    const delBuiltin = await app.request('/api/items/900000001', { method: 'DELETE' });
    expect(delBuiltin.status).toBe(400);

    // 5. 允许删除自定义道具
    const delCustom = await app.request(`/api/items/${created.id}`, { method: 'DELETE' });
    expect(delCustom.status).toBe(200);

    // 6. 复制内嵌道具并恢复内嵌出厂值
    const dupRes = await app.request('/api/items/900000001/duplicate', { method: 'POST' });
    expect(dupRes.status).toBe(201);
    await app.request('/api/items/900000001', {
      method: 'PATCH',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ amount: 99 }),
    });
    const resetRes = await app.request('/api/items/900000001/reset', { method: 'POST' });
    expect(resetRes.status).toBe(200);
    const resetItem = ((await resetRes.json()) as { item: { amount: number } }).item;
    expect(resetItem.amount).toBe(5);
  });

  it('校验 PNG 魔数并支持上传、读取、同步自定义图标', async () => {
    // 非法 PNG 必须拒绝（400）
    const badRes = await app.request('/api/items/900000001/icon', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ dataUrl: 'data:image/png;base64,bm90LWEtcG5n' }),
    });
    expect(badRes.status).toBe(400);

    // 合法 PNG 接受
    const okRes = await app.request('/api/items/900000001/icon', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ dataUrl: `data:image/png;base64,${VALID_PNG_BASE64}` }),
    });
    expect(okRes.status).toBe(200);

    const getIcon = await app.request('/api/items/900000001/icon');
    expect(getIcon.status).toBe(200);
    expect(getIcon.headers.get('content-type')).toBe('image/png');

    const signatureOnlyId = BUILTIN_ITEMS[1].id;
    const signatureOnlyRes = await app.request(`/api/items/${signatureOnlyId}/icon`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ dataUrl: 'data:image/png;base64,iVBORw0KGgo=' }),
    });
    expect(signatureOnlyRes.status).toBe(400);
    expect(await signatureOnlyRes.json()).toMatchObject({ error: expect.stringContaining('PNG 解码失败') });
    await expect(fs.stat(path.join(dataDir, 'icons', `${signatureOnlyId}.png`))).rejects.toMatchObject({ code: 'ENOENT' });
  });

  it('拒绝越界/重复 ID 与未知效果导入，并保持工作区字节不变', async () => {
    const workspacePath = path.join(dataDir, 'workspace.json');
    const before = await fs.readFile(workspacePath);
    const invalidPayloads = [
      [{ id: 10_000_000_000, kind: 'heal', name: 'bad' }],
      [{ id: Number.MAX_SAFE_INTEGER + 1, kind: 'heal', name: 'unsafe' }],
      [{ id: 900000201, kind: 'not-an-effect', name: 'unknown' }],
      [
        { id: 900000201, kind: 'heal', name: 'first' },
        { id: 900000201, kind: 'gold', name: 'duplicate' },
      ],
    ];

    for (const items of invalidPayloads) {
      const response = await app.request('/api/items/import', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ items }),
      });
      expect(response.status).toBe(400);
      expect(await fs.readFile(workspacePath)).toEqual(before);
      expect((await app.request('/api/items')).status).toBe(200);
    }

    const gameItemsPath = path.join(fakeGameDir, 'BepInEx', 'plugins', 'ItemForge', 'items.json');
    await fs.writeFile(gameItemsPath, JSON.stringify([{ id: 900000202, kind: 'unknown-kind', name: 'bad source' }]));
    const gameImport = await app.request('/api/game/import-from-game', { method: 'POST' });
    expect(gameImport.status).toBe(400);
    expect(await fs.readFile(workspacePath)).toEqual(before);
    expect((await app.request('/api/items')).status).toBe(200);
  });

  it('同 ID 导入两条路径都完整更新显式提供的游戏字段', async () => {
    const sourceItem = {
      id: 900000001,
      name: '完整导入覆盖',
      desc: '保留全部游戏字段',
      kind: 'gold',
      amount: 12,
      secondaryAmount: 4,
      target: 'richest',
      modelTemplate: 13,
      weaponSpaceItem: true,
      dropWeight: 4.75,
      color: '#ABCDEF',
      enabled: false,
    };

    const importResponse = await app.request('/api/items/import', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ items: [sourceItem] }),
    });
    expect(importResponse.status).toBe(200);
    const imported = (await (await app.request('/api/items')).json()) as {
      items: Array<typeof BUILTIN_ITEMS[number]>;
    };
    const importedItem = imported.items.find((item) => item.id === sourceItem.id);
    expect(importedItem).toMatchObject(sourceItem);

    await fs.writeFile(
      path.join(fakeGameDir, 'BepInEx', 'plugins', 'ItemForge', 'items.json'),
      JSON.stringify([sourceItem])
    );
    const gameImportResponse = await app.request('/api/game/import-from-game', { method: 'POST' });
    expect(gameImportResponse.status).toBe(200);
    const afterGameImport = (await (await app.request('/api/items')).json()) as {
      items: Array<typeof BUILTIN_ITEMS[number]>;
    };
    expect(afterGameImport.items.find((item) => item.id === sourceItem.id)).toMatchObject(sourceItem);

    const partialImport = await app.request('/api/items/import', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ items: [{ id: sourceItem.id, kind: 'gold', name: '仅覆盖名称' }] }),
    });
    expect(partialImport.status).toBe(200);
    const afterPartialImport = (await (await app.request('/api/items')).json()) as {
      items: Array<typeof BUILTIN_ITEMS[number]>;
    };
    expect(afterPartialImport.items.find((item) => item.id === sourceItem.id)).toMatchObject({
      name: '仅覆盖名称',
      modelTemplate: 13,
      weaponSpaceItem: true,
      dropWeight: 4.75,
      color: '#ABCDEF',
      enabled: false,
    });
  });

  it('未知道具上传图标返回 404 且不创建孤儿文件；未知图标删除返回 404', async () => {
    const id = 777777777;
    const upload = await app.request(`/api/items/${id}/icon`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ dataUrl: `data:image/png;base64,${VALID_PNG_BASE64}` }),
    });
    expect(upload.status).toBe(404);
    await expect(fs.stat(path.join(dataDir, 'icons', `${id}.png`))).rejects.toMatchObject({ code: 'ENOENT' });
    expect((await app.request(`/api/items/${id}/icon`, { method: 'DELETE' })).status).toBe(404);
  });

  it('全库恢复出厂会删除所有内置自定义图标并保持状态回显', async () => {
    const id = BUILTIN_ITEMS[0].id;
    const upload = await app.request(`/api/items/${id}/icon`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ dataUrl: `data:image/png;base64,${VALID_PNG_BASE64}` }),
    });
    expect(upload.status).toBe(200);
    expect((await fs.stat(path.join(dataDir, 'icons', `${id}.png`))).size).toBeGreaterThan(0);

    const reset = await app.request('/api/items/reset-all', { method: 'POST' });
    expect(reset.status).toBe(200);
    await expect(fs.stat(path.join(dataDir, 'icons', `${id}.png`))).rejects.toMatchObject({ code: 'ENOENT' });
    const list = (await (await app.request('/api/items')).json()) as {
      items: Array<{ id: number; hasCustomIcon: boolean }>;
    };
    expect(list.items.find((item) => item.id === id)?.hasCustomIcon).toBe(false);
  });

  it('完整闭环：预设切换 -> 差异检测 -> 原子同步 -> 插件升级 -> 回滚快照', async () => {
    // 应用精简 14 件预设
    const presetRes = await app.request('/api/presets/light_party_14/apply', { method: 'POST' });
    expect(presetRes.status).toBe(200);

    // 同步前状态应显示 13 新增 + 1 修改 + 旧版 DLL
    const beforeStatus = (await (await app.request('/api/game/status')).json()) as {
      status: {
        inSync: boolean;
        pluginVersionHint: string;
        diff: { added: unknown[]; modified: unknown[] };
      };
    };
    expect(beforeStatus.status.inSync).toBe(false);
    expect(beforeStatus.status.pluginVersionHint).toContain('1.1.0');
    expect(beforeStatus.status.diff.added.length).toBe(13);
    expect(beforeStatus.status.diff.modified.length).toBe(1);

    // 执行原子同步
    const syncRes = await app.request('/api/game/sync', { method: 'POST' });
    expect(syncRes.status).toBe(200);
    const receipt = ((await syncRes.json()) as { receipt: { enabledCount: number; backupId: string } }).receipt;
    expect(receipt.enabledCount).toBe(14);
    expect(receipt.backupId).toMatch(/^bak_/);

    // JSON 已写入，但旧 DLL 尚未升级，不能显示已完全一致。
    const afterStatus = (await (await app.request('/api/game/status')).json()) as {
      status: { inSync: boolean; gameEnabledCount: number };
    };
    expect(afterStatus.status.inSync).toBe(false);
    expect(afterStatus.status.gameEnabledCount).toBe(14);

    // 升级 DLL 到 v4.5.0
    const dllRes = await app.request('/api/game/deploy-dll', { method: 'POST' });
    expect(dllRes.status).toBe(200);
    const dllStatus = (await (await app.request('/api/game/status')).json()) as {
      status: { pluginVersionHint: string; inSync: boolean };
    };
    expect(dllStatus.status.pluginVersionHint).toContain('5.0.0');
    expect(dllStatus.status.inSync).toBe(true);

    // 回滚到备份快照，应恢复原 1 个道具
    const rbRes = await app.request(`/api/game/rollback/${receipt.backupId}`, { method: 'POST' });
    expect(rbRes.status).toBe(200);
    const rbStatus = (await (await app.request('/api/game/status')).json()) as {
      status: { gameEnabledCount: number };
    };
    expect(rbStatus.status.gameEnabledCount).toBe(1);
  });

  it('状态检查会检出配置、DLL 和图标哈希差异，并区分写入与可启动条件', async () => {
    const before = (await (await app.request('/api/game/status')).json()) as {
      status: { inSync: boolean; synchronizationReady: boolean; diff: { runtime: Array<{ name: string }> } };
    };
    expect(before.status.inSync).toBe(false);
    expect(before.status.synchronizationReady).toBe(false);
    expect(before.status.diff.runtime.map((entry) => entry.name)).toContain('config.json');
    expect(before.status.diff.runtime.map((entry) => entry.name)).toContain('ItemForge.dll');

    await fs.writeFile(path.join(fakeGameDir, 'BepInEx', 'plugins', 'ItemForge', 'ItemForge.dll'), await fs.readFile(fakeDllPath));
    const sync = await app.request('/api/game/sync', { method: 'POST' });
    expect(sync.status).toBe(200);
    const receipt = (await sync.json()) as { receipt: { readyForGameLaunch: boolean; runtimeLoaded: false; degradedReasons: string[] } };
    expect(receipt.receipt.readyForGameLaunch).toBe(true);
    expect(receipt.receipt.runtimeLoaded).toBe(false);
    expect(receipt.receipt.degradedReasons).toEqual([]);

    await fs.writeFile(path.join(fakeGameDir, 'BepInEx', 'plugins', 'ItemForge', 'config.json'), '{"author":"tampered"}');
    const afterConfigDrift = (await (await app.request('/api/game/status')).json()) as {
      status: { inSync: boolean; diff: { runtime: Array<{ name: string }> } };
    };
    expect(afterConfigDrift.status.inSync).toBe(false);
    expect(afterConfigDrift.status.diff.runtime.map((entry) => entry.name)).toContain('config.json');
  });

  it('同步缺失的工作区配置文件会回滚其原始不存在状态', async () => {
    const itemsPath = path.join(fakeGameDir, 'BepInEx', 'plugins', 'ItemForge', 'items.json');
    const configPath = path.join(fakeGameDir, 'BepInEx', 'plugins', 'ItemForge', 'config.json');
    await fs.rm(configPath, { force: true });
    const beforeItems = await fs.readFile(itemsPath);

    const sync = await app.request('/api/game/sync', { method: 'POST' });
    expect(sync.status).toBe(200);
    const result = (await sync.json()) as { receipt: { backupId: string } };
    expect(result.receipt.backupId).toMatch(/^bak_/);
    expect(await fs.readFile(itemsPath, 'utf8')).toContain('"id"');
    expect((await fs.readFile(path.join(dataDir, 'backups', result.receipt.backupId, 'manifest.json'), 'utf8'))).toContain('"key": "config.json"');

    const rollback = await app.request(`/api/game/rollback/${result.receipt.backupId}`, { method: 'POST' });
    expect(rollback.status).toBe(200);
    await expect(fs.stat(configPath)).rejects.toMatchObject({ code: 'ENOENT' });
    expect(await fs.readFile(itemsPath)).toEqual(beforeItems);
  });

  it('缺 BepInEx 时同步只返回未就绪回执，插件部署拒绝且不写 DLL', async () => {
    const corePath = path.join(fakeGameDir, 'BepInEx', 'core', 'BepInEx.dll');
    const doorstopPath = path.join(fakeGameDir, 'winhttp.dll');
    await fs.rm(corePath, { force: true });
    await fs.rm(doorstopPath, { force: true });
    const status = (await (await app.request('/api/game/status')).json()) as {
      status: { synchronizationReady: boolean; diff: { runtime: Array<{ name: string }> } };
    };
    expect(status.status.synchronizationReady).toBe(false);
    expect(status.status.diff.runtime.map((entry) => entry.name)).toContain('BepInEx/core/BepInEx.dll');

    const sync = await app.request('/api/game/sync', { method: 'POST' });
    expect(sync.status).toBe(200);
    const receipt = (await sync.json()) as { receipt: { readyForGameLaunch: boolean; degradedReasons: string[] } };
    expect(receipt.receipt.readyForGameLaunch).toBe(false);
    expect(receipt.receipt.degradedReasons.length).toBeGreaterThan(0);

    const dllPath = path.join(fakeGameDir, 'BepInEx', 'plugins', 'ItemForge', 'ItemForge.dll');
    await fs.rm(dllPath, { force: true });
    const deploy = await app.request('/api/game/deploy-dll', { method: 'POST' });
    expect(deploy.status).toBe(400);
    await expect(fs.stat(dllPath)).rejects.toMatchObject({ code: 'ENOENT' });
  });

  it('配置四点一线：支持清空 creditSuffix 与 communityText 并持久化回显', async () => {
    const patch = await app.request('/api/config', {
      method: 'PATCH',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ author: 'PartyMaster', creditSuffix: '', communityText: '', banner: false }),
    });
    expect(patch.status).toBe(200);

    const getRes = await app.request('/api/config');
    const cfg = ((await getRes.json()) as { config: Record<string, unknown> }).config;
    expect(cfg.author).toBe('PartyMaster');
    expect(cfg.creditSuffix).toBe('');
    expect(cfg.communityText).toBe('');
    expect(cfg.banner).toBe(false);
  });

  it('同步第二文件写入失败与第 N 张图标失败均补偿全部文件，并恢复原不存在状态', async () => {
    const pluginDir = path.join(fakeGameDir, 'BepInEx', 'plugins', 'ItemForge');
    const itemsPath = path.join(pluginDir, 'items.json');
    const configPath = path.join(pluginDir, 'config.json');
    const beforeItems = await fs.readFile(itemsPath);
    const originalWrite = storage.atomicWriteFile.bind(storage);
    let injected = false;
    const writeSpy = vi.spyOn(storage, 'atomicWriteFile').mockImplementation(async (target, content) => {
      if (target === configPath && !injected) { injected = true; throw new Error('INJECT_SECOND_FILE_FAILURE'); }
      return originalWrite(target, content);
    });
    const failed = await app.request('/api/game/sync', { method: 'POST' });
    expect(failed.status).toBe(500);
    expect(await failed.json()).toMatchObject({ error: 'INJECT_SECOND_FILE_FAILURE' });
    expect(injected).toBe(true);
    expect(await fs.readFile(itemsPath)).toEqual(beforeItems);
    await expect(fs.stat(configPath)).rejects.toMatchObject({ code: 'ENOENT' });
    await expect(fs.stat(path.join(fakeGameDir, '.itemforge-transaction.json'))).rejects.toMatchObject({ code: 'ENOENT' });
    writeSpy.mockRestore();

    const id = BUILTIN_ITEMS[0].id;
    await storage.saveCustomIcon(id, Buffer.from(VALID_PNG_BASE64, 'base64'));
    let iconFailure = false;
    vi.spyOn(storage, 'atomicWriteFile').mockImplementation(async (target, content) => {
      if (target === path.join(pluginDir, 'icons', `${id}.png`) && !iconFailure) { iconFailure = true; throw new Error('INJECT_ICON_FAILURE'); }
      return originalWrite(target, content);
    });
    const failedIcon = await app.request('/api/game/sync', { method: 'POST' });
    expect(failedIcon.status).toBe(500);
    expect(iconFailure).toBe(true);
    expect(await fs.readFile(itemsPath)).toEqual(beforeItems);
    await expect(fs.stat(configPath)).rejects.toMatchObject({ code: 'ENOENT' });
    await expect(fs.stat(path.join(pluginDir, 'icons', `${id}.png`))).rejects.toMatchObject({ code: 'ENOENT' });
  });

  it('补偿失败保留真实恢复记录，并以降级状态阻止继续覆盖', async () => {
    const pluginDir = path.join(fakeGameDir, 'BepInEx', 'plugins', 'ItemForge');
    const configPath = path.join(pluginDir, 'config.json');
    const itemsPath = path.join(pluginDir, 'items.json');
    const originalWrite = storage.atomicWriteFile.bind(storage);
    let itemsWritten = false;
    const writeSpy = vi.spyOn(storage, 'atomicWriteFile').mockImplementation(async (target, content) => {
      if (target === configPath) throw new Error('INJECT_CONFIG_FAILURE');
      if (target === itemsPath && itemsWritten) throw new Error('INJECT_COMPENSATION_FAILURE');
      if (target === itemsPath) itemsWritten = true;
      return originalWrite(target, content);
    });
    const response = await app.request('/api/game/sync', { method: 'POST' });
    expect(response.status).toBe(500);
    expect(await response.json()).toMatchObject({ error: expect.stringContaining('补偿不完整') });
    const record = JSON.parse(await fs.readFile(path.join(fakeGameDir, '.itemforge-transaction.json'), 'utf8'));
    expect(record.files.some((file: { path: string; previousBase64: string | null }) => file.path.endsWith('items.json') && file.previousBase64 !== null)).toBe(true);
    writeSpy.mockRestore();
    const status = await (await app.request('/api/game/status')).json();
    expect(status.status.inSync).toBe(false);
    expect(status.status.diff.runtime).toContainEqual(expect.objectContaining({ name: '未完成文件事务' }));
    const retry = await app.request('/api/game/sync', { method: 'POST' });
    expect(retry.status).toBe(409);
  });

  it('恢复默认会恢复随包图标，删除源道具会清理已归属的旧游戏图标并保留无关文件', async () => {
    const id = BUILTIN_ITEMS[0].id;
    const bundledIcons = path.join(path.dirname(fakeDllPath), 'icons');
    await fs.mkdir(bundledIcons);
    const { PNG } = await import('pngjs');
    const image = new PNG({ width: 1, height: 1 });
    image.data.set([255, 0, 0, 255]);
    const defaultIcon = PNG.sync.write(image);
    await fs.writeFile(path.join(bundledIcons, `${id}.png`), defaultIcon);
    await storage.saveCustomIcon(id, Buffer.from(VALID_PNG_BASE64, 'base64'));
    expect((await app.request('/api/game/sync', { method: 'POST' })).status).toBe(200);
    const pluginDir = path.join(fakeGameDir, 'BepInEx', 'plugins', 'ItemForge');
    const iconPath = path.join(pluginDir, 'icons', `${id}.png`);
    expect(await fs.readFile(iconPath)).not.toEqual(defaultIcon);
    expect((await app.request(`/api/items/${id}/icon`, { method: 'DELETE' })).status).toBe(200);
    expect((await app.request('/api/game/sync', { method: 'POST' })).status).toBe(200);
    expect(await fs.readFile(iconPath)).toEqual(defaultIcon);
    expect(JSON.parse(await fs.readFile(path.join(pluginDir, '.itemforge-sync-manifest.json'), 'utf8')).customIcons).toEqual([]);

    const duplicate = await (await app.request(`/api/items/${id}/duplicate`, { method: 'POST' })).json();
    const duplicateId = duplicate.item.id;
    await storage.saveCustomIcon(duplicateId, Buffer.from(VALID_PNG_BASE64, 'base64'));
    const foreignFile = path.join(pluginDir, 'icons', '77777777.png');
    await fs.writeFile(foreignFile, 'UNMANAGED_SENTINEL');
    expect((await app.request('/api/game/sync', { method: 'POST' })).status).toBe(200);
    expect((await app.request(`/api/items/${duplicateId}`, { method: 'DELETE' })).status).toBe(200);
    expect((await app.request('/api/game/sync', { method: 'POST' })).status).toBe(200);
    await expect(fs.stat(path.join(pluginDir, 'icons', `${duplicateId}.png`))).rejects.toMatchObject({ code: 'ENOENT' });
    expect(await fs.readFile(foreignFile, 'utf8')).toBe('UNMANAGED_SENTINEL');
  });

  it('快照回滚恢复全部图标、DLL 与清单，并拒绝已损坏快照且不改目标', async () => {
    const id = BUILTIN_ITEMS[0].id;
    await storage.saveCustomIcon(id, Buffer.from(VALID_PNG_BASE64, 'base64'));
    const pluginDir = path.join(fakeGameDir, 'BepInEx', 'plugins', 'ItemForge');
    const beforeDll = await fs.readFile(path.join(pluginDir, 'ItemForge.dll'));
    const receipt = (await (await app.request('/api/game/sync', { method: 'POST' })).json()).receipt;
    expect((await app.request('/api/game/deploy-dll', { method: 'POST' })).status).toBe(200);
    expect((await app.request(`/api/game/rollback/${receipt.backupId}`, { method: 'POST' })).status).toBe(200);
    expect(await fs.readFile(path.join(pluginDir, 'ItemForge.dll'))).toEqual(beforeDll);
    await expect(fs.stat(path.join(pluginDir, 'icons', `${id}.png`))).rejects.toMatchObject({ code: 'ENOENT' });
    await expect(fs.stat(path.join(pluginDir, '.itemforge-sync-manifest.json'))).rejects.toMatchObject({ code: 'ENOENT' });
    const itemsBefore = await fs.readFile(path.join(pluginDir, 'items.json'));
    await fs.writeFile(path.join(dataDir, 'backups', receipt.backupId, 'items.json'), 'CORRUPTED');
    expect((await app.request(`/api/game/rollback/${receipt.backupId}`, { method: 'POST' })).status).toBe(400);
    expect(await fs.readFile(path.join(pluginDir, 'items.json'))).toEqual(itemsBefore);
    expect((await (await app.request('/api/game/status')).json()).status.backups.some((entry: { id: string }) => entry.id === receipt.backupId)).toBe(false);
  });

  it('工作区删除/出厂重置均可撤销，完整恢复分类标签与 PNG 字节', async () => {
    const duplicate = await (await app.request(`/api/items/${BUILTIN_ITEMS[0].id}/duplicate`, { method: 'POST' })).json();
    const id = duplicate.item.id;
    await storage.saveCustomIcon(id, Buffer.from(VALID_PNG_BASE64, 'base64'));
    const before = (await (await app.request('/api/items')).json()).items.find((item: { id: number }) => item.id === id);
    expect((await app.request(`/api/items/${id}`, { method: 'DELETE' })).status).toBe(200);
    expect((await (await app.request('/api/workspace/undo')).json()).available).toBe(true);
    expect((await app.request('/api/workspace/undo', { method: 'POST' })).status).toBe(200);
    expect((await (await app.request('/api/items')).json()).items.find((item: { id: number }) => item.id === id)).toEqual(before);
    expect(await fs.readFile(storage.getIconPath(id))).toEqual(Buffer.from(VALID_PNG_BASE64, 'base64'));
    expect((await (await app.request('/api/workspace/undo')).json()).available).toBe(false);

    const builtInId = BUILTIN_ITEMS[0].id;
    await storage.saveCustomIcon(builtInId, Buffer.from(VALID_PNG_BASE64, 'base64'));
    await app.request('/api/items/reset-all', { method: 'POST' });
    await expect(fs.stat(storage.getIconPath(builtInId))).rejects.toMatchObject({ code: 'ENOENT' });
    await app.request('/api/workspace/undo', { method: 'POST' });
    expect(await fs.readFile(storage.getIconPath(builtInId))).toEqual(Buffer.from(VALID_PNG_BASE64, 'base64'));
  });

  it('工作区持久化失败时恢复受管图标，未知快照与重复 ID 返回明确客户端错误', async () => {
    const id = BUILTIN_ITEMS[0].id;
    await storage.saveCustomIcon(id, Buffer.from(VALID_PNG_BASE64, 'base64'));
    const before = await fs.readFile(storage.workspaceFile);
    const originalWrite = storage.atomicWriteFile.bind(storage);
    let injected = false;
    const spy = vi.spyOn(storage, 'atomicWriteFile').mockImplementation(async (target, content) => {
      if (target === storage.workspaceFile && !injected) { injected = true; throw new Error('INJECT_WORKSPACE_FAILURE'); }
      return originalWrite(target, content);
    });
    const reset = await app.request(`/api/items/${id}/reset`, { method: 'POST' });
    expect(reset.status).toBe(500);
    expect(await fs.readFile(storage.workspaceFile)).toEqual(before);
    expect(await fs.readFile(storage.getIconPath(id))).toEqual(Buffer.from(VALID_PNG_BASE64, 'base64'));
    spy.mockRestore();
    expect((await app.request('/api/game/rollback/bak_missing', { method: 'POST' })).status).toBe(404);
    const duplicateInput = { ...BUILTIN_ITEMS[0], id, builtIn: undefined, updatedAt: undefined };
    expect((await app.request('/api/items', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(duplicateInput) })).status).toBe(409);
  });

  it('被拒绝的删除不覆盖有效撤销，旧快照回滚清理后来新增的受管图标', async () => {
    const firstSync = await (await app.request('/api/game/sync', { method: 'POST' })).json();
    const duplicate = await (await app.request(`/api/items/${BUILTIN_ITEMS[0].id}/duplicate`, { method: 'POST' })).json();
    const id = duplicate.item.id;
    await storage.saveCustomIcon(id, Buffer.from(VALID_PNG_BASE64, 'base64'));
    expect((await app.request('/api/game/sync', { method: 'POST' })).status).toBe(200);
    const iconPath = path.join(fakeGameDir, 'BepInEx', 'plugins', 'ItemForge', 'icons', `${id}.png`);
    expect((await fs.stat(iconPath)).size).toBeGreaterThan(0);
    expect((await app.request(`/api/game/rollback/${firstSync.receipt.backupId}`, { method: 'POST' })).status).toBe(200);
    await expect(fs.stat(iconPath)).rejects.toMatchObject({ code: 'ENOENT' });

    await app.request(`/api/items/${id}`, { method: 'DELETE' });
    const undoBefore = await fs.readFile(path.join(dataDir, 'undo.json'));
    expect((await app.request(`/api/items/${BUILTIN_ITEMS[0].id}`, { method: 'DELETE' })).status).toBe(400);
    expect((await app.request('/api/items/777777777', { method: 'DELETE' })).status).toBe(404);
    expect(await fs.readFile(path.join(dataDir, 'undo.json'))).toEqual(undoBefore);
    await app.request('/api/workspace/undo', { method: 'POST' });
    expect((await (await app.request('/api/items')).json()).items.some((item: { id: number }) => item.id === id)).toBe(true);
  });

  it('拒绝插件目录 junction 前不创建外部目录；权重导入保留全部精度并检测微小漂移', async () => {
    const pluginDir = path.join(fakeGameDir, 'BepInEx', 'plugins', 'ItemForge');
    const parked = path.join(fakeGameDir, 'BepInEx', 'plugins', 'Parked');
    const outside = path.join(tmpRoot, 'outside');
    await fs.mkdir(outside);
    await fs.rename(pluginDir, parked);
    await fs.symlink(outside, pluginDir, process.platform === 'win32' ? 'junction' : 'dir');
    try {
      const response = await app.request('/api/game/sync', { method: 'POST' });
      expect(response.status).toBe(400);
      expect(await response.json()).toMatchObject({ error: expect.stringContaining('重解析链接') });
      expect(await fs.readdir(outside)).toEqual([]);
    } finally {
      await fs.unlink(pluginDir);
      await fs.rename(parked, pluginDir);
    }
    const id = BUILTIN_ITEMS[0].id;
    const weight = 1.234567;
    const imported = await app.request('/api/items/import', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify([{ id, kind: BUILTIN_ITEMS[0].kind, dropWeight: weight }]) });
    expect(imported.status).toBe(200);
    expect((await (await app.request('/api/items')).json()).items.find((item: { id: number }) => item.id === id).dropWeight).toBe(weight);
    await app.request('/api/game/sync', { method: 'POST' });
    const targetItemsPath = path.join(pluginDir, 'items.json');
    const targetItems = JSON.parse(await fs.readFile(targetItemsPath, 'utf8'));
    targetItems.find((item: { id: number }) => item.id === id).dropWeight = weight + 0.000001;
    await fs.writeFile(targetItemsPath, JSON.stringify(targetItems));
    const status = (await (await app.request('/api/game/status')).json()).status;
    expect(status.diff.modified).toContainEqual(expect.objectContaining({ id, detail: expect.stringContaining('掉率权重') }));
  });

  it('坏 JSON 与无效快照标识返回 400，且不修改游戏目录', async () => {
    const itemsPath = path.join(fakeGameDir, 'BepInEx', 'plugins', 'ItemForge', 'items.json');
    const before = await fs.readFile(itemsPath);
    const badJson = await app.request('/api/items/import', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: '{',
    });
    expect(badJson.status).toBe(400);

    const invalidBackup = await app.request('/api/game/rollback/%2e%2e%5cx', { method: 'POST' });
    expect(invalidBackup.status).toBe(400);
    expect(await fs.readFile(itemsPath)).toEqual(before);
  });

  it('回归测试：冷启动多路并发 GET 请求不触发 Windows 文件重命名竞争', async () => {
    const freshDataDir = path.join(tmpRoot, 'cold-start-data');
    const coldStorage = new WorkspaceStorage({ dataDir: freshDataDir });
    const coldSync = new GameSyncService(coldStorage, { bundledDllPath: fakeDllPath });
    const coldApp = createApp({ storage: coldStorage, gameSync: coldSync });

    const responses = await Promise.all([
      coldApp.request('/api/items'),
      coldApp.request('/api/config'),
      coldApp.request('/api/game/status'),
      coldApp.request('/api/items'),
      coldApp.request('/api/game/status'),
    ]);

    for (const res of responses) {
      expect(res.status).toBe(200);
    }
  });

  it('v5.0 复合效果积木：支持 1~3 段连招同步/Diff，并拒绝多个异步位移冲突', async () => {
    // 1. 合法 3 段连招：1 个异步位移(warp_goal) + 2 个瞬发/状态(blood_pact + spell_reflect)
    const createOk = await app.request('/api/items', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        name: '血祭空降反镜符',
        desc: '直飞宝箱并卖血换钥匙再开反弹镜',
        kind: 'warp_goal',
        amount: 0,
        secondaryAmount: 0,
        target: 'self',
        modelTemplate: 8,
        category: 'trophy',
        rarity: 'legendary',
        color: '#E09F00',
        iconKey: 'trophy',
        enabled: true,
        tags: ['复合连招'],
        comboEffects: [
          { kind: 'blood_pact', amount: 15, secondaryAmount: 5, target: 'self', chance: 100 },
          { kind: 'spell_reflect', amount: 2, secondaryAmount: 0, target: 'self', chance: 75 },
        ],
      }),
    });
    expect(createOk.status).toBe(201);
    const created = (await createOk.json()).item;
    expect(created.comboEffects).toHaveLength(2);

    // 同步至游戏并验证 items.json 包含完整 comboEffects
    const syncRes = await app.request('/api/game/sync', { method: 'POST' });
    expect(syncRes.status).toBe(200);
    const gameItems = JSON.parse(
      await fs.readFile(path.join(fakeGameDir, 'BepInEx', 'plugins', 'ItemForge', 'items.json'), 'utf8')
    );
    const syncedCombo = gameItems.find((i: { id: number }) => i.id === created.id);
    expect(syncedCombo.comboEffects).toHaveLength(2);
    expect(syncedCombo.comboEffects[1].chance).toBe(75);

    // 修改子步骤概率 -> Diff 必须检测出「复合连招」变更
    const patchRes = await app.request(`/api/items/${created.id}`, {
      method: 'PATCH',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        comboEffects: [
          { kind: 'blood_pact', amount: 15, secondaryAmount: 5, target: 'self', chance: 100 },
          { kind: 'spell_reflect', amount: 2, secondaryAmount: 0, target: 'self', chance: 50 },
        ],
      }),
    });
    expect(patchRes.status).toBe(200);
    const status = (await (await app.request('/api/game/status')).json()).status;
    expect(status.diff.modified).toContainEqual(
      expect.objectContaining({ id: created.id, detail: expect.stringContaining('复合连招') })
    );

    // 2. 非法冲突：主效果 warp_goal + 附加 sky_drop（两个异步位移）必须被 POST 与 PATCH 均拒绝 400
    const badCreate = await app.request('/api/items', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        name: '冲突位移器',
        desc: '测试拒绝双位移',
        kind: 'warp_goal',
        amount: 0,
        secondaryAmount: 0,
        target: 'self',
        modelTemplate: 8,
        category: 'physics',
        rarity: 'epic',
        color: '#2563EB',
        iconKey: 'rocket',
        enabled: true,
        comboEffects: [{ kind: 'sky_drop', amount: 5, secondaryAmount: 0, target: 'leader', chance: 100 }],
      }),
    });
    expect(badCreate.status).toBe(400);

    const badPatch = await app.request(`/api/items/${created.id}`, {
      method: 'PATCH',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        comboEffects: [{ kind: 'meteor_slam', amount: 5, secondaryAmount: 0, target: 'leader', chance: 100 }],
      }),
    });
    expect(badPatch.status).toBe(400);
  });

  it('v5.0 64 槽位硬上限护栏：启用超过 49 件自定义道具时状态告警并拒绝同步', async () => {
    // 默认已有 48 件启用，再新建 2 件（共 50 件 > 49 上限）
    for (let i = 1; i <= 2; i++) {
      const res = await app.request('/api/items', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          name: `超限测试卡${i}`,
          desc: '测试 64 槽位保护',
          kind: 'gold',
          amount: 5,
          secondaryAmount: 0,
          target: 'self',
          modelTemplate: 10,
          category: 'clutch',
          rarity: 'common',
          color: '#16A34A',
          iconKey: 'gold',
          enabled: true,
        }),
      });
      expect(res.status).toBe(201);
    }

    const status = (await (await app.request('/api/game/status')).json()).status;
    expect(status.workspaceEnabledCount).toBe(50);
    expect(status.synchronizationReady).toBe(false);
    expect(status.diff.runtime).toContainEqual(expect.objectContaining({ name: '游戏 64 槽位超限' }));

    const syncRes = await app.request('/api/game/sync', { method: 'POST' });
    expect(syncRes.status).toBe(400);
    expect(await syncRes.json()).toMatchObject({ error: expect.stringContaining('64 槽位') });
  });

  it('P0-13 + P1-12 损坏的 sync-manifest / items.json / undo.json 不锁死工坊且可自愈', async () => {
    const pluginDir = path.join(fakeGameDir, 'BepInEx', 'plugins', 'ItemForge');
    await fs.writeFile(path.join(pluginDir, '.itemforge-sync-manifest.json'), '{broken-manifest');
    await fs.writeFile(path.join(pluginDir, 'items.json'), '{broken-items');
    await fs.writeFile(path.join(dataDir, 'undo.json'), '{broken-undo');

    // 首屏必调的两个接口均必须正常返回 200（不得瘫痪）
    const undoRes = await app.request('/api/workspace/undo');
    expect(undoRes.status).toBe(200);
    expect(await undoRes.json()).toMatchObject({ available: false });

    const statusRes = await app.request('/api/game/status');
    expect(statusRes.status).toBe(200);
    const st = (await statusRes.json()).status;
    expect(st.inSync).toBe(false);
    expect(st.diff.runtime).toContainEqual(expect.objectContaining({ name: '图标归属清单损坏' }));

    // 开启 autoBackup 下仍能通过重新写入游戏自愈修复坏掉的 items.json 与 manifest
    const syncRes = await app.request('/api/game/sync', { method: 'POST' });
    expect(syncRes.status).toBe(200);
    const healedItems = JSON.parse(await fs.readFile(path.join(pluginDir, 'items.json'), 'utf8'));
    expect(Array.isArray(healedItems) && healedItems.length).toBe(48);
  });

  it('P0-14 完整载荷导入省略 comboEffects 时清空旧连招，更换 kind 时同步分类', async () => {
    const id = BUILTIN_ITEMS[0].id;
    await app.request(`/api/items/${id}`, {
      method: 'PATCH',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        comboEffects: [{ kind: 'steal', amount: 5, secondaryAmount: 0, target: 'leader', chance: 100 }],
      }),
    });
    const importRes = await app.request('/api/items/import', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        items: [{ id, name: '纯钥匙测试', desc: '无连招', kind: 'gold', amount: 10 }],
      }),
    });
    expect(importRes.status).toBe(200);
    const list = (await (await app.request('/api/items')).json()).items as Array<{
      id: number;
      comboEffects: unknown[];
      category: string;
    }>;
    const item = list.find((x) => x.id === id);
    expect(item?.comboEffects).toEqual([]);
    expect(item?.category).toBe('trophy');
  });

  it('P1-11 v9->v10 迁移保留内置道具改动并避免自定义 ID 撞车', async () => {
    const migDir = path.join(tmpRoot, 'mig-v9');
    await fs.mkdir(migDir, { recursive: true });
    await fs.writeFile(
      path.join(migDir, 'workspace.json'),
      JSON.stringify({
        version: 9,
        config: { author: 'OldAuthor', communityText: '', creditSuffix: '', banner: false, gamePath: '', autoBackup: true },
        lastSyncedAt: null,
        items: [
          { ...BUILTIN_ITEMS[0], enabled: false, amount: 9, builtIn: true },
          { ...BUILTIN_ITEMS[0], id: 900000054, name: '旧自创撞车ID', builtIn: false },
        ],
      })
    );
    const migStorage = new WorkspaceStorage({ dataDir: migDir });
    const migrated = await migStorage.readWorkspace();
    expect(migrated.version).toBe(10);
    expect(migrated.items.find((i) => i.id === BUILTIN_ITEMS[0].id)).toMatchObject({ enabled: false, amount: 9 });
    expect(new Set(migrated.items.map((i) => i.id)).size).toBe(migrated.items.length);
    expect(migrated.items.some((i) => i.name === '旧自创撞车ID' && i.id !== 900000054)).toBe(true);
  });

  it('P1-12 + RISK-04 空 gamePath 拒绝从游戏导入；跨源写请求返回 403', async () => {
    await app.request('/api/config', {
      method: 'PATCH',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ gamePath: '' }),
    });
    expect((await app.request('/api/game/import-from-game', { method: 'POST' })).status).toBe(400);

    const csrfRes = await app.request('/api/game/sync', {
      method: 'POST',
      headers: { Origin: 'https://evil.example.com' },
    });
    expect(csrfRes.status).toBe(403);
  });

  it('PKG-01/04 + sandboxEnabled：完整一键安装/强刷/安全卸载，且静态 distDir 脱离 process.cwd()', async () => {
    const isoGame = path.join(tmpRoot, 'iso-full-install-game');
    const isoPayload = path.join(tmpRoot, 'iso-payload');
    const isoDist = path.join(tmpRoot, 'iso-custom-dist');
    const isoData = path.join(tmpRoot, 'iso-data');

    await fs.mkdir(isoGame, { recursive: true });
    await fs.writeFile(path.join(isoGame, 'PummelParty.exe'), 'MZ-GAME');
    await fs.mkdir(path.join(isoPayload, 'BepInEx', 'core'), { recursive: true });
    await fs.mkdir(path.join(isoPayload, 'ItemForge', 'icons'), { recursive: true });
    await fs.mkdir(isoDist, { recursive: true });

    const validPe = Buffer.concat([Buffer.from('MZ'), Buffer.alloc(96, 1)]);
    await fs.writeFile(path.join(isoPayload, 'winhttp.dll'), validPe);
    await fs.writeFile(path.join(isoPayload, 'doorstop_config.ini'), '[General]\nenabled=true\n');
    await fs.writeFile(path.join(isoPayload, 'BepInEx', 'core', 'BepInEx.dll'), validPe);
    await fs.writeFile(path.join(isoPayload, 'ItemForge', 'ItemForge.dll'), validPe);
    await fs.writeFile(path.join(isoPayload, 'ItemForge', 'items.json'), '[]');
    await fs.writeFile(
      path.join(isoPayload, 'ItemForge', 'config.json'),
      JSON.stringify({ author: '春风肩上停', communityText: '', creditSuffix: '', banner: true, sandboxEnabled: false })
    );
    await fs.writeFile(path.join(isoDist, 'index.html'), '<!doctype html><title>ISO_DIST_OK</title>');

    const isoStorage = new WorkspaceStorage({ dataDir: isoData });
    const isoSync = new GameSyncService(isoStorage, {
      bundledDllPath: path.join(isoPayload, 'ItemForge', 'ItemForge.dll'),
      bundledIconsDir: path.join(isoPayload, 'ItemForge', 'icons'),
      bundledPayloadDir: isoPayload,
    });
    const isoApp = createApp({ storage: isoStorage, gameSync: isoSync, distDir: isoDist });

    // PKG-01: distDir 不依赖 process.cwd()
    const htmlRes = await isoApp.request('/');
    expect(htmlRes.status).toBe(200);
    expect(await htmlRes.text()).toContain('ISO_DIST_OK');

    // 配置 gamePath + sandboxEnabled=true
    const cfgRes = await isoApp.request('/api/config', {
      method: 'PATCH',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ gamePath: isoGame, sandboxEnabled: true }),
    });
    expect(cfgRes.status).toBe(200);
    expect((await cfgRes.json()).config.sandboxEnabled).toBe(true);

    // 首次完整安装
    const inst1 = await isoApp.request('/api/game/install-full', { method: 'POST', body: JSON.stringify({}) });
    expect(inst1.status).toBe(200);
    expect((await inst1.json()).receipt.installedFiles).toBe(6);

    // 一步到位安装后无需额外调用 sync，游戏 config.json 已直接含 sandboxEnabled: true
    const writtenCfg = JSON.parse(await fs.readFile(path.join(isoGame, 'BepInEx', 'plugins', 'ItemForge', 'config.json'), 'utf8'));
    expect(writtenCfg.sandboxEnabled).toBe(true);

    // 后续若游戏目录文件被外部/用户修改，未传 force 时完整升级与卸载仍应 409 保护
    await fs.writeFile(path.join(isoGame, 'BepInEx', 'plugins', 'ItemForge', 'config.json'), '{"sandboxEnabled":false,"author":"edited"}', 'utf8');
    expect((await isoApp.request('/api/game/install-full', { method: 'POST', body: JSON.stringify({ force: false }) })).status).toBe(409);
    expect((await isoApp.request('/api/game/uninstall-full', { method: 'POST', body: JSON.stringify({ force: false }) })).status).toBe(409);

    // 传 force: true 强刷升级成功
    expect((await isoApp.request('/api/game/install-full', { method: 'POST', body: JSON.stringify({ force: true }) })).status).toBe(200);

    // 放入第三方插件 -> 卸载时保留共享 BepInEx 运行时
    await fs.writeFile(path.join(isoGame, 'BepInEx', 'plugins', 'OtherMod.dll'), validPe);
    const uninst = await isoApp.request('/api/game/uninstall-full', { method: 'POST', body: JSON.stringify({ force: true }) });
    expect(uninst.status).toBe(200);
    const uninstData = (await uninst.json()).receipt;
    expect(uninstData.retained).toBeGreaterThan(0);
    expect(await fs.stat(path.join(isoGame, 'BepInEx', 'core', 'BepInEx.dll'))).toBeTruthy();
    await expect(fs.stat(path.join(isoGame, 'BepInEx', 'plugins', 'ItemForge', 'ItemForge.dll'))).rejects.toThrow();
  });

  it('Gitee 远端双层更新检测、安全域名白名单与 Q 群暗号 SHA-256 持久化/轮换', async () => {
    // 1. URL 白名单与版本号比较守卫
    expect(compareSemver('1.2.0', '1.1.0')).toBe(1);
    expect(compareSemver('1.1.0', '1.1.0')).toBe(0);
    expect(compareSemver('1.0.9', '1.1.0')).toBe(-1);
    expect(() => assertTrustedReleaseUrl('http://gitee.com/huasjj/pummel-toybox-release/releases/a.zip')).toThrow();
    expect(() => assertTrustedReleaseUrl('https://evil.example.com/payload.zip')).toThrow();
    expect(assertTrustedReleaseUrl(`${RELEASE_REPO_BASE}/releases/download/v1.2.0/ItemForge-Payload_1.2.0.zip`).protocol).toBe('https:');

    // 2. 使用模拟远端 latest.json 测试暗号校验、持久化与远端暗号轮换
    const testSecretV1 = 'unit-test-passcode-v1';
    const testSecretV2 = 'unit-test-passcode-v2';
    let currentPasscodeHash = hashPasscode(testSecretV1);
    const fakeSha = 'a'.repeat(64);
    const mockFetch: typeof fetch = async () =>
      new Response(
        JSON.stringify({
          appVersion: '9.1.0',
          modVersion: '9.0.1',
          releasedAt: '2026-12-12',
          changelog: ['修复联机同步'],
          appDownloadUrl: `${RELEASE_REPO_BASE}/releases/download/v9.1.0/ItemForgeStudio_9.1.0_x64-setup.exe`,
          appSha256: fakeSha,
          payloadDownloadUrl: `${RELEASE_REPO_BASE}/releases/download/v9.0.1/ItemForge-Payload_9.0.1.zip`,
          payloadSha256: fakeSha,
          community: {
            qqGroup: '903635610',
            joinUrl: 'https://qm.qq.com/q/9zBi43SJLG',
            passcodeSha256: currentPasscodeHash,
            notice: '测试群公告',
          },
        }),
        { status: 200, headers: { 'Content-Type': 'application/json' } }
      );

    const remDataDir = path.join(tmpRoot, 'remote-test-data');
    const remStorage = new WorkspaceStorage({ dataDir: remDataDir });
    const remSync = new GameSyncService(remStorage, { bundledDllPath: fakeDllPath });
    const remUpdate = new RemoteUpdateService({ dataDir: remDataDir, fetchImpl: mockFetch });
    const remApp = createApp({ storage: remStorage, gameSync: remSync, remoteUpdate: remUpdate });

    // 初始状态：检测到双层更新，且未验证暗号
    const st1 = (await (await remApp.request('/api/remote/status')).json()).status;
    expect(st1.remoteChecked).toBe(true);
    expect(st1.hasModUpdate).toBe(true);
    expect(st1.hasAppUpdate).toBe(true);
    expect(st1.community.qqGroup).toBe('903635610');
    expect(st1.community.joinUrl).toBe('https://qm.qq.com/q/9zBi43SJLG');
    expect(st1.communityVerified).toBe(false);

    // 错误暗号 -> 400 且不持久化
    const badRes = await remApp.request('/api/remote/verify-passcode', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ passcode: 'wrong-code' }),
    });
    expect(badRes.status).toBe(400);
    expect((await remStorage.readWorkspace()).config.communityVerifiedPasscodeHash).toBe('');

    // 正确暗号 -> 200 并持久化 SHA-256，再次拉取 status 为 communityVerified=true
    const okRes = await remApp.request('/api/remote/verify-passcode', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ passcode: `  ${testSecretV1}  ` }),
    });
    expect(okRes.status).toBe(200);
    expect((await okRes.json()).verified).toBe(true);
    expect((await remStorage.readWorkspace()).config.communityVerifiedPasscodeHash).toBe(hashPasscode(testSecretV1));

    const st2 = (await (await remApp.request('/api/remote/status')).json()).status;
    expect(st2.communityVerified).toBe(true);

    // 远端轮换暗号后 -> communityVerified 自动失效，重新引导
    currentPasscodeHash = hashPasscode(testSecretV2);
    const st3 = (await (await remApp.request('/api/remote/status')).json()).status;
    expect(st3.communityVerified).toBe(false);
  });

  it('P0-05 + P1-10: 外部链接与重定向逐跳校验拦截控制字符、HTTP 降级与内网 SSRF', async () => {
    expect(() => assertTrustedExternalUrl('https://qm.qq.com/q/abc?k=1&foo=2')).not.toThrow();
    expect(() => assertTrustedExternalUrl('https://qm.qq.com/q/abc"calc')).toThrow();
    expect(() => assertTrustedExternalUrl('https://qm.qq.com/q/abc\r\n')).toThrow();
    expect(() => assertTrustedExternalUrl('https://evil.example.com/a')).toThrow();

    expect(() => assertSafeRedirectHopUrl('http://gitee.com/huasjj/a.zip')).toThrow(/非 HTTPS/);
    expect(() => assertSafeRedirectHopUrl('https://127.0.0.1/internal')).toThrow(/内网或本机/);
    expect(() => assertSafeRedirectHopUrl('https://192.168.1.10/a.zip')).toThrow(/内网或本机/);
    expect(() => assertSafeRedirectHopUrl('https://localhost/a.zip')).toThrow(/内网或本机/);

    // 302 跳转至 HTTP 降级地址时必须在发出第二跳前直接拦截
    const calls: string[] = [];
    const downgradeFetch: typeof fetch = async (input) => {
      const url = String(input);
      calls.push(url);
      if (url.endsWith('latest.json')) {
        return new Response(
          JSON.stringify({
            appVersion: '9.0.0',
            modVersion: '9.0.1',
            payloadDownloadUrl: `${RELEASE_REPO_BASE}/releases/download/v9.0.1/ItemForge-Payload_9.0.1.zip`,
            payloadSha256: 'b'.repeat(64),
          }),
          { status: 200, headers: { 'Content-Type': 'application/json' } }
        );
      }
      return new Response(null, { status: 302, headers: { location: 'http://cdn.insecure.example/a.zip' } });
    };
    const svc = new RemoteUpdateService({ dataDir: path.join(tmpRoot, 'redir-data'), fetchImpl: downgradeFetch });
    await svc.checkStatus('');
    await expect(svc.downloadModPayloadUpdate()).rejects.toThrow(/非 HTTPS/);
    expect(calls.some((u) => u.startsWith('http://'))).toBe(false);
  });

  it('P0-06: 篡改 .itemforge-manifest.json 企图删除 PummelParty.exe 或目录穿越 restorePath 被强拦', async () => {
    const evilGame = path.join(tmpRoot, 'EvilManifestGame');
    await fs.mkdir(path.join(evilGame, 'BepInEx', 'plugins', 'ItemForge'), { recursive: true });
    await fs.writeFile(path.join(evilGame, 'PummelParty.exe'), Buffer.from('MZ' + '0'.repeat(120)));

    await app.request('/api/config', {
      method: 'PATCH',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ gamePath: evilGame }),
    });

    // 情况 1: 企图在 manifest 中登记 PummelParty.exe
    await fs.writeFile(
      path.join(evilGame, '.itemforge-manifest.json'),
      JSON.stringify({
        format: 1,
        package: 'ItemForge',
        installedAt: new Date().toISOString(),
        files: [{ path: 'PummelParty.exe', sha256: 'a'.repeat(64), length: 122, previousSha256: null, restorePath: null }],
      })
    );
    const badUninst1 = await app.request('/api/game/uninstall-full', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ force: true }),
    });
    expect(badUninst1.status).toBe(400);
    expect(await fs.stat(path.join(evilGame, 'PummelParty.exe'))).toBeTruthy();

    // 情况 2: 合法路径但 restorePath 企图目录穿越读取宿主机文件
    await fs.writeFile(
      path.join(evilGame, '.itemforge-manifest.json'),
      JSON.stringify({
        format: 1,
        package: 'ItemForge',
        installedAt: new Date().toISOString(),
        files: [
          {
            path: 'BepInEx\\plugins\\ItemForge\\items.json',
            sha256: 'a'.repeat(64),
            length: 10,
            previousSha256: 'b'.repeat(64),
            restorePath: '..\\..\\..\\PummelParty.exe',
          },
        ],
      })
    );
    const badUninst2 = await app.request('/api/game/uninstall-full', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ force: true }),
    });
    expect(badUninst2.status).toBe(400);
  });

  it('P0-07 + P1-07: Tier 1 热更新同步刷新 .itemforge-manifest.json 且非强制卸载无 409 并清理运行期残留', async () => {
    const hotRoot = path.join(tmpRoot, 'hot-update-case');
    const gameDir = path.join(hotRoot, 'Game');
    const payloadV1 = path.join(hotRoot, 'payload-v1');
    const payloadV2 = path.join(hotRoot, 'payload-v2');
    const validPeV1 = Buffer.from('MZ' + '1'.repeat(120) + 'ItemForge v1.1.0');
    const validPeV2 = Buffer.from('MZ' + '2'.repeat(140) + 'ItemForge v1.1.1');
    await fs.mkdir(gameDir, { recursive: true });
    await fs.writeFile(path.join(gameDir, 'PummelParty.exe'), validPeV1);
    for (const [dir, pe, itemName] of [
      [payloadV1, validPeV1, '旧道具'],
      [payloadV2, validPeV2, '热更道具'],
    ] as const) {
      await fs.mkdir(path.join(dir, 'BepInEx', 'core'), { recursive: true });
      await fs.mkdir(path.join(dir, 'ItemForge', 'icons'), { recursive: true });
      await fs.writeFile(path.join(dir, 'winhttp.dll'), pe);
      await fs.writeFile(path.join(dir, 'doorstop_config.ini'), '[General]\nenabled=true\n');
      await fs.writeFile(path.join(dir, 'BepInEx', 'core', 'BepInEx.dll'), pe);
      await fs.writeFile(path.join(dir, 'ItemForge', 'ItemForge.dll'), pe);
      await fs.writeFile(path.join(dir, 'ItemForge', 'items.json'), JSON.stringify([{ id: 900000001, name: itemName, kind: 'chicken_curse' }]));
      await fs.writeFile(path.join(dir, 'ItemForge', 'config.json'), JSON.stringify({ sandboxEnabled: false }));
    }

    const hotStorage = new WorkspaceStorage({ dataDir: path.join(hotRoot, 'data') });
    const hotSync = new GameSyncService(hotStorage, {
      bundledDllPath: path.join(payloadV1, 'ItemForge', 'ItemForge.dll'),
      bundledIconsDir: path.join(payloadV1, 'ItemForge', 'icons'),
      bundledPayloadDir: payloadV1,
    });
    const hotApp = createApp({ storage: hotStorage, gameSync: hotSync });
    await hotApp.request('/api/config', {
      method: 'PATCH',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ gamePath: gameDir }),
    });

    // 首次安装 v1
    expect((await hotApp.request('/api/game/install-full', { method: 'POST', body: JSON.stringify({}) })).status).toBe(200);
    // 模拟运行期产生的伴生存档 turn-saves.json 与 .itemforge-sync-manifest.json
    const pluginDir = path.join(gameDir, 'BepInEx', 'plugins', 'ItemForge');
    await fs.writeFile(path.join(pluginDir, 'turn-saves.json'), '{"entries":[]}');
    await fs.writeFile(path.join(pluginDir, '.itemforge-sync-manifest.json'), '{"icons":[],"customIcons":[]}');

    // 应用 Tier 1 热更新 v2（DLL + items.json + 刷新 manifest）
    const cfg = (await hotStorage.readWorkspace()).config;
    const hotRes = await hotSync.applyRemoteModPayload(payloadV2, cfg);
    expect(hotRes.deployedToGame).toBe(true);
    expect(hotRes.updatedFiles).toBeGreaterThanOrEqual(2);
    const updatedItems = JSON.parse(await fs.readFile(path.join(pluginDir, 'items.json'), 'utf8'));
    expect(updatedItems[0].name).toBe('热更道具');

    // 关键验证：热更后直接执行非强制卸载（force: false）必须 200 成功，绝不报 409，且清理 turn-saves.json
    const uninstRes = await hotApp.request('/api/game/uninstall-full', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ force: false }),
    });
    expect(uninstRes.status).toBe(200);
    await expect(fs.stat(path.join(pluginDir, 'turn-saves.json'))).rejects.toThrow();
    await expect(fs.stat(path.join(pluginDir, '.itemforge-sync-manifest.json'))).rejects.toThrow();
  });

  it('P1-09 + P1-13 + P2-03: 损坏 workspace.json 自动隔离自愈、僵死锁自动回收、通用 MIME PNG 上传与套牌撤销原因', async () => {
    // 1. 写入损坏 workspace.json -> 读取不应 500，而应隔离备份并重建 48 件默认库
    const corruptDataDir = path.join(tmpRoot, 'corrupt-ws-data');
    await fs.mkdir(corruptDataDir, { recursive: true });
    await fs.writeFile(path.join(corruptDataDir, 'workspace.json'), '{ BROKEN_JSON !!!', 'utf8');
    const cStorage = new WorkspaceStorage({ dataDir: corruptDataDir });
    const cApp = createApp({ storage: cStorage, gameSync: new GameSyncService(cStorage, { bundledDllPath: fakeDllPath }) });
    const itemsRes = await cApp.request('/api/items');
    expect(itemsRes.status).toBe(200);
    const itemsJson = await itemsRes.json();
    expect(itemsJson.items.length).toBe(BUILTIN_ITEMS.length);
    const dirEntries = await fs.readdir(corruptDataDir);
    expect(dirEntries.some((f) => f.startsWith('workspace.json.corrupt.'))).toBe(true);

    // 2. 放置已退出进程的僵死锁 -> 写操作自动回收锁并成功
    await fs.writeFile(
      path.join(corruptDataDir, '.workspace-operation.lock'),
      JSON.stringify({ pid: 999999, startedAt: new Date(Date.now() - 60000).toISOString() })
    );
    const presetRes = await cApp.request(`/api/presets/${BUILTIN_PRESETS[1].id}/apply`, { method: 'POST' });
    expect(presetRes.status).toBe(200);
    const undoRes = await (await cApp.request('/api/workspace/undo')).json();
    expect(undoRes.available).toBe(true);
    expect(undoRes.reason).toContain(BUILTIN_PRESETS[1].name);

    // 3. P1-13: application/octet-stream 与空 MIME 的合法 PNG 可上传成功，伪造非 PNG 字节仍被拒绝
    const okOctet = await cApp.request(`/api/items/${BUILTIN_ITEMS[0].id}/icon`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ dataUrl: `data:application/octet-stream;base64,${VALID_PNG_BASE64}` }),
    });
    expect(okOctet.status).toBe(200);
    const badMagic = await cApp.request(`/api/items/${BUILTIN_ITEMS[0].id}/icon`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ dataUrl: `data:application/octet-stream;base64,${Buffer.from('NOT_A_PNG').toString('base64')}` }),
    });
    expect(badMagic.status).toBe(400);
  });

  it('R-05: 桌面壳会话令牌 (ITEMFORGE_SESSION_TOKEN) 注入 HTML 并在写接口强制校验 X-ItemForge-Token', async () => {
    const tokRoot = path.join(tmpRoot, 'session-token-case');
    const tokDist = path.join(tokRoot, 'dist');
    await fs.mkdir(tokDist, { recursive: true });
    await fs.writeFile(path.join(tokDist, 'index.html'), '<!doctype html><html><head><title>t</title></head><body>ok</body></html>');

    const secretToken = 'a1b2c3d4e5f60718293a4b5c6d7e8f90';
    const tokStorage = new WorkspaceStorage({ dataDir: path.join(tokRoot, 'data') });
    const tokApp = createApp({
      storage: tokStorage,
      gameSync: new GameSyncService(tokStorage, { bundledDllPath: fakeDllPath }),
      distDir: tokDist,
      sessionToken: secretToken,
    });

    // GET index.html 自动注入 meta 标签
    const html = await (await tokApp.request('/')).text();
    expect(html).toContain(`<meta name="itemforge-token" content="${secretToken}" />`);

    // GET 接口正常放行
    expect((await tokApp.request('/api/health')).status).toBe(200);
    expect((await (await tokApp.request('/api/health')).json()).version).toBe(LOCAL_APP_VERSION);

    // 无令牌或错误令牌的写请求被 403 拒绝
    const noTokenRes = await tokApp.request('/api/config', {
      method: 'PATCH',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ autoBackup: false }),
    });
    expect(noTokenRes.status).toBe(403);

    const wrongTokenRes = await tokApp.request('/api/config', {
      method: 'PATCH',
      headers: { 'Content-Type': 'application/json', 'X-ItemForge-Token': 'wrong-token' },
      body: JSON.stringify({ autoBackup: false }),
    });
    expect(wrongTokenRes.status).toBe(403);

    // 携带正确令牌的写请求成功通过
    const okTokenRes = await tokApp.request('/api/config', {
      method: 'PATCH',
      headers: { 'Content-Type': 'application/json', 'X-ItemForge-Token': secretToken },
      body: JSON.stringify({ autoBackup: false }),
    });
    expect(okTokenRes.status).toBe(200);
    expect((await okTokenRes.json()).config.autoBackup).toBe(false);
  });

  it('v1.2 可选扩展玩法配置四点一线：默认关闭，开启保存后写入游戏 config.json 并参与差异检测', async () => {
    const initial = (await (await app.request('/api/config')).json()) as {
      config: { landlordModeEnabled: boolean; roamingShopEnabled: boolean };
    };
    expect(initial.config.landlordModeEnabled).toBe(false);
    expect(initial.config.roamingShopEnabled).toBe(false);

    const patchRes = await app.request('/api/config', {
      method: 'PATCH',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ landlordModeEnabled: true, roamingShopEnabled: true }),
    });
    expect(patchRes.status).toBe(200);
    const patched = (await patchRes.json()) as {
      config: { landlordModeEnabled: boolean; roamingShopEnabled: boolean };
    };
    expect(patched.config.landlordModeEnabled).toBe(true);
    expect(patched.config.roamingShopEnabled).toBe(true);

    // 同步至游戏目录并核验 config.json 真实落盘
    const syncRes = await app.request('/api/game/sync', { method: 'POST' });
    expect(syncRes.status).toBe(200);
    const writtenConfig = JSON.parse(
      await fs.readFile(path.join(fakeGameDir, 'BepInEx', 'plugins', 'ItemForge', 'config.json'), 'utf8')
    ) as { landlordModeEnabled: boolean; roamingShopEnabled: boolean };
    expect(writtenConfig.landlordModeEnabled).toBe(true);
    expect(writtenConfig.roamingShopEnabled).toBe(true);

    // 修改回 false 后，差异检查应检出 config.json 漂移
    const revertRes = await app.request('/api/config', {
      method: 'PATCH',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ landlordModeEnabled: false }),
    });
    expect(revertRes.status).toBe(200);
    const driftStatus = (await (await app.request('/api/game/status')).json()) as {
      status: { inSync: boolean; diff: { runtime: Array<{ name: string }> } };
    };
    expect(driftStatus.status.inSync).toBe(false);
    expect(driftStatus.status.diff.runtime.map((e) => e.name)).toContain('config.json');
  });

  it('v1.2.1 Layer 4 加密金库：IFPK1 (AES-256-GCM) 与 IFDT1 (items.ifdat) 加解密闭环及 1 字节篡改拦截', () => {
    const plainZip = Buffer.from('PK\x03\x04mock-zip-payload-itemforge-v121', 'binary');
    const pkg = encryptIfPkg(plainZip);
    expect(isIfPkgBuffer(pkg)).toBe(true);
    expect(pkg.subarray(0, 5).toString('ascii')).toBe('IFPK1');
    expect(pkg.includes(plainZip)).toBe(false);
    expect(decryptIfPkg(pkg).equals(plainZip)).toBe(true);

    // 任意翻转密文 1 字节必须被 GCM AuthTag 拒绝
    const tampered = Buffer.from(pkg);
    tampered[tampered.length - 1] ^= 0x01;
    expect(() => decryptIfPkg(tampered)).toThrow(/完整性校验失败/);

    // items.ifdat 编码/解码闭环与魔数校验
    const sampleJson = JSON.stringify([{ id: 900000001, name: '彩虹拳头' }]);
    const dat = encodeItemsIfDat(sampleJson);
    expect(dat.subarray(0, 5).toString('ascii')).toBe('IFDT1');
    expect(dat.includes(Buffer.from('彩虹拳头', 'utf8'))).toBe(false);
    expect(decodeItemsIfDat(dat)).toBe(sampleJson);
    expect(() => decodeItemsIfDat(Buffer.from('NOT_IFDT_FILE'))).toThrow(/头部校验失败/);
  });

  it('v1.2.1 Layer 3 内存内嵌前端托管：无磁盘 dist/ 时正常返回页面、注入令牌并阻断路径穿越', async () => {
    const memRoot = path.join(tmpRoot, 'embedded-dist-case');
    const memStorage = new WorkspaceStorage({ dataDir: path.join(memRoot, 'data') });
    const secret = 'ff00ee11dd22cc33bb44aa5599668877';
    const memApp = createApp({
      storage: memStorage,
      gameSync: new GameSyncService(memStorage, { bundledDllPath: fakeDllPath }),
      distDir: path.join(memRoot, 'non-existent-dist'),
      sessionToken: secret,
      embeddedDist: {
        'index.html': {
          mime: 'text/html; charset=utf-8',
          b64: Buffer.from('<!doctype html><html><head><title>mem</title></head><body>ok</body></html>', 'utf8').toString('base64'),
        },
        'assets/app.js': {
          mime: 'application/javascript; charset=utf-8',
          b64: Buffer.from('console.log("obf");', 'utf8').toString('base64'),
        },
      },
    });

    const htmlRes = await memApp.request('/');
    expect(htmlRes.status).toBe(200);
    expect(await htmlRes.text()).toContain(`<meta name="itemforge-token" content="${secret}" />`);

    const jsRes = await memApp.request('/assets/app.js');
    expect(jsRes.status).toBe(200);
    expect(await jsRes.text()).toContain('obf');

    const badTraversal = await memApp.request('/..%5Csecret.txt');
    expect(badTraversal.status).toBe(403);
  });

  it('v1.2.1 Layer 2 加固金库同步：游戏目录写入加密 items.ifdat、清除旧明文 items.json、零裸默认 PNG 且保留自定义 PNG', async () => {
    const hRoot = path.join(tmpRoot, 'hardened-vault-sync');
    const hPayload = path.join(hRoot, 'payload');
    const hGame = path.join(hRoot, 'game');
    const hData = path.join(hRoot, 'data');

    // 构造无明文 items.json、无默认 icons/*.png 的加固载荷目录
    await fs.mkdir(path.join(hPayload, 'BepInEx', 'core'), { recursive: true });
    await fs.mkdir(path.join(hPayload, 'ItemForge'), { recursive: true });
    const dllBuf = Buffer.concat([Buffer.from('MZ'), Buffer.alloc(128, 0x55), Buffer.from('ItemForge v1.2.1', 'utf8')]);
    await fs.writeFile(path.join(hPayload, 'winhttp.dll'), dllBuf);
    await fs.writeFile(path.join(hPayload, 'BepInEx', 'core', 'BepInEx.dll'), dllBuf);
    await fs.writeFile(path.join(hPayload, 'ItemForge', 'ItemForge.dll'), dllBuf);
    await fs.writeFile(path.join(hPayload, 'ItemForge', 'config.json'), JSON.stringify({ author: '春风肩上停', communityText: 't', creditSuffix: 'c', banner: true, sandboxEnabled: false, landlordModeEnabled: false, roamingShopEnabled: false }));

    await fs.mkdir(path.join(hGame, 'BepInEx', 'plugins', 'ItemForge', 'icons'), { recursive: true });
    await fs.writeFile(path.join(hGame, 'PummelParty.exe'), 'exe');
    // 预设旧版明文 items.json 验证同步时会被自动清除
    await fs.writeFile(path.join(hGame, 'BepInEx', 'plugins', 'ItemForge', 'items.json'), '[]');

    const hStorage = new WorkspaceStorage({ dataDir: hData });
    const hSync = new GameSyncService(hStorage, {
      bundledDllPath: path.join(hPayload, 'ItemForge', 'ItemForge.dll'),
      bundledIconsDir: path.join(hPayload, 'ItemForge', 'icons'),
      bundledPayloadDir: hPayload,
    });
    const hApp = createApp({ storage: hStorage, gameSync: hSync });

    await hApp.request('/api/config', {
      method: 'PATCH',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ gamePath: hGame }),
    });
    const installRes = await hApp.request('/api/game/install-full', { method: 'POST' });
    expect(installRes.status).toBe(200);

    // 上传 1 张用户自定义图标
    const uploadRes = await hApp.request(`/api/items/${BUILTIN_ITEMS[0].id}/icon`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ dataUrl: `data:image/png;base64,${VALID_PNG_BASE64}` }),
    });
    expect(uploadRes.status).toBe(200);

    const syncRes = await hApp.request('/api/game/sync', { method: 'POST' });
    expect(syncRes.status).toBe(200);

    const pluginDir = path.join(hGame, 'BepInEx', 'plugins', 'ItemForge');
    const ifdatBytes = await fs.readFile(path.join(pluginDir, 'items.ifdat'));
    expect(ifdatBytes.subarray(0, 5).toString('ascii')).toBe('IFDT1');
    const decoded = JSON.parse(decodeItemsIfDat(ifdatBytes)) as Array<{ id: number }>;
    expect(decoded.length).toBe(BUILTIN_ITEMS.length);

    // 旧明文 items.json 已被清除，且 icons/ 目录仅有 1 张用户自定义 PNG（零 48 张裸默认 PNG）
    await expect(fs.access(path.join(pluginDir, 'items.json'))).rejects.toThrow();
    const iconsOnDisk = await fs.readdir(path.join(pluginDir, 'icons'));
    expect(iconsOnDisk).toEqual([`${BUILTIN_ITEMS[0].id}.png`]);

    // 同步完成后状态为 100% 就绪一致
    const statusJson = (await (await hApp.request('/api/game/status')).json()) as {
      status: { inSync: boolean; synchronizationReady: boolean };
    };
    expect(statusJson.status.inSync).toBe(true);
    expect(statusJson.status.synchronizationReady).toBe(true);

    // 强制卸载后连带 items.ifdat 一并清空
    const uninstRes = await hApp.request('/api/game/uninstall-full', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ force: true }),
    });
    expect(uninstRes.status).toBe(200);
    await expect(fs.access(path.join(pluginDir, 'items.ifdat'))).rejects.toThrow();
  });

  it('sfxVolume 音效音量四点一线与一键导出脱敏诊断报告 (/api/diagnostics/export)', async () => {
    const initial = (await (await app.request('/api/config')).json()) as {
      config: { sfxVolume: number };
    };
    expect(initial.config.sfxVolume).toBeCloseTo(0.55, 2);

    const patchRes = await app.request('/api/config', {
      method: 'PATCH',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ sfxVolume: 0.25 }),
    });
    expect(patchRes.status).toBe(200);
    expect(((await patchRes.json()) as { config: { sfxVolume: number } }).config.sfxVolume).toBeCloseTo(0.25, 2);

    const syncRes = await app.request('/api/game/sync', { method: 'POST' });
    expect(syncRes.status).toBe(200);
    const writtenConfig = JSON.parse(
      await fs.readFile(path.join(fakeGameDir, 'BepInEx', 'plugins', 'ItemForge', 'config.json'), 'utf8')
    ) as { sfxVolume: number };
    expect(writtenConfig.sfxVolume).toBeCloseTo(0.25, 2);

    // 写入模拟 Mod 飞行黑匣子日志与 BepInEx 日志（含待脱敏本机路径）
    await fs.writeFile(
      path.join(fakeGameDir, 'BepInEx', 'plugins', 'ItemForge', 'diagnostics.log'),
      '[12:00:00][T2][Host][ReaperGuard] Skip unowned reaper popup at Node#12\nC:\\Users\\TestSecretUser\\Desktop\\test.txt\n',
      'utf8'
    );
    await fs.writeFile(
      path.join(fakeGameDir, 'BepInEx', 'LogOutput.log'),
      '[Info : ItemForge] Ready\n',
      'utf8'
    );

    const diagRes = await app.request('/api/diagnostics/export');
    expect(diagRes.status).toBe(200);
    const diag = (await diagRes.json()) as {
      filename: string;
      content: string;
      sources: Array<{ name: string; found: boolean; lines: number }>;
    };
    expect(diag.filename).toMatch(/^ItemForge-Diagnostics-\d{8}-\d{6}\.txt$/);
    expect(diag.content).toContain('[ReaperGuard] Skip unowned reaper popup at Node#12');
    expect(diag.content).toContain('[Info : ItemForge] Ready');
    expect(diag.content).not.toContain('TestSecretUser');
    expect(diag.content).toContain('C:\\Users\\<USER>\\Desktop\\test.txt');
    expect(diag.sources.find((s) => s.name === 'ItemForge/diagnostics.log')?.found).toBe(true);
    expect(diag.sources.find((s) => s.name === 'BepInEx/LogOutput.log')?.found).toBe(true);

    // download=1 返回可下载纯文本响应头
    const dlRes = await app.request('/api/diagnostics/export?download=1');
    expect(dlRes.status).toBe(200);
    expect(dlRes.headers.get('content-disposition')).toContain('attachment; filename="ItemForge-Diagnostics-');
  });

  it('一步到位安装闭环：加固模式 install-full 自动同步 items.ifdat 与自定义配置，无需再点第二遍写入即 inSync=true', async () => {
    const oneRoot = path.join(tmpRoot, 'one-step-install');
    const onePayload = path.join(oneRoot, 'payload');
    const oneGame = path.join(oneRoot, 'game');
    const oneData = path.join(oneRoot, 'data');

    await fs.mkdir(path.join(onePayload, 'BepInEx', 'core'), { recursive: true });
    await fs.mkdir(path.join(onePayload, 'ItemForge'), { recursive: true });
    const dllBuf = Buffer.concat([Buffer.from('MZ'), Buffer.alloc(128, 0x66), Buffer.from('ItemForge v1.2.3', 'utf8')]);
    await fs.writeFile(path.join(onePayload, 'winhttp.dll'), dllBuf);
    await fs.writeFile(path.join(onePayload, 'BepInEx', 'core', 'BepInEx.dll'), dllBuf);
    await fs.writeFile(path.join(onePayload, 'ItemForge', 'ItemForge.dll'), dllBuf);
    await fs.writeFile(
      path.join(onePayload, 'ItemForge', 'config.json'),
      JSON.stringify({ author: '春风肩上停', communityText: 't', creditSuffix: '', banner: true, sandboxEnabled: false, landlordModeEnabled: false, roamingShopEnabled: false, sfxVolume: 0.55 })
    );

    await fs.mkdir(oneGame, { recursive: true });
    await fs.writeFile(path.join(oneGame, 'PummelParty.exe'), 'exe');

    const oneStorage = new WorkspaceStorage({ dataDir: oneData });
    const oneSync = new GameSyncService(oneStorage, {
      bundledDllPath: path.join(onePayload, 'ItemForge', 'ItemForge.dll'),
      bundledPayloadDir: onePayload,
    });
    const oneApp = createApp({ storage: oneStorage, gameSync: oneSync });

    // 先在工坊改好游戏目录、大富翁开关与音效音量
    await oneApp.request('/api/config', {
      method: 'PATCH',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ gamePath: oneGame, landlordModeEnabled: true, sfxVolume: 0.35 }),
    });

    // 仅点一次 install-full，不调用 /api/game/sync
    const installRes = await oneApp.request('/api/game/install-full', { method: 'POST' });
    expect(installRes.status).toBe(200);
    const installJson = (await installRes.json()) as { receipt: { ok: boolean; autoSynced: boolean } };
    expect(installJson.receipt.autoSynced).toBe(true);

    // 紧接着查状态：必须直接 inSync=true & synchronizationReady=true，且游戏 config.json 已带用户刚改的 0.35 音量！
    const statusJson = (await (await oneApp.request('/api/game/status')).json()) as {
      status: { inSync: boolean; synchronizationReady: boolean; diff: { added: unknown[]; modified: unknown[]; runtime: unknown[] } };
    };
    expect(statusJson.status.inSync).toBe(true);
    expect(statusJson.status.synchronizationReady).toBe(true);
    expect(statusJson.status.diff.runtime).toEqual([]);

    const gameCfg = JSON.parse(
      await fs.readFile(path.join(oneGame, 'BepInEx', 'plugins', 'ItemForge', 'config.json'), 'utf8')
    ) as { landlordModeEnabled: boolean; sfxVolume: number };
    expect(gameCfg.landlordModeEnabled).toBe(true);
    expect(gameCfg.sfxVolume).toBeCloseTo(0.35, 2);

    // 且因为 manifest 同步刷新了哈希，直接非强制安全卸载仍返回 200（无 409 误拦）
    const uninstRes = await oneApp.request('/api/game/uninstall-full', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ force: false }),
    });
    expect(uninstRes.status).toBe(200);
  });

  it('远端更新网络兼容性：错误码细化、Windows 原生栈兜底、GitHub 备用源与镜像下载回退', async () => {
    // 1. 错误码展开（杜绝只显示模糊的 fetch failed）
    const timeoutErr = Object.assign(new TypeError('fetch failed'), {
      cause: Object.assign(new Error('Connect Timeout Error'), { code: 'UND_ERR_CONNECT_TIMEOUT' }),
    });
    expect(formatNetworkError(timeoutErr)).toMatch(/连接超时.*UND_ERR_CONNECT_TIMEOUT/);

    const certErr = Object.assign(new TypeError('fetch failed'), {
      cause: Object.assign(new Error('unable to verify the first certificate'), { code: 'UNABLE_TO_VERIFY_LEAF_SIGNATURE' }),
    });
    expect(formatNetworkError(certErr)).toMatch(/HTTPS 证书.*UNABLE_TO_VERIFY_LEAF_SIGNATURE/);

    const dnsErr = Object.assign(new TypeError('fetch failed'), {
      cause: Object.assign(new Error('getaddrinfo ENOTFOUND gitee.com'), { code: 'ENOTFOUND' }),
    });
    expect(formatNetworkError(dnsErr)).toMatch(/域名解析失败.*ENOTFOUND/);

    // 2. 官方双源白名单：允许 Gitee + GitHub 官方仓，拒绝其他域名
    expect(
      assertTrustedReleaseUrl(`${GITHUB_RELEASE_REPO_BASE}/releases/download/v9.2.0/ItemForge-Payload_9.2.0.ifpkg`).hostname
    ).toBe('github.com');
    expect(() => assertTrustedReleaseUrl('https://github.com/other/repo/releases/download/v1.0.0/a.exe')).toThrow();

    // 3. Node fetch 抛代理/网络异常时自动触发 nativeFallback 兜底成功拿清单
    const fakeSha = 'c'.repeat(64);
    let nativeCalls = 0;
    const svcNative = new RemoteUpdateService({
      dataDir: path.join(tmpRoot, 'net-native-data'),
      fetchImpl: async () => {
        throw timeoutErr;
      },
      nativeFallback: async () => {
        nativeCalls++;
        return {
          status: 200,
          body: Buffer.from(
            JSON.stringify({
              appVersion: '9.2.0',
              modVersion: '9.2.0',
              appDownloadUrl: `${RELEASE_REPO_BASE}/releases/download/v9.2.0/ItemForgeStudio_9.2.0_x64-setup.exe`,
              appSha256: fakeSha,
              payloadDownloadUrl: `${RELEASE_REPO_BASE}/releases/download/v9.2.0/ItemForge-Payload_9.2.0.ifpkg`,
              payloadSha256: fakeSha,
            }),
            'utf8'
          ),
        };
      },
      enableGithubFallback: false,
    });
    const stNative = await svcNative.checkStatus('');
    expect(nativeCalls).toBe(1);
    expect(stNative.remoteChecked).toBe(true);
    expect(stNative.remoteError).toBeNull();
    expect(stNative.hasAppUpdate).toBe(true);

    // 4. Gitee 主源不可达时自动切换 GitHub Release 备用源并解析 SHA256SUMS.txt
    const ghExeSha = 'd'.repeat(64);
    const ghPkgSha = 'e'.repeat(64);
    const ghMockFetch: typeof fetch = async (input) => {
      const u = String(input);
      if (u.startsWith(RELEASE_REPO_BASE)) {
        throw dnsErr;
      }
      if (u === GITHUB_LATEST_RELEASE_API) {
        return new Response(
          JSON.stringify({
            tag_name: 'v9.3.0',
            published_at: '2026-12-17T12:00:00Z',
            body: '## v9.3.0\n- 增强网络兼容性',
            assets: [
              { name: 'SHA256SUMS.txt', browser_download_url: `${GITHUB_RELEASE_REPO_BASE}/releases/download/v9.3.0/SHA256SUMS.txt` },
              { name: 'ItemForgeStudio_9.3.0_x64-setup.exe', browser_download_url: `${GITHUB_RELEASE_REPO_BASE}/releases/download/v9.3.0/ItemForgeStudio_9.3.0_x64-setup.exe` },
              { name: 'ItemForge-Payload_9.3.0.ifpkg', browser_download_url: `${GITHUB_RELEASE_REPO_BASE}/releases/download/v9.3.0/ItemForge-Payload_9.3.0.ifpkg` },
            ],
          }),
          { status: 200, headers: { 'Content-Type': 'application/json' } }
        );
      }
      if (u.endsWith('/SHA256SUMS.txt')) {
        return new Response(
          `${ghExeSha}  ItemForgeStudio_9.3.0_x64-setup.exe\r\n${ghPkgSha}  ItemForge-Payload_9.3.0.ifpkg\r\n`,
          { status: 200 }
        );
      }
      return new Response('not found', { status: 404 });
    };

    const svcGithub = new RemoteUpdateService({
      dataDir: path.join(tmpRoot, 'net-gh-data'),
      fetchImpl: ghMockFetch,
      enableGithubFallback: true,
    });
    const stGh = await svcGithub.checkStatus('');
    expect(stGh.remoteChecked).toBe(true);
    expect(stGh.remoteError).toBeNull();
    expect(stGh.hasAppUpdate).toBe(true);
    expect(stGh.hasModUpdate).toBe(true);
    expect(stGh.remoteManifest?.appVersion).toBe('9.3.0');
    expect(stGh.remoteManifest?.appDownloadUrl).toBe(`${GITHUB_RELEASE_REPO_BASE}/releases/download/v9.3.0/ItemForgeStudio_9.3.0_x64-setup.exe`);
    expect(stGh.remoteManifest?.payloadSha256).toBe(ghPkgSha);

    // 5. 两个源全失败时返回细化错误原因（含中文诊断 + 底层错误码，不再只显示 fetch failed）
    const svcAllFail = new RemoteUpdateService({
      dataDir: path.join(tmpRoot, 'net-fail-data'),
      fetchImpl: async () => {
        throw timeoutErr;
      },
      enableGithubFallback: true,
    });
    const stFail = await svcAllFail.checkStatus('');
    expect(stFail.remoteChecked).toBe(false);
    expect(stFail.remoteError).toMatch(/连接超时.*UND_ERR_CONNECT_TIMEOUT/);
  });

  it('v1.3.3 内存直读加密 payload.ifpkg 与杀软删除缓存 winhttp.dll 后自愈重解（一键安装永不变灰）', async () => {
    // 构造标准 STORE 模式 ZIP（含 CRC32），加密为 IFPK1 容器
    const crcTable = new Uint32Array(256);
    for (let i = 0; i < 256; i++) {
      let c = i;
      for (let k = 0; k < 8; k++) c = (c & 1) ? (0xedb88320 ^ (c >>> 1)) : (c >>> 1);
      crcTable[i] = c >>> 0;
    }
    const calcCrc = (buf: Buffer) => {
      let c = 0xffffffff;
      for (let i = 0; i < buf.length; i++) c = crcTable[(c ^ buf[i]) & 0xff] ^ (c >>> 8);
      return (c ^ 0xffffffff) >>> 0;
    };
    const buildStoreZip = (files: Array<{ name: string; data: Buffer }>): Buffer => {
      const locals: Buffer[] = [];
      const centrals: Buffer[] = [];
      let offset = 0;
      for (const f of files) {
        const nameBuf = Buffer.from(f.name, 'utf8');
        const crc = calcCrc(f.data);
        const lh = Buffer.alloc(30 + nameBuf.length);
        lh.writeUInt32LE(0x04034b50, 0);
        lh.writeUInt16LE(20, 4);
        lh.writeUInt16LE(0, 8); // store
        lh.writeUInt32LE(crc, 14);
        lh.writeUInt32LE(f.data.length, 18);
        lh.writeUInt32LE(f.data.length, 22);
        lh.writeUInt16LE(nameBuf.length, 26);
        nameBuf.copy(lh, 30);
        locals.push(lh, f.data);

        const ch = Buffer.alloc(46 + nameBuf.length);
        ch.writeUInt32LE(0x02014b50, 0);
        ch.writeUInt16LE(20, 4);
        ch.writeUInt16LE(20, 6);
        ch.writeUInt16LE(0, 10); // store
        ch.writeUInt32LE(crc, 16);
        ch.writeUInt32LE(f.data.length, 20);
        ch.writeUInt32LE(f.data.length, 24);
        ch.writeUInt16LE(nameBuf.length, 28);
        ch.writeUInt32LE(offset, 42);
        nameBuf.copy(ch, 46);
        centrals.push(ch);
        offset += lh.length + f.data.length;
      }
      const cdBuf = Buffer.concat(centrals);
      const eocd = Buffer.alloc(22);
      eocd.writeUInt32LE(0x06054b50, 0);
      eocd.writeUInt16LE(files.length, 8);
      eocd.writeUInt16LE(files.length, 10);
      eocd.writeUInt32LE(cdBuf.length, 12);
      eocd.writeUInt32LE(offset, 16);
      return Buffer.concat([...locals, cdBuf, eocd]);
    };

    const validPe = Buffer.concat([Buffer.from('MZ'), Buffer.alloc(126, 0x22)]);
    const rawZip = buildStoreZip([
      { name: 'winhttp.dll', data: validPe },
      { name: 'doorstop_config.ini', data: Buffer.from('[General]\nenabled=true\n', 'utf8') },
      { name: 'BepInEx/core/BepInEx.dll', data: validPe },
      { name: 'ItemForge/ItemForge.dll', data: validPe },
      { name: 'ItemForge/config.json', data: Buffer.from('{"author":"春风肩上停","banner":true}', 'utf8') },
    ]);
    const pkgBytes = encryptIfPkg(rawZip);
    const pkgPath = path.join(tmpRoot, 'resources', 'payload.ifpkg');
    await fs.mkdir(path.dirname(pkgPath), { recursive: true });
    await fs.writeFile(pkgPath, pkgBytes);

    // 1. 纯内存直读：磁盘不存在任何 unpacked resources/payload 目录，照样 bundledPayloadAvailable=true 且一步安装成功！
    const entries = readIfPkgOrZipEntries(pkgBytes);
    expect(entries.size).toBe(5);
    expect(entries.has('winhttp.dll')).toBe(true);

    const memGameDir = path.join(tmpRoot, 'MemPkgGame');
    await fs.mkdir(memGameDir, { recursive: true });
    await fs.writeFile(path.join(memGameDir, 'PummelParty.exe'), validPe);

    const memDataDir = path.join(tmpRoot, 'mem-pkg-data');
    const memStorage = new WorkspaceStorage({ dataDir: memDataDir });
    const memSync = new GameSyncService(memStorage, {
      bundledDllPath: path.join(tmpRoot, 'nonexistent-payload', 'ItemForge', 'ItemForge.dll'),
      bundledPayloadDir: path.join(tmpRoot, 'nonexistent-payload'),
      bundledPayloadPkgPath: pkgPath,
    });
    await memSync.warmPayloadPackage();

    const memApp = createApp({ storage: memStorage, gameSync: memSync });
    await memApp.request('/api/config', {
      method: 'PATCH',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ gamePath: memGameDir }),
    });

    const stBefore = (await (await memApp.request('/api/game/status')).json()).status;
    expect(stBefore.gamePathValid).toBe(true);
    expect(stBefore.bundledDllAvailable).toBe(true);
    expect(stBefore.bundledDllSize).toBe(validPe.length);
    expect(stBefore.bundledPayloadAvailable).toBe(true);
    // 确认 %APPDATA%/.runtime-payload 未被写入裸 winhttp.dll
    await expect(fs.access(path.join(memDataDir, '.runtime-payload', 'winhttp.dll'))).rejects.toThrow();

    const instRes = await memApp.request('/api/game/install-full', { method: 'POST', body: JSON.stringify({}) });
    expect(instRes.status).toBe(200);
    const instData = await instRes.json();
    expect(instData.receipt.installedFiles).toBe(5);
    expect(instData.receipt.autoSynced).toBe(true);
    expect(await fs.stat(path.join(memGameDir, 'winhttp.dll'))).toBeTruthy();
    expect(await fs.stat(path.join(memGameDir, 'BepInEx', 'core', 'BepInEx.dll'))).toBeTruthy();
    expect(await fs.stat(path.join(memGameDir, 'BepInEx', 'plugins', 'ItemForge', 'items.ifdat'))).toBeTruthy();

    // 2. 缓存自愈：模拟杀软单删 .runtime-payload/winhttp.dll（但保留 .runtime-payload.sha256 与 ItemForge.dll）
    const unpackedDir = await ensureUnpackedBundledPayload(pkgPath, memDataDir);
    expect(await getMissingPayloadCoreFiles(unpackedDir)).toEqual([]);
    await fs.unlink(path.join(unpackedDir, 'winhttp.dll'));
    expect(await getMissingPayloadCoreFiles(unpackedDir)).toEqual(['winhttp.dll']);
    // 再次调用 ensureUnpackedBundledPayload 必须检测到缺失并自动重解补回 winhttp.dll
    const healedDir = await ensureUnpackedBundledPayload(pkgPath, memDataDir);
    expect(await getMissingPayloadCoreFiles(healedDir)).toEqual([]);
  });
});
