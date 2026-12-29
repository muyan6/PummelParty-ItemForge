import { useEffect, useRef, useState } from 'react';
import type { ForgeConfig, GameStatus } from '@contracts/index.js';
import type { RemoteStatusResponse } from '../api/client';
import { bindDialogFocusRecovery } from './dialogFocus';
import {
  Check,
  CheckCircle2,
  ChevronDown,
  ChevronRight,
  Copy,
  Download,
  ExternalLink,
  Gamepad2,
  KeyRound,
  MessageCircle,
  Search,
  ShieldCheck,
  Sparkles,
  X,
} from 'lucide-react';

interface WelcomeGuideModalProps {
  open: boolean;
  status: GameStatus | null;
  config: ForgeConfig | null;
  remoteStatus: RemoteStatusResponse | null;
  busy: boolean;
  onDetectGamePath: () => Promise<string | null>;
  onInstallFull: () => Promise<void>;
  onOpenJoinUrl: () => Promise<void>;
  onVerifyPasscode: (passcode: string) => Promise<boolean>;
  onGoSettings: () => void;
  onClose: () => void;
}

export function extractQqGroup(text: string | undefined): string {
  const match = text?.match(/\b(\d{6,12})\b/);
  return match?.[1] ?? '903635610';
}

export function WelcomeGuideModal({
  open,
  status,
  config,
  remoteStatus,
  busy,
  onDetectGamePath,
  onInstallFull,
  onOpenJoinUrl,
  onVerifyPasscode,
  onGoSettings,
  onClose,
}: WelcomeGuideModalProps) {
  const [copied, setCopied] = useState(false);
  const [passcodeExpanded, setPasscodeExpanded] = useState(false);
  const [passcodeInput, setPasscodeInput] = useState('');
  const [passcodeError, setPasscodeError] = useState<string | null>(null);
  const [verifying, setVerifying] = useState(false);
  const dialogRef = useRef<HTMLDialogElement | null>(null);

  // P1-14: 原生 <dialog> 模态层 + Tab 焦点陷阱 + Escape 关闭 + 焦点恢复 + 锁定背景滚动
  useEffect(() => {
    if (!open) return;
    const dialog = dialogRef.current;
    const previousFocus = document.activeElement;
    dialog?.showModal();
    const unbindFocusRecovery = bindDialogFocusRecovery(dialog);
    const prevOverflow = document.body.style.overflow;
    document.body.style.overflow = 'hidden';
    return () => {
      unbindFocusRecovery();
      dialog?.close();
      document.body.style.overflow = prevOverflow;
      if (previousFocus instanceof HTMLElement && previousFocus.isConnected) {
        previousFocus.focus();
      }
    };
  }, [open]);

  if (!open) return null;

  const gameReady = Boolean(status?.gamePathValid);
  const modInstalled = Boolean(status?.bepInExInstalled && status?.pluginInstalled);
  const qqNumber = remoteStatus?.community.qqGroup || extractQqGroup(config?.communityText);
  const communityNotice =
    remoteStatus?.community.notice ||
    config?.communityText?.trim() ||
    `加入交流群 ${qqNumber} 反馈 Bug 或投稿你的整蛊道具脑洞！进群看公告输入暗号可永久关闭弹窗。`;
  const communityVerified = Boolean(remoteStatus?.communityVerified);

  const handleCopyQq = async () => {
    try {
      await navigator.clipboard.writeText(qqNumber);
      setCopied(true);
      window.setTimeout(() => setCopied(false), 2000);
    } catch {
      window.prompt('请复制交流 QQ 群号：', qqNumber);
    }
  };

  const handleSubmitPasscode = async (e: React.FormEvent) => {
    e.preventDefault();
    const trimmed = passcodeInput.trim();
    if (!trimmed) {
      setPasscodeError('请先输入 QQ 群公告里的暗号');
      return;
    }
    setPasscodeError(null);
    setVerifying(true);
    try {
      const ok = await onVerifyPasscode(trimmed);
      if (ok) {
        setPasscodeInput('');
        onClose();
      }
    } catch (err: unknown) {
      setPasscodeError((err as Error).message || '暗号校验失败，请重试');
    } finally {
      setVerifying(false);
    }
  };

  return (
    <dialog
      ref={dialogRef}
      onCancel={(e) => {
        e.preventDefault();
        onClose();
      }}
      className="fixed inset-0 m-auto max-h-none max-w-none w-screen h-screen border-0 bg-transparent p-4 backdrop:bg-black/55 backdrop:backdrop-blur-[2px] flex items-center justify-center overflow-visible"
      aria-labelledby="welcome-guide-title"
    >
      <div className="toy-panel relative w-full max-w-2xl overflow-hidden rounded-3xl bg-[#FFFBF2] max-h-[92vh] flex flex-col">
        {/* 顶栏 */}
        <div className="flex items-start justify-between gap-4 border-b-[3px] border-[#181512] bg-[#FFE27A] px-6 py-4">
          <div>
            <div className="inline-flex items-center gap-1.5 rounded-md border-2 border-[#181512] bg-[#FF4D3D] px-2.5 py-0.5 text-[11px] font-black text-white">
              <Sparkles className="h-3.5 w-3.5" />
              新手 3 步快速上手 · v{remoteStatus?.localAppVersion || '1.3.3'}
            </div>
            <h2 id="welcome-guide-title" className="mt-1.5 text-xl font-black text-[#181512]">
              欢迎使用揍击整蛊工坊（ItemForge Studio）
            </h2>
            <p className="mt-0.5 text-xs font-bold text-[#453E38]">
              跟着下面 3 步点完就能直接进游戏玩，全程不用手动拷文件！
            </p>
          </div>
          <button
            type="button"
            onClick={onClose}
            aria-label="关闭引导"
            className="toy-btn rounded-xl bg-white p-2 text-[#181512]"
          >
            <X className="h-4 w-4" />
          </button>
        </div>

        {/* 主体 */}
        <div className="overflow-y-auto px-6 py-5 space-y-3.5">
          {/* 加群与暗号永久关闭卡（按发布计划 Stage 3 柔性引导） */}
          <div className="rounded-2xl border-2 border-[#181512] bg-[#E8F1FF] p-4 space-y-3">
            <div className="flex flex-wrap items-start justify-between gap-3">
              <div className="flex items-start gap-3">
                <div className="flex h-10 w-10 shrink-0 items-center justify-center rounded-xl border-2 border-[#181512] bg-[#2563EB] text-white">
                  <MessageCircle className="h-5 w-5" />
                </div>
                <div>
                  <div className="flex flex-wrap items-center gap-2">
                    <span className="text-sm font-black text-[#1E3A8A]">
                      玩家交流 / 更新通知 / 道具投稿 QQ 群：{qqNumber}
                    </span>
                    {communityVerified && (
                      <span className="inline-flex items-center gap-1 rounded-md border border-[#181512] bg-[#00A878] px-2 py-0.5 text-[10px] font-black text-white">
                        <ShieldCheck className="h-3 w-3" />
                        暗号已验证（启动自动静默）
                      </span>
                    )}
                  </div>
                  <p className="mt-0.5 text-xs font-bold text-[#181512]">{communityNotice}</p>
                </div>
              </div>
              <div className="flex flex-wrap items-center gap-2">
                <button
                  type="button"
                  onClick={() => void onOpenJoinUrl()}
                  className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-[#2563EB] px-3.5 py-2 text-xs font-black text-white"
                >
                  <ExternalLink className="h-3.5 w-3.5" />
                  一键加入 Q 群 {qqNumber}
                </button>
                <button
                  type="button"
                  onClick={() => void handleCopyQq()}
                  className={`toy-btn inline-flex items-center gap-1.5 rounded-xl px-3 py-2 text-xs font-black ${
                    copied ? 'bg-[#00A878] text-white' : 'bg-white text-[#181512]'
                  }`}
                >
                  {copied ? <CheckCircle2 className="h-3.5 w-3.5" /> : <Copy className="h-3.5 w-3.5" />}
                  {copied ? '已复制群号' : '复制群号'}
                </button>
              </div>
            </div>

            {!communityVerified && (
              <div className="border-t-2 border-dashed border-[#181512]/25 pt-2.5">
                <button
                  type="button"
                  onClick={() => {
                    setPasscodeExpanded((v) => !v);
                    setPasscodeError(null);
                  }}
                  className="inline-flex items-center gap-1.5 text-xs font-black text-[#1E3A8A] hover:underline"
                >
                  {passcodeExpanded ? <ChevronDown className="h-3.5 w-3.5" /> : <ChevronRight className="h-3.5 w-3.5" />}
                  <KeyRound className="h-3.5 w-3.5" />
                  我已进群，输入群公告暗号永久关闭启动提示
                </button>

                {passcodeExpanded && (
                  <form onSubmit={handleSubmitPasscode} className="mt-2.5 space-y-2">
                    <div className="flex flex-wrap items-center gap-2">
                      <input
                        type="text"
                        value={passcodeInput}
                        onChange={(e) => {
                          setPasscodeInput(e.target.value);
                          setPasscodeError(null);
                        }}
                        placeholder="请输入 QQ 群公告里发布的暗号..."
                        className="toy-input flex-1 min-w-[200px] rounded-xl bg-white px-3 py-2 text-xs font-bold"
                        autoFocus
                      />
                      <button
                        type="submit"
                        disabled={verifying || !passcodeInput.trim()}
                        className="toy-btn rounded-xl bg-[#00A878] px-4 py-2 text-xs font-black text-white disabled:opacity-45"
                      >
                        {verifying ? '校验中...' : '验证暗号并永久关闭'}
                      </button>
                    </div>
                    {passcodeError && (
                      <p className="text-xs font-black text-[#B42318]">{passcodeError}</p>
                    )}
                  </form>
                )}
              </div>
            )}
          </div>

          {/* Step 1 */}
          <div
            className={`rounded-2xl border-2 border-[#181512] p-4 ${
              gameReady ? 'bg-[#EAFBF4]' : 'bg-white'
            }`}
          >
            <div className="flex flex-wrap items-center justify-between gap-3">
              <div className="flex items-start gap-3">
                <span
                  className={`flex h-7 w-7 shrink-0 items-center justify-center rounded-full border-2 border-[#181512] text-xs font-black ${
                    gameReady ? 'bg-[#00A878] text-white' : 'bg-[#FFBE0B] text-[#181512]'
                  }`}
                >
                  {gameReady ? <Check className="h-4 w-4 stroke-[3]" /> : '1'}
                </span>
                <div>
                  <div className="text-sm font-black text-[#181512]">
                    定位《揍击派对》游戏目录
                    {gameReady && <span className="ml-2 text-xs text-[#047857]">（已就绪）</span>}
                  </div>
                  <p className="mt-0.5 font-mono-num text-[11px] font-medium text-[#5E564E] break-all">
                    {gameReady ? status?.gamePath : '点右侧按钮自动扫描 Steam 游戏库，无需手动翻文件夹。'}
                  </p>
                </div>
              </div>
              <div className="flex items-center gap-2">
                {!gameReady && (
                  <button
                    type="button"
                    disabled={busy}
                    onClick={() => void onDetectGamePath()}
                    className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-[#00A878] px-3.5 py-2 text-xs font-black text-white"
                  >
                    <Search className="h-3.5 w-3.5" />
                    自动识别 Steam 路径
                  </button>
                )}
                <button
                  type="button"
                  onClick={() => {
                    onClose();
                    onGoSettings();
                  }}
                  className="rounded-xl border-2 border-[#181512] bg-white px-3 py-1.5 text-xs font-bold text-[#181512] hover:bg-[#FAF6EE]"
                >
                  {gameReady ? '修改路径' : '手动填写'}
                </button>
              </div>
            </div>
          </div>

          {/* Step 2 */}
          <div
            className={`rounded-2xl border-2 border-[#181512] p-4 ${
              modInstalled ? 'bg-[#EAFBF4]' : 'bg-white'
            }`}
          >
            <div className="flex flex-wrap items-center justify-between gap-3">
              <div className="flex items-start gap-3">
                <span
                  className={`flex h-7 w-7 shrink-0 items-center justify-center rounded-full border-2 border-[#181512] text-xs font-black ${
                    modInstalled ? 'bg-[#00A878] text-white' : 'bg-[#FFBE0B] text-[#181512]'
                  }`}
                >
                  {modInstalled ? <Check className="h-4 w-4 stroke-[3]" /> : '2'}
                </span>
                <div>
                  <div className="text-sm font-black text-[#181512]">
                    一键安装 Mod 到游戏
                    {modInstalled && <span className="ml-2 text-xs text-[#047857]">（已安装）</span>}
                  </div>
                  <p className="mt-0.5 text-xs font-medium text-[#5E564E]">
                    自动部署 BepInEx 运行时 + v{remoteStatus?.localModVersion || '1.3.3'} 引擎 + 全部 48 件整蛊道具与图标（安装前请退出游戏）。
                  </p>
                  {gameReady && !status?.bundledPayloadAvailable && (
                    <p className="mt-1 text-[11px] font-black text-[#B42318]">
                      内置安装载荷缺失（可能被 Windows 安全中心 / 杀毒软件拦截了 winhttp.dll），请先检查安全中心保护历史记录或重装正版工坊。
                    </p>
                  )}
                </div>
              </div>
              <button
                type="button"
                disabled={busy || !gameReady || !status?.bundledPayloadAvailable}
                onClick={() => void onInstallFull()}
                className={`toy-btn inline-flex items-center gap-1.5 rounded-xl px-4 py-2 text-xs font-black disabled:opacity-45 ${
                  modInstalled ? 'bg-white text-[#181512]' : 'bg-[#00A878] text-white'
                }`}
              >
                <Download className="h-3.5 w-3.5" />
                {modInstalled ? '重新安装/修复' : '一键完整安装 Mod'}
              </button>
            </div>
          </div>

          {/* Step 3 */}
          <div className="rounded-2xl border-2 border-[#181512] bg-white p-4">
            <div className="flex items-start gap-3">
              <span className="flex h-7 w-7 shrink-0 items-center justify-center rounded-full border-2 border-[#181512] bg-[#E8F1FF] text-xs font-black text-[#1D4ED8]">
                3
              </span>
              <div className="space-y-1">
                <div className="flex items-center gap-1.5 text-sm font-black text-[#181512]">
                  <Gamepad2 className="h-4 w-4 text-[#2563EB]" />
                  从 Steam 启动开玩（随时回工坊 DIY 道具）
                </div>
                <p className="text-xs font-medium leading-relaxed text-[#5E564E]">
                  安装完即可直接开玩！想开关道具、切「玩法套牌」或自创 3 段连招，改完点右上角黄色「写入游戏」再重启游戏即可生效。
                </p>
                <p className="text-[11px] font-bold text-[#92400E]">
                  提示：联机时请让房主和好友保持相同版本与道具配置（开局会自动校验）；局内如遇工坊地图卡住按 Ctrl+Shift+F9 安全脱困。
                </p>
              </div>
            </div>
          </div>
        </div>

        {/* 底栏：绝不锁死用户，永远提供无门槛跳过按钮 */}
        <div className="flex flex-wrap items-center justify-between gap-3 border-t-2 border-[#181512] bg-[#FAF6EE] px-6 py-3.5">
          <span className="text-xs font-bold text-[#5E564E]">
            {communityVerified
              ? '已通过群暗号验证，后续启动将自动静默（可从顶栏随时重开）'
              : '未输入暗号也可直接使用全部工坊功能；进群输入暗号后下次不再弹出'}
          </span>
          <button
            type="button"
            onClick={onClose}
            className="toy-btn rounded-xl bg-[#181512] px-5 py-2 text-xs font-black text-[#FFE27A]"
          >
            {communityVerified ? '回到工坊' : '暂不加入，先用工具'}
          </button>
        </div>
      </div>
    </dialog>
  );
}
