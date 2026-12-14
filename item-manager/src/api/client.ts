import type {
  BatchItemAction,
  CreateItemInput,
  ForgeConfig,
  GameItemPayload,
  GameStatus,
  ItemDefinition,
  PresetDefinition,
  RemoteReleaseManifest,
  RemoteStatusResponse,
  SyncReceipt,
  UpdateConfigInput,
  UpdateItemInput,
  WorkspaceUndoStatus,
} from '@contracts/index.js';

export type { RemoteReleaseManifest, RemoteStatusResponse };

export class ApiError extends Error {
  readonly status: number;
  readonly details?: string[];

  constructor(message: string, status: number, details?: string[]) {
    const suffix = details && details.length > 0 ? `（${details.slice(0, 3).join('；')}）` : '';
    super(`${message}${suffix}`);
    this.status = status;
    this.details = details;
  }
}

function readSessionToken(): string {
  if (typeof document === 'undefined') return '';
  return document.querySelector<HTMLMetaElement>('meta[name="itemforge-token"]')?.content?.trim() ?? '';
}

async function request<T>(url: string, init?: RequestInit & { timeoutMs?: number }): Promise<T> {
  const { timeoutMs = 15000, ...fetchInit } = init ?? {};
  const controller = new AbortController();
  const timer = window.setTimeout(() => controller.abort(), timeoutMs);
  const sessionToken = readSessionToken();
  let res: Response;
  try {
    res = await fetch(url, {
      ...fetchInit,
      signal: fetchInit.signal ?? controller.signal,
      headers: {
        'Content-Type': 'application/json',
        ...(sessionToken ? { 'X-ItemForge-Token': sessionToken } : {}),
        ...(fetchInit.headers ?? {}),
      },
    });
  } catch (err: unknown) {
    if ((err as Error)?.name === 'AbortError') {
      throw new ApiError('请求超时，请检查本地工坊服务或网络状态后重试', 408);
    }
    throw err;
  } finally {
    window.clearTimeout(timer);
  }

  const text = await res.text();
  let data: unknown = null;
  if (text) {
    try {
      data = JSON.parse(text);
    } catch {
      throw new ApiError(`接口返回非 JSON 内容 (${res.status})`, res.status);
    }
  }

  if (!res.ok) {
    const errObj = data as { error?: string; details?: string[] } | null;
    throw new ApiError(errObj?.error || `请求失败 (${res.status})`, res.status, errObj?.details);
  }

  return data as T;
}

