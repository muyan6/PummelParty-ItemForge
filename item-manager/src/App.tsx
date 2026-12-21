import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  CATEGORY_META,
  EFFECT_METADATA,
  ITEM_CATEGORIES,
  ITEM_KINDS,
  ITEM_RARITIES,
  MAX_CUSTOM_ENABLED_ITEMS,
  MAX_GAME_ITEM_SLOTS,
  MODEL_TEMPLATES,
  NATIVE_GAME_ITEMS,
  RARITY_META,
  TARGET_META,
  type CreateItemInput,
  type ForgeConfig,
  type GameStatus,
  type ItemCategory,
  type ItemDefinition,
  type ItemRarity,
  type PresetDefinition,
  type UpdateConfigInput,
  type UpdateItemInput,
  type WorkspaceUndoStatus,
} from '@contracts/index.js';
import {
  AlertCircle,
  Box,
  Check,
  CheckCircle2,
  Clapperboard,
  Copy,
  Download,
  ExternalLink,
  FileJson,
  Gamepad2,
  HelpCircle,
  KeyRound,
  LayoutGrid,
  List,
  MessageCircle,
  Pencil,
  Plus,
  RefreshCw,
  RotateCcw,
  Search,
  Settings,
  Sparkles,
  Trash2,
  UploadCloud,
  X,
} from 'lucide-react';
import { api, ApiError, type RemoteStatusResponse } from './api/client';
import { ItemIconBadge } from './components/ItemIconBadge';
import { ItemEditorDrawer } from './components/ItemEditorDrawer';
import { ImportExportModal } from './components/ImportExportModal';
import { PresetsPanel } from './components/PresetsPanel';
import { SyncPanel } from './components/SyncPanel';
import { SettingsPanel } from './components/SettingsPanel';
import { UpdateModal } from './components/UpdateModal';
import { WelcomeGuideModal, extractQqGroup } from './components/WelcomeGuideModal';

type NavTab = 'items' | 'presets' | 'sync' | 'settings';
type ViewMode = 'grid' | 'table';
type StatusFilter = 'all' | 'enabled' | 'disabled' | 'weapon_cache' | 'normal_pool' | 'custom';

interface ToastMessage {
  id: number;
  text: string;
  type: 'success' | 'error';
}

