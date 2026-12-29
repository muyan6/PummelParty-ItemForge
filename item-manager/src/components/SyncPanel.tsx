import { useState } from 'react';
import {
  MAX_CUSTOM_ENABLED_ITEMS,
  MAX_GAME_ITEM_SLOTS,
  NATIVE_GAME_ITEMS,
  type GameStatus,
} from '@contracts/index.js';
import {
  AlertTriangle,
  ArrowDownToLine,
  CheckCircle2,
  ChevronDown,
  ChevronUp,
  Cpu,
  Download,
  FileText,
  FolderCheck,
  History,
  MinusCircle,
  PencilLine,
  PlusCircle,
  RefreshCw,
  RotateCcw,
  Search,
  Trash2,
  UploadCloud,
} from 'lucide-react';

interface SyncPanelProps {
  status: GameStatus | null;
  loading: boolean;
  busy: boolean;
  onRefresh: () => Promise<void>;
  onSync: () => Promise<void>;
  onDeployDll: () => Promise<void>;
  onInstallFull: () => Promise<void>;
  onUninstallFull: () => Promise<void>;
  onDetectGamePath: () => Promise<string | null>;
  onImportFromGame: () => Promise<void>;
  onRollback: (backupId: string) => Promise<void>;
  onExportDiagnostics: () => Promise<void>;
  onGoSettings: () => void;
}

