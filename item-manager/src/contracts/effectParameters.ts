import type { ItemKind } from './item.js';

/** Mirrors ForgeItem.Execute and its downstream TurnStatus/Mine/KeyRain consumers. */
export interface EffectiveParameterDescription {
  amount: string;
  secondaryAmount: string;
  target: string;
}

type ValueDescription = (amount: number, secondaryAmount: number) => string;
interface ParameterRule {
  amount: ValueDescription;
  secondaryAmount: ValueDescription;
}

const unused: ValueDescription = () => '未读取此参数；修改不会改变该机制';
const minimum = (minimumValue: number, unit: string, suffix = ''): ValueDescription =>
  (amount) => `${Math.max(minimumValue, amount)} ${unit}（最少 ${minimumValue}；0 按 ${minimumValue} 计算）${suffix}`;
const nonNegative = (unit: string, suffix = ''): ValueDescription =>
  (amount) => `${Math.max(0, amount)} ${unit}（0 表示无此项增减）${suffix}`;
const fallback = (defaultValue: number, unit: string, suffix = ''): ValueDescription =>
  (amount) => `${amount > 0 ? amount : defaultValue} ${unit}（0 使用默认 ${defaultValue}）${suffix}`;
const turns = (defaultValue: number): ValueDescription =>
  (_amount, secondary) => `${secondary > 0 ? secondary : defaultValue} 轮（0 使用默认 ${defaultValue} 轮）`;
const secondaryFallback = (defaultValue: number, unit: string, suffix = ''): ValueDescription =>
  (_amount, secondary) => `${secondary > 0 ? secondary : defaultValue} ${unit}（0 使用默认 ${defaultValue}）${suffix}`;
const boundedCount = (defaultValue: number): ValueDescription =>
  (amount) => `${Math.max(1, Math.min(3, amount > 0 ? amount : defaultValue))} 件（0 使用默认 ${defaultValue}；有效范围 1–3 件）`;
const noParameters: ParameterRule = { amount: unused, secondaryAmount: unused };
const damage = (minimumValue = 1): ParameterRule => ({ amount: minimum(minimumValue, 'HP 基础伤害'), secondaryAmount: unused });

