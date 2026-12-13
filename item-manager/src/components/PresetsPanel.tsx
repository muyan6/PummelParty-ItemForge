import type { ItemDefinition, PresetDefinition } from '@contracts/index.js';
import { Check, Sparkles } from 'lucide-react';

interface PresetsPanelProps {
  presets: PresetDefinition[];
  items: ItemDefinition[];
  busy: boolean;
  onApplyPreset: (presetId: string) => Promise<void>;
}

export function PresetsPanel({ presets, items, busy, onApplyPreset }: PresetsPanelProps) {
  const itemMap = new Map(items.map((i) => [i.id, i]));
  const currentEnabledSet = new Set(items.filter((i) => i.enabled).map((i) => i.id));

  return (
    <div className="space-y-6">
      <div className="toy-panel rounded-2xl bg-[#FFFBF2] px-6 py-5 flex flex-wrap items-center justify-between gap-4">
        <div>
          <span className="inline-block rounded-md border-2 border-[#181512] bg-[#FFBE0B] px-2.5 py-0.5 text-[11px] font-black text-[#181512]">
            PARTY DECKS
          </span>
          <h1 className="mt-2 text-2xl font-black tracking-tight text-[#181512]">开黑整蛊主题套牌</h1>
          <p className="mt-1 text-sm font-medium text-[#5E564E]">
            不同局换不同口味：想笑到肚子痛选「变身整蛊」，想彻底绝交选「友尽宫心计」。
          </p>
        </div>
        <div className="rounded-xl border-2 border-[#181512] bg-white px-4 py-2.5 shadow-[3px_3px_0_#181512] text-xs font-bold text-[#181512]">
          工作区已启用{' '}
          <span className="font-mono-num text-lg font-black text-[#FF4D3D]">{currentEnabledSet.size}</span> / {items.length} 件
        </div>
      </div>

      <div className="grid grid-cols-1 gap-5 lg:grid-cols-2">
        {presets.map((preset) => {
          const isExactMatch =
            preset.itemIds.length === currentEnabledSet.size &&
            preset.itemIds.every((id) => currentEnabledSet.has(id));
          const previewItems = preset.itemIds
            .map((id) => itemMap.get(id))
            .filter((x): x is ItemDefinition => Boolean(x));

          return (
            <div key={preset.id} className="toy-card rounded-2xl overflow-hidden flex flex-col">
              {/* 顶部色带 */}
              <div
                className="flex items-center justify-between border-b-2 border-[#181512] px-5 py-3"
                style={{ backgroundColor: preset.accent }}
              >
                <div className="flex items-center gap-2.5">
                  <h3 className="text-base font-black text-white drop-shadow-[1px_1px_0_#181512]">
                    {preset.name}
                  </h3>
                  <span className="rounded-md border-2 border-[#181512] bg-white px-2 py-0.5 text-[11px] font-black text-[#181512]">
                    {preset.badge}
                  </span>
                </div>

                {isExactMatch ? (
                  <span className="inline-flex items-center gap-1 rounded-xl border-2 border-[#181512] bg-[#FFE27A] px-3 py-1 text-xs font-black text-[#181512]">
                    <Check className="h-3.5 w-3.5 stroke-[3]" />
                    工作区已选
                  </span>
                ) : (
                  <button
                    type="button"
                    disabled={busy}
                    onClick={() => {
                      if (
                        !window.confirm(
                          `确定切换为「${preset.name}」？这会把工作区启用池更新为该套牌的 ${preset.itemIds.length} 件道具（之后仍可点底部撤销或切回原池）。`
                        )
                      ) {
                        return;
                      }
                      void onApplyPreset(preset.id);
                    }}
                    className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-white px-3.5 py-1.5 text-xs font-black text-[#181512]"
                  >
                    <Sparkles className="h-3.5 w-3.5" />
                    换上这套牌
                  </button>
                )}
              </div>

              <div className="p-5 flex-1 bg-white">
                <p className="text-xs font-bold leading-relaxed text-[#4E463F]">{preset.subtitle}</p>
                <div className="mt-4 flex flex-wrap gap-1.5">
                  {previewItems.slice(0, 14).map((item) => (
                    <span
                      key={item.id}
                      className="inline-flex items-center gap-1.5 rounded-lg border-2 border-[#181512] bg-[#FAF6EE] px-2.5 py-1 text-[11px] font-bold text-[#181512]"
                    >
                      <span
                        className="h-2 w-2 rounded-full border border-[#181512]"
                        style={{ backgroundColor: item.color }}
                      />
                      {item.name}
                    </span>
                  ))}
                  {previewItems.length > 14 && (
                    <span className="rounded-lg border-2 border-dashed border-[#A89E8E] px-2.5 py-1 text-[11px] font-bold text-[#5E564E]">
                      +{previewItems.length - 14} 件更多
                    </span>
                  )}
                </div>
              </div>
            </div>
          );
        })}
      </div>
    </div>
  );
}