export function SyncPanel({
  status,
  loading,
  busy,
  onRefresh,
  onSync,
  onDeployDll,
  onInstallFull,
  onUninstallFull,
  onDetectGamePath,
  onImportFromGame,
  onRollback,
  onExportDiagnostics,
  onGoSettings,
}: SyncPanelProps) {
  const [showRawDetails, setShowRawDetails] = useState(false);
  const [showAllBackups, setShowAllBackups] = useState(false);

  if (loading && !status) {
    return (
      <div className="space-y-4 animate-pulse">
        <div className="h-28 rounded-2xl border-2 border-[#181512] bg-[#EAE3D5]" />
        <div className="grid grid-cols-1 gap-4 md:grid-cols-3">
          <div className="h-32 rounded-2xl border-2 border-[#181512] bg-[#EAE3D5]" />
          <div className="h-32 rounded-2xl border-2 border-[#181512] bg-[#EAE3D5]" />
          <div className="h-32 rounded-2xl border-2 border-[#181512] bg-[#EAE3D5]" />
        </div>
      </div>
    );
  }

  if (!status) {
    return (
      <div className="toy-panel rounded-2xl bg-[#FFE4E2] p-8 text-center">
        <AlertTriangle className="mx-auto h-8 w-8 text-[#B42318]" />
        <p className="mt-2 text-sm font-black text-[#181512]">无法读取游戏同步状态</p>
        <button
          type="button"
          onClick={onRefresh}
          className="toy-btn mt-4 rounded-xl bg-white px-4 py-2 text-xs font-black text-[#181512]"
        >
          重新检测
        </button>
      </div>
    );
  }

  const totalChanges =
    status.diff.added.length + status.diff.modified.length + status.diff.removed.length + status.diff.runtime.length;
  const isFirstTimeInstall = !status.bepInExInstalled || !status.pluginInstalled;
  const needsDllUpgrade = !status.pluginInstalled || status.diff.runtime.some((entry) => entry.name === 'ItemForge.dll');
  const slotOverflow = status.workspaceEnabledCount > MAX_CUSTOM_ENABLED_ITEMS;

  return (
    <div className="space-y-6">
      {/* Header Banner */}
      <div className="toy-panel rounded-2xl bg-[#FFFBF2] px-6 py-5 flex flex-wrap items-center justify-between gap-4">
        <div>
          <span className="inline-block rounded-md border-2 border-[#181512] bg-[#2563EB] px-2.5 py-0.5 text-[11px] font-black text-white">
            GAME CARTRIDGE SYNC
          </span>
          <h1 className="mt-2 text-2xl font-black tracking-tight text-[#181512]">游戏卡带同步与 3D 引擎部署</h1>
          <p className="mt-1 text-sm font-medium text-[#5E564E]">
            比对 <code className="font-mono-num rounded bg-[#EAE3D5] px-1.5 py-0.5 text-xs font-bold text-[#181512]">BepInEx/plugins/ItemForge</code> 的配置、图标与 DLL；开启自动备份时，同步前生成快照。
          </p>
        </div>

        <div className="flex flex-wrap items-center gap-2.5">
          <button
            type="button"
            disabled={busy}
            onClick={onRefresh}
            className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-white px-3.5 py-2 text-xs font-bold text-[#181512]"
          >
            <RefreshCw className={`h-3.5 w-3.5 ${busy ? 'animate-spin' : ''}`} />
            重新检测
          </button>

          <button
            type="button"
            disabled={busy}
            onClick={onExportDiagnostics}
            title="汇总 Mod 飞行黑匣子 (diagnostics.log)、BepInEx 日志与 Unity Player.log（自动脱敏用户名），遇到卡死请按 Ctrl+Shift+F9 脱困后点此导出发群"
            className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-[#FFF3CD] px-3.5 py-2 text-xs font-black text-[#181512] disabled:opacity-45"
          >
            <FileText className="h-3.5 w-3.5" />
            导出故障日志 (.txt)
          </button>

          <button
            type="button"
            disabled={busy || !status.gamePathValid || isFirstTimeInstall}
            onClick={onImportFromGame}
            title={isFirstTimeInstall ? '请先一键安装 Mod 后再从游戏导入' : undefined}
            className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-white px-3.5 py-2 text-xs font-bold text-[#181512] disabled:opacity-45"
          >
            <ArrowDownToLine className="h-3.5 w-3.5" />
            从游戏导入
          </button>

          {status.bundledPayloadAvailable && status.gamePathValid && (
            <button
              type="button"
              disabled={busy}
              onClick={onInstallFull}
              className={`toy-btn inline-flex items-center gap-1.5 rounded-xl px-4 py-2 text-xs font-black ${
                isFirstTimeInstall
                  ? 'bg-[#00A878] text-white'
                  : 'bg-white text-[#181512]'
              }`}
            >
              <Download className="h-3.5 w-3.5" />
              {isFirstTimeInstall ? '一键安装并启用 Mod' : '重装/修复 Mod 底座'}
            </button>
          )}

          {status.installManifestPresent && status.gamePathValid && (
            <button
              type="button"
              disabled={busy}
              onClick={onUninstallFull}
              className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-white px-3.5 py-2 text-xs font-bold text-[#B42318]"
            >
              <Trash2 className="h-3.5 w-3.5" />
              安全卸载
            </button>
          )}

          {!isFirstTimeInstall && (
            <button
              type="button"
              disabled={busy || !status.gamePathValid || slotOverflow}
              onClick={onSync}
              title={
                slotOverflow
                  ? `已启用 ${status.workspaceEnabledCount} 件，超过游戏自定义上限 ${MAX_CUSTOM_ENABLED_ITEMS} 件`
                  : needsDllUpgrade
                    ? '将自动升级最新版引擎 DLL 并同步全部道具与配置到游戏目录'
                    : undefined
              }
              className="toy-btn inline-flex items-center gap-2 rounded-xl bg-[#FFBE0B] px-5 py-2 text-xs font-black text-[#181512] disabled:opacity-45"
            >
              <UploadCloud className="h-4 w-4" />
              {slotOverflow
                ? `槽位超限 (${status.workspaceEnabledCount}/${MAX_CUSTOM_ENABLED_ITEMS})`
                : needsDllUpgrade
                  ? `一键同步并升级引擎 (${totalChanges})`
                  : totalChanges > 0
                    ? `一键同步到游戏 (${totalChanges} 处变更)`
                    : '重新同步到游戏'}
            </button>
          )}
        </div>
      </div>

      {slotOverflow && (
        <div className="toy-panel rounded-2xl bg-[#FFE4E2] px-5 py-4 flex flex-wrap items-center justify-between gap-3">
          <div className="flex items-start gap-3">
            <AlertTriangle className="mt-0.5 h-5 w-5 shrink-0 text-[#B42318]" />
            <div>
              <div className="text-sm font-black text-[#991B1B]">游戏 64 槽位容量超限（禁止写入）</div>
              <p className="mt-0.5 text-xs font-medium text-[#7F1D1D]">
                当前启用了 {status.workspaceEnabledCount} 件自定义道具，加原版 {NATIVE_GAME_ITEMS} 件共 {status.workspaceEnabledCount + NATIVE_GAME_ITEMS}/{MAX_GAME_ITEM_SLOTS} 槽。请先在卡组中关闭多余道具或切换精简预设（≤ {MAX_CUSTOM_ENABLED_ITEMS} 件）。
              </p>
            </div>
          </div>
        </div>
      )}

      {/* P0-09: 明确展示后端降级原因（损坏清单/未完成事务/权限异常等），严禁吞错并误显“纯净原版” */}
      {status.degradedReason && status.gamePathValid && !isFirstTimeInstall && (
        <div className="toy-panel rounded-2xl bg-[#FFE4E2] px-5 py-4 flex flex-wrap items-center justify-between gap-4" role="alert">
          <div className="flex items-start gap-3">
            <AlertTriangle className="mt-0.5 h-5 w-5 shrink-0 text-[#B42318]" />
            <div>
              <div className="text-sm font-black text-[#991B1B]">检测到同步环境降级或异常</div>
              <p className="mt-0.5 text-xs font-bold text-[#7F1D1D] break-words">{status.degradedReason}</p>
            </div>
          </div>
          <div className="flex flex-wrap items-center gap-2">
            {status.bundledPayloadAvailable && (
              <button
                type="button"
                disabled={busy}
                onClick={onInstallFull}
                className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-[#FF4D3D] px-4 py-2 text-xs font-black text-white"
              >
                <Download className="h-3.5 w-3.5" />
                重装修复 Mod
              </button>
            )}
            <button
              type="button"
              onClick={onGoSettings}
              className="toy-btn rounded-xl bg-white px-3.5 py-2 text-xs font-black text-[#181512]"
            >
              检查目录设置
            </button>
          </div>
        </div>
      )}

      {/* 首次未安装 / 未定位游戏目录引导横幅 */}
      {(!status.gamePathValid || isFirstTimeInstall) && (
        <div
          className={`toy-panel rounded-2xl px-5 py-4 flex flex-wrap items-center justify-between gap-4 ${
            status.gamePathValid && !status.bundledPayloadAvailable ? 'bg-[#FFE4E2]' : 'bg-[#EAFBF4]'
          }`}
        >
          <div className="flex items-start gap-3">
            {status.gamePathValid && status.bundledPayloadAvailable ? (
              <Download className="mt-0.5 h-5 w-5 shrink-0 text-[#047857]" />
            ) : status.gamePathValid && !status.bundledPayloadAvailable ? (
              <AlertTriangle className="mt-0.5 h-5 w-5 shrink-0 text-[#B42318]" />
            ) : (
              <AlertTriangle className="mt-0.5 h-5 w-5 shrink-0 text-[#B45309]" />
            )}
            <div>
              <div className="text-sm font-black text-[#181512]">
                {!status.gamePathValid
                  ? '第 1 步：先定位《揍击派对》游戏目录'
                  : status.bundledPayloadAvailable
                    ? '第 2 步：游戏还是纯净原版，点右侧一键装好 Mod 就能开玩！'
                    : '内置 Mod 安装载荷缺失（可能被 Windows 安全中心 / 杀毒软件拦截）'}
              </div>
              <p className="mt-0.5 text-xs font-medium text-[#374151]">
                {!status.gamePathValid
                  ? (status.degradedReason || '点击「自动识别游戏目录」即可自动找到 Steam 里的 Pummel Party，无需手动配置。')
                  : status.bundledPayloadAvailable
                    ? '一键安装会自动写入 BepInEx 运行时 + 最新插件引擎 + 48 件道具与全部图标（安装前请先退出游戏）。'
                    : '缺少内置 winhttp.dll / BepInEx 核心包，请检查 Windows 安全中心保护历史记录或重新安装正版 ItemForge Studio 后点「重新检测」。'}
              </p>
            </div>
          </div>
          <div className="flex flex-wrap items-center gap-2">
            {!status.gamePathValid && (
              <button
                type="button"
                disabled={busy}
                onClick={() => void onDetectGamePath()}
                className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-[#00A878] px-4 py-2 text-xs font-black text-white"
              >
                <Search className="h-3.5 w-3.5" />
                自动识别游戏目录
              </button>
            )}
            {status.gamePathValid && isFirstTimeInstall && status.bundledPayloadAvailable && (
              <button
                type="button"
                disabled={busy}
                onClick={onInstallFull}
                className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-[#00A878] px-4 py-2 text-xs font-black text-white"
              >
                <Download className="h-3.5 w-3.5" />
                一键安装并启用 Mod
              </button>
            )}
            {status.gamePathValid && isFirstTimeInstall && !status.bundledPayloadAvailable && (
              <button
                type="button"
                disabled={busy}
                onClick={onRefresh}
                className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-[#FF4D3D] px-4 py-2 text-xs font-black text-white"
              >
                <RefreshCw className={`h-3.5 w-3.5 ${busy ? 'animate-spin' : ''}`} />
                重新检测载荷
              </button>
            )}
            <button
              type="button"
              onClick={onGoSettings}
              className="toy-btn rounded-xl bg-white px-3.5 py-2 text-xs font-black text-[#181512]"
            >
              修改游戏路径
            </button>
          </div>
        </div>
      )}

      {/* 三张状态卡 */}
      <div className="grid grid-cols-1 gap-4 md:grid-cols-3">
        <div className="toy-panel rounded-2xl p-4 bg-white">
          <div className="flex items-center justify-between">
            <span className="text-xs font-black text-[#5E564E]">游戏主目录</span>
            <FolderCheck className={`h-5 w-5 ${status.gamePathValid ? 'text-[#00A878]' : 'text-[#FF4D3D]'}`} />
          </div>
          <div className="mt-2 text-base font-black text-[#181512]">
            {status.gamePathValid ? '已定位 PummelParty.exe' : '目录无效'}
          </div>
          <div className="font-mono-num mt-1 truncate text-[11px] font-medium text-[#5E564E]" title={status.gamePath}>
            {status.gamePath || '未设置'}
          </div>
        </div>

        <div className="toy-panel rounded-2xl p-4 bg-white">
          <div className="flex items-center justify-between">
            <span className="text-xs font-black text-[#5E564E]">ItemForge.dll 3D 引擎</span>
            <Cpu className={`h-5 w-5 ${needsDllUpgrade ? 'text-[#FF7A00]' : 'text-[#00A878]'}`} />
          </div>
          <div className="mt-2 flex items-center justify-between gap-2">
            <span className="text-sm font-black text-[#181512]">{status.pluginVersionHint}</span>
            {status.bundledDllAvailable && status.gamePathValid && status.bepInExInstalled ? (
              <button
                type="button"
                disabled={busy}
                onClick={onDeployDll}
                className={`toy-btn shrink-0 whitespace-nowrap rounded-lg px-2.5 py-1 text-[11px] font-black ${
                  needsDllUpgrade ? 'bg-[#FF4D3D] text-white' : 'bg-white text-[#181512]'
                }`}
              >
                {needsDllUpgrade ? '一键升级引擎' : '重刷内置引擎'}
              </button>
            ) : !status.bepInExInstalled && status.gamePathValid ? (
              <span className="shrink-0 whitespace-nowrap rounded-md border border-[#181512] bg-[#FAF6EE] px-2 py-0.5 text-[10px] font-black text-[#5E564E]">
                需先装 BepInEx 底座
              </span>
            ) : null}
          </div>
          <div className="font-mono-num mt-1.5 text-[11px] font-medium text-[#5E564E]">
            磁盘 DLL: {status.pluginSize > 0 ? `${(status.pluginSize / 1024).toFixed(1)} KB` : '未安装'} · 内置 DLL:{' '}
            {status.bundledDllAvailable ? `${(status.bundledDllSize / 1024).toFixed(1)} KB` : '缺失'}
          </div>
        </div>

        <div className="toy-panel rounded-2xl p-4 bg-white">
          <div className="flex items-center justify-between">
            <span className="text-xs font-black text-[#5E564E]">磁盘同步状态</span>
            {status.inSync ? (
              <CheckCircle2 className="h-5 w-5 text-[#00A878]" />
            ) : (
              <AlertTriangle className="h-5 w-5 text-[#FF7A00]" />
            )}
          </div>
          <div className="mt-2 text-base font-black text-[#181512]">
            {status.inSync ? '受管文件已一致' : `待处理 ${totalChanges} 处差异`}
          </div>
          <div className="font-mono-num mt-1 text-[11px] font-medium text-[#5E564E]">
            工作区启用 {status.workspaceEnabledCount} 件 · 游戏文件启用 {status.gameEnabledCount} 件
          </div>
          <p className="mt-2 text-xs font-medium text-[#5E564E]">
            {status.synchronizationReady ? '启动条件满足，需重启游戏加载。' : '启动条件尚未满足，请处理下方环境与文件差异。'}
            尚无本次游戏运行的加载回执。
          </p>
        </div>
      </div>

      {/* 差异预览 Diff：首次未安装时默认折叠底层明细，避免满屏技术项吓到新手 */}
      <div className="toy-panel rounded-2xl overflow-hidden bg-white">
        <div className="flex flex-wrap items-center justify-between gap-2 border-b-2 border-[#181512] bg-[#FAF6EE] px-5 py-3.5">
          <div>
            <h2 className="text-base font-black text-[#181512]">
              {isFirstTimeInstall ? '首次安装文件清单（已自动准备就绪）' : '写入差异清单（Diff）'}
            </h2>
            <p className="text-xs font-bold text-[#5E564E]">
              {isFirstTimeInstall
                ? `游戏尚未安装 Mod：点击上方绿色「一键安装并启用 Mod」即可一步装齐 BepInEx、引擎 DLL 与当前 ${status.workspaceEnabledCount} 件道具/设置，装完直接开玩。`
                : `不变 ${status.diff.unchangedCount} 件 · 新增 ${status.diff.added.length} 件 · 修改 ${status.diff.modified.length} 件 · 移除 ${status.diff.removed.length} 件 · 环境与文件 ${status.diff.runtime.length} 项`}
            </p>
          </div>
          <div className="flex items-center gap-2">
            {isFirstTimeInstall && (
              <button
                type="button"
                onClick={() => setShowRawDetails((v) => !v)}
                className="inline-flex items-center gap-1 rounded-lg border-2 border-[#181512] bg-white px-3 py-1 text-xs font-black text-[#181512] hover:bg-[#FFE27A]"
              >
                {showRawDetails ? <ChevronUp className="h-3.5 w-3.5" /> : <ChevronDown className="h-3.5 w-3.5" />}
                {showRawDetails ? '收起底层明细' : `查看底层明细 (${totalChanges})`}
              </button>
            )}
            {status.lastSyncedAt && (
              <span className="font-mono-num rounded-md border-2 border-[#181512] bg-white px-2.5 py-1 text-[11px] font-bold text-[#181512]">
                上次写入：{new Date(status.lastSyncedAt).toLocaleString('zh-CN')}
              </span>
            )}
          </div>
        </div>

        {(!isFirstTimeInstall || showRawDetails) && (
        <div className="p-5">
          {status.inSync ? (
            <div className="py-10 text-center">
              <CheckCircle2 className="mx-auto h-10 w-10 text-[#00A878]" />
              <p className="mt-2 text-sm font-black text-[#181512]">受管磁盘文件与工作区一致</p>
              <p className="mt-1 text-xs font-medium text-[#5E564E]">
                当前文件包含 {status.gameEnabledCount} 件启用道具，重启后请核对游戏加载日志。
              </p>
            </div>
          ) : (
            <div className="grid grid-cols-1 gap-4 md:grid-cols-3">
              <div className="rounded-xl border-2 border-[#181512] bg-[#EAFBF4] p-3.5">
                <div className="flex items-center gap-1.5 text-xs font-black text-[#065F46]">
                  <PlusCircle className="h-4 w-4" />
                  即将新增 ({status.diff.added.length})
                </div>
                <div className="mt-2.5 max-h-56 space-y-1.5 overflow-y-auto pr-1">
                  {status.diff.added.length === 0 ? (
                    <p className="text-xs text-[#5E564E]">无新增项</p>
                  ) : (
                    status.diff.added.map((d) => (
                      <div key={d.id} className="rounded-lg border border-[#181512] bg-white px-2.5 py-1.5 text-xs">
                        <div className="font-black text-[#181512]">{d.name}</div>
                        <div className="font-mono-num text-[11px] text-[#5E564E]">
                          #{d.id} · {d.kind}
                        </div>
                      </div>
                    ))
                  )}
                </div>
              </div>

              <div className="rounded-xl border-2 border-[#181512] bg-[#FFF8DB] p-3.5">
                <div className="flex items-center gap-1.5 text-xs font-black text-[#92400E]">
                  <PencilLine className="h-4 w-4" />
                  属性变更 ({status.diff.modified.length})
                </div>
                <div className="mt-2.5 max-h-56 space-y-1.5 overflow-y-auto pr-1">
                  {status.diff.modified.length === 0 ? (
                    <p className="text-xs text-[#5E564E]">无修改项</p>
                  ) : (
                    status.diff.modified.map((d) => (
                      <div key={d.id} className="rounded-lg border border-[#181512] bg-white px-2.5 py-1.5 text-xs">
                        <div className="font-black text-[#181512]">{d.name}</div>
                        <div className="text-[11px] font-medium text-[#5E564E]">{d.detail}</div>
                      </div>
                    ))
                  )}
                </div>
              </div>

              <div className="rounded-xl border-2 border-[#181512] bg-[#FFE8E6] p-3.5">
                <div className="flex items-center gap-1.5 text-xs font-black text-[#991B1B]">
                  <MinusCircle className="h-4 w-4" />
                  移出启用池 ({status.diff.removed.length})
                </div>
                <div className="mt-2.5 max-h-56 space-y-1.5 overflow-y-auto pr-1">
                  {status.diff.removed.length === 0 ? (
                    <p className="text-xs text-[#5E564E]">无移除项</p>
                  ) : (
                    status.diff.removed.map((d) => (
                      <div key={d.id} className="rounded-lg border border-[#181512] bg-white px-2.5 py-1.5 text-xs">
                        <div className="font-black text-[#181512]">{d.name}</div>
                        <div className="font-mono-num text-[11px] text-[#5E564E]">
                          #{d.id} · {d.kind}
                        </div>
                      </div>
                    ))
                  )}
                </div>
              </div>
            </div>
          )}
          {status.diff.runtime.length > 0 && (
            <div className="mt-4 rounded-xl border-2 border-[#181512] bg-[#FFF3CD] p-4">
              <h3 className="text-sm font-black text-[#181512]">环境、配置与图标差异 ({status.diff.runtime.length})</h3>
              <ul className="mt-2 space-y-2 text-xs font-medium text-[#5E4A1F]">
                {status.diff.runtime.map((entry, index) => (
                  <li key={`${entry.id}-${entry.name}-${index}`} className="break-words">
                    <span className="font-black">{entry.name}</span>：{entry.detail}
                  </li>
                ))}
              </ul>
            </div>
          )}
        </div>
        )}
      </div>

      {/* 回滚备份历史 */}
      <div className="toy-panel rounded-2xl overflow-hidden bg-white">
        <div className="flex items-center gap-2 border-b-2 border-[#181512] bg-[#FAF6EE] px-5 py-3.5">
          <History className="h-4 w-4 text-[#181512]" />
          <h2 className="text-base font-black text-[#181512]">历史快照与一键回滚</h2>
          <span className="font-mono-num ml-auto rounded-md border-2 border-[#181512] bg-white px-2 py-0.5 text-xs font-bold">
            {status.backups.length} 个快照
          </span>
        </div>

        <div className="px-5 py-2">
          {status.backups.length === 0 ? (
            <p className="py-6 text-center text-xs font-medium text-[#5E564E]">
              暂无快照。启用「写入前自动生成回滚快照」后，同步前会保存受管文件原状。
            </p>
          ) : (
            <div className="divide-y-2 divide-dashed divide-[#E5DDD0]">
              {(showAllBackups ? status.backups : status.backups.slice(0, 8)).map((bak) => (
                <div key={bak.id} className="flex flex-wrap items-center justify-between gap-3 py-3">
                  <div>
                    <div className="flex items-center gap-2">
                      <span className="font-mono-num text-xs font-black text-[#181512]">{bak.id}</span>
                      <span className="rounded-md border border-[#181512] bg-[#FAF6EE] px-2 py-0.5 text-[11px] font-bold text-[#181512]">
                        {bak.reason}
                      </span>
                    </div>
                    <div className="mt-0.5 text-[11px] font-medium text-[#5E564E]">
                      {new Date(bak.createdAt).toLocaleString('zh-CN')} · {bak.itemsCount} 件道具
                      {bak.hasConfig ? ' + config.json' : ''}
                      {bak.hasManifest ? ' · 完整文件清单' : ' · 旧格式：仅恢复已保存文件'}
                    </div>
                  </div>
                  <button
                    type="button"
                    disabled={busy || !status.gamePathValid}
                    onClick={() => onRollback(bak.id)}
                    className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-white px-3 py-1.5 text-xs font-black text-[#181512]"
                  >
                    <RotateCcw className="h-3.5 w-3.5" />
                    回滚到此快照
                  </button>
                </div>
              ))}
              {status.backups.length > 8 && (
                <div className="py-3 text-center">
                  <button
                    type="button"
                    onClick={() => setShowAllBackups((v) => !v)}
                    className="toy-btn rounded-xl bg-white px-4 py-1.5 text-xs font-black text-[#181512]"
                  >
                    {showAllBackups ? '收起历史快照' : `展开全部 ${status.backups.length} 个快照`}
                  </button>
                </div>
              )}
            </div>
          )}
        </div>
      </div>
    </div>
  );
}