/** Every selectable kind has an explicit rule; do not infer behavior from editor labels. */
export const EFFECT_PARAMETER_RULES: Record<ItemKind, ParameterRule> = {
  chicken_curse: { amount: nonNegative('把每轮掉落钥匙', '；实际不超过受害者现有钥匙'), secondaryAmount: turns(1) },
  flatten_pancake: { amount: minimum(1, 'HP 基础伤害'), secondaryAmount: turns(1) },
  shrink_ant: { amount: nonNegative('把偷取钥匙', '；实际不超过目标现有钥匙'), secondaryAmount: turns(2) },
  giant_inflate: { amount: minimum(4, 'HP 爆裂基础伤害'), secondaryAmount: () => '未读取；固定在目标下轮开始时爆裂' },
  tornado_spin: { amount: nonNegative('把每轮掉落钥匙', '；移动固定随机 1–10 格'), secondaryAmount: turns(1) },
  ghost_cloak: { amount: nonNegative('把附加吸取钥匙', '；实际不超过目标现有钥匙'), secondaryAmount: turns(1) },
  cursed_present: { amount: minimum(4, 'HP 引爆基础伤害'), secondaryAmount: () => '未读取；先固定回复目标 2 HP，再于目标下轮引爆并禁魔' },
  cactus: noParameters,
  cactus_party: noParameters,
  iron_ball: { amount: fallback(2, '格移动上限', '；只限制最多步数，不会补足不足的步数'), secondaryAmount: turns(2) },
  rocket_boots: { amount: (amount) => `${amount > 1 ? amount : 2} 倍移动（0 或 1 均使用默认 2 倍）`, secondaryAmount: turns(1) },
  thorns_armor: { amount: nonNegative('HP 即时回复', '；反伤比例固定为 50%'), secondaryAmount: turns(2) },
  bounty_mark: { amount: fallback(3, 'HP 额外易伤', '；打中目标的钥匙赏金固定为 3 把'), secondaryAmount: turns(2) },
  sky_drop: damage(),
  arc_yeet: { amount: nonNegative('HP 落地基础伤害'), secondaryAmount: unused },
  ragdoll_launch: damage(),
  boing_bounce: { amount: minimum(1, 'HP 每跳基础伤害', '；固定连跳 3 次'), secondaryAmount: unused },
  black_hole: damage(),
  meteor_slam: damage(3),
  hot_potato_bomb: { amount: minimum(4, 'HP 爆炸基础伤害'), secondaryAmount: turns(2) },
  russian_roulette: { amount: minimum(5, 'HP 中弹基础伤害'), secondaryAmount: secondaryFallback(18, '把胜出奖励钥匙') },
  robin_hood: {
    amount: (amount) => amount > 0
      ? `最多 ${amount} 把钥匙，且不超过首富现有钥匙；一半（向下取整且至少 1 把）直给最穷者，其余撒落`
      : '0 使用动态默认：首富现有钥匙的一半（向下取整且至少 1 把）；再拆为直给与撒落两部分',
    secondaryAmount: unused,
  },
  teleport: noParameters,
  swap: noParameters,
  chaos_swap: noParameters,
  banish_start: noParameters,
  warp_goal: noParameters,
  smite: damage(),
  snipe: damage(),
  vampire: {
    amount: minimum(1, 'HP 基础伤害'),
    secondaryAmount: (amount, secondary) => `${secondary > 0 ? secondary : Math.max(1, Math.floor(Math.max(1, amount) / 2))} HP 回复（0 按有效基础伤害的一半向下取整，至少 1 HP；不按实际伤害结算）`,
  },
  nuke: {
    amount: fallback(4, 'HP 对手基础伤害'),
    secondaryAmount: (amount, secondary) => `${secondary > 0 ? secondary : Math.max(1, Math.floor((amount > 0 ? amount : 4) / 2))} HP 自伤（0 按对手基础伤害的一半向下取整，至少 1 HP）`,
  },
  execute: {
    amount: (amount) => { const threshold = amount > 0 ? amount : 10; return `处决阈值 ${threshold} HP（0 默认 10）；高于阈值时造成 ${Math.max(4, Math.floor(threshold / 2))} HP 基础伤害`; },
    secondaryAmount: unused,
  },
  skip: { amount: fallback(1, '个追加跳过回合', '；实际总值 = min(255, 目标现有 TurnSkip + 追加值)'), secondaryAmount: unused },
  mass_skip: { amount: fallback(1, '个每位对手追加跳过回合', '；每位目标的 TurnSkip 总值最多 255'), secondaryAmount: unused },
  mute: noParameters,
  mass_mute: noParameters,
  trophy: { amount: fallback(1, '座移除奖杯', '；实际不超过目标现有奖杯'), secondaryAmount: unused },
  trophy_steal: { amount: fallback(1, '座偷取奖杯', '；实际不超过目标现有奖杯'), secondaryAmount: (_amount, secondary) => `${Math.max(0, secondary)} 把目标无杯时的补偿钥匙（0 不补偿）` },
  mystery_gift: { amount: boundedCount(1), secondaryAmount: unused },
  rob_item: { amount: nonNegative('把目标空包时的补偿钥匙', '；偷取件数固定为 1 件'), secondaryAmount: unused },
  heal: { amount: minimum(1, 'HP 回复'), secondaryAmount: unused },
  full_heal: { amount: () => '未读取；固定申请回复 max(30, 自身最大生命) HP，由游戏生命上限限制最终血量', secondaryAmount: unused },
  shield: { amount: fallback(8, 'HP 净化后回复'), secondaryAmount: unused },
  cleanse: { amount: fallback(8, 'HP 净化后回复'), secondaryAmount: unused },
  gold: { amount: minimum(1, '把获得钥匙'), secondaryAmount: unused },
  steal: { amount: minimum(1, '把偷取钥匙上限', '；实际不超过目标现有钥匙'), secondaryAmount: unused },
  burn_gold: { amount: minimum(1, '把震出钥匙上限', '；实际不超过目标现有钥匙'), secondaryAmount: unused },
  drain: { amount: fallback(3, '把每位对手收取钥匙上限', '；分别受各目标现有钥匙限制'), secondaryAmount: unused },
  tax_redistribute: { amount: nonNegative('把平分后额外给自身的钥匙', '；平分值按全员非负钥匙总和 / 人数向下取整'), secondaryAmount: unused },
  gamble_gold: { amount: fallback(25, '把胜出奖励钥匙'), secondaryAmount: secondaryFallback(10, '把失败掉落钥匙上限', '；不超过自身现有钥匙') },
  blood_pact: { amount: fallback(22, '把获得钥匙'), secondaryAmount: secondaryFallback(6, 'HP 自伤') },
  soul_link: { amount: fallback(100, '% 伤害传导', '；每次传导按 Unity RoundToInt 取整，且至少造成 1 HP'), secondaryAmount: turns(2) },
  hp_swap: { amount: () => '未读取；互换当前血量，目标值限制在 1 至 max(30, 接收者最大生命) HP', secondaryAmount: unused },
  scapegoat_doll: { amount: () => '未读取；下一次伤害 100% 转嫁给存活榜一', secondaryAmount: turns(2) },
  board_mine: { amount: (amount) => `${Math.max(3, amount > 0 ? amount : 7)} HP 地雷基础伤害（0 默认 7；最终至少 3 HP）`, secondaryAmount: unused },
  hitchhike_leash: { amount: fallback(4, '把搭车时偷取钥匙上限', '；实际不超过司机现有钥匙'), secondaryAmount: turns(2) },
  bag_shuffle: noParameters,
  item_clone: { amount: boundedCount(2), secondaryAmount: secondaryFallback(8, '把目标空包时的补偿钥匙', '；空包另随机补 1 件道具') },
  extreme_dice: { amount: (amount) => `50% 走 1 格 / 50% 走 ${Math.max(10, amount > 6 ? amount : 12)} 格（0–6 默认高值 12；高值最终至少 10 格）`, secondaryAmount: turns(2) },
  key_rain: { amount: (amount) => `${Math.max(10, Math.min(60, amount > 0 ? amount : 35))}% 钥匙（0 默认 35%；有效范围 10–60%；每位有钥匙玩家向上取整且至少 1 把；总撒落池至少 12 把）`, secondaryAmount: unused },
  key_parasite: { amount: (amount) => `每轮收取 max(向上取整目标钥匙 × 25%, ${Math.max(2, amount > 0 ? amount : 4)} 把)，最多取现有钥匙（0 默认保底 4；保底至少 2 把）`, secondaryAmount: turns(2) },
  chaos_roulette: noParameters,
  spell_reflect: { amount: (amount) => `${Math.max(1, Math.min(5, amount > 0 ? amount : 2))} 轮反弹持续（0 默认 2 轮；有效范围 1–5 轮；成功反弹一次即消耗）`, secondaryAmount: unused },
  exact_dice: { amount: (amount) => `1–${Math.max(2, Math.min(12, amount > 0 ? amount : 10))} 格可选步数上限（0 默认 10；有效范围 2–12 格）`, secondaryAmount: unused },
  trojan_item: { amount: fallback(8, 'HP 木马引爆基础伤害'), secondaryAmount: secondaryFallback(6, '把额外喷出物理钥匙上限', '；不超过受害者现有钥匙') },
  toll_gate: { amount: (amount) => `${Math.max(1, Math.min(99, amount > 0 ? amount : 6))} 把每次过路费（0 默认 6；有效范围 1–99 把）`, secondaryAmount: ( _amount, secondary) => `${Math.max(1, Math.min(10, secondary > 0 ? secondary : 3))} 轮收费站营业时间（0 默认 3 轮；有效范围 1–10 轮）` },
  move_goal: noParameters,
  extra_turn: noParameters,
  minigame_wager: { amount: (amount) => `${Math.max(1, Math.min(60, amount > 0 ? amount : 12))} 把冠军额外赏金（0 默认 12；单次上限 60，全图最多叠 3 层）`, secondaryAmount: (_amount, secondary) => `${Math.max(0, Math.min(60, secondary))} 把末位罚金（0 不扣末位；平局不扣）` },
  reverse_move: { amount: nonNegative('把倒车落地刮蹭掉落钥匙', '；实际不超过受害者现有钥匙'), secondaryAmount: turns(1) },
};

