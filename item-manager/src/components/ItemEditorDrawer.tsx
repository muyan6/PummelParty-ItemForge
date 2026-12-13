import { useEffect, useRef, useState } from 'react';
import {
  ASYNC_DISPLACEMENT_KINDS,
  CATEGORY_META,
  EFFECT_METADATA,
  describeEffectiveParameters,
  ITEM_CATEGORIES,
  ITEM_KINDS,
  ITEM_RARITIES,
  MODEL_TEMPLATES,
  RARITY_DEFAULT_WEIGHT,
  RARITY_META,
  TARGET_META,
  TARGET_MODES,
  validateComboAsyncGuard,
  type ComboEffectStep,
  type CreateItemInput,
  type ItemCategory,
  type ItemDefinition,
  type ItemKind,
  type ItemRarity,
  type TargetMode,
  type UpdateItemInput,
} from '@contracts/index.js';
import { Box, Check, Clapperboard, ImagePlus, Layers, Plus, RotateCcw, Save, Trash2, X } from 'lucide-react';
import { ItemIconBadge } from './ItemIconBadge';
import { bindDialogFocusRecovery, cycleDialogFocus } from './dialogFocus';

const COLOR_SWATCHES = [
  '#FF4D3D',
  '#FF7A00',
  '#FFBE0B',
  '#16A34A',
  '#00A878',
  '#0EA5E9',
  '#2563EB',
  '#6366F1',
  '#7C3AED',
  '#EC4899',
  '#E11D48',
  '#7C2D12',
];

interface ItemEditorDrawerProps {
  open: boolean;
  mode: 'create' | 'edit';
  item: ItemDefinition | null;
  creditSuffix: string;
  iconVersion: number;
  busy: boolean;
  onClose: () => void;
  onSaveCreate: (input: CreateItemInput) => Promise<void>;
  onSaveEdit: (id: number, patch: UpdateItemInput) => Promise<void>;
  onDelete: (id: number) => Promise<boolean>;
  onReset: (id: number) => Promise<boolean>;
  onUploadIcon: (id: number, dataUrl: string) => Promise<void>;
  onDeleteIcon: (id: number) => Promise<void>;
}

