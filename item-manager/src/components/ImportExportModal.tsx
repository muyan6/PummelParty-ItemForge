import { useEffect, useRef, useState } from 'react';
import { Download, FileJson, FileText, Upload, X } from 'lucide-react';
import { api } from '../api/client';
import { bindDialogFocusRecovery, cycleDialogFocus } from './dialogFocus';

interface ImportExportModalProps {
  open: boolean;
  busy: boolean;
  onClose: () => void;
  onImportJson: (items: unknown[]) => Promise<void>;
  onExportDiagnostics?: () => Promise<void>;
  onNotify: (msg: string, type?: 'success' | 'error') => void;
}

export function ImportExportModal({
  open,
  busy,
  onClose,
  onImportJson,
  onExportDiagnostics,
  onNotify,
}: ImportExportModalProps) {
  const [jsonText, setJsonText] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [downloading, setDownloading] = useState(false);
  const dialogRef = useRef<HTMLDialogElement | null>(null);

  useEffect(() => {
    if (!open) return;
    const dialog = dialogRef.current;
    const previousFocus = document.activeElement;
    const previousOverflow = document.body.style.overflow;
    dialog?.showModal();
    const unbindFocusRecovery = bindDialogFocusRecovery(dialog);
    document.body.style.overflow = 'hidden';
    return () => {
      unbindFocusRecovery();
      dialog?.close();
      document.body.style.overflow = previousOverflow;
      if (previousFocus instanceof HTMLElement && previousFocus.isConnected) previousFocus.focus();
    };
  }, [open]);

  if (!open) return null;
  const requestClose = () => {
    if (busy || downloading) return;
    if (jsonText.trim() && !window.confirm('关闭并保留尚未导入的 JSON 草稿？')) return;
    onClose();
  };

  const handleDownload = async (scope: 'enabled' | 'all') => {
    if (busy || downloading) return;
    setDownloading(true);
    try {
      const res = await api.exportItems(scope);
      const blob = new Blob([JSON.stringify(res.items, null, 2)], { type: 'application/json' });
      const url = URL.createObjectURL(blob);
      const a = document.createElement('a');
      a.href = url;
      a.download = `pummel-toybox-${scope}-${res.count}items.json`;
      a.click();
      URL.revokeObjectURL(url);
      onNotify(`已导出 ${res.count} 件道具配置 (.json)`, 'success');
    } catch (err: unknown) {
      onNotify((err as Error).message || '导出失败', 'error');
    } finally {
      setDownloading(false);
    }
  };

  const handleFileUpload = (e: React.ChangeEvent<HTMLInputElement>) => {
    const file = e.target.files?.[0];
    e.target.value = '';
    if (!file) return;
    const reader = new FileReader();
    reader.onerror = () => setError('读取 JSON 文件失败，请重新选择文件');
    reader.onload = () => {
      if (typeof reader.result === 'string') {
        setJsonText(reader.result);
        setError(null);
      }
    };
    reader.readAsText(file, 'utf-8');
  };

  const handleImportSubmit = async () => {
    setError(null);
    if (!jsonText.trim()) {
      setError('请粘贴 JSON 内容或选择本地 items.json 文件');
      return;
    }
    try {
      const parsed = JSON.parse(jsonText);
      const list = Array.isArray(parsed) ? parsed : Array.isArray(parsed?.items) ? parsed.items : null;
      if (!list) {
        setError('JSON 必须是道具数组 [...] 格式');
        return;
      }
      await onImportJson(list);
      setJsonText('');
      onClose();
    } catch (err: unknown) {
      setError(`${err instanceof SyntaxError ? 'JSON 解析失败' : '导入失败'}: ${(err as Error).message}`);
    }
  };

  return (
    <dialog
      ref={dialogRef}
      aria-labelledby="import-export-title"
      aria-modal="true"
      tabIndex={-1}
      onKeyDown={cycleDialogFocus}
      onCancel={(event) => { event.preventDefault(); requestClose(); }}
      onClick={(event) => { if (event.target === event.currentTarget) requestClose(); }}
      className="fixed inset-0 z-50 m-0 h-dvh max-h-none w-full max-w-none items-center justify-center border-0 bg-transparent p-4 text-inherit open:flex backdrop:bg-[#181512]/55 backdrop:backdrop-blur-[2px]"
    >
      <div className="toy-panel relative z-10 max-h-[calc(100dvh-2rem)] w-full max-w-2xl overflow-y-auto rounded-2xl">
        <div className="flex items-center justify-between border-b-2 border-[#181512] bg-[#FFE27A] px-6 py-4">
          <div className="flex items-center gap-2.5">
            <FileJson className="h-5 w-5 text-[#181512]" />
            <h2 id="import-export-title" className="text-base font-black text-[#181512]">联机卡组分享 · 导入 / 导出</h2>
          </div>
          <button
            type="button"
            disabled={busy || downloading}
            aria-label="关闭导入导出窗口"
            onClick={requestClose}
            className="toy-btn rounded-lg bg-white p-1.5 text-[#181512]"
          >
            <X className="h-4 w-4" />
          </button>
        </div>

        <div className="bg-[#FAF6EE] p-6 space-y-5">
          {onExportDiagnostics && (
            <div className="rounded-xl border-2 border-[#181512] bg-[#FFF3CD] p-4 flex flex-wrap items-center justify-between gap-3">
              <div className="min-w-0 flex-1">
                <h3 className="text-sm font-black text-[#181512]">要反馈游戏卡死 / 联机异常？请导故障日志 (.txt)</h3>
                <p className="mt-1 text-xs font-medium text-[#5E564E]">
                  下方的 <code className="font-mono-num font-bold">.json</code> 仅是道具配置表，不包含报错堆栈。反馈 Bug 请点右侧导出 <code className="font-mono-num font-bold">ItemForge-Diagnostics-*.txt</code> 发群！
                </p>
              </div>
              <button
                type="button"
                disabled={busy || downloading}
                onClick={async () => {
                  await onExportDiagnostics();
                }}
                className="toy-btn inline-flex shrink-0 items-center gap-1.5 rounded-xl bg-[#181512] px-4 py-2 text-xs font-black text-[#FFE27A] disabled:opacity-45"
              >
                <FileText className="h-3.5 w-3.5" />
                直接导出故障诊断日志 (.txt)
              </button>
            </div>
          )}

          <div className="toy-panel rounded-xl p-4">
            <h3 className="text-sm font-black text-[#181512]">发给开黑好友（一键同步同款整蛊池）</h3>
            <p className="mt-1 text-xs font-medium text-[#5E564E]">
              导出游戏配置文件后，好友仍需安装相同插件、写入配置并重启游戏；当前页面不验证联机加载状态。
            </p>
            <div className="mt-3 flex flex-wrap gap-2.5">
              <button
                type="button"
                disabled={busy || downloading}
                onClick={() => handleDownload('enabled')}
                className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-[#FFBE0B] px-4 py-2 text-xs font-black text-[#181512]"
              >
                <Download className="h-3.5 w-3.5" />
                导出工作区已启用道具 (.json)
              </button>
              <button
                type="button"
                disabled={busy || downloading}
                onClick={() => handleDownload('all')}
                className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-white px-4 py-2 text-xs font-bold text-[#181512]"
              >
                <Download className="h-3.5 w-3.5" />
                导出全部游戏道具配置 (.json)
              </button>
            </div>
          </div>

          <div className="space-y-3">
            <div className="flex items-center justify-between">
              <h3 className="text-sm font-black text-[#181512]">导入外部 items.json</h3>
              <label className="toy-btn inline-flex cursor-pointer items-center gap-1.5 rounded-xl bg-white px-3 py-1.5 text-xs font-bold text-[#181512]">
                <Upload className="h-3.5 w-3.5" />
                选择本地 JSON 文件
                <input type="file" accept=".json,application/json" disabled={busy} className="sr-only" onChange={handleFileUpload} />
              </label>
            </div>

            <textarea
              aria-label="待导入的道具 JSON"
              value={jsonText}
              onChange={(e) => setJsonText(e.target.value)}
              rows={6}
              placeholder='粘贴 JSON 数组，例如：[{"id":900000201,"name":"超级变鸡","desc":"变成鸡","kind":"chicken_curse","amount":5}]'
              className="toy-input font-mono-num w-full rounded-xl p-3.5 text-xs"
            />

            {error && (
              <div className="rounded-xl border-2 border-[#181512] bg-[#FFE4E2] px-3.5 py-2.5 text-xs font-bold text-[#B42318]">
                {error}
              </div>
            )}

            <div className="flex justify-end gap-2">
              <button
                type="button"
                disabled={busy || downloading}
                onClick={requestClose}
                className="toy-btn rounded-xl bg-white px-4 py-2 text-xs font-bold text-[#181512]"
              >
                取消
              </button>
              <button
                type="button"
                disabled={busy}
                onClick={handleImportSubmit}
                className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-[#2563EB] px-4 py-2 text-xs font-black text-white"
              >
                <Upload className="h-3.5 w-3.5" />
                解析并合并导入
              </button>
            </div>
          </div>
        </div>
      </div>
    </dialog>
  );
}