export function App() {
  const [tab, setTab] = useState<NavTab>('items');
  const [items, setItems] = useState<ItemDefinition[]>([]);
  const [presets, setPresets] = useState<PresetDefinition[]>([]);
  const [config, setConfig] = useState<ForgeConfig | null>(null);
  const [gameStatus, setGameStatus] = useState<GameStatus | null>(null);
  const [undoStatus, setUndoStatus] = useState<WorkspaceUndoStatus>({ available: false, createdAt: null, reason: null });

  const [loading, setLoading] = useState(true);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const mutationActive = useRef(false);
  const [iconVersion, setIconVersion] = useState(1);

  const [search, setSearch] = useState('');
  const [categoryFilter, setCategoryFilter] = useState<ItemCategory | 'all'>('all');
  const [rarityFilter, setRarityFilter] = useState<ItemRarity | 'all'>('all');
  const [statusFilter, setStatusFilter] = useState<StatusFilter>('all');
  const [viewMode, setViewMode] = useState<ViewMode>('grid');
  const [selectedIds, setSelectedIds] = useState<Set<number>>(new Set());
  const [updateError, setUpdateError] = useState<string | null>(null);
  const configRef = useRef<ForgeConfig | null>(null);

  const [editorOpen, setEditorOpen] = useState(false);
  const [editorMode, setEditorMode] = useState<'create' | 'edit'>('create');
  const [editingItem, setEditingItem] = useState<ItemDefinition | null>(null);
  const [importModalOpen, setImportModalOpen] = useState(false);
  const [remoteStatus, setRemoteStatus] = useState<RemoteStatusResponse | null>(null);
  const [checkingUpdate, setCheckingUpdate] = useState(false);
  const [guideOpen, setGuideOpen] = useState(false);
  const [updateModalOpen, setUpdateModalOpen] = useState(false);
  const guideCheckedRef = useRef(false);
  const updateShownRef = useRef(false);
  const [footerCopied, setFooterCopied] = useState(false);

  const [toasts, setToasts] = useState<ToastMessage[]>([]);
  const toastTimersRef = useRef<Map<number, number>>(new Map());

  useEffect(() => {
    const timers = toastTimersRef.current;
    return () => {
      for (const timerId of timers.values()) {
        window.clearTimeout(timerId);
      }
      timers.clear();
    };
  }, []);

  const notify = useCallback((text: string, type: 'success' | 'error' = 'success') => {
    const id = Date.now() + Math.random();
    const durationMs = type === 'error' ? 5200 : 3800;
    setToasts((prev) => {
      const existing = prev.find((t) => t.text === text && t.type === type);
      if (existing) {
        const oldTimer = toastTimersRef.current.get(existing.id);
        if (oldTimer !== undefined) {
          window.clearTimeout(oldTimer);
          toastTimersRef.current.delete(existing.id);
        }
        return [...prev.filter((t) => t.id !== existing.id), { id, text, type }];
      }
      const trimmed = prev.slice(-2);
      for (const dropped of prev.slice(0, Math.max(0, prev.length - 2))) {
        const oldTimer = toastTimersRef.current.get(dropped.id);
        if (oldTimer !== undefined) {
          window.clearTimeout(oldTimer);
          toastTimersRef.current.delete(dropped.id);
        }
      }
      return [...trimmed, { id, text, type }];
    });
    const timer = window.setTimeout(() => {
      toastTimersRef.current.delete(id);
      setToasts((prev) => prev.filter((t) => t.id !== id));
    }, durationMs);
    toastTimersRef.current.set(id, timer);
  }, []);

  const refreshAll = useCallback(async () => {
    setLoadError(null);
    try {
      const [itemsRes, presetsRes, configRes, statusRes, undoRes] = await Promise.all([
        api.getItems(),
        api.getPresets(),
        api.getConfig(),
        api.getGameStatus(),
        api.getUndoStatus(),
      ]);
      setItems(itemsRes.items);
      setPresets(presetsRes.presets);
      setConfig(configRes.config);
      configRef.current = configRes.config;
      setGameStatus(statusRes.status);
      setUndoStatus(undoRes);
    } catch (err: unknown) {
      setLoadError((err as Error).message || '加载道具工坊数据失败');
    } finally {
      setLoading(false);
    }
  }, []);

  const refreshRemoteStatus = useCallback(async (manual = false) => {
    setCheckingUpdate(true);
    try {
      const res = await api.getRemoteStatus();
      setRemoteStatus(res.status);
      const hasAnyUpdate = Boolean((res.status.hasAppUpdate || res.status.hasModUpdate) && res.status.remoteManifest);
      if (hasAnyUpdate) {
        if (manual || !updateShownRef.current) {
          updateShownRef.current = true;
          setUpdateModalOpen(true);
          setGuideOpen(false);
        }
      } else if (!guideCheckedRef.current) {
        guideCheckedRef.current = true;
        // P1-14: 离线或远端暂不可达时，若本地已持久化 64 位暗号哈希则信任老用户，避免断网强弹新手引导
        const localHasVerifiedHash =
          /^[a-fA-F0-9]{64}$/.test((configRef.current?.communityVerifiedPasscodeHash ?? '').trim());
        const shouldSkipGuide = res.status.communityVerified || (!res.status.remoteChecked && localHasVerifiedHash);
        if (!shouldSkipGuide) {
          setGuideOpen(true);
        }
      }
      if (manual) {
        if (res.status.hasAppUpdate) {
          notify(`发现新版工坊客户端 v${res.status.remoteManifest?.appVersion}，已弹出升级窗口！`);
        } else if (res.status.hasModUpdate) {
          notify(`发现新版 Mod 引擎 v${res.status.remoteManifest?.modVersion}，已弹出热更新窗口！`);
        } else if (res.status.remoteChecked) {
          notify(`当前已是最新版（工坊 v${res.status.localAppVersion} · Mod v${res.status.localModVersion}）`);
        } else {
          notify(res.status.remoteError || '当前处于离线模式，已跳过远端更新检测', 'error');
        }
      }
    } catch (err: unknown) {
      if (!guideCheckedRef.current) {
        guideCheckedRef.current = true;
        const localHasVerifiedHash =
          /^[a-fA-F0-9]{64}$/.test((configRef.current?.communityVerifiedPasscodeHash ?? '').trim());
        if (!localHasVerifiedHash) {
          setGuideOpen(true);
        }
      }
      if (manual) {
        notify((err as Error).message || '检查更新失败', 'error');
      }
    } finally {
      setCheckingUpdate(false);
    }
  }, [notify]);

  const refreshStatusOnly = useCallback(async () => {
    try {
      const res = await api.getGameStatus();
      setGameStatus(res.status);
    } catch (err: unknown) {
      notify((err as Error).message || '刷新游戏状态失败', 'error');
    }
  }, [notify]);

  useEffect(() => {
    // 先加载配置（含本地已验证暗号哈希），再拉取远端状态，避免离线误弹新手引导
    void (async () => {
      await refreshAll();
      await refreshRemoteStatus(false);
    })();
  }, [refreshAll, refreshRemoteStatus]);

  // P2-04: 筛选条件变化时自动清理不可见条目的选中状态，防止批量操作误伤隐藏道具
  useEffect(() => {
    setSelectedIds(new Set());
  }, [search, categoryFilter, rarityFilter, statusFilter]);

  const filteredItems = useMemo(() => {
    const q = search.trim().toLowerCase();
    return items.filter((item) => {
      if (categoryFilter !== 'all' && item.category !== categoryFilter) return false;
      if (rarityFilter !== 'all' && item.rarity !== rarityFilter) return false;
      if (statusFilter === 'enabled' && !item.enabled) return false;
      if (statusFilter === 'disabled' && item.enabled) return false;
      if (statusFilter === 'weapon_cache' && !item.weaponSpaceItem) return false;
      if (statusFilter === 'normal_pool' && item.weaponSpaceItem) return false;
      if (statusFilter === 'custom' && item.builtIn) return false;
      if (q) {
        const effect = EFFECT_METADATA[item.kind];
        const haystack = `${item.name} ${item.desc} ${item.kind} ${effect?.label ?? ''} ${effect?.animBadge ?? ''} ${item.id} ${item.tags.join(' ')}`.toLowerCase();
        if (!haystack.includes(q)) return false;
      }
      return true;
    });
  }, [items, search, categoryFilter, rarityFilter, statusFilter]);

  const categoryCounts = useMemo(() => {
    const counts: Record<string, number> = { all: items.length };
    for (const c of ITEM_CATEGORIES) counts[c] = 0;
    for (const item of items) counts[item.category] = (counts[item.category] ?? 0) + 1;
    return counts;
  }, [items]);

  const enabledCount = useMemo(() => items.filter((i) => i.enabled).length, [items]);
  const pendingDiffCount = gameStatus
    ? gameStatus.diff.added.length + gameStatus.diff.modified.length + gameStatus.diff.removed.length + gameStatus.diff.runtime.length
    : 0;

  const runMutation = async (fn: () => Promise<void>, propagateError = false): Promise<boolean> => {
    if (mutationActive.current) {
      if (propagateError) throw new Error('上一个操作仍在进行，请稍后再试');
      return false;
    }
    mutationActive.current = true;
    setBusy(true);
    try {
      await fn();
      return true;
    } catch (err: unknown) {
      notify((err as Error).message || '操作失败', 'error');
      if (propagateError) throw err;
      return false;
    } finally {
      mutationActive.current = false;
      setBusy(false);
    }
  };

  const handleToggleItem = async (item: ItemDefinition) => {
    await runMutation(async () => {
      const res = await api.updateItem(item.id, { enabled: !item.enabled });
      setItems((prev) => prev.map((x) => (x.id === item.id ? res.item : x)));
      await refreshStatusOnly();
      notify(`${res.item.name} 已在工作区${res.item.enabled ? '启用' : '禁用'}，写入并重启游戏后加载`);
    });
  };

  const handleCreateItem = async (input: CreateItemInput) => {
    await runMutation(async () => {
      const res = await api.createItem(input);
      setItems((prev) => [res.item, ...prev]);
      await refreshStatusOnly();
      notify(`已打造新道具「${res.item.name}」(#${res.item.id})`);
    }, true);
  };

  const handleEditItem = async (id: number, patch: UpdateItemInput) => {
    await runMutation(async () => {
      const res = await api.updateItem(id, patch);
      setItems((prev) => prev.map((x) => (x.id === id ? res.item : x)));
      await refreshStatusOnly();
      notify(`已保存「${res.item.name}」改造`);
    }, true);
  };

  const handleDeleteItem = async (id: number) => {
    const name = items.find((item) => item.id === id)?.name ?? `#${id}`;
    if (busy || !window.confirm(`删除工作区自创道具「${name}」及其图标？可用“撤销上次工作区更改”恢复。`)) return false;
    return runMutation(async () => {
      await api.deleteItem(id);
      setItems((prev) => prev.filter((x) => x.id !== id));
      setSelectedIds((prev) => {
        const next = new Set(prev);
        next.delete(id);
        return next;
      });
      await refreshStatusOnly();
      setUndoStatus(await api.getUndoStatus());
      notify(`已移除自创道具 #${id}`);
    });
  };

  const handleDuplicateItem = async (item: ItemDefinition) => {
    await runMutation(async () => {
      const res = await api.duplicateItem(item.id);
      setItems((prev) => [res.item, ...prev]);
      await refreshStatusOnly();
      notify(`已复制生成「${res.item.name}」`);
    });
  };

  const handleResetItem = async (id: number) => {
    if (busy || !window.confirm(`将道具 #${id} 的工作区参数和图标恢复出厂配置？可用“撤销上次工作区更改”恢复。`)) return false;
    return runMutation(async () => {
      const res = await api.resetItem(id);
      setItems((prev) => prev.map((x) => (x.id === id ? res.item : x)));
      setIconVersion((v) => v + 1);
      await refreshStatusOnly();
      setUndoStatus(await api.getUndoStatus());
      notify(`「${res.item.name}」已恢复出厂配置`);
    });
  };

  const handleUploadIcon = async (id: number, dataUrl: string) => {
    await runMutation(async () => {
      const res = await api.uploadIcon(id, dataUrl);
      setItems((prev) => prev.map((x) => (x.id === id ? res.item : x)));
      setEditingItem((prev) => (prev && prev.id === id ? res.item : prev));
      setIconVersion((v) => v + 1);
      await refreshStatusOnly();
      notify(`已上传 #${id} 自定义 PNG 图标`);
    }, true);
  };

  const handleDeleteIcon = async (id: number) => {
    await runMutation(async () => {
      const res = await api.deleteIcon(id);
      if (res.item) {
        setItems((prev) => prev.map((x) => (x.id === id ? res.item! : x)));
        setEditingItem((prev) => (prev && prev.id === id ? res.item : prev));
      }
      setIconVersion((v) => v + 1);
      await refreshStatusOnly();
      notify('已恢复贴纸默认图标');
    }, true);
  };

  const handleBatch = async (action: 'enable' | 'disable' | 'delete', targetIds?: number[]) => {
    const ids = targetIds ?? Array.from(selectedIds);
    if (ids.length === 0) return;
    if (action === 'delete') {
      const count = items.filter((item) => ids.includes(item.id) && !item.builtIn).length;
      if (count === 0) { notify('选中项中没有可删除的自创道具', 'error'); return; }
      if (busy || !window.confirm(`删除选中 ${count} 件自创道具及其图标？内置道具将保留。可用“撤销上次工作区更改”恢复。`)) return;
    }
    await runMutation(async () => {
      const res = await api.batchItems({ action, ids });
      await refreshAll();
      setSelectedIds(new Set());
      const label = action === 'enable' ? '启用' : action === 'disable' ? '禁用' : '删除自创';
      notify(`批量${label}完成（影响 ${res.affected} 件）`);
    });
  };

  const handleApplyPreset = async (presetId: string) => {
    await runMutation(async () => {
      const res = await api.applyPreset(presetId);
      await refreshAll();
      notify(`工作区已选「${res.presetName}」共 ${res.enabledCount} 件，写入并重启游戏后加载`);
    });
  };

  const handleImportJson = async (rawItems: unknown[]) => {
    await runMutation(async () => {
      const res = await api.importItems(rawItems);
      await refreshAll();
      notify(`导入完成：新增 ${res.added} 件，更新 ${res.updated} 件`);
    }, true);
  };

  const handleSaveConfig = async (patch: UpdateConfigInput) => {
    await runMutation(async () => {
      const res = await api.updateConfig(patch);
      setConfig(res.config);
      await refreshStatusOnly();
      notify('工坊设置已保存');
    }, true);
  };

  const handleSyncToGame = async () => {
    await runMutation(async () => {
      const needsDll = Boolean(
        gameStatus?.bepInExInstalled &&
          (!gameStatus.pluginInstalled ||
            gameStatus.diff.runtime.some((entry) => entry.name === 'ItemForge.dll'))
      );
      if (needsDll) {
        await api.deployDll();
      }
      const res = await api.syncToGame();
      await refreshStatusOnly();
      notify(
        `${needsDll ? '已自动升级 Mod 引擎并' : ''}写入 ${res.receipt.enabledCount} 件道具与配置；` +
          (res.receipt.readyForGameLaunch ? '现已完全就绪，从 Steam 启动游戏即可生效！' : `尚未就绪：${res.receipt.degradedReasons.join('；')}`) +
          (res.receipt.backupId ? `（快照 ${res.receipt.backupId}）` : '')
      );
    });
  };

  const handleDeployDll = async () => {
    await runMutation(async () => {
      const res = await api.deployDll();
      await refreshStatusOnly();
      notify(`DLL 已写入磁盘 (${(res.receipt.size / 1024).toFixed(1)} KB)，需重启游戏加载`);
    });
  };

  const handleDetectGamePath = async (): Promise<string | null> => {
    let found: string | null = null;
    await runMutation(async () => {
      const res = await api.detectGamePath();
      if (!res.recommended) {
        notify('未自动扫描到 Pummel Party，请手动填写含 PummelParty.exe 的目录', 'error');
        return;
      }
      found = res.recommended;
      const updated = await api.updateConfig({ gamePath: res.recommended });
      setConfig(updated.config);
      await refreshStatusOnly();
      notify(`已自动识别并保存游戏目录：${res.recommended}`);
    });
    return found;
  };

  const handleInstallFull = async () => {
    if (busy) return;
    const isInstalled = Boolean(gameStatus?.bepInExInstalled);
    const verLabel = remoteStatus?.localModVersion || '1.3.1';
    const msg = isInstalled
      ? `将重新部署完整 BepInEx + ItemForge v${verLabel} 并自动同步当前全部道具与设置。安装前请确保已退出游戏。继续？`
      : `将向游戏目录一步到位安装完整 BepInEx + ItemForge v${verLabel} 并自动同步当前道具与设置，装完直接就能开玩！请确保已退出游戏。继续？`;
    if (!window.confirm(msg)) return;
    await runMutation(async () => {
      try {
        const res = await api.installFullMod(false);
        await refreshStatusOnly();
        notify(
          res.receipt.autoSynced
            ? `一键安装并同步完成（${res.receipt.installedFiles} 个核心文件 + 当前工作区配置），直接从 Steam 启动游戏即可生效！`
            : `完整安装完成：已校验写入 ${res.receipt.installedFiles} 个文件，从 Steam 启动游戏即可生效`
        );
      } catch (err: unknown) {
        if (err instanceof ApiError && err.status === 409 && err.message.includes('已安装文件被修改')) {
          if (window.confirm(`${err.message}\n\n是否强制覆盖升级并自动同步当前工作区配置？`)) {
            const res = await api.installFullMod(true);
            await refreshStatusOnly();
            notify(
              res.receipt.autoSynced
                ? `强制升级并同步完成：已更新全部文件与工作区配置，直接启动游戏即可！`
                : `强制升级完成：已写入 ${res.receipt.installedFiles} 个文件`
            );
            return;
          }
        }
        throw err;
      }
    });
  };

  const handleUninstallFull = async () => {
    if (busy) return;
    if (!window.confirm('将按 .itemforge-manifest.json 安全卸载 ItemForge（保留其他插件与你的工作区数据）。请确保游戏已退出。继续？')) return;
    await runMutation(async () => {
      try {
        const res = await api.uninstallFullMod(false);
        await refreshStatusOnly();
        notify(`卸载完成：移除 ${res.receipt.removed} 项，恢复原文件 ${res.receipt.restored} 项，保留共享运行时 ${res.receipt.retained} 项`);
      } catch (err: unknown) {
        if (err instanceof ApiError && err.status === 409 && err.message.includes('已修改文件')) {
          if (window.confirm(`${err.message}\n\n是否强制卸载并清理所有 ItemForge 受管文件？`)) {
            const res = await api.uninstallFullMod(true);
            await refreshStatusOnly();
            notify(`强制卸载完成：移除 ${res.receipt.removed} 项，恢复 ${res.receipt.restored} 项`);
            return;
          }
        }
        throw err;
      }
    });
  };

  const handleImportFromGame = async () => {
    await runMutation(async () => {
      const res = await api.importFromGame();
      await refreshAll();
      notify(`已从游戏读取：新增 ${res.added} 件，更新 ${res.updated} 件`);
    });
  };

  const handleRollback = async (backupId: string) => {
    if (busy || !window.confirm(`将游戏目录中的受管文件恢复到快照 ${backupId}？当前磁盘文件将被替换，工作区不会改变。`)) return;
    await runMutation(async () => {
      await api.rollbackBackup(backupId);
      await refreshStatusOnly();
      notify(`游戏磁盘文件已恢复到 ${backupId}，需重启游戏加载`);
    });
  };

  const handleExportDiagnostics = async () => {
    if (busy) return;
    await runMutation(async () => {
      const report = await api.exportDiagnostics();
      const blob = new Blob([report.content], { type: 'text/plain;charset=utf-8' });
      const url = URL.createObjectURL(blob);
      const a = document.createElement('a');
      a.href = url;
      a.download = report.filename;
      document.body.appendChild(a);
      a.click();
      a.remove();
      URL.revokeObjectURL(url);
      const hitNames = report.sources.filter((s) => s.found).map((s) => s.name);
      notify(
        hitNames.length > 0
          ? `已导出诊断日志 ${report.filename}（含 ${hitNames.join('、')}），直接发群或贴到 GitHub Issue 即可`
          : `已导出基础诊断报告 ${report.filename}（暂未检测到游戏运行日志，请先启动一次游戏）`
      );
    });
  };

  const handleResetAllBuiltIn = async () => {
    const count = items.filter((item) => item.builtIn).length;
    if (busy || !window.confirm(`恢复全部 ${count} 件内置道具的工作区参数和默认图标？自创道具保留。可用“撤销上次工作区更改”恢复。`)) return;
    await runMutation(async () => {
      await api.resetAllBuiltIn();
      await refreshAll();
      setIconVersion((v) => v + 1);
      notify(`${count} 件内置道具已在工作区恢复出厂配置`);
    });
  };

  const handleUndoWorkspace = async () => {
    if (busy || !undoStatus.available || !window.confirm(`撤销“${undoStatus.reason ?? '上次工作区更改'}”，恢复当时的完整工作区和图标？游戏磁盘文件不会改变。`)) return;
    await runMutation(async () => {
      await api.undoWorkspaceChanges();
      await refreshAll();
      setIconVersion((value) => value + 1);
      notify('已恢复上次更改前的工作区和图标');
    });
  };

  const handleOpenJoinUrl = async () => {
    try {
      await api.openJoinUrl();
      notify(`正在打开 QQ 群 ${remoteStatus?.community.qqGroup || '903635610'} 加群页...`);
    } catch (err: unknown) {
      notify((err as Error).message || '无法自动拉起浏览器，请点击“复制群号”手动搜索加入', 'error');
    }
  };

  const handleVerifyPasscode = async (passcode: string): Promise<boolean> => {
    const res = await api.verifyPasscode(passcode);
    if (res.verified) {
      setRemoteStatus((prev) => (prev ? { ...prev, communityVerified: true } : prev));
      const cfgRes = await api.getConfig();
      setConfig(cfgRes.config);
      notify('群暗号验证通过！以后启动将自动静默，不再弹出引导窗。');
      return true;
    }
    return false;
  };

  const handleApplyModUpdate = async () => {
    if (busy) return;
    const nextVer = remoteStatus?.remoteManifest?.modVersion ?? '';
    if (!window.confirm(`将从官方 Gitee 发布仓下载并校验 SHA-256，热更新 Mod 至 v${nextVer}（无需重装本软件）。更新前请确保已退出游戏。继续？`)) return;
    setUpdateError(null);
    try {
      await runMutation(async () => {
        const res = await api.applyModUpdate();
        await Promise.all([refreshStatusOnly(), refreshRemoteStatus(false)]);
        notify(`Mod v${res.modVersion} 更新完成：${res.message}`);
      }, true);
    } catch (err: unknown) {
      setUpdateError((err as Error).message || 'Mod 热更新失败，请检查网络或退出游戏后重试');
    }
  };

  const handleApplyAppUpdate = async () => {
    if (busy) return;
    const nextVer = remoteStatus?.remoteManifest?.appVersion ?? '';
    if (!window.confirm(`将下载并通过 SHA-256 校验新版工坊安装包 v${nextVer}，随后自动启动覆盖安装程序（你的道具和配置将完整保留）。继续？`)) return;
    setUpdateError(null);
    try {
      await runMutation(async () => {
        const res = await api.applyAppUpdate();
        notify(`新版安装包 v${res.appVersion} 已校验通过并启动，请按安装向导完成覆盖升级。`);
      }, true);
    } catch (err: unknown) {
      setUpdateError((err as Error).message || '客户端升级下载失败，请检查网络后重试');
    }
  };

  const handleLaunchSteamGame = async () => {
    if (busy) return;
    await runMutation(async () => {
      await api.launchSteamGame();
      notify('正在通过 Steam 启动《揍击派对》...');
    });
  };

  const toggleSelect = (id: number) => {
    setSelectedIds((prev) => {
      const next = new Set(prev);
      if (next.has(id)) next.delete(id);
      else next.add(id);
      return next;
    });
  };

  const openCreateEditor = () => {
    setEditorMode('create');
    setEditingItem(null);
    setEditorOpen(true);
  };

  const openEditEditor = (item: ItemDefinition) => {
    setEditorMode('edit');
    setEditingItem(item);
    setEditorOpen(true);
  };

  const resetFilters = () => {
    setSearch('');
    setCategoryFilter('all');
    setRarityFilter('all');
    setStatusFilter('all');
  };

  const hasActiveFilters =
    Boolean(search.trim()) || categoryFilter !== 'all' || rarityFilter !== 'all' || statusFilter !== 'all';

  return (
    <div className="min-h-screen flex flex-col">
      {/* ======================== 顶栏：桌游玩具盒工作台 ======================== */}
      <header className="sm:sticky sm:top-0 z-40 border-b-[3px] border-[#181512] bg-[#FFFBF2]">
        <div className="mx-auto flex max-w-[1400px] flex-wrap items-center justify-between gap-3 px-4 py-3 sm:px-6">
          {/* 品牌贴纸 */}
          <button
            type="button"
            onClick={() => setTab('items')}
            className="flex items-center gap-3 text-left group"
          >
            <div className="flex h-11 w-11 items-center justify-center rounded-xl border-2 border-[#181512] bg-[#FF4D3D] shadow-[3px_3px_0_#181512] -rotate-3 transition-transform group-hover:rotate-0">
              <svg viewBox="0 0 36 36" className="h-7 w-7">
                <path d="M13 10c0-3 2.5-4.5 4-2 1.5-3 4.5-2 4.5 1.5 2-.8 3.5 1.5 2 3.5H12.5z" fill="#FFE27A" stroke="#181512" strokeWidth="2" />
                <circle cx="18" cy="21" r="9.5" fill="#FFFDF7" stroke="#181512" strokeWidth="2.2" />
                <polygon points="27,18 33,20.5 27,23" fill="#FFBE0B" stroke="#181512" strokeWidth="2" strokeLinejoin="round" />
                <circle cx="22" cy="18.5" r="1.8" fill="#181512" />
              </svg>
            </div>
            <div>
              <div className="flex items-center gap-2">
                <span className="text-lg font-black tracking-tight text-[#181512]">揍击整蛊工坊</span>
                <span className="font-mono-num rounded-md border-2 border-[#181512] bg-[#FFE27A] px-1.5 py-0.5 text-[10px] font-black text-[#181512]">
                  v{remoteStatus?.localModVersion || remoteStatus?.localAppVersion || '1.3.1'}
                </span>
              </div>
              <p className="text-[11px] font-bold text-[#6E6459]">PUMMEL TOYBOX · 70 效果底座 & 复合积木工坊</p>
            </div>
          </button>

          {/* 中部实体分段导航 */}
          <nav className="flex flex-wrap items-center gap-1.5 rounded-2xl border-2 border-[#181512] bg-[#EDE6D8] p-1">
            {[
              { id: 'items' as const, label: '道具卡组', badge: `${enabledCount}/${items.length}` },
              { id: 'presets' as const, label: '玩法套牌', badge: `${presets.length}` },
              {
                id: 'sync' as const,
                label: '安装与同步',
                badge: !gameStatus?.gamePathValid
                  ? '待定位'
                  : !gameStatus?.bepInExInstalled || !gameStatus?.pluginInstalled
                    ? '待安装'
                    : gameStatus?.inSync
                      ? '已就绪'
                      : pendingDiffCount > 0
                        ? `${pendingDiffCount} 项变更`
                        : '待检测',
                alert:
                  !gameStatus?.gamePathValid ||
                  !gameStatus?.bepInExInstalled ||
                  !gameStatus?.pluginInstalled ||
                  pendingDiffCount > 0,
              },
              { id: 'settings' as const, label: '工坊设置' },
            ].map((nav) => {
              const active = tab === nav.id;
              return (
                <button
                  key={nav.id}
                  type="button"
                  onClick={() => setTab(nav.id)}
                  className={`inline-flex items-center gap-1.5 rounded-xl px-3.5 py-1.5 text-xs font-black transition-all ${
                    active
                      ? 'border-2 border-[#181512] bg-[#181512] text-[#FFE27A] shadow-[2px_2px_0_#FF4D3D]'
                      : 'border-2 border-transparent text-[#3D3731] hover:bg-[#FFFDF8] hover:text-[#181512]'
                  }`}
                >
                  {nav.id === 'settings' && <Settings className="h-3.5 w-3.5" />}
                  {nav.label}
                  {nav.badge && (
                    <span
                      className={`font-mono-num rounded px-1.5 py-0.5 text-[10px] font-black ${
                        active
                          ? 'bg-[#FFE27A] text-[#181512]'
                          : nav.alert
                            ? 'bg-[#FF4D3D] text-white'
                            : 'bg-white border border-[#181512]/25 text-[#181512]'
                      }`}
                    >
                      {nav.badge}
                    </span>
                  )}
                </button>
              );
            })}
          </nav>

          {/* 右侧：检查更新 + 新手引导 + 智能单一主操作按钮 */}
          <div className="flex items-center gap-2">
            <button
              type="button"
              disabled={checkingUpdate || busy}
              onClick={() => void refreshRemoteStatus(true)}
              className={`toy-btn inline-flex items-center gap-1.5 rounded-xl px-3 py-1.5 text-xs font-black disabled:opacity-50 ${
                remoteStatus?.hasAppUpdate || remoteStatus?.hasModUpdate
                  ? 'bg-[#FFE27A] text-[#181512]'
                  : 'bg-white text-[#181512]'
              }`}
              title="从 Gitee 发布仓检查 Mod 热更新或客户端新版（离线自动跳过）"
            >
              <RefreshCw className={`h-3.5 w-3.5 ${checkingUpdate ? 'animate-spin' : ''}`} />
              <span className="hidden md:inline">
                {remoteStatus?.hasAppUpdate
                  ? `新版 v${remoteStatus.remoteManifest?.appVersion}`
                  : remoteStatus?.hasModUpdate
                    ? `热更 v${remoteStatus.remoteManifest?.modVersion}`
                    : '检查更新'}
              </span>
            </button>

            <button
              type="button"
              onClick={() => setGuideOpen(true)}
              className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-white px-3 py-1.5 text-xs font-black text-[#181512]"
              title="查看 3 步新手上手引导与 QQ 群暗号设置"
            >
              <HelpCircle className="h-3.5 w-3.5 text-[#2563EB]" />
              <span className="hidden sm:inline">新手引导</span>
            </button>

            {loading && !gameStatus ? (
              <button
                type="button"
                disabled
                className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-[#EDE6D8] px-4 py-2 text-xs font-black text-[#5E564E] opacity-75"
              >
                <RefreshCw className="h-4 w-4 animate-spin" />
                检测游戏状态...
              </button>
            ) : !gameStatus?.gamePathValid ? (
              <button
                type="button"
                disabled={busy}
                onClick={() => void handleDetectGamePath()}
                className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-[#00A878] px-4 py-2 text-xs font-black text-white disabled:opacity-45"
              >
                <Search className="h-4 w-4" />
                自动找游戏
              </button>
            ) : (!gameStatus.bepInExInstalled || !gameStatus.pluginInstalled) && gameStatus.bundledPayloadAvailable ? (
              <button
                type="button"
                disabled={busy}
                onClick={() => void handleInstallFull()}
                className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-[#00A878] px-4 py-2 text-xs font-black text-white disabled:opacity-45"
              >
                <Download className="h-4 w-4" />
                一键安装并启用 Mod
              </button>
            ) : gameStatus.inSync && !gameStatus.degradedReason && enabledCount <= MAX_CUSTOM_ENABLED_ITEMS ? (
              <button
                type="button"
                disabled={busy}
                onClick={() => void handleLaunchSteamGame()}
                title="受管文件已与工作区完全一致，点击通过 Steam 启动《揍击派对》"
                className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-[#EAFBF4] px-4 py-2 text-xs font-black text-[#065F46] disabled:opacity-45"
              >
                <Gamepad2 className="h-4 w-4" />
                已就绪 · 去 Steam 启动
              </button>
            ) : (
              <button
                type="button"
                disabled={busy || !gameStatus?.gamePathValid || enabledCount > MAX_CUSTOM_ENABLED_ITEMS}
                onClick={handleSyncToGame}
                title={enabledCount > MAX_CUSTOM_ENABLED_ITEMS ? `当前已启用 ${enabledCount} 件，超过上限 ${MAX_CUSTOM_ENABLED_ITEMS} 件` : undefined}
                className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-[#FFBE0B] px-4 py-2 text-xs font-black text-[#181512] disabled:opacity-45"
              >
                <UploadCloud className="h-4 w-4" />
                {enabledCount > MAX_CUSTOM_ENABLED_ITEMS
                  ? `超限 ${enabledCount}/${MAX_CUSTOM_ENABLED_ITEMS}`
                  : pendingDiffCount > 0
                    ? `一键同步到游戏 (${pendingDiffCount})`
                    : '一键同步到游戏'}
              </button>
            )}
          </div>
        </div>
      </header>

      {/* ======================== 主工作区 ======================== */}
      <main className="mx-auto w-full max-w-[1400px] flex-1 px-4 py-6 sm:px-6">
        {(remoteStatus?.hasModUpdate || remoteStatus?.hasAppUpdate) && remoteStatus.remoteManifest && (
          <div className="toy-panel mb-5 flex flex-wrap items-center justify-between gap-3 rounded-2xl bg-[#FFF3CD] px-5 py-3.5">
            <div className="space-y-0.5">
              <div className="flex flex-wrap items-center gap-2 text-sm font-black text-[#181512]">
                <Sparkles className="h-4 w-4 text-[#D97706]" />
                {remoteStatus.hasAppUpdate
                  ? `发现新版揍击整蛊工坊 v${remoteStatus.remoteManifest.appVersion}（当前 v${remoteStatus.localAppVersion}）`
                  : `发现 Mod 引擎热更新 v${remoteStatus.remoteManifest.modVersion}（当前 v${remoteStatus.localModVersion} · 无需重装软件）`}
              </div>
              {remoteStatus.remoteManifest.changelog.length > 0 && (
                <p className="text-xs font-bold text-[#6E5619]">
                  更新内容：{remoteStatus.remoteManifest.changelog.slice(0, 3).join('；')}
                </p>
              )}
              {updateError && (
                <p className="text-xs font-black text-[#B42318]" role="alert">
                  上次更新失败：{updateError}（可点击右侧按钮重试）
                </p>
              )}
            </div>
            <div className="flex flex-wrap items-center gap-2">
              <button
                type="button"
                disabled={busy}
                onClick={() => setUpdateModalOpen(true)}
                className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-[#FF4D3D] px-4 py-2 text-xs font-black text-white disabled:opacity-45"
              >
                <Download className="h-3.5 w-3.5" />
                查看更新并立即升级
              </button>
            </div>
          </div>
        )}

        {loadError && (
          <div className="toy-panel mb-6 flex flex-wrap items-center justify-between gap-3 rounded-2xl bg-[#FFE4E2] px-5 py-4">
            <div className="flex items-center gap-3 text-sm font-black text-[#991B1B]">
              <AlertCircle className="h-5 w-5 shrink-0" />
              <span>{loadError}</span>
            </div>
            <button
              type="button"
              onClick={refreshAll}
              className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-white px-3.5 py-1.5 text-xs font-black text-[#181512]"
            >
              <RefreshCw className="h-3.5 w-3.5" />
              重新加载
            </button>
          </div>
        )}

        {/* ======================== TAB 1: 道具卡组 ======================== */}
        {tab === 'items' && (
          <div className="space-y-5">
            {/* 杂志风头部条 + 操作区 */}
            <div className="toy-panel rounded-2xl bg-[#FFFBF2] p-5 flex flex-wrap items-center justify-between gap-4">
              <div>
                <div className="flex flex-wrap items-center gap-2">
                  <span className="rounded-md border-2 border-[#181512] bg-[#FF4D3D] px-2.5 py-0.5 text-[11px] font-black text-white">
                    {items.filter((item) => item.builtIn).length} 件内置整蛊神装
                  </span>
                  <span className="rounded-md border-2 border-[#181512] bg-[#E8F1FF] px-2.5 py-0.5 text-[11px] font-black text-[#1D4ED8]">
                    {ITEM_KINDS.length} 种效果底座 · 支持 3 段复合连招
                  </span>
                  <span
                    className={`font-mono-num rounded-md border-2 border-[#181512] px-2.5 py-0.5 text-[11px] font-black ${
                      enabledCount > MAX_CUSTOM_ENABLED_ITEMS
                        ? 'bg-[#FFE4E2] text-[#B42318]'
                        : enabledCount >= MAX_CUSTOM_ENABLED_ITEMS - 2
                          ? 'bg-[#FFF3CD] text-[#92400E]'
                          : 'bg-[#EAFBF4] text-[#047857]'
                    }`}
                  >
                    游戏槽位：{enabledCount + NATIVE_GAME_ITEMS}/{MAX_GAME_ITEM_SLOTS}（自定义 {enabledCount}/{MAX_CUSTOM_ENABLED_ITEMS}）
                  </span>
                </div>
                <h1 className="mt-2 text-2xl font-black tracking-tight text-[#181512]">
                  派对道具卡组 · 点开关或选套牌，还能自由拼接复合连招
                </h1>
                <p className="mt-1 text-xs font-medium text-[#5E564E]">
                  涵盖反弹镜、遥控精准骰、木马假神装、过路费收费站、宝箱大挪移、连动表、小游戏赌约、倒车魔咒等 70 种效果底座——每张卡都能拼接多段连招、改数值模型并上传 PNG 图标。
                </p>
              </div>

              <div className="flex flex-wrap items-center gap-2.5">
                <button
                  type="button"
                  disabled={busy || !undoStatus.available}
                  onClick={handleUndoWorkspace}
                  title={undoStatus.reason ?? '没有可撤销的工作区更改'}
                  className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-white px-3.5 py-2 text-xs font-bold text-[#181512]"
                >
                  <RotateCcw className="h-3.5 w-3.5" />
                  撤销上次工作区更改
                </button>
                <button
                  type="button"
                  onClick={() => setImportModalOpen(true)}
                  className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-white px-3.5 py-2 text-xs font-black text-[#181512]"
                >
                  <FileJson className="h-3.5 w-3.5" />
                  导入 / 导出配表
                </button>
                <button
                  type="button"
                  disabled={busy}
                  onClick={handleResetAllBuiltIn}
                  className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-white px-3.5 py-2 text-xs font-bold text-[#181512]"
                >
                  <RotateCcw className="h-3.5 w-3.5" />
                  恢复出厂
                </button>
                <button
                  type="button"
                  onClick={openCreateEditor}
                  className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-[#FF4D3D] px-4 py-2 text-xs font-black text-white"
                >
                  <Plus className="h-4 w-4 stroke-[3]" />
                  新建整蛊道具
                </button>
              </div>
            </div>

            {/* 桌游分类索引标签 */}
            <div className="flex flex-wrap items-center gap-2">
              <button
                type="button"
                onClick={() => setCategoryFilter('all')}
                className={`toy-btn inline-flex items-center gap-1.5 rounded-xl px-3.5 py-1.5 text-xs font-black ${
                  categoryFilter === 'all'
                    ? 'bg-[#181512] text-[#FFE27A]'
                    : 'bg-white text-[#181512]'
                }`}
              >
                全部卡组
                <span className="font-mono-num rounded bg-black/15 px-1.5 py-0.5 text-[10px]">
                  {categoryCounts.all ?? 0}
                </span>
              </button>

              {ITEM_CATEGORIES.map((cat) => {
                const meta = CATEGORY_META[cat];
                const active = categoryFilter === cat;
                return (
                  <button
                    key={cat}
                    type="button"
                    onClick={() => setCategoryFilter(active ? 'all' : cat)}
                    className="toy-btn inline-flex items-center gap-2 rounded-xl px-3.5 py-1.5 text-xs font-black"
                    style={{
                      backgroundColor: active ? meta.color : '#FFFFFF',
                      color: active ? '#FFFFFF' : '#181512',
                    }}
                  >
                    <span
                      className="h-2.5 w-2.5 rounded-full border-2 border-[#181512]"
                      style={{ backgroundColor: active ? '#FFFFFF' : meta.color }}
                    />
                    {meta.label}
                    <span className="font-mono-num text-[11px] opacity-85">{categoryCounts[cat] ?? 0}</span>
                  </button>
                );
              })}
            </div>

            {/* 搜索与过滤工具条 */}
            <div className="toy-panel rounded-2xl bg-white p-3 flex flex-wrap items-center gap-3">
              <div className="relative flex-1 min-w-[230px]">
                <Search className="pointer-events-none absolute left-3.5 top-1/2 h-4 w-4 -translate-y-1/2 text-[#5E564E]" />
                <input
                  type="text"
                  aria-label="搜索道具"
                  value={search}
                  onChange={(e) => setSearch(e.target.value)}
                  placeholder="搜道具名、整蛊效果（如：变鸡、飞天、炸弹、陨石、纸片）或 ID..."
                  className="toy-input w-full rounded-xl py-2 pl-10 pr-9 text-sm font-bold placeholder-[#948A7C]"
                />
                {search && (
                  <button
                    type="button"
                    aria-label="清空搜索"
                    onClick={() => setSearch('')}
                    className="absolute right-2.5 top-1/2 -translate-y-1/2 text-[#5E564E] hover:text-[#181512]"
                  >
                    <X className="h-4 w-4" />
                  </button>
                )}
              </div>

              <div className="flex flex-wrap items-center gap-2">
                <select
                  aria-label="筛选稀有度"
                  value={rarityFilter}
                  onChange={(e) => setRarityFilter(e.target.value as ItemRarity | 'all')}
                  className="toy-input rounded-xl px-3 py-2 text-xs font-black"
                >
                  <option value="all">全部稀有度</option>
                  {ITEM_RARITIES.map((r) => (
                    <option key={r} value={r}>
                      {RARITY_META[r].label}
                    </option>
                  ))}
                </select>

                <select
                  aria-label="筛选状态"
                  value={statusFilter}
                  onChange={(e) => setStatusFilter(e.target.value as StatusFilter)}
                  className="toy-input rounded-xl px-3 py-2 text-xs font-black"
                >
                  <option value="all">全部状态 / 掉落池</option>
                  <option value="enabled">仅已启用</option>
                  <option value="disabled">仅未启用</option>
                  <option value="weapon_cache">仅武器库专属宝箱</option>
                  <option value="normal_pool">仅常规 / 小游戏池</option>
                  <option value="custom">仅自创道具</option>
                </select>

                <div className="inline-flex rounded-xl border-2 border-[#181512] bg-[#FAF6EE] p-0.5">
                  <button
                    type="button"
                    onClick={() => setViewMode('grid')}
                    className={`rounded-lg p-1.5 ${
                      viewMode === 'grid' ? 'bg-[#181512] text-[#FFE27A]' : 'text-[#5E564E] hover:text-[#181512]'
                    }`}
                    title="卡牌网格视图"
                    aria-label="卡牌网格视图"
                    aria-pressed={viewMode === 'grid'}
                  >
                    <LayoutGrid className="h-4 w-4" />
                  </button>
                  <button
                    type="button"
                    onClick={() => setViewMode('table')}
                    className={`rounded-lg p-1.5 ${
                      viewMode === 'table' ? 'bg-[#181512] text-[#FFE27A]' : 'text-[#5E564E] hover:text-[#181512]'
                    }`}
                    title="清单表格视图"
                    aria-label="清单表格视图"
                    aria-pressed={viewMode === 'table'}
                  >
                    <List className="h-4 w-4" />
                  </button>
                </div>
              </div>
            </div>

            {/* 统计 + 批量操作条 */}
            <div className="flex flex-wrap items-center justify-between gap-3 text-xs font-bold text-[#4E463F]">
              <div className="flex items-center gap-2">
                <span>
                  当前展示 <strong className="font-mono-num text-[#181512]">{filteredItems.length}</strong> /{' '}
                  <span className="font-mono-num">{items.length}</span> 张道具卡
                </span>
                {hasActiveFilters && (
                  <button
                    type="button"
                    onClick={resetFilters}
                    className="rounded-md border border-[#181512] bg-[#FFE27A] px-2 py-0.5 text-[11px] font-black text-[#181512]"
                  >
                    清空筛选
                  </button>
                )}
              </div>

              <div className="flex flex-wrap items-center gap-2">
                {selectedIds.size > 0 ? (
                  <div className="flex flex-wrap items-center gap-2 rounded-xl border-2 border-[#181512] bg-[#FFE27A] px-3 py-1.5 shadow-[2px_2px_0_#181512]">
                    <span className="font-black text-[#181512]">已勾选 {selectedIds.size} 张</span>
                    <button
                      type="button"
                      disabled={busy}
                      onClick={() => handleBatch('enable')}
                      className="rounded-lg border border-[#181512] bg-[#00A878] px-2.5 py-0.5 text-white font-bold"
                    >
                      批量启用
                    </button>
                    <button
                      type="button"
                      disabled={busy}
                      onClick={() => handleBatch('disable')}
                      className="rounded-lg border border-[#181512] bg-white px-2.5 py-0.5 text-[#181512] font-bold"
                    >
                      批量禁用
                    </button>
                    <button
                      type="button"
                      disabled={busy}
                      onClick={() => handleBatch('delete')}
                      className="rounded-lg border border-[#181512] bg-[#FF4D3D] px-2.5 py-0.5 text-white font-bold"
                    >
                      删自创
                    </button>
                    <button
                      type="button"
                      onClick={() => setSelectedIds(new Set())}
                      className="text-[#181512] underline"
                    >
                      取消
                    </button>
                  </div>
                ) : (
                  filteredItems.length > 0 && (
                    <>
                      <button
                        type="button"
                        disabled={busy}
                        onClick={() => handleBatch('enable', filteredItems.map((i) => i.id))}
                        className="toy-btn rounded-xl bg-white px-3 py-1 text-[11px] font-black text-[#181512]"
                      >
                        全开当前筛选
                      </button>
                      <button
                        type="button"
                        disabled={busy}
                        onClick={() => handleBatch('disable', filteredItems.map((i) => i.id))}
                        className="toy-btn rounded-xl bg-white px-3 py-1 text-[11px] font-bold text-[#5E564E]"
                      >
                        全关当前筛选
                      </button>
                    </>
                  )
                )}
              </div>
            </div>

            {/* 卡牌内容 */}
            {loading ? (
              <div className="grid grid-cols-1 gap-5 sm:grid-cols-2 xl:grid-cols-3">
                {Array.from({ length: 9 }).map((_, idx) => (
                  <div key={idx} className="h-56 rounded-2xl border-2 border-[#181512] bg-[#EAE3D5] animate-pulse" />
                ))}
              </div>
            ) : filteredItems.length === 0 ? (
              <div className="toy-panel rounded-2xl bg-[#FFFBF2] py-16 text-center">
                <Sparkles className="mx-auto h-10 w-10 text-[#FF7A00]" />
                <h3 className="mt-3 text-base font-black text-[#181512]">没搜到符合条件的整蛊卡</h3>
                <p className="mt-1 text-xs font-medium text-[#5E564E]">换个关键词试试，或者直接自己造一个离谱新道具！</p>
                <div className="mt-4 flex justify-center gap-2.5">
                  {hasActiveFilters && (
                    <button
                      type="button"
                      onClick={resetFilters}
                      className="toy-btn rounded-xl bg-white px-4 py-2 text-xs font-black text-[#181512]"
                    >
                      清空筛选条件
                    </button>
                  )}
                  <button
                    type="button"
                    onClick={openCreateEditor}
                    className="toy-btn rounded-xl bg-[#FF4D3D] px-4 py-2 text-xs font-black text-white"
                  >
                    新建整蛊道具
                  </button>
                </div>
              </div>
            ) : viewMode === 'grid' ? (
              <div className="grid grid-cols-1 gap-5 sm:grid-cols-2 xl:grid-cols-3">
                {filteredItems.map((item) => {
                  const effect = EFFECT_METADATA[item.kind];
                  const cat = CATEGORY_META[item.category];
                  const rarity = RARITY_META[item.rarity];
                  const isSelected = selectedIds.has(item.id);
                  const resolvedModelId = item.modelTemplate >= 0 ? item.modelTemplate : effect.defaultModelId;
                  const modelShort =
                    (MODEL_TEMPLATES.find((m) => m.id === resolvedModelId)?.name ?? '默认模型').split(' ')[0];

                  return (
                    <article
                      key={item.id}
                      className={`toy-card rounded-2xl overflow-hidden flex flex-col justify-between ${
                        !item.enabled ? 'opacity-65 grayscale-[25%] hover:opacity-100 hover:grayscale-0' : ''
                      } ${isSelected ? 'ring-4 ring-[#FFBE0B]' : ''}`}
                    >
                      {/* 卡牌顶部彩条 */}
                      <div
                        className="flex items-center justify-between border-b-2 border-[#181512] px-3.5 py-2"
                        style={{ backgroundColor: cat.tintBg }}
                      >
                        <div className="flex flex-wrap items-center gap-1.5 min-w-0">
                          <button
                            type="button"
                            onClick={() => toggleSelect(item.id)}
                            aria-label={`选择 ${item.name}`}
                            aria-pressed={isSelected}
                            className={`flex h-4 w-4 shrink-0 items-center justify-center rounded border-2 border-[#181512] ${
                              isSelected ? 'bg-[#181512] text-[#FFE27A]' : 'bg-white'
                            }`}
                          >
                            {isSelected && <Check className="h-3 w-3 stroke-[3]" />}
                          </button>

                          <span
                            className="rounded-md border border-[#181512] px-1.5 py-0.5 text-[10px] font-black text-white"
                            style={{ backgroundColor: cat.color }}
                          >
                            {cat.label}
                          </span>

                          <span
                            className="rounded-md border border-[#181512] px-1.5 py-0.5 text-[10px] font-black"
                            style={{ backgroundColor: rarity.bg, color: rarity.text }}
                          >
                            {rarity.label} · ×{(item.dropWeight ?? 1).toFixed(2)}
                          </span>

                          {item.weaponSpaceItem && (
                            <span className="rounded-md border border-[#181512] bg-[#B91C1C] px-1.5 py-0.5 text-[10px] font-black text-white">
                              武器库专属
                            </span>
                          )}

                          {!item.builtIn && (
                            <span className="rounded-md border border-[#181512] bg-[#181512] px-1.5 py-0.5 text-[10px] font-black text-[#FFE27A]">
                              自创
                            </span>
                          )}

                          {(item.comboEffects?.length ?? 0) > 0 && (
                            <span className="rounded-md border border-[#181512] bg-[#2563EB] px-1.5 py-0.5 text-[10px] font-black text-white">
                              连招 ×{(item.comboEffects?.length ?? 0) + 1}
                            </span>
                          )}
                        </div>

                        {/* 实体物理拨片开关 */}
                        <button
                          type="button"
                          role="switch"
                          aria-checked={item.enabled}
                          aria-label={`启用或禁用 ${item.name}`}
                          disabled={busy}
                          onClick={() => handleToggleItem(item)}
                          className={`relative inline-flex h-6 w-11 shrink-0 cursor-pointer items-center rounded-full border-2 border-[#181512] transition-colors disabled:opacity-50 ${
                            item.enabled ? 'bg-[#00A878]' : 'bg-[#D6CEC0]'
                          }`}
                        >
                          <span
                            className={`inline-block h-4 w-4 transform rounded-full border-2 border-[#181512] bg-white transition ${
                              item.enabled ? 'translate-x-5' : 'translate-x-0.5'
                            }`}
                          />
                        </button>
                      </div>

                      {/* 卡牌主体 */}
                      <div className="p-4 flex-1 flex flex-col justify-between bg-white">
                        <div>
                          <div className="flex items-start gap-3.5">
                            <ItemIconBadge
                              id={item.id}
                              iconKey={item.iconKey}
                              color={item.color}
                              hasCustomIcon={item.hasCustomIcon}
                              iconVersion={iconVersion}
                            />
                            <div className="min-w-0 flex-1">
                              <div className="flex items-baseline justify-between gap-2">
                                <h3 className="truncate text-base font-black text-[#181512]">{item.name}</h3>
                                <span className="font-mono-num shrink-0 text-[10px] font-bold text-[#8A8073]">
                                  #{item.id}
                                </span>
                              </div>
                              <p className="mt-1.5 text-xs font-medium leading-relaxed text-[#453E38]">
                                {item.desc}
                              </p>
                            </div>
                          </div>

                          {/* 3D 模型 & 演出规格栏 */}
                          <div className="mt-3.5 rounded-xl border-2 border-[#181512] bg-[#FAF6EE] px-3 py-2 space-y-1.5">
                            <div className="flex items-center justify-between gap-2 text-[11px] font-bold">
                              <span className="inline-flex items-center gap-1 text-[#181512] truncate">
                                <Clapperboard className="h-3.5 w-3.5 shrink-0 text-[#FF4D3D]" />
                                <span className="truncate">{effect.animBadge}</span>
                              </span>
                            </div>
                            <div className="flex flex-wrap items-center gap-1.5 text-[10px] font-bold">
                              <span className="inline-flex items-center gap-1 rounded border border-[#181512] bg-white px-1.5 py-0.5 text-[#181512]">
                                <Box className="h-3 w-3 text-[#2563EB]" />
                                3D模型: {modelShort}
                              </span>
                              {effect.usesAmount && (
                                <span className="font-mono-num rounded border border-[#181512] bg-[#FFE27A] px-1.5 py-0.5 text-[#181512]">
                                  {effect.amountLabel} {item.amount}
                                  {effect.amountUnit}
                                </span>
                              )}
                              {effect.usesSecondary && item.secondaryAmount > 0 && (
                                <span className="font-mono-num rounded border border-[#181512] bg-[#FFD8D4] px-1.5 py-0.5 text-[#991B1B]">
                                  {effect.secondaryLabel} {item.secondaryAmount}
                                  {effect.secondaryUnit}
                                </span>
                              )}
                              {effect.usesTarget && (
                                <span className="rounded border border-[#181512] bg-[#E8F1FF] px-1.5 py-0.5 text-[#1D4ED8]">
                                  {TARGET_META[item.target].label}
                                </span>
                              )}
                            </div>
                          </div>
                        </div>

                        {/* 卡牌底栏 */}
                        <div className="mt-3.5 flex items-center justify-between pt-2.5 border-t-2 border-dashed border-[#E5DDD0]">
                          <div className="flex flex-wrap gap-1.5">
                            {item.tags.slice(0, 2).map((tag) => (
                              <span key={tag} className="text-[11px] font-bold text-[#786E62]">
                                #{tag}
                              </span>
                            ))}
                          </div>

                          <div className="flex items-center gap-1.5">
                            <button
                              type="button"
                              disabled={busy}
                              onClick={() => openEditEditor(item)}
                              className="inline-flex items-center gap-1 rounded-lg border-2 border-[#181512] bg-[#FFFDF8] px-2.5 py-1 text-[11px] font-black text-[#181512] hover:bg-[#FFE27A] transition-colors"
                            >
                              <Pencil className="h-3 w-3" />
                              改造
                            </button>
                            <button
                              type="button"
                              disabled={busy}
                              onClick={() => handleDuplicateItem(item)}
                              className="rounded-lg border-2 border-[#181512] bg-white p-1 text-[#181512] hover:bg-[#E8F1FF]"
                              title="复制为新道具"
                              aria-label={`复制 ${item.name} 为新道具`}
                            >
                              <Copy className="h-3.5 w-3.5" />
                            </button>
                            {!item.builtIn && (
                              <button
                                type="button"
                                disabled={busy}
                                onClick={() => handleDeleteItem(item.id)}
                                className="rounded-lg border-2 border-[#181512] bg-[#FFE4E2] p-1 text-[#B42318] hover:bg-[#FF4D3D] hover:text-white"
                                title="删除自创道具"
                                aria-label={`删除自创道具 ${item.name}`}
                              >
                                <Trash2 className="h-3.5 w-3.5" />
                              </button>
                            )}
                          </div>
                        </div>
                      </div>
                    </article>
                  );
                })}
              </div>
            ) : (
              /* 清单表格视图（P1-17 & P2-04: 窄屏隐藏次要列防裁切 + 补齐批量勾选与复制/删除） */
              <div className="toy-panel overflow-x-auto rounded-2xl bg-white">
                <table className="w-full text-left text-xs">
                  <thead className="border-b-2 border-[#181512] bg-[#FAF6EE] text-[11px] font-black text-[#181512]">
                    <tr>
                      <th className="w-10 px-3 py-3 text-center">选</th>
                      <th className="px-3 py-3">道具</th>
                      <th className="hidden sm:table-cell px-3 py-3">分类 / 稀有度</th>
                      <th className="hidden lg:table-cell px-3 py-3">3D 模型 & 动画演出</th>
                      <th className="px-3 py-3 text-center whitespace-nowrap">启用</th>
                      <th className="px-3 py-3 text-right whitespace-nowrap">操作</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y-2 divide-[#EDE6D8]">
                    {filteredItems.map((item) => {
                      const effect = EFFECT_METADATA[item.kind];
                      const cat = CATEGORY_META[item.category];
                      const rarity = RARITY_META[item.rarity];
                      const isSelected = selectedIds.has(item.id);
                      const resolvedModelId = item.modelTemplate >= 0 ? item.modelTemplate : effect.defaultModelId;
                      const modelShort =
                        (MODEL_TEMPLATES.find((m) => m.id === resolvedModelId)?.name ?? '默认模型').split(' ')[0];

                      return (
                        <tr key={item.id} className={`hover:bg-[#FFFBF2] ${isSelected ? 'bg-[#FFF8DB]' : ''}`}>
                          <td className="px-3 py-3 text-center">
                            <button
                              type="button"
                              onClick={() => toggleSelect(item.id)}
                              aria-label={`选择 ${item.name}`}
                              aria-pressed={isSelected}
                              className={`inline-flex h-4 w-4 items-center justify-center rounded border-2 border-[#181512] ${
                                isSelected ? 'bg-[#181512] text-[#FFE27A]' : 'bg-white'
                              }`}
                            >
                              {isSelected && <Check className="h-3 w-3 stroke-[3]" />}
                            </button>
                          </td>
                          <td className="px-3 py-3">
                            <div className="flex items-center gap-2.5">
                              <ItemIconBadge
                                id={item.id}
                                iconKey={item.iconKey}
                                color={item.color}
                                hasCustomIcon={item.hasCustomIcon}
                                iconVersion={iconVersion}
                                size="sm"
                              />
                              <div className="min-w-0 max-w-[200px] sm:max-w-[260px]">
                                <div className="font-black text-[#181512] truncate">{item.name}</div>
                                <div className="text-[11px] font-medium text-[#5E564E] truncate">{item.desc}</div>
                              </div>
                            </div>
                          </td>
                          <td className="hidden sm:table-cell px-3 py-3 whitespace-nowrap">
                            <div className="flex items-center gap-1.5">
                              <span
                                className="rounded border border-[#181512] px-1.5 py-0.5 text-[10px] font-black text-white"
                                style={{ backgroundColor: cat.color }}
                              >
                                {cat.label}
                              </span>
                              <span
                                className="rounded border border-[#181512] px-1.5 py-0.5 text-[10px] font-black"
                                style={{ backgroundColor: rarity.bg, color: rarity.text }}
                              >
                                {rarity.label}
                              </span>
                            </div>
                          </td>
                          <td className="hidden lg:table-cell px-3 py-3">
                            <div className="font-bold text-[#181512]">{effect.animBadge}</div>
                            <div className="text-[11px] font-medium text-[#5E564E]">
                              3D 模型：{modelShort} · {item.weaponSpaceItem ? '武器库专属' : '常规池'} · 权重 ×
                              {(item.dropWeight ?? 1).toFixed(2)}
                            </div>
                          </td>
                          <td className="px-3 py-3 text-center">
                            <button
                              type="button"
                              role="switch"
                              aria-checked={item.enabled}
                              aria-label={`启用或禁用 ${item.name}`}
                              disabled={busy}
                              onClick={() => handleToggleItem(item)}
                              className={`relative inline-flex h-6 w-11 cursor-pointer items-center rounded-full border-2 border-[#181512] ${
                                item.enabled ? 'bg-[#00A878]' : 'bg-[#D6CEC0]'
                              }`}
                            >
                              <span
                                className={`inline-block h-4 w-4 transform rounded-full border-2 border-[#181512] bg-white transition ${
                                  item.enabled ? 'translate-x-5' : 'translate-x-0.5'
                                }`}
                              />
                            </button>
                          </td>
                          <td className="px-3 py-3 text-right whitespace-nowrap">
                            <div className="inline-flex items-center gap-1">
                              <button
                                type="button"
                                disabled={busy}
                                onClick={() => openEditEditor(item)}
                                className="rounded-lg border-2 border-[#181512] bg-white px-2.5 py-1 text-[11px] font-black hover:bg-[#FFE27A]"
                              >
                                改造
                              </button>
                              <button
                                type="button"
                                disabled={busy}
                                onClick={() => handleDuplicateItem(item)}
                                className="rounded-lg border-2 border-[#181512] bg-white p-1 text-[#181512] hover:bg-[#E8F1FF]"
                                title="复制为新道具"
                                aria-label={`复制 ${item.name} 为新道具`}
                              >
                                <Copy className="h-3.5 w-3.5" />
                              </button>
                              {!item.builtIn && (
                                <button
                                  type="button"
                                  disabled={busy}
                                  onClick={() => handleDeleteItem(item.id)}
                                  className="rounded-lg border-2 border-[#181512] bg-[#FFE4E2] p-1 text-[#B42318] hover:bg-[#FF4D3D] hover:text-white"
                                  title="删除自创道具"
                                  aria-label={`删除自创道具 ${item.name}`}
                                >
                                  <Trash2 className="h-3.5 w-3.5" />
                                </button>
                              )}
                            </div>
                          </td>
                        </tr>
                      );
                    })}
                  </tbody>
                </table>
              </div>
            )}
          </div>
        )}

        {tab === 'presets' && (
          <PresetsPanel
            presets={presets}
            items={items}
            busy={busy}
            onApplyPreset={handleApplyPreset}
          />
        )}

        {tab === 'sync' && (
          <SyncPanel
            status={gameStatus}
            loading={loading}
            busy={busy}
            onRefresh={refreshStatusOnly}
            onSync={handleSyncToGame}
            onDeployDll={handleDeployDll}
            onInstallFull={handleInstallFull}
            onUninstallFull={handleUninstallFull}
            onDetectGamePath={handleDetectGamePath}
            onImportFromGame={handleImportFromGame}
            onRollback={handleRollback}
            onExportDiagnostics={handleExportDiagnostics}
            onGoSettings={() => setTab('settings')}
          />
        )}

        {tab === 'settings' && (
          <SettingsPanel
            config={config}
            remoteStatus={remoteStatus}
            busy={busy}
            checkingUpdate={checkingUpdate}
            onSave={handleSaveConfig}
            onDetectGamePath={handleDetectGamePath}
            onCheckUpdates={() => refreshRemoteStatus(true)}
            onOpenJoinUrl={handleOpenJoinUrl}
            onOpenGuide={() => setGuideOpen(true)}
          />
        )}
      </main>

      <ItemEditorDrawer
        open={editorOpen}
        mode={editorMode}
        item={editingItem}
        creditSuffix={config?.creditSuffix ?? ''}
        iconVersion={iconVersion}
        busy={busy}
        onClose={() => setEditorOpen(false)}
        onSaveCreate={handleCreateItem}
        onSaveEdit={handleEditItem}
        onDelete={handleDeleteItem}
        onReset={handleResetItem}
        onUploadIcon={handleUploadIcon}
        onDeleteIcon={handleDeleteIcon}
      />

      <ImportExportModal
        open={importModalOpen}
        busy={busy}
        onClose={() => setImportModalOpen(false)}
        onImportJson={handleImportJson}
        onExportDiagnostics={handleExportDiagnostics}
        onNotify={notify}
      />

      <UpdateModal
        open={updateModalOpen}
        remoteStatus={remoteStatus}
        busy={busy}
        updateError={updateError}
        onApplyAppUpdate={handleApplyAppUpdate}
        onApplyModUpdate={async () => {
          await handleApplyModUpdate();
          setUpdateModalOpen(false);
        }}
        onDismissTemporarily={() => {
          setUpdateModalOpen(false);
          if (!guideCheckedRef.current) {
            guideCheckedRef.current = true;
            const localHasVerifiedHash =
              /^[a-fA-F0-9]{64}$/.test((configRef.current?.communityVerifiedPasscodeHash ?? '').trim());
            const shouldSkipGuide = Boolean(remoteStatus?.communityVerified || (!remoteStatus?.remoteChecked && localHasVerifiedHash));
            if (!shouldSkipGuide) setGuideOpen(true);
          }
        }}
      />

      <WelcomeGuideModal
        open={guideOpen}
        status={gameStatus}
        config={config}
        remoteStatus={remoteStatus}
        busy={busy}
        onDetectGamePath={handleDetectGamePath}
        onInstallFull={handleInstallFull}
        onOpenJoinUrl={handleOpenJoinUrl}
        onVerifyPasscode={handleVerifyPasscode}
        onGoSettings={() => setTab('settings')}
        onClose={() => setGuideOpen(false)}
      />

      {/* 常驻底部交流加群与版本条 */}
      <footer className="mt-auto border-t-2 border-[#181512] bg-[#FFFBF2]">
        <div className="mx-auto flex max-w-[1400px] flex-wrap items-center justify-between gap-3 px-4 py-2.5 sm:px-6 text-xs">
          <div className="flex flex-wrap items-center gap-2 font-bold text-[#453E38]">
            <span className="rounded border border-[#181512] bg-[#FFE27A] px-1.5 py-0.5 text-[11px] font-black text-[#181512]">
              ItemForge Studio v{remoteStatus?.localAppVersion || '1.3.1'} · Mod v{remoteStatus?.localModVersion || '1.3.1'}
            </span>
            <span>作者：{config?.author || '春风肩上停'}</span>
            <span className="text-[#8C8275]">·</span>
            <span className="inline-flex items-center gap-1 text-[#1E3A8A] font-black">
              <MessageCircle className="h-3.5 w-3.5 text-[#2563EB]" />
              交流 QQ 群：{remoteStatus?.community.qqGroup || extractQqGroup(config?.communityText)}
            </span>
          </div>
          <div className="flex flex-wrap items-center gap-2">
            <button
              type="button"
              onClick={() => void handleOpenJoinUrl()}
              className="inline-flex items-center gap-1 rounded-lg border-2 border-[#181512] bg-[#2563EB] px-2.5 py-1 text-[11px] font-black text-white hover:bg-[#1D4ED8]"
            >
              <ExternalLink className="h-3.5 w-3.5" />
              一键加群
            </button>
            <button
              type="button"
              onClick={async () => {
                const qq = remoteStatus?.community.qqGroup || extractQqGroup(config?.communityText);
                try {
                  await navigator.clipboard.writeText(qq);
                  setFooterCopied(true);
                  notify(`已复制交流 QQ 群号：${qq}`);
                  window.setTimeout(() => setFooterCopied(false), 2000);
                } catch {
                  window.prompt('请复制交流 QQ 群号：', qq);
                }
              }}
              className="inline-flex items-center gap-1 rounded-lg border-2 border-[#181512] bg-[#E8F1FF] px-2.5 py-1 text-[11px] font-black text-[#1D4ED8] hover:bg-[#DBEAFE]"
            >
              {footerCopied ? <CheckCircle2 className="h-3.5 w-3.5 text-[#00A878]" /> : <Copy className="h-3.5 w-3.5" />}
              {footerCopied ? '已复制群号' : '复制群号'}
            </button>
            {remoteStatus && !remoteStatus.communityVerified && (
              <button
                type="button"
                onClick={() => setGuideOpen(true)}
                className="inline-flex items-center gap-1 rounded-lg border-2 border-[#181512] bg-white px-2.5 py-1 text-[11px] font-black text-[#181512] hover:bg-[#FAF6EE]"
              >
                <KeyRound className="h-3.5 w-3.5 text-[#D97706]" />
                输入暗号免打扰
              </button>
            )}
          </div>
        </div>
      </footer>

      {/* 桌游贴纸 Toast 提示 */}
      <div aria-live="polite" className="fixed bottom-5 right-5 z-50 flex max-w-[min(32rem,calc(100vw-2.5rem))] flex-col gap-2 pointer-events-none">
        {toasts.map((t) => (
          <div
            key={t.id}
            className={`pointer-events-none flex items-center gap-2 rounded-xl border-2 border-[#181512] px-4 py-2.5 text-xs font-black shadow-[4px_4px_0_#181512] ${
              t.type === 'error'
                ? 'bg-[#FFE4E2] text-[#991B1B]'
                : 'bg-[#FFE27A] text-[#181512]'
            }`}
          >
            {t.type === 'error' ? (
              <AlertCircle className="h-4 w-4 shrink-0" />
            ) : (
              <CheckCircle2 className="h-4 w-4 text-[#00A878] shrink-0" />
            )}
            <span>{t.text}</span>
          </div>
        ))}
      </div>
    </div>
  );
}

export default App;