export function ItemEditorDrawer({
  open,
  mode,
  item,
  creditSuffix,
  iconVersion,
  busy,
  onClose,
  onSaveCreate,
  onSaveEdit,
  onDelete,
  onReset,
  onUploadIcon,
  onDeleteIcon,
}: ItemEditorDrawerProps) {
  const [name, setName] = useState('');
  const [desc, setDesc] = useState('');
  const [kind, setKind] = useState<ItemKind>('chicken_curse');
  const [amount, setAmount] = useState(5);
  const [amountText, setAmountText] = useState('5');
  const [secondaryAmount, setSecondaryAmount] = useState(16);
  const [secondaryAmountText, setSecondaryAmountText] = useState('16');
  const [target, setTarget] = useState<TargetMode>('leader');
  const [modelTemplate, setModelTemplate] = useState<number>(-1);
  const [category, setCategory] = useState<ItemCategory>('prank');
  const [rarity, setRarity] = useState<ItemRarity>('epic');
  const [weaponSpaceItem, setWeaponSpaceItem] = useState(false);
  const [dropWeight, setDropWeight] = useState(0.65);
  const [color, setColor] = useState('#FF4D3D');
  const [iconKey, setIconKey] = useState('chicken');
  const [enabled, setEnabled] = useState(true);
  const [tagsText, setTagsText] = useState('');
  const [comboEffects, setComboEffects] = useState<ComboEffectStep[]>([]);
  const [comboKeys, setComboKeys] = useState<string[]>([]);
  const comboUidCounter = useRef(1);
  const nextComboKey = () => `step-${comboUidCounter.current++}`;
  const [localError, setLocalError] = useState<string | null>(null);
  const fileInputRef = useRef<HTMLInputElement | null>(null);
  const dialogRef = useRef<HTMLDialogElement | null>(null);
  const initializedItem = useRef<string | null>(null);
  const [initialDraft, setInitialDraft] = useState('');

  useEffect(() => {
    if (!open) return;
    const dialog = dialogRef.current;
    const previousFocus = document.activeElement;
    dialog?.showModal();
    const unbindFocusRecovery = bindDialogFocusRecovery(dialog);
    const previousOverflow = document.body.style.overflow;
    document.body.style.overflow = 'hidden';
    return () => {
      unbindFocusRecovery();
      dialog?.close();
      document.body.style.overflow = previousOverflow;
      if (previousFocus instanceof HTMLElement && previousFocus.isConnected) previousFocus.focus();
    };
  }, [open]);

  useEffect(() => {
    if (!open) { initializedItem.current = null; return; }
    const identity = `${mode}:${item?.id ?? 'new'}`;
    if (initializedItem.current === identity) return;
    initializedItem.current = identity;
    setLocalError(null);
    if (mode === 'edit' && item) {
      setName(item.name);
      setDesc(item.desc);
      setKind(item.kind);
      setAmount(item.amount);
      setAmountText(String(item.amount));
      setSecondaryAmount(item.secondaryAmount);
      setSecondaryAmountText(String(item.secondaryAmount));
      setTarget(item.target);
      setModelTemplate(item.modelTemplate ?? -1);
      setCategory(item.category);
      setRarity(item.rarity);
      setWeaponSpaceItem(Boolean(item.weaponSpaceItem));
      setDropWeight(item.dropWeight ?? RARITY_DEFAULT_WEIGHT[item.rarity]);
      setColor(item.color);
      setIconKey(item.iconKey);
      setEnabled(item.enabled);
      setTagsText(item.tags.join(', '));
      const nextCombo = (item.comboEffects ?? []).map((s) => ({ ...s }));
      setComboEffects(nextCombo);
      setComboKeys(nextCombo.map(() => nextComboKey()));
      setInitialDraft(JSON.stringify([item.name, item.desc, item.kind, item.amount, item.secondaryAmount, item.target, item.modelTemplate ?? -1, item.category, item.rarity, Boolean(item.weaponSpaceItem), item.dropWeight ?? RARITY_DEFAULT_WEIGHT[item.rarity], item.color, item.iconKey, item.enabled, item.tags.join(', '), nextCombo]));
    } else {
      const defMeta = EFFECT_METADATA.sky_drop;
      setName('新整蛊道具');
      setDesc('把领先者弹射到 18 米高空再随机砸落，摔掉 6 点生命！');
      setKind('sky_drop');
      setAmount(6);
      setAmountText('6');
      setSecondaryAmount(0);
      setSecondaryAmountText('0');
      setTarget('leader');
      setModelTemplate(defMeta.defaultModelId);
      setCategory(defMeta.category);
      setRarity('epic');
      setWeaponSpaceItem(false);
      setDropWeight(RARITY_DEFAULT_WEIGHT.epic);
      setColor(defMeta.defaultColor);
      setIconKey(defMeta.defaultIconKey);
      setEnabled(true);
      setTagsText('自创整蛊');
      setComboEffects([]);
      setComboKeys([]);
      setInitialDraft(JSON.stringify(['新整蛊道具', '把领先者弹射到 18 米高空再随机砸落，摔掉 6 点生命！', 'sky_drop', 6, 0, 'leader', defMeta.defaultModelId, defMeta.category, 'epic', false, RARITY_DEFAULT_WEIGHT.epic, defMeta.defaultColor, defMeta.defaultIconKey, true, '自创整蛊', []]));
    }
  }, [open, mode, item]);

  if (!open) return null;

  const effectMeta = EFFECT_METADATA[kind];
  const effectiveParameters = describeEffectiveParameters(kind, amount, secondaryAmount);
  const resolvedModelId = modelTemplate >= 0 ? modelTemplate : effectMeta.defaultModelId;
  const resolvedModelName =
    MODEL_TEMPLATES.find((m) => m.id === resolvedModelId)?.name ?? '默认模型';
  const comboAsyncError = validateComboAsyncGuard(kind, comboEffects);
  const dirty = JSON.stringify([name, desc, kind, amount, secondaryAmount, target, modelTemplate, category, rarity, weaponSpaceItem, dropWeight, color, iconKey, enabled, tagsText, comboEffects]) !== initialDraft;
  const requestClose = () => {
    if (busy) return;
    if (dirty && !window.confirm('放弃尚未保存的道具改造？已上传或清除的图标已单独保存。')) return;
    onClose();
  };

  const handleKindChange = (nextKind: ItemKind) => {
    setKind(nextKind);
    const meta = EFFECT_METADATA[nextKind];
    setCategory(meta.category);
    setColor(meta.defaultColor);
    setIconKey(meta.defaultIconKey);
    setModelTemplate(meta.defaultModelId);
    // P1-13: 切换主效果时自动清理未读取的残余参数，避免保存脏字段
    if (!meta.usesAmount) { setAmount(0); setAmountText('0'); }
    if (!meta.usesSecondary) { setSecondaryAmount(0); setSecondaryAmountText('0'); }
    if (!meta.usesTarget) setTarget('auto');
  };

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (busy) return;
    setLocalError(null);
    if (!name.trim()) {
      setLocalError('请填写道具名称');
      return;
    }
    if (!desc.trim()) {
      setLocalError('请填写道具描述');
      return;
    }
    if (!/^#[0-9A-Fa-f]{6}$/.test(color)) {
      setLocalError('颜色格式必须为 #RRGGBB');
      return;
    }
    if (![amount, secondaryAmount].every((value) => Number.isInteger(value) && value >= 0 && value <= 999)) {
      setLocalError('主数值和副数值必须是 0–999 的整数');
      return;
    }
    if (!Number.isFinite(dropWeight) || dropWeight < 0.05 || dropWeight > 5) {
      setLocalError('掉落权重必须在 0.05–5 之间');
      return;
    }
    if (comboAsyncError) {
      setLocalError(comboAsyncError);
      return;
    }
    for (const [idx, step] of comboEffects.entries()) {
      if (![step.amount, step.secondaryAmount].every((v) => Number.isInteger(v) && v >= 0 && v <= 999)) {
        setLocalError(`复合效果 #${idx + 1} 的主副数值必须是 0–999 的整数`);
        return;
      }
      if (!Number.isInteger(step.chance) || step.chance < 1 || step.chance > 100) {
        setLocalError(`复合效果 #${idx + 1} 的触发概率必须是 1–100 的整数`);
        return;
      }
    }

    const tags = tagsText
      .split(/[,，\s]+/)
      .map((s) => s.trim())
      .filter(Boolean)
      .slice(0, 6);

    const payload = {
      name: name.trim(),
      desc: desc.trim(),
      kind,
      amount,
      secondaryAmount,
      target,
      modelTemplate,
      category,
      rarity,
      weaponSpaceItem,
      dropWeight,
      color,
      iconKey,
      enabled,
      tags,
      comboEffects,
    };

    try {
      if (mode === 'create') {
        await onSaveCreate(payload);
      } else if (item) {
        await onSaveEdit(item.id, payload);
      }
      onClose();
    } catch (err: unknown) {
      setLocalError((err as Error).message || '保存失败');
    }
  };

  const handleFileSelected = async (e: React.ChangeEvent<HTMLInputElement>) => {
    const file = e.target.files?.[0];
    e.target.value = '';
    if (!file || !item) return;
    if (file.type !== 'image/png' && !file.name.toLowerCase().endsWith('.png')) {
      setLocalError('自定义图标仅支持 PNG 格式图片');
      return;
    }
    if (file.size > 2 * 1024 * 1024) {
      setLocalError('图标大小不能超过 2 MB');
      return;
    }
    const reader = new FileReader();
    reader.onerror = () => setLocalError('读取 PNG 文件失败，请重新选择文件');
    reader.onload = async () => {
      if (typeof reader.result === 'string') {
        try {
          setLocalError(null);
          await onUploadIcon(item.id, reader.result);
        } catch (err: unknown) {
          setLocalError((err as Error).message || '上传图标失败');
        }
      }
    };
    reader.readAsDataURL(file);
  };

  return (
    <dialog
      ref={dialogRef}
      aria-labelledby="item-editor-title"
      aria-modal="true"
      tabIndex={-1}
      onKeyDown={cycleDialogFocus}
      onCancel={(event) => { event.preventDefault(); requestClose(); }}
      onClick={(event) => { if (event.target === event.currentTarget) requestClose(); }}
      className="fixed inset-0 z-50 m-0 h-dvh max-h-none w-full max-w-none justify-end border-0 bg-transparent p-0 text-inherit open:flex backdrop:bg-[#181512]/55 backdrop:backdrop-blur-[2px]"
    >
      <aside className="relative z-10 flex h-full w-full max-w-xl flex-col border-l-3 border-[#181512] bg-[#FAF6EE] shadow-[-8px_0_0_#181512]">
        {/* Header */}
        <div className="flex items-center justify-between border-b-2 border-[#181512] bg-[#FFE27A] px-6 py-4">
          <div>
            <div className="flex items-center gap-2">
              <h2 id="item-editor-title" className="text-lg font-black text-[#181512]">
                {mode === 'create' ? '打造新整蛊道具' : `改造道具 · ${item?.name ?? ''}`}
              </h2>
              {mode === 'edit' && item && (
                <span className="font-mono-num rounded-md border-2 border-[#181512] bg-white px-2 py-0.5 text-xs font-bold text-[#181512]">
                  #{item.id}
                </span>
              )}
            </div>
            <p className="mt-0.5 text-xs font-medium text-[#473D2B]">
              绑定游戏真实 3D 模型与物理动画协程，同步后重启 Pummel Party 生效
            </p>
          </div>
          <button
            type="button"
            disabled={busy}
            onClick={requestClose}
            className="toy-btn rounded-xl bg-white p-2 text-[#181512]"
            aria-label="关闭编辑面板"
          >
            <X className="w-4 h-4" />
          </button>
        </div>

        {/* Body */}
        <form onSubmit={handleSubmit} className="flex-1 overflow-y-auto px-6 py-5 space-y-5">
          {/* 实体卡牌实时预览 */}
          <div className="toy-panel rounded-2xl overflow-hidden">
            <div
              className="flex items-center justify-between border-b-2 border-[#181512] px-4 py-2"
              style={{ backgroundColor: CATEGORY_META[category].tintBg }}
            >
              <span className="text-xs font-black uppercase tracking-wide text-[#181512]">
                游戏内物品栏 & 演出规格预览
              </span>
              <span
                className="rounded-md border-2 border-[#181512] px-2 py-0.5 text-[11px] font-bold"
                style={{ backgroundColor: RARITY_META[rarity].bg, color: RARITY_META[rarity].text }}
              >
                {RARITY_META[rarity].label}
              </span>
            </div>
            <div className="p-4 flex items-start gap-4 bg-white">
              <ItemIconBadge
                id={item?.id ?? 0}
                iconKey={iconKey}
                color={/^#[0-9A-Fa-f]{6}$/.test(color) ? color : '#FF4D3D'}
                hasCustomIcon={mode === 'edit' && Boolean(item?.hasCustomIcon)}
                iconVersion={iconVersion}
                size="lg"
              />
              <div className="min-w-0 flex-1">
                <div className="flex items-center gap-2">
                  <span className="text-base font-black text-[#181512] truncate">{name || '未命名道具'}</span>
                  <span className="font-mono-num text-[11px] font-bold text-[#6E6459]">[{kind}]</span>
                </div>
                <p className="mt-1 text-xs font-medium leading-relaxed text-[#453E38]">
                  {desc || '道具描述将显示在这里'}
                  {creditSuffix && <span className="font-bold text-[#FF4D3D]">{creditSuffix}</span>}
                </p>
                <div className="mt-2.5 flex flex-wrap items-center gap-1.5 text-[11px] font-bold">
                  <span className="inline-flex items-center gap-1 rounded-md border border-[#181512] bg-[#FFF4CC] px-2 py-0.5 text-[#181512]">
                    <Box className="w-3 h-3" /> {resolvedModelName.split(' ')[0]}
                  </span>
                  <span className="inline-flex items-center gap-1 rounded-md border border-[#181512] bg-[#E8F1FF] px-2 py-0.5 text-[#1D4ED8]">
                    <Clapperboard className="w-3 h-3" /> {effectMeta.animBadge}
                  </span>
                </div>
              </div>
            </div>
          </div>

          {localError && (
            <div className="rounded-xl border-2 border-[#181512] bg-[#FFE4E2] px-4 py-3 text-sm font-bold text-[#B42318]">
              {localError}
            </div>
          )}

          {/* 名称与文案 */}
          <div className="space-y-4">
            <div>
              <label htmlFor="item-name" className="mb-1.5 block text-xs font-black text-[#181512]">道具名称</label>
              <input
                id="item-name"
                type="text"
                value={name}
                onChange={(e) => setName(e.target.value)}
                maxLength={40}
                placeholder="例如：咯咯变鸡魔咒"
                className="toy-input w-full rounded-xl px-3.5 py-2.5 text-sm font-bold"
              />
            </div>

            <div>
              <label htmlFor="item-desc" className="mb-1.5 block text-xs font-black text-[#181512]">游戏内说明文案</label>
              <textarea
                id="item-desc"
                value={desc}
                onChange={(e) => setDesc(e.target.value)}
                rows={2}
                maxLength={200}
                placeholder="写得越欠揍越好，悬停道具时展示"
                className="toy-input w-full rounded-xl px-3.5 py-2.5 text-sm font-medium resize-none"
              />
            </div>
          </div>

          {/* 整蛊机制 + 3D 模型 */}
          <div className="toy-panel rounded-2xl p-4 space-y-4">
            <div className="flex items-center justify-between border-b-2 border-dashed border-[#D6CEC0] pb-2.5">
              <h3 className="text-xs font-black uppercase tracking-wider text-[#181512]">核心整蛊机制 & 3D 模型</h3>
              <span className="font-mono-num text-[11px] font-bold text-[#6E6459]">{effectMeta.nativeApi}</span>
            </div>

            <div>
              <label htmlFor="item-kind" className="mb-1.5 block text-xs font-bold text-[#181512]">触发效果与动画协程</label>
              <select
                id="item-kind"
                value={kind}
                onChange={(e) => handleKindChange(e.target.value as ItemKind)}
                className="toy-input w-full rounded-xl px-3.5 py-2.5 text-sm font-bold"
              >
                {ITEM_CATEGORIES.map((cat) => (
                  <optgroup key={cat} label={`【${CATEGORY_META[cat].label}】`}>
                    {ITEM_KINDS.filter((k) => EFFECT_METADATA[k].category === cat).map((k) => (
                      <option key={k} value={k}>
                        {EFFECT_METADATA[k].label} — {EFFECT_METADATA[k].animBadge}
                      </option>
                    ))}
                  </optgroup>
                ))}
              </select>
            </div>

            <div>
              <label htmlFor="item-model" className="mb-1.5 block text-xs font-bold text-[#181512]">
                游戏内 3D 手持 & 展示模型（继承官方 15 套真实 3D 资产）
              </label>
              <select
                id="item-model"
                value={modelTemplate}
                onChange={(e) => setModelTemplate(Number(e.target.value))}
                className="toy-input w-full rounded-xl px-3.5 py-2.5 text-sm font-bold"
              >
                {MODEL_TEMPLATES.map((m) => (
                  <option key={m.id} value={m.id}>
                    [{m.tag}] {m.name}
                  </option>
                ))}
              </select>
            </div>

            <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
              <div>
                <label htmlFor="item-amount" className="mb-1.5 block text-xs font-bold text-[#181512]">
                  {effectMeta.usesAmount ? `${effectMeta.amountLabel} (${effectMeta.amountUnit || '值'})` : '主数值(留0)'}
                </label>
                <input
                  id="item-amount"
                  type="number"
                  min={0}
                  max={999}
                  value={amountText}
                  onChange={(e) => {
                    const raw = e.target.value;
                    setAmountText(raw);
                    if (raw.trim() !== '') {
                      const n = Number(raw);
                      if (Number.isFinite(n)) setAmount(n);
                    }
                  }}
                  onBlur={() => {
                    if (amountText.trim() === '') {
                      setAmount(0);
                      setAmountText('0');
                    }
                  }}
                  disabled={!effectMeta.usesAmount}
                  className="toy-input font-mono-num w-full rounded-xl px-3 py-2 text-sm font-bold disabled:opacity-45"
                />
              </div>

              <div>
                <label htmlFor="item-secondary" className="mb-1.5 block text-xs font-bold text-[#181512]">
                  {effectMeta.usesSecondary
                    ? `${effectMeta.secondaryLabel} (${effectMeta.secondaryUnit || '值'})`
                    : '副数值(无)'}
                </label>
                <input
                  id="item-secondary"
                  type="number"
                  min={0}
                  max={999}
                  value={secondaryAmountText}
                  onChange={(e) => {
                    const raw = e.target.value;
                    setSecondaryAmountText(raw);
                    if (raw.trim() !== '') {
                      const n = Number(raw);
                      if (Number.isFinite(n)) setSecondaryAmount(n);
                    }
                  }}
                  onBlur={() => {
                    if (secondaryAmountText.trim() === '') {
                      setSecondaryAmount(0);
                      setSecondaryAmountText('0');
                    }
                  }}
                  disabled={!effectMeta.usesSecondary}
                  className="toy-input font-mono-num w-full rounded-xl px-3 py-2 text-sm font-bold disabled:opacity-45"
                />
              </div>

              <div>
                <label htmlFor="item-target" className="mb-1.5 block text-xs font-bold text-[#181512]">整蛊目标</label>
                <select
                  id="item-target"
                  value={target}
                  onChange={(e) => setTarget(e.target.value as TargetMode)}
                  disabled={!effectMeta.usesTarget}
                  className="toy-input w-full rounded-xl px-3 py-2 text-sm font-bold disabled:opacity-45"
                >
                  {TARGET_MODES.map((m) => (
                    <option key={m} value={m}>
                      {TARGET_META[m].label}
                    </option>
                  ))}
                </select>
              </div>
            </div>
            <div className="rounded-xl border-2 border-dashed border-[#B9AD99] bg-[#FFFBF2] p-3 text-xs leading-relaxed text-[#5E564E]" aria-live="polite">
              <p className="font-black text-[#181512]">游戏实际参数</p>
              <p className="mt-1"><span className="font-bold">主数值：</span>{effectiveParameters.amount}</p>
              <p><span className="font-bold">副数值：</span>{effectiveParameters.secondaryAmount}</p>
              <p><span className="font-bold">目标：</span>{effectiveParameters.target}</p>
              <p className="mt-1 text-[11px]">此处显示当前插件默认值和数值限制；伤害、回复与资源仍受游戏当前状态限制。手写道具说明不会随参数自动改写。</p>
            </div>
          </div>

          {/* v5.0 复合效果积木（最多追加 2 段连招） */}
          <div className="toy-panel rounded-2xl p-4 space-y-3 bg-[#F6F9FF]">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <div className="flex items-center gap-2">
                <Layers className="h-4 w-4 text-[#2563EB]" />
                <span className="text-xs font-black text-[#181512]">复合效果积木（自由拼接 1~3 段连招）</span>
                <span className="rounded bg-[#E0ECFF] px-1.5 py-0.5 text-[10px] font-black text-[#1D4ED8]">
                  已追加 {comboEffects.length}/2
                </span>
              </div>
              <button
                type="button"
                disabled={busy || comboEffects.length >= 2}
                onClick={() => {
                  setComboEffects((prev) => [
                    ...prev,
                    { kind: 'steal', amount: 5, secondaryAmount: 0, target: 'leader', chance: 100 },
                  ]);
                  setComboKeys((prev) => [...prev, nextComboKey()]);
                }}
                className="toy-btn inline-flex items-center gap-1 rounded-xl bg-white px-3 py-1.5 text-xs font-black text-[#181512] disabled:opacity-45"
              >
                <Plus className="h-3.5 w-3.5" />
                追加子效果
              </button>
            </div>
            <p className="text-[11px] font-medium text-[#5E564E]">
              在主效果触发后自动顺序执行，支持独立目标与触发概率（例如「卖血 + 直飞宝箱」「变鸡 + 偷钥匙 + 自己加速」）。单件道具最多含 1 个异步位移演出，其余请组合瞬发/状态/经济/反制类。
            </p>

            {comboAsyncError && (
              <div className="rounded-xl border-2 border-[#B42318] bg-[#FFE4E2] px-3 py-2 text-xs font-bold text-[#991B1B]" role="alert">
                {comboAsyncError}
              </div>
            )}

            {comboEffects.length > 0 && (
              <div className="space-y-2.5">
                {comboEffects.map((step, idx) => {
                  const stepMeta = EFFECT_METADATA[step.kind];
                  const stepEffective = describeEffectiveParameters(step.kind, step.amount, step.secondaryAmount);
                  const updateStep = (patch: Partial<ComboEffectStep>) => {
                    setComboEffects((prev) => prev.map((entry, i) => (i === idx ? { ...entry, ...patch } : entry)));
                  };
                  return (
                    <div key={comboKeys[idx] ?? `step-fallback-${idx}`} className="rounded-xl border-2 border-[#181512] bg-white p-3 space-y-2.5">
                      <div className="flex items-center justify-between gap-2">
                        <span className="rounded bg-[#181512] px-2 py-0.5 text-[10px] font-black text-[#FFE27A]">
                          连招步骤 #{idx + 1}
                        </span>
                        <button
                          type="button"
                          onClick={() => {
                            setComboEffects((prev) => prev.filter((_, i) => i !== idx));
                            setComboKeys((prev) => prev.filter((_, i) => i !== idx));
                          }}
                          aria-label={`移除连招步骤 ${idx + 1}`}
                          className="inline-flex items-center gap-1 rounded-lg border border-[#181512] bg-[#FFE4E2] px-2 py-0.5 text-[11px] font-bold text-[#B42318]"
                        >
                          <Trash2 className="h-3 w-3" />
                          移除
                        </button>
                      </div>

                      <div className="grid grid-cols-1 gap-2 sm:grid-cols-2">
                        <div>
                          <label htmlFor={`combo-kind-${idx}`} className="mb-1 block text-[11px] font-bold text-[#181512]">
                            附加效果（70 种底座）
                          </label>
                          <select
                            id={`combo-kind-${idx}`}
                            value={step.kind}
                            onChange={(e) => {
                              const nextKind = e.target.value as ItemKind;
                              const nextMeta = EFFECT_METADATA[nextKind];
                              updateStep({
                                kind: nextKind,
                                amount: nextMeta.usesAmount ? (step.amount || 5) : 0,
                                secondaryAmount: nextMeta.usesSecondary ? step.secondaryAmount : 0,
                                target: nextMeta.usesTarget ? step.target : 'auto',
                              });
                            }}
                            className="toy-input w-full rounded-lg px-2.5 py-1.5 text-xs font-bold"
                          >
                            {ITEM_KINDS.map((k) => {
                              const m = EFFECT_METADATA[k];
                              const asyncTag = ASYNC_DISPLACEMENT_KINDS.has(k) ? ' [位移演出]' : '';
                              return (
                                <option key={k} value={k}>
                                  [{CATEGORY_META[m.category].label}] {m.label}{asyncTag}
                                </option>
                              );
                            })}
                          </select>
                        </div>

                        <div>
                          <label htmlFor={`combo-target-${idx}`} className="mb-1 block text-[11px] font-bold text-[#181512]">
                            {stepMeta.usesTarget ? '子步骤目标' : '子步骤目标(固定)'}
                          </label>
                          <select
                            id={`combo-target-${idx}`}
                            value={step.target}
                            disabled={!stepMeta.usesTarget}
                            onChange={(e) => updateStep({ target: e.target.value as TargetMode })}
                            className="toy-input w-full rounded-lg px-2.5 py-1.5 text-xs font-bold disabled:opacity-45"
                          >
                            {TARGET_MODES.map((m) => (
                              <option key={m} value={m}>
                                {TARGET_META[m].label}
                              </option>
                            ))}
                          </select>
                        </div>
                      </div>

                      <div className="grid grid-cols-3 gap-2">
                        <div>
                          <label htmlFor={`combo-amount-${idx}`} className="mb-1 block text-[11px] font-bold text-[#181512]">
                            {stepMeta.usesAmount ? stepMeta.amountLabel : '主值(0)'}
                          </label>
                          <input
                            id={`combo-amount-${idx}`}
                            type="number"
                            min={0}
                            max={999}
                            value={step.amount}
                            disabled={!stepMeta.usesAmount}
                            onChange={(e) => updateStep({ amount: Number(e.target.value) })}
                            className="toy-input font-mono-num w-full rounded-lg px-2.5 py-1 text-xs font-bold disabled:opacity-45"
                          />
                        </div>

                        <div>
                          <label htmlFor={`combo-sec-${idx}`} className="mb-1 block text-[11px] font-bold text-[#181512]">
                            {stepMeta.usesSecondary ? stepMeta.secondaryLabel : '副值(0)'}
                          </label>
                          <input
                            id={`combo-sec-${idx}`}
                            type="number"
                            min={0}
                            max={999}
                            value={step.secondaryAmount}
                            disabled={!stepMeta.usesSecondary}
                            onChange={(e) => updateStep({ secondaryAmount: Number(e.target.value) })}
                            className="toy-input font-mono-num w-full rounded-lg px-2.5 py-1 text-xs font-bold disabled:opacity-45"
                          />
                        </div>

                        <div>
                          <label htmlFor={`combo-chance-${idx}`} className="mb-1 block text-[11px] font-bold text-[#181512]">
                            触发概率 (%)
                          </label>
                          <input
                            id={`combo-chance-${idx}`}
                            type="number"
                            min={1}
                            max={100}
                            value={step.chance}
                            onChange={(e) => updateStep({ chance: Number(e.target.value) })}
                            className="toy-input font-mono-num w-full rounded-lg px-2.5 py-1 text-xs font-bold"
                          />
                        </div>
                      </div>
                      <p className="rounded-lg border border-dashed border-[#B9AD99] bg-[#FFFBF2] px-2.5 py-1.5 text-[11px] leading-snug text-[#5E564E]">
                        <span className="font-black text-[#181512]">实际参数：</span>
                        主值 {stepEffective.amount} · 副值 {stepEffective.secondaryAmount} · {stepEffective.target}
                      </p>
                    </div>
                  );
                })}
              </div>
            )}
          </div>

          {/* 分类、稀有度与色彩 */}
          <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
            <div>
              <label htmlFor="item-category" className="mb-1.5 block text-xs font-black text-[#181512]">卡组分类</label>
              <select
                id="item-category"
                value={category}
                onChange={(e) => setCategory(e.target.value as ItemCategory)}
                className="toy-input w-full rounded-xl px-3.5 py-2.5 text-sm font-bold"
              >
                {ITEM_CATEGORIES.map((c) => (
                  <option key={c} value={c}>
                    {CATEGORY_META[c].label}
                  </option>
                ))}
              </select>
            </div>

            <div>
              <label htmlFor="item-rarity" className="mb-1.5 block text-xs font-black text-[#181512]">稀有度印章</label>
              <select
                id="item-rarity"
                value={rarity}
                onChange={(e) => {
                  const next = e.target.value as ItemRarity;
                  setRarity(next);
                  setDropWeight(RARITY_DEFAULT_WEIGHT[next]);
                }}
                className="toy-input w-full rounded-xl px-3.5 py-2.5 text-sm font-bold"
              >
                {ITEM_RARITIES.map((r) => (
                  <option key={r} value={r}>
                    {RARITY_META[r].label}（推荐权重 ×{RARITY_DEFAULT_WEIGHT[r]}）
                  </option>
                ))}
              </select>
            </div>

            <div className="sm:col-span-2 toy-panel rounded-2xl p-4 grid grid-cols-1 gap-4 sm:grid-cols-2">
              <div>
                <p className="mb-1.5 block text-xs font-black text-[#181512]">获取途径（掉落池）</p>
                <div className="grid grid-cols-2 gap-2">
                  <button
                    type="button"
                    onClick={() => setWeaponSpaceItem(false)}
                    aria-pressed={!weaponSpaceItem}
                    className={`rounded-xl border-2 border-[#181512] px-3 py-2 text-xs font-black transition-all ${
                      !weaponSpaceItem
                        ? 'bg-[#181512] text-[#FFE27A] shadow-[2px_2px_0_#00A878]'
                        : 'bg-white text-[#5E564E]'
                    }`}
                  >
                    常规道具池
                  </button>
                  <button
                    type="button"
                    onClick={() => setWeaponSpaceItem(true)}
                    aria-pressed={weaponSpaceItem}
                    className={`rounded-xl border-2 border-[#181512] px-3 py-2 text-xs font-black transition-all ${
                      weaponSpaceItem
                        ? 'bg-[#B91C1C] text-white shadow-[2px_2px_0_#181512]'
                        : 'bg-white text-[#5E564E]'
                    }`}
                  >
                    武器库专属
                  </button>
                </div>
                <p className="mt-1.5 text-[11px] font-medium text-[#5E564E]">
                  {weaponSpaceItem
                    ? '仅限地图红色「武器库宝箱 (Weapons Cache)」开出，小游戏奖励与普通格不出。'
                    : '可通过小游戏排名奖励与棋盘普通道具格抽取。'}
                </p>
              </div>

              <div>
                <label htmlFor="item-weight" className="mb-1.5 block text-xs font-black text-[#181512]">
                  掉落权重倍率（原版道具 = 1.00）
                </label>
                <div className="flex items-center gap-2">
                  <input
                    id="item-weight"
                    type="number"
                    min={0.05}
                    max={5}
                    step="any"
                    value={dropWeight}
                    onChange={(e) => setDropWeight(Number(e.target.value))}
                    className="toy-input font-mono-num w-28 rounded-xl px-3 py-2 text-sm font-black"
                  />
                  <span className="text-[11px] font-bold text-[#5E564E]">
                    越小越稀有（0.35 ≈ 原版 1/3 概率）
                  </span>
                </div>
              </div>
            </div>

            <div className="sm:col-span-2">
              <label htmlFor="item-color" className="mb-1.5 block text-xs font-black text-[#181512]">贴纸与默认游戏徽章配色</label>
              <div className="flex flex-wrap items-center gap-2">
                {COLOR_SWATCHES.map((hex) => (
                  <button
                    key={hex}
                    type="button"
                    onClick={() => setColor(hex)}
                    className="h-7 w-7 rounded-lg border-2 border-[#181512] shadow-[2px_2px_0_#181512] transition-transform hover:scale-110 flex items-center justify-center"
                    style={{ backgroundColor: hex }}
                    title={hex}
                    aria-label={`选择主题色 ${hex}`}
                    aria-pressed={color.toUpperCase() === hex}
                  >
                    {color.toUpperCase() === hex && <Check className="h-4 w-4 text-white stroke-[3]" />}
                  </button>
                ))}
                <input
                  id="item-color"
                  type="text"
                  value={color}
                  onChange={(e) => setColor(e.target.value)}
                  className="toy-input font-mono-num ml-1 w-24 rounded-lg px-2.5 py-1 text-xs font-bold"
                />
              </div>
              <p className="mt-1.5 text-[11px] font-medium text-[#5E564E]">自定义 PNG 保留原图像素；默认徽章配色在同步并重启游戏后加载。</p>
            </div>

            {mode === 'edit' && item && (
              <div className="sm:col-span-2 toy-panel rounded-xl p-3.5 flex items-center justify-between gap-3">
                <div>
                  <div className="text-xs font-black text-[#181512]">自定义游戏内 PNG 图标（icons/{item.id}.png）</div>
                  <div className="text-[11px] font-medium text-[#5E564E]">
                    可上传 64×64 或 128×128 透明 PNG，同步时自动写入游戏
                  </div>
                </div>
                <div className="flex items-center gap-2">
                  <input
                    ref={fileInputRef}
                    aria-label="上传自定义 PNG 图标"
                    type="file"
                    accept="image/png"
                    className="hidden"
                    onChange={handleFileSelected}
                  />
                  <button
                    type="button"
                    disabled={busy}
                    onClick={() => fileInputRef.current?.click()}
                    className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-white px-3 py-1.5 text-xs font-bold text-[#181512]"
                  >
                    <ImagePlus className="h-3.5 w-3.5" />
                    上传 PNG
                  </button>
                  {item.hasCustomIcon && (
                    <button
                      type="button"
                      disabled={busy}
                      onClick={async () => {
                        try { setLocalError(null); await onDeleteIcon(item.id); }
                        catch (error: unknown) { setLocalError((error as Error).message || '恢复默认图标失败'); }
                      }}
                      className="toy-btn rounded-xl bg-[#FFE4E2] px-2.5 py-1.5 text-xs font-bold text-[#B42318]"
                    >
                      恢复默认
                    </button>
                  )}
                </div>
              </div>
            )}

            <div className="sm:col-span-2">
              <label htmlFor="item-tags" className="mb-1.5 block text-xs font-black text-[#181512]">标签（逗号或空格分隔）</label>
              <input
                id="item-tags"
                type="text"
                value={tagsText}
                onChange={(e) => setTagsText(e.target.value)}
                placeholder="例如：3D变鸡, 友尽必带"
                className="toy-input w-full rounded-xl px-3.5 py-2 text-sm font-medium"
              />
            </div>

            <div className="sm:col-span-2 toy-panel rounded-xl px-4 py-3 flex items-center justify-between">
              <div>
                <div className="text-sm font-black text-[#181512]">在工作区启用道具</div>
                <div className="text-xs font-medium text-[#5E564E]">写入游戏并重启后，按所选掉落池参与抽取</div>
              </div>
              <button
                type="button"
                role="switch"
                aria-checked={enabled}
                aria-label="在工作区启用道具"
                onClick={() => setEnabled((v) => !v)}
                className={`relative inline-flex h-7 w-12 shrink-0 cursor-pointer items-center rounded-full border-2 border-[#181512] transition-colors ${
                  enabled ? 'bg-[#00A878]' : 'bg-[#D6CEC0]'
                }`}
              >
                <span
                  className={`inline-block h-5 w-5 transform rounded-full border-2 border-[#181512] bg-white transition ${
                    enabled ? 'translate-x-5' : 'translate-x-0.5'
                  }`}
                />
              </button>
            </div>
          </div>
        </form>

        {/* Footer */}
        <div className="flex flex-wrap items-center justify-between gap-3 border-t-2 border-[#181512] bg-[#FFFBF2] px-4 py-4 sm:px-6">
          <div className="flex items-center gap-2">
            {mode === 'edit' && item && item.builtIn && (
              <button
                type="button"
                disabled={busy}
                onClick={async () => {
                  try {
                    if (await onReset(item.id)) onClose();
                  } catch (error: unknown) { setLocalError((error as Error).message || '恢复出厂失败'); }
                }}
                className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-white px-3 py-2 text-xs font-bold text-[#181512]"
              >
                <RotateCcw className="h-3.5 w-3.5" />
                恢复出厂
              </button>
            )}
            {mode === 'edit' && item && !item.builtIn && (
              <button
                type="button"
                disabled={busy}
                onClick={async () => {
                  try {
                    if (await onDelete(item.id)) onClose();
                  } catch (error: unknown) { setLocalError((error as Error).message || '删除失败'); }
                }}
                className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-[#FFE4E2] px-3 py-2 text-xs font-bold text-[#B42318]"
              >
                <Trash2 className="h-3.5 w-3.5" />
                删除道具
              </button>
            )}
          </div>

          <div className="flex items-center gap-2.5">
            <button
              type="button"
              disabled={busy}
              onClick={requestClose}
              className="toy-btn rounded-xl bg-white px-4 py-2 text-sm font-bold text-[#181512]"
            >
              取消
            </button>
            <button
              type="button"
              disabled={busy}
              onClick={handleSubmit}
              className="toy-btn inline-flex items-center gap-1.5 rounded-xl bg-[#FFBE0B] px-5 py-2 text-sm font-black text-[#181512]"
            >
              <Save className="h-4 w-4" />
              {mode === 'create' ? '创建道具' : '保存改造'}
            </button>
          </div>
        </div>
      </aside>
    </dialog>
  );
}
