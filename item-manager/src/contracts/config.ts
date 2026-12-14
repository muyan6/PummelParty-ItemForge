import { z } from 'zod';

export const ForgeConfigSchema = z.object({
  author: z.string().trim().min(1, '作者名不能为空').max(40).default('春风肩上停'),
  communityText: z.string().max(240).default('反馈与新道具脑洞交流 QQ 群：903635610'),
  creditSuffix: z.string().max(40).default(''),
  banner: z.boolean().default(true),
  sandboxEnabled: z.boolean().default(false),
  landlordModeEnabled: z.boolean().default(false),
  roamingShopEnabled: z.boolean().default(false),
  sfxVolume: z.number().min(0).max(1).default(0.55),
  gamePath: z.string().trim().max(300).default(''),
  autoBackup: z.boolean().default(true),
  communityVerifiedPasscodeHash: z.string().max(128).default(''),
});

export type ForgeConfig = z.infer<typeof ForgeConfigSchema>;

export const UpdateConfigInputSchema = ForgeConfigSchema.partial();
export type UpdateConfigInput = z.infer<typeof UpdateConfigInputSchema>;

/** 写入游戏 BepInEx/plugins/ItemForge/config.json 的子集 */
export const GameConfigPayloadSchema = z.object({
  author: z.string(),
  communityText: z.string(),
  creditSuffix: z.string(),
  banner: z.boolean(),
  sandboxEnabled: z.boolean().default(false),
  landlordModeEnabled: z.boolean().default(false),
  roamingShopEnabled: z.boolean().default(false),
  sfxVolume: z.number().min(0).max(1).default(0.55),
});

export type GameConfigPayload = z.infer<typeof GameConfigPayloadSchema>;