const FIXED_SELF = new Set<ItemKind>(['rocket_boots', 'thorns_armor', 'shield', 'cleanse', 'heal', 'full_heal', 'warp_goal', 'teleport', 'mystery_gift', 'gamble_gold', 'gold', 'blood_pact', 'scapegoat_doll', 'spell_reflect', 'exact_dice', 'extra_turn']);
const ALL_OPPONENTS = new Set<ItemKind>(['cactus_party', 'black_hole', 'nuke', 'smite', 'mass_skip', 'mass_mute', 'drain']);
const ALL_PLAYERS = new Set<ItemKind>(['chaos_swap', 'tax_redistribute', 'bag_shuffle', 'key_rain', 'chaos_roulette', 'move_goal', 'minigame_wager']);
const RICHEST_AUTO = new Set<ItemKind>(['shrink_ant', 'tornado_spin', 'rob_item', 'steal', 'burn_gold', 'item_clone', 'key_parasite']);

export function describeEffectiveParameters(kind: ItemKind, amount: number, secondaryAmount: number): EffectiveParameterDescription {
  const rule = EFFECT_PARAMETER_RULES[kind];
  let target: string;
  if (kind === 'ghost_cloak') target = '隐身固定作用自身；目标选项仅控制附加吸钥匙对象，auto 默认首富';
  else if (kind === 'russian_roulette') target = '固定随机：35% 中弹自身 / 65% 中弹奖杯领先对手；目标选项不参与';
  else if (kind === 'board_mine') target = '固定在自身当前棋盘格布雷；对手路过或停下触发；布雷者离格并结束该回合后也会触发';
  else if (kind === 'toll_gate') target = '固定在自身当前棋盘格立站；其他玩家路过自动交过路费，站主本人过站免单';
  else if (kind === 'robin_hood') target = '固定选择全场首富与最穷者；目标选项不参与';
  else if (FIXED_SELF.has(kind)) target = '固定作用自身；目标选项不参与';
  else if (ALL_OPPONENTS.has(kind)) target = '固定作用所有对手；目标选项不参与';
  else if (ALL_PLAYERS.has(kind)) target = '固定作用全场玩家；目标选项不参与';
  else target = `按目标选项选人；self 为自身，manual 为手动选定者；auto 默认${RICHEST_AUTO.has(kind) ? '首富' : kind === 'execute' ? '血量最低对手' : kind === 'hp_swap' ? '血量最高对手' : '奖杯领先对手'}`;
  return { amount: rule.amount(amount, secondaryAmount), secondaryAmount: rule.secondaryAmount(amount, secondaryAmount), target };
}