export const api = {
  getItems: () =>
    request<{ items: ItemDefinition[]; total: number; enabledCount: number }>('/api/items'),

  getUndoStatus: () => request<WorkspaceUndoStatus>('/api/workspace/undo'),

  undoWorkspaceChanges: () => request<{ ok: true }>('/api/workspace/undo', { method: 'POST' }),

  createItem: (input: CreateItemInput) =>
    request<{ item: ItemDefinition }>('/api/items', {
      method: 'POST',
      body: JSON.stringify(input),
    }),

  updateItem: (id: number, patch: UpdateItemInput) =>
    request<{ item: ItemDefinition }>(`/api/items/${id}`, {
      method: 'PATCH',
      body: JSON.stringify(patch),
    }),

  deleteItem: (id: number) =>
    request<{ ok: boolean; deletedId: number }>(`/api/items/${id}`, {
      method: 'DELETE',
    }),

  duplicateItem: (id: number) =>
    request<{ item: ItemDefinition }>(`/api/items/${id}/duplicate`, {
      method: 'POST',
    }),

  resetItem: (id: number) =>
    request<{ item: ItemDefinition }>(`/api/items/${id}/reset`, {
      method: 'POST',
    }),

  uploadIcon: (id: number, dataUrl: string) =>
    request<{ ok: boolean; item: ItemDefinition }>(`/api/items/${id}/icon`, {
      method: 'POST',
      body: JSON.stringify({ dataUrl }),
    }),

  deleteIcon: (id: number) =>
    request<{ ok: boolean; item: ItemDefinition | null }>(`/api/items/${id}/icon`, {
      method: 'DELETE',
    }),

  batchItems: (payload: BatchItemAction) =>
    request<{ ok: boolean; affected: number; total: number; enabledCount: number }>('/api/items/batch', {
      method: 'POST',
      body: JSON.stringify(payload),
    }),

  resetAllBuiltIn: () =>
    request<{ ok: boolean; total: number; enabledCount: number }>('/api/items/reset-all', {
      method: 'POST',
    }),

  importItems: (items: unknown[]) =>
    request<{ ok: boolean; added: number; updated: number; total: number }>('/api/items/import', {
      method: 'POST',
      body: JSON.stringify({ items }),
    }),

  exportItems: (scope: 'enabled' | 'all') =>
    request<{ scope: string; count: number; items: GameItemPayload[] }>(`/api/items/export?scope=${scope}`),

  getPresets: () => request<{ presets: PresetDefinition[] }>('/api/presets'),

  applyPreset: (presetId: string) =>
    request<{ ok: boolean; presetId: string; presetName: string; enabledCount: number }>(
      `/api/presets/${encodeURIComponent(presetId)}/apply`,
      { method: 'POST' }
    ),

  getConfig: () => request<{ config: ForgeConfig }>('/api/config'),

  updateConfig: (patch: UpdateConfigInput) =>
    request<{ config: ForgeConfig }>('/api/config', {
      method: 'PATCH',
      body: JSON.stringify(patch),
    }),

  getGameStatus: () => request<{ status: GameStatus }>('/api/game/status'),

  syncToGame: () =>
    request<{ receipt: SyncReceipt }>('/api/game/sync', {
      method: 'POST',
    }),

  importFromGame: () =>
    request<{ ok: boolean; sourcePath: string; added: number; updated: number; total: number }>(
      '/api/game/import-from-game',
      { method: 'POST' }
    ),

  deployDll: () =>
    request<{ receipt: { ok: boolean; targetPath: string; size: number; backedUp: boolean } }>(
      '/api/game/deploy-dll',
      { method: 'POST' }
    ),

  detectGamePath: () =>
    request<{ detected: string[]; recommended: string | null }>('/api/game/detect', {
      method: 'POST',
    }),

  installFullMod: (force = false) =>
    request<{ receipt: { ok: boolean; installedFiles: number; targetRoot: string; autoSynced?: boolean } }>(
      '/api/game/install-full',
      { method: 'POST', body: JSON.stringify({ force }) }
    ),

  uninstallFullMod: (force = false) =>
    request<{ receipt: { ok: boolean; removed: number; restored: number; retained: number } }>(
      '/api/game/uninstall-full',
      { method: 'POST', body: JSON.stringify({ force }) }
    ),

  rollbackBackup: (backupId: string) =>
    request<{ receipt: { ok: boolean; restoredItems: boolean; restoredConfig: boolean; restoredDll?: boolean } }>(
      `/api/game/rollback/${encodeURIComponent(backupId)}`,
      { method: 'POST' }
    ),

  exportDiagnostics: () =>
    request<{
      filename: string;
      content: string;
      sources: Array<{ name: string; found: boolean; lines: number }>;
    }>('/api/diagnostics/export'),

  getRemoteStatus: () => request<{ status: RemoteStatusResponse }>('/api/remote/status'),

  verifyPasscode: (passcode: string) =>
    request<{ ok: boolean; verified: boolean }>('/api/remote/verify-passcode', {
      method: 'POST',
      body: JSON.stringify({ passcode }),
    }),

  openJoinUrl: () =>
    request<{ ok: boolean; url: string }>('/api/remote/open-join-url', {
      method: 'POST',
    }),

  launchSteamGame: () =>
    request<{ ok: boolean }>('/api/remote/launch-steam', {
      method: 'POST',
    }),

  applyModUpdate: () =>
    request<{ ok: boolean; modVersion: string; deployedToGame: boolean; targetPath: string | null; message: string }>(
      '/api/remote/apply-mod-update',
      { method: 'POST', timeoutMs: 120000 }
    ),

  applyAppUpdate: () =>
    request<{ ok: boolean; appVersion: string; installerPath: string }>('/api/remote/apply-app-update', {
      method: 'POST',
      timeoutMs: 120000,
    }),
};
