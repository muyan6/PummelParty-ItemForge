import { describe, expect, it } from 'vitest';
import { describeEffectiveParameters, EFFECT_PARAMETER_RULES, ITEM_KINDS } from '../src/contracts/index.js';

describe('游戏有效参数说明', () => {
  it('为全部 70 种可选效果提供明确的主副值与目标说明，覆盖 0 和边界输入', () => {
    expect(Object.keys(EFFECT_PARAMETER_RULES).sort()).toEqual([...ITEM_KINDS].sort());
    expect(ITEM_KINDS).toHaveLength(70);
    for (const kind of ITEM_KINDS) {
      for (const value of [0, 1, 6, 7, 999]) {
        const result = describeEffectiveParameters(kind, value, value);
        for (const text of Object.values(result)) {
          expect(text.length).toBeGreaterThan(4);
          expect(text).not.toMatch(/undefined|NaN|Infinity/);
        }
      }
    }
  });

  it('展示实际默认、下限、上限及按主数值派生的副值', () => {
    expect(describeEffectiveParameters('nuke', 0, 0)).toMatchObject({ amount: expect.stringContaining('4 HP'), secondaryAmount: expect.stringContaining('2 HP') });
    expect(describeEffectiveParameters('vampire', 9, 0).secondaryAmount).toContain('4 HP');
    expect(describeEffectiveParameters('vampire', 0, 0).secondaryAmount).toContain('1 HP');
    expect(describeEffectiveParameters('mystery_gift', 999, 0).amount).toMatch(/^3 件/);
    expect(describeEffectiveParameters('item_clone', 0, 0)).toMatchObject({ amount: expect.stringMatching(/^2 件/), secondaryAmount: expect.stringMatching(/^8 把/) });
    expect(describeEffectiveParameters('board_mine', 1, 0).amount).toMatch(/^3 HP/);
    expect(describeEffectiveParameters('key_rain', 1, 0).amount).toMatch(/^10%/);
    expect(describeEffectiveParameters('key_rain', 999, 0).amount).toMatch(/^60%/);
    expect(describeEffectiveParameters('key_rain', 0, 0).amount).toMatch(/^35%/);
    expect(describeEffectiveParameters('extreme_dice', 6, 0).amount).toContain('50% 走 12 格');
    expect(describeEffectiveParameters('extreme_dice', 7, 0).amount).toContain('50% 走 10 格');
    expect(describeEffectiveParameters('soul_link', 0, 0).amount).toMatch(/^100 %/);
    expect(describeEffectiveParameters('soul_link', 70, 0).amount).toMatch(/^70 %/);
    expect(describeEffectiveParameters('spell_reflect', 0, 0).amount).toMatch(/^2 轮/);
    expect(describeEffectiveParameters('exact_dice', 99, 0).amount).toContain('1–12');
    expect(describeEffectiveParameters('trojan_item', 0, 0)).toMatchObject({ amount: expect.stringContaining('8 HP'), secondaryAmount: expect.stringContaining('6 把') });
    expect(describeEffectiveParameters('toll_gate', 0, 0)).toMatchObject({ amount: expect.stringContaining('6 把'), secondaryAmount: expect.stringContaining('3 轮') });
    expect(describeEffectiveParameters('minigame_wager', 99, 99)).toMatchObject({ amount: expect.stringContaining('60 把'), secondaryAmount: expect.stringContaining('60 把') });
    expect(describeEffectiveParameters('reverse_move', 4, 0)).toMatchObject({ amount: expect.stringContaining('4 把'), secondaryAmount: expect.stringContaining('1 轮') });
  });

  it('明确动态资源边界、忽略参数与固定作用对象', () => {
    expect(describeEffectiveParameters('robin_hood', 0, 0).amount).toContain('首富现有钥匙的一半');
    expect(describeEffectiveParameters('skip', 999, 0).amount).toContain('min(255, 目标现有 TurnSkip');
    expect(describeEffectiveParameters('key_parasite', 1, 0).amount).toContain('25%, 2 把');
    expect(describeEffectiveParameters('cactus', 99, 99).amount).toContain('未读取');
    expect(describeEffectiveParameters('heal', 10, 0).target).toContain('固定作用自身');
    expect(describeEffectiveParameters('mass_skip', 1, 0).target).toContain('所有对手');
    expect(describeEffectiveParameters('ghost_cloak', 1, 0).target).toContain('仅控制附加吸钥匙对象');
    expect(describeEffectiveParameters('item_clone', 1, 0).target).toContain('auto 默认首富');
  });
});
