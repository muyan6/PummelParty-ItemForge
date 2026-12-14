import { useEffect, useRef, useState } from 'react';
import type { ForgeConfig, UpdateConfigInput } from '@contracts/index.js';
import type { RemoteStatusResponse } from '../api/client';
import {
  ChevronDown,
  ChevronUp,
  ExternalLink,
  Keyboard,
  KeyRound,
  MessageCircle,
  RefreshCw,
  Save,
  Search,
  ShieldCheck,
} from 'lucide-react';

interface SettingsPanelProps {
  config: ForgeConfig | null;
  remoteStatus: RemoteStatusResponse | null;
  busy: boolean;
  checkingUpdate: boolean;
  onSave: (patch: UpdateConfigInput) => Promise<void>;
  onDetectGamePath: () => Promise<string | null>;
  onCheckUpdates: () => Promise<void>;
  onOpenJoinUrl: () => Promise<void>;
  onOpenGuide: () => void;
}

export function SettingsPanel({
  config,
  remoteStatus,
  busy,
  checkingUpdate,
  onSave,
  onDetectGamePath,
  onCheckUpdates,
  onOpenJoinUrl,
  onOpenGuide,
}: SettingsPanelProps) {
  const [sandboxEnabled, setSandboxEnabled] = useState(false);
  const [landlordModeEnabled, setLandlordModeEnabled] = useState(false);
  const [roamingShopEnabled, setRoamingShopEnabled] = useState(false);
  const [sfxVolume, setSfxVolume] = useState(0.55);
  const [gamePath, setGamePath] = useState('');
  const [autoBackup, setAutoBackup] = useState(true);
  const [author, setAuthor] = useState('');
  const [communityText, setCommunityText] = useState('');
  const [creditSuffix, setCreditSuffix] = useState('');
  const [banner, setBanner] = useState(true);
  const [showAdvanced, setShowAdvanced] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const dirtyFieldsRef = useRef<Set<string>>(new Set());

  // P1-15: 自动识别路径触发 config 刷新时，保留用户尚未保存的本地开关草稿，仅同步未脏字段
  useEffect(() => {
    if (!config) return;
    if (!dirtyFieldsRef.current.has('sandboxEnabled')) setSandboxEnabled(Boolean(config.sandboxEnabled));
    if (!dirtyFieldsRef.current.has('landlordModeEnabled')) setLandlordModeEnabled(Boolean(config.landlordModeEnabled));
    if (!dirtyFieldsRef.current.has('roamingShopEnabled')) setRoamingShopEnabled(Boolean(config.roamingShopEnabled));
    if (!dirtyFieldsRef.current.has('sfxVolume')) setSfxVolume(typeof config.sfxVolume === 'number' ? config.sfxVolume : 0.55);
    if (!dirtyFieldsRef.current.has('gamePath')) setGamePath(config.gamePath);
    if (!dirtyFieldsRef.current.has('autoBackup')) setAutoBackup(config.autoBackup);
    if (!dirtyFieldsRef.current.has('author')) setAuthor(config.author);
    if (!dirtyFieldsRef.current.has('communityText')) setCommunityText(config.communityText);
    if (!dirtyFieldsRef.current.has('creditSuffix')) setCreditSuffix(config.creditSuffix);
    if (!dirtyFieldsRef.current.has('banner')) setBanner(Boolean(config.banner));
  }, [config]);

  const markDirty = (field: string) => {
    dirtyFieldsRef.current.add(field);
  };

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!config) return;
    setError(null);
    try {
      await onSave({
        sandboxEnabled,
        landlordModeEnabled,
        roamingShopEnabled,
        sfxVolume: Number(sfxVolume.toFixed(2)),
        gamePath: gamePath.trim(),
        autoBackup,
        author: author.trim() || config.author,
        communityText: communityText.trim(),
        creditSuffix: creditSuffix.trim(),
        banner,
      });
      dirtyFieldsRef.current.clear();
    } catch (err: unknown) {
      setError((err as Error).message || '保存配置失败');
    }
  };

  const handleDetectClick = async () => {
    setError(null);
    try {
      const found = await onDetectGamePath();
      if (found) {
        setGamePath(found);
        dirtyFieldsRef.current.delete('gamePath');
      }
    } catch (err: unknown) {
      setError((err as Error).message || '自动识别失败');
    }
  };

  const qqGroup = remoteStatus?.community.qqGroup || '903635610';
  const communityVerified = Boolean(remoteStatus?.communityVerified);

  return (
    <div className="space-y-6">
      <div className="toy-panel rounded-2xl bg-[#FFFBF2] px-6 py-5">
        <span className="inline-block rounded-md border-2 border-[#181512] bg-[#00A878] px-2.5 py-0.5 text-[11px] font-black text-white">
          工坊设置
        </span>
        <h1 className="mt-2 text-2xl font-black tracking-tight text-[#181512]">游戏目录与常用选项</h1>
        <p className="mt-1 text-sm font-medium text-[#5E564E]">
          修改开关后先点「保存设置」，再点右上角「写入游戏」并重启游戏即可生效。
        </p>
      </div>

      <form onSubmit={handleSubmit} className="grid grid-cols-1 gap-6 lg:grid-cols-5">
        {/* 左侧：玩家真正需要配置的 3 项设置 */}
        <div className="toy-panel rounded-2xl p-6 space-y-5 bg-white lg:col-span-3">
          {error && (
            <div className="rounded-xl border-2 border-[#181512] bg-[#FFE4E2] px-4 py-3 text-sm font-bold text-[#B42318]">
              {error}
            </div>
          )}

          <div>
            <div className="mb-1.5 flex items-center justify-between gap-2">
              <label htmlFor="settings-game-path" className="block text-xs font-black text-[#181512]">
                Pummel Party 游戏安装目录
              </label>
              <button
                type="button"
                disabled={busy}
                onClick={handleDetectClick}
                className="inline-flex items-center gap-1 rounded-lg border-2 border-[#181512] bg-[#EAFBF4] px-2.5 py-0.5 text-[11px] font-black text-[#065F46] hover:bg-[#D1FAE5] disabled:opacity-50"
              >
                <Search className="h-3 w-3" />
                自动识别 Steam 路径
              </button>
            </div>
            <input
              id="settings-game-path"
              type="text"
              value={gamePath}
              onChange={(e) => {
                markDirty('gamePath');
                setGamePath(e.target.value);
              }}
              placeholder="例如：C:\Program Files (x86)\Steam\steamapps\common\Pummel Party"
              className="toy-input font-mono-num w-full rounded-xl px-3.5 py-2.5 text-xs font-bold"
            />
            <p className="mt-1 text-[11px] font-medium text-[#5E564E]">
              需包含 PummelParty.exe，安装或同步前会自动校验目录合法性与写入权限。
            </p>
          </div>

          <div className="space-y-3 pt-1">
            <div className="flex items-center justify-between gap-4 rounded-xl border-2 border-[#181512] bg-[#FAF6EE] px-4 py-3.5">
              <div>
                <div className="text-sm font-black text-[#181512]">写入前自动生成回滚快照</div>
                <div className="text-xs font-medium text-[#5E564E]">
                  推荐开启：每次写入游戏前自动备份当前道具配置，改乱可一键还原。
                </div>
              </div>
              <button
                type="button"
                role="switch"
                aria-checked={autoBackup}
                aria-label="写入前自动生成回滚快照"
                onClick={() => {
                  markDirty('autoBackup');
                  setAutoBackup((v) => !v);
                }}
                className={`relative inline-flex h-7 w-12 shrink-0 cursor-pointer items-center rounded-full border-2 border-[#181512] transition-colors ${
                  autoBackup ? 'bg-[#00A878]' : 'bg-[#D6CEC0]'
                }`}
              >
                <span
                  className={`inline-block h-5 w-5 transform rounded-full border-2 border-[#181512] bg-white transition ${
                    autoBackup ? 'translate-x-5' : 'translate-x-0.5'
                  }`}
                />
              </button>
            </div>

            <div className="flex items-center justify-between gap-4 rounded-xl border-2 border-[#181512] bg-[#FAF6EE] px-4 py-3.5">
              <div>
                <div className="text-sm font-black text-[#181512]">启用单机道具测试沙盒（游戏内按 F8）</div>
                <div className="text-xs font-medium text-[#5E564E]">
                  默认关闭；开启并写入游戏后，仅在单人房主局生效（可随时试玩全部 48 件道具），多人联机自动禁用。
                </div>
              </div>
              <button
                type="button"
                role="switch"
                aria-checked={sandboxEnabled}
                aria-label="启用单机测试沙盒"
                onClick={() => {
                  markDirty('sandboxEnabled');
                  setSandboxEnabled((v) => !v);
                }}
                className={`relative inline-flex h-7 w-12 shrink-0 cursor-pointer items-center rounded-full border-2 border-[#181512] transition-colors ${
                  sandboxEnabled ? 'bg-[#FF7A00]' : 'bg-[#D6CEC0]'
                }`}
              >
                <span
                  className={`inline-block h-5 w-5 transform rounded-full border-2 border-[#181512] bg-white transition ${
                    sandboxEnabled ? 'translate-x-5' : 'translate-x-0.5'
                  }`}
                />
              </button>
            </div>

            <div className="rounded-xl border-2 border-[#181512] bg-[#FFF8E6] p-4 space-y-3">
              <div className="flex items-center justify-between gap-2">
                <div className="text-xs font-black text-[#181512]">
                  v1.2 可选扩展玩法（默认关闭 · 联机时以房主开关为准，全员自动同步）
                </div>
                <span className="rounded-md border border-[#181512] bg-[#FFBE0B] px-2 py-0.5 text-[10px] font-black text-[#181512]">
                  可选模式
                </span>
              </div>

              <div className="flex items-center justify-between gap-4 rounded-xl border-2 border-[#181512] bg-white px-3.5 py-3">
                <div>
                  <div className="text-sm font-black text-[#181512]">大富翁买地收租模式</div>
                  <div className="text-xs font-medium text-[#5E564E]">
                    踩到普通棋盘格可花钥匙买地并升至 Lv3（棋盘显示 3D 领地光环与旗帜），对手踩中自动扣过路费并可强行收购，AI 会自动决策，支持联机同步与伴生存档。
                  </div>
                </div>
                <button
                  type="button"
                  role="switch"
                  aria-checked={landlordModeEnabled}
                  aria-label="启用大富翁买地收租模式"
                  onClick={() => {
                    markDirty('landlordModeEnabled');
                    setLandlordModeEnabled((v) => !v);
                  }}
                  className={`relative inline-flex h-7 w-12 shrink-0 cursor-pointer items-center rounded-full border-2 border-[#181512] transition-colors ${
                    landlordModeEnabled ? 'bg-[#00A878]' : 'bg-[#D6CEC0]'
                  }`}
                >
                  <span
                    className={`inline-block h-5 w-5 transform rounded-full border-2 border-[#181512] bg-white transition ${
                      landlordModeEnabled ? 'translate-x-5' : 'translate-x-0.5'
                    }`}
                  />
                </button>
              </div>

              <div className="flex items-center justify-between gap-4 rounded-xl border-2 border-[#181512] bg-white px-3.5 py-3">
                <div>
                  <div className="text-sm font-black text-[#181512]">流动黑市道具商店</div>
                  <div className="text-xs font-medium text-[#5E564E]">
                    每 3 回合在棋盘随机刷新 3D 紫金黑市摊位，上架 3 件来自当前生效池（含全部自定义与 DIY 道具）的商品，踩中即可用钥匙选购。
                  </div>
                </div>
                <button
                  type="button"
                  role="switch"
                  aria-checked={roamingShopEnabled}
                  aria-label="启用流动黑市道具商店"
                  onClick={() => {
                    markDirty('roamingShopEnabled');
                    setRoamingShopEnabled((v) => !v);
                  }}
                  className={`relative inline-flex h-7 w-12 shrink-0 cursor-pointer items-center rounded-full border-2 border-[#181512] transition-colors ${
                    roamingShopEnabled ? 'bg-[#7C3AED]' : 'bg-[#D6CEC0]'
                  }`}
                >
                  <span
                    className={`inline-block h-5 w-5 transform rounded-full border-2 border-[#181512] bg-white transition ${
                      roamingShopEnabled ? 'translate-x-5' : 'translate-x-0.5'
                    }`}
                  />
                </button>
              </div>
            </div>

            <div className="flex flex-col gap-3 rounded-xl border-2 border-[#181512] bg-[#FAF6EE] px-4 py-3 sm:flex-row sm:items-center sm:justify-between">
              <div className="min-w-0">
                <div className="text-sm font-black text-[#181512]">
                  Mod 道具音效音量（当前：{Math.round(sfxVolume * 100)}%{sfxVolume <= 0.001 ? ' · 已静音' : ''}）
                </div>
                <div className="text-xs font-medium text-[#5E564E]">
                  已接入《揍击派对》原生音效混音总线，自动随游戏内主音量/音效设置缩放；如仍觉偏大，可在此进一步调低或拉到 0% 静音（保存并同步后重启游戏生效）。
                </div>
              </div>
              <div className="flex items-center gap-3 shrink-0">
                <input
                  id="settings-sfx-volume"
                  type="range"
                  min={0}
                  max={100}
                  step={5}
                  value={Math.round(sfxVolume * 100)}
                  onChange={(e) => {
                    markDirty('sfxVolume');
                    setSfxVolume(Number(e.target.value) / 100);
                  }}
                  aria-label="Mod 道具音效音量"
                  className="w-36 accent-[#FF5A36] cursor-pointer"
                />
                <span className="font-mono-num w-11 text-right text-xs font-black text-[#181512]">
                  {Math.round(sfxVolume * 100)}%
                </span>
              </div>
            </div>
          </div>

          {/* P1-15: 高级游戏内署名与横幅设置（补齐配置四点一线闭环） */}
          <div className="rounded-xl border-2 border-[#181512] bg-[#FAF6EE] px-4 py-3">
            <button
              type="button"
              onClick={() => setShowAdvanced((v) => !v)}
              className="flex w-full items-center justify-between text-left text-xs font-black text-[#181512]"
            >
              <span>高级游戏内署名与横幅设置（可选）</span>
              {showAdvanced ? <ChevronUp className="h-4 w-4" /> : <ChevronDown className="h-4 w-4" />}
            </button>
            {showAdvanced && (
              <div className="mt-3 space-y-3 border-t-2 border-dashed border-[#D6CEC0] pt-3">
                <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
                  <div>
                    <label htmlFor="settings-author" className="mb-1 block text-[11px] font-black text-[#181512]">
                      作者署名 (author)
                    </label>
                    <input
                      id="settings-author"
                      type="text"
                      value={author}
                      readOnly
                      className="toy-input w-full rounded-lg px-3 py-1.5 text-xs font-bold bg-[#F3EFE6] text-[#6E6459] cursor-not-allowed"
                    />
                  </div>
                  <div>
                    <label htmlFor="settings-credit-suffix" className="mb-1 block text-[11px] font-black text-[#181512]">
                      道具说明署名后缀 (creditSuffix)
                    </label>
                    <input
                      id="settings-credit-suffix"
                      type="text"
                      value={creditSuffix}
                      placeholder="留空则不追加后缀"
                      onChange={(e) => {
                        markDirty('creditSuffix');
                        setCreditSuffix(e.target.value);
                      }}
                      className="toy-input w-full rounded-lg px-3 py-1.5 text-xs font-bold"
                    />
                  </div>
                </div>
                <div>
                  <label htmlFor="settings-community-text" className="mb-1 block text-[11px] font-black text-[#181512]">
                    游戏内横幅/交流群文案 (communityText)
                  </label>
                  <input
                    id="settings-community-text"
                    type="text"
                    value={communityText}
                    readOnly
                    className="toy-input w-full rounded-lg px-3 py-1.5 text-xs font-bold bg-[#F3EFE6] text-[#6E6459] cursor-not-allowed"
                  />
                  <p className="mt-1 text-[10px] font-bold text-[#6E6459]">
                    官方署名与交流群已锁定防篡改，自定义后缀与横幅开关仍可自由调节。
                  </p>
                </div>
                <label className="flex items-center justify-between gap-3 text-xs font-bold text-[#181512]">
                  <span>游戏启动时显示顶部欢迎横幅 (banner)</span>
                  <input
                    type="checkbox"
                    checked={banner}
                    onChange={(e) => {
                      markDirty('banner');
                      setBanner(e.target.checked);
                    }}
                    className="h-4 w-4 accent-[#00A878]"
                  />
                </label>
              </div>
            )}
          </div>

          <div className="flex justify-end pt-2">
            <button
              type="submit"
              disabled={busy || !config}
              className="toy-btn inline-flex items-center gap-2 rounded-xl bg-[#FFBE0B] px-6 py-2.5 text-sm font-black text-[#181512] disabled:opacity-45"
            >
              <Save className="h-4 w-4" />
              保存设置
            </button>
          </div>
        </div>

        {/* 右侧：对玩家真正有用的游戏内快捷键 & 版本/交流信息 */}
        <div className="space-y-4 lg:col-span-2">
          <div className="toy-panel rounded-2xl p-5 bg-white space-y-3">
            <div className="flex items-center gap-2 text-sm font-black text-[#181512]">
              <Keyboard className="h-4 w-4 text-[#2563EB]" />
              游戏内快捷键与联机须知
            </div>
            <div className="space-y-2.5 text-xs">
              <div className="rounded-xl border-2 border-[#181512] bg-[#FAF6EE] px-3.5 py-2.5">
                <div className="font-black text-[#181512]">
                  <code className="font-mono-num rounded bg-[#FFE27A] px-1.5 py-0.5 text-[11px]">Ctrl + Shift + F9</code>{' '}
                  安全脱困
                </div>
                <p className="mt-1 font-medium text-[#5E564E]">
                  如遇创意工坊地图或极端情况卡住，按下可无作弊安全恢复视角与回合操作（不改血量与钥匙）。
                </p>
              </div>
              <div className="rounded-xl border-2 border-[#181512] bg-[#FAF6EE] px-3.5 py-2.5">
                <div className="font-black text-[#181512]">
                  <code className="font-mono-num rounded bg-[#E8F1FF] px-1.5 py-0.5 text-[11px]">M</code> 键 / 手柄视角键
                </div>
                <p className="mt-1 font-medium text-[#5E564E]">
                  瞄准整蛊道具时可一键切换全图居中俯瞰，看清对手位置再下手。
                </p>
              </div>
              <div className="rounded-xl border-2 border-[#181512] bg-[#FAF6EE] px-3.5 py-2.5">
                <div className="font-black text-[#181512]">联机开黑自动对账</div>
                <p className="mt-1 font-medium text-[#5E564E]">
                  联机时请确保房主与好友版本和道具开关一致；如不一致，开局顶部会自动弹出红条提示具体差异。
                </p>
              </div>
            </div>

            <div className="flex flex-col gap-3 rounded-xl border-2 border-[#181512] bg-[#FAF6EE] px-4 py-3 sm:flex-row sm:items-center sm:justify-between">
              <div className="min-w-0">
                <div className="text-sm font-black text-[#181512]">
                  Mod 道具音效音量（当前：{Math.round(sfxVolume * 100)}%{sfxVolume <= 0.001 ? ' · 已静音' : ''}）
                </div>
                <div className="text-xs font-medium text-[#5E564E]">
                  已接入《揍击派对》原生音效混音总线，自动随游戏内主音量/音效设置缩放；如仍觉偏大，可在此进一步调低或拉到 0% 静音（保存并同步后重启游戏生效）。
                </div>
              </div>
              <div className="flex items-center gap-3 shrink-0">
                <input
                  id="settings-sfx-volume"
                  type="range"
                  min={0}
                  max={100}
                  step={5}
                  value={Math.round(sfxVolume * 100)}
                  onChange={(e) => {
                    markDirty('sfxVolume');
                    setSfxVolume(Number(e.target.value) / 100);
                  }}
                  aria-label="Mod 道具音效音量"
                  className="w-36 accent-[#FF5A36] cursor-pointer"
                />
                <span className="font-mono-num w-11 text-right text-xs font-black text-[#181512]">
                  {Math.round(sfxVolume * 100)}%
                </span>
              </div>
            </div>
          </div>

          <div className="toy-panel rounded-2xl p-5 bg-[#E8F1FF] space-y-3">
            <div className="flex items-center justify-between gap-2">
              <div className="flex items-center gap-2 text-sm font-black text-[#1E3A8A]">
                <MessageCircle className="h-4 w-4 text-[#2563EB]" />
                版本与交流群
              </div>
              <span className="font-mono-num rounded-md border border-[#181512] bg-[#FFE27A] px-2 py-0.5 text-[11px] font-black text-[#181512]">
                v{remoteStatus?.localAppVersion || '1.2.1'} · Mod v{remoteStatus?.localModVersion || '1.2.1'}
              </span>
            </div>

            <div className="flex flex-wrap items-center gap-2 text-xs font-bold text-[#181512]">
              <span>玩家反馈 / 更新通知 QQ 群：{qqGroup}</span>
              {communityVerified && (
                <span className="inline-flex items-center gap-1 rounded-md border border-[#181512] bg-[#00A878] px-2 py-0.5 text-[10px] font-black text-white">
                  <ShieldCheck className="h-3 w-3" />
                  暗号已验证
                </span>
              )}
            </div>

            <div className="flex flex-wrap items-center gap-2 pt-1">
              <button
                type="button"
                onClick={() => void onOpenJoinUrl()}
                className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-[#2563EB] px-3.5 py-1.5 text-xs font-black text-white"
              >
                <ExternalLink className="h-3.5 w-3.5" />
                一键加入 Q 群
              </button>
              <button
                type="button"
                disabled={checkingUpdate || busy}
                onClick={() => void onCheckUpdates()}
                className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-white px-3.5 py-1.5 text-xs font-black text-[#181512] disabled:opacity-50"
              >
                <RefreshCw className={`h-3.5 w-3.5 ${checkingUpdate ? 'animate-spin' : ''}`} />
                检查更新
              </button>
              {!communityVerified && (
                <button
                  type="button"
                  onClick={onOpenGuide}
                  className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-[#FFE27A] px-3.5 py-1.5 text-xs font-black text-[#181512]"
                >
                  <KeyRound className="h-3.5 w-3.5" />
                  输入群暗号免打扰
                </button>
              )}
            </div>
          </div>
        </div>
      </form>
    </div>
  );
}
