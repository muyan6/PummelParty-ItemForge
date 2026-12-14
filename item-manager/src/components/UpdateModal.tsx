import { useEffect, useRef } from 'react';
import type { RemoteStatusResponse } from '@contracts/index.js';
import { AlertTriangle, ArrowRight, Download, RefreshCw, ShieldCheck, Sparkles } from 'lucide-react';
import { bindDialogFocusRecovery } from './dialogFocus.js';

interface UpdateModalProps {
  open: boolean;
  remoteStatus: RemoteStatusResponse | null;
  busy: boolean;
  updateError: string | null;
  onApplyAppUpdate: () => Promise<void>;
  onApplyModUpdate: () => Promise<void>;
  onDismissTemporarily: () => void;
}

export function UpdateModal({
  open,
  remoteStatus,
  busy,
  updateError,
  onApplyAppUpdate,
  onApplyModUpdate,
  onDismissTemporarily,
}: UpdateModalProps) {
  const dialogRef = useRef<HTMLDialogElement>(null);

  useEffect(() => {
    const dialog = dialogRef.current;
    if (!dialog) return;
    if (open) {
      if (!dialog.open) dialog.showModal();
      const prevOverflow = document.body.style.overflow;
      document.body.style.overflow = 'hidden';
      const unbindFocus = bindDialogFocusRecovery(dialog);
      return () => {
        unbindFocus();
        document.body.style.overflow = prevOverflow;
        if (dialog.open) dialog.close();
      };
    } else if (dialog.open) {
      dialog.close();
    }
  }, [open]);

  if (!open || !remoteStatus?.remoteManifest) return null;

  const manifest = remoteStatus.remoteManifest;
  const hasAppUpdate = remoteStatus.hasAppUpdate;
  const hasModUpdate = remoteStatus.hasModUpdate;
  if (!hasAppUpdate && !hasModUpdate) return null;

  const targetVersion = hasAppUpdate ? manifest.appVersion : manifest.modVersion;
  const currentVersion = hasAppUpdate ? remoteStatus.localAppVersion : remoteStatus.localModVersion;
  const isForced = manifest.forceUpdate !== false;

  return (
    <dialog
      ref={dialogRef}
      onCancel={(e) => {
        // 强更弹窗阻止 Esc 随手误关，确保玩家看到重要更新说明；仅允许通过底部按钮或非强更关闭
        if (isForced || busy) {
          e.preventDefault();
          return;
        }
        onDismissTemporarily();
      }}
      aria-labelledby="update-modal-title"
      className="m-auto w-[min(94vw,560px)] max-h-[90vh] overflow-y-auto rounded-3xl border-[3px] border-[#181512] bg-[#FFFBF2] p-0 shadow-[8px_8px_0_#181512] backdrop:bg-[#181512]/70 backdrop:backdrop-blur-[2px]"
    >
      {/* 醒目顶部强更警示头 */}
      <div className="border-b-[3px] border-[#181512] bg-[#FF4D3D] px-6 py-5 text-white">
        <div className="flex flex-wrap items-center gap-2">
          <span className="inline-flex items-center gap-1 rounded-md border-2 border-[#181512] bg-[#FFBE0B] px-2.5 py-0.5 text-[11px] font-black text-[#181512]">
            <Sparkles className="h-3.5 w-3.5" />
            {isForced ? '重要版本更新 · 强烈建议升级' : '发现新版本'}
          </span>
          {manifest.releasedAt && (
            <span className="font-mono-num rounded-md border border-white/40 bg-black/15 px-2 py-0.5 text-[11px] font-bold text-white">
              {manifest.releasedAt}
            </span>
          )}
        </div>

        <h2 id="update-modal-title" className="mt-2.5 text-2xl font-black tracking-tight text-white">
          {hasAppUpdate ? `揍击整蛊工坊 v${targetVersion} 已发布` : `Mod 游戏引擎 v${targetVersion} 热更新`}
        </h2>

        <div className="mt-2.5 inline-flex items-center gap-2 rounded-xl border-2 border-[#181512] bg-[#FFFBF2] px-3 py-1.5 text-xs font-black text-[#181512]">
          <span className="font-mono-num text-[#6E6459]">当前 v{currentVersion}</span>
          <ArrowRight className="h-3.5 w-3.5 text-[#FF4D3D]" />
          <span className="font-mono-num text-[#00A878]">最新 v{targetVersion}</span>
        </div>
      </div>

      {/* 主体：更新日志 + 安全校验说明 + 操作区 */}
      <div className="space-y-4 px-6 py-5">
        {manifest.changelog.length > 0 && (
          <div className="rounded-2xl border-2 border-[#181512] bg-white p-4">
            <div className="text-xs font-black uppercase tracking-wider text-[#5E564E]">本次更新亮点</div>
            <ul className="mt-2.5 space-y-2 text-xs font-bold leading-relaxed text-[#181512]">
              {manifest.changelog.map((line, idx) => (
                <li key={idx} className="flex items-start gap-2">
                  <span className="mt-0.5 inline-flex h-4 w-4 shrink-0 items-center justify-center rounded-full border border-[#181512] bg-[#FFBE0B] text-[10px] font-black text-[#181512]">
                    {idx + 1}
                  </span>
                  <span>{line}</span>
                </li>
              ))}
            </ul>
          </div>
        )}

        <div className="flex items-start gap-2.5 rounded-xl border-2 border-[#181512] bg-[#EAFBF4] px-3.5 py-2.5 text-xs font-bold text-[#065F46]">
          <ShieldCheck className="mt-0.5 h-4 w-4 shrink-0 text-[#00A878]" />
          <span>
            {hasAppUpdate
              ? '升级全程自动校验 SHA-256 完整性，并完整保留你的自定义道具、图标与工作区设置；安装程序将自动安全覆盖旧版本。'
              : 'Mod 引擎热更新采用 AES-256-GCM 加密校验，无需重装桌面软件，一键同步至游戏目录。'}
          </span>
        </div>

        {updateError && (
          <div
            role="alert"
            className="flex items-start gap-2.5 rounded-xl border-2 border-[#B42318] bg-[#FFE4E2] px-3.5 py-3 text-xs font-black text-[#991B1B]"
          >
            <AlertTriangle className="mt-0.5 h-4 w-4 shrink-0 text-[#B42318]" />
            <div className="space-y-1">
              <div>更新下载或校验失败：{updateError}</div>
              <div className="font-bold text-[#7F1D1D]">请点击下方按钮重试；若持续失败可关闭代理或稍后从群公告链接手动下载覆盖安装。</div>
            </div>
          </div>
        )}

        {/* 主操作按钮区 */}
        <div className="space-y-2.5 pt-1">
          {hasAppUpdate ? (
            <>
              <button
                type="button"
                disabled={busy}
                onClick={() => void onApplyAppUpdate()}
                className="toy-btn flex w-full items-center justify-center gap-2 rounded-2xl bg-[#FF4D3D] px-5 py-3.5 text-sm font-black text-white disabled:opacity-60"
              >
                {busy ? <RefreshCw className="h-4 w-4 animate-spin" /> : <Download className="h-4 w-4" />}
                {busy
                  ? '正在下载并校验安装包，完成后将自动拉起安装向导...'
                  : updateError
                    ? `重试下载并升级到 v${manifest.appVersion}`
                    : `立即升级到最新版 v${manifest.appVersion}（推荐）`}
              </button>

              {hasModUpdate && (
                <button
                  type="button"
                  disabled={busy}
                  onClick={() => void onApplyModUpdate()}
                  className="toy-btn flex w-full items-center justify-center gap-2 rounded-xl bg-white px-4 py-2.5 text-xs font-black text-[#181512] disabled:opacity-50"
                >
                  <Download className="h-3.5 w-3.5 text-[#00A878]" />
                  仅热更游戏内 Mod 引擎 v{manifest.modVersion}（暂不更新客户端）
                </button>
              )}
            </>
          ) : (
            <button
              type="button"
              disabled={busy}
              onClick={() => void onApplyModUpdate()}
              className="toy-btn flex w-full items-center justify-center gap-2 rounded-2xl bg-[#00A878] px-5 py-3.5 text-sm font-black text-white disabled:opacity-60"
            >
              {busy ? <RefreshCw className="h-4 w-4 animate-spin" /> : <Download className="h-4 w-4" />}
              {busy
                ? '正在下载加密热更包并写入游戏目录...'
                : updateError
                  ? `重试一键更新 Mod v${manifest.modVersion}`
                  : `立即一键更新 Mod 引擎 v${manifest.modVersion}`}
            </button>
          )}
        </div>

        {/* 底部防锁死低权重逃生口 */}
        <div className="pt-1 text-center">
          <button
            type="button"
            disabled={busy}
            onClick={onDismissTemporarily}
            className="text-[11px] font-bold text-[#8C8275] underline decoration-dashed underline-offset-4 hover:text-[#181512] disabled:opacity-40"
          >
            暂不更新，稍后再说（顶部将保留更新提醒）
          </button>
        </div>
      </div>
    </dialog>
  );
}
