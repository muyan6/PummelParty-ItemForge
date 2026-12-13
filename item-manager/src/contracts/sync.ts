import { z } from 'zod';

export const BackupEntrySchema = z.object({
  id: z.string(),
  createdAt: z.string(),
  reason: z.string(),
  itemsCount: z.number().int(),
  hasConfig: z.boolean(),
  hasManifest: z.boolean().default(false),
});

export type BackupEntry = z.infer<typeof BackupEntrySchema>;

export const SyncDiffItemSchema = z.object({
  id: z.number().int(),
  name: z.string(),
  kind: z.string(),
  detail: z.string().optional(),
});

export const GameStatusSchema = z.object({
  gamePath: z.string(),
  gamePathValid: z.boolean(),
  bepInExInstalled: z.boolean(),
  pluginInstalled: z.boolean(),
  pluginSize: z.number().int(),
  pluginVersionHint: z.string(),
  bundledDllAvailable: z.boolean(),
  bundledDllSize: z.number().int(),
  bundledPayloadAvailable: z.boolean().optional(),
  installManifestPresent: z.boolean().optional(),
  gameItemsCount: z.number().int(),
  gameEnabledCount: z.number().int(),
  workspaceTotalCount: z.number().int(),
  workspaceEnabledCount: z.number().int(),
  inSync: z.boolean(),
  diff: z.object({
    added: z.array(SyncDiffItemSchema),
    modified: z.array(SyncDiffItemSchema),
    removed: z.array(SyncDiffItemSchema),
    runtime: z.array(SyncDiffItemSchema),
    unchangedCount: z.number().int(),
  }),
  synchronizationReady: z.boolean(),
  backups: z.array(BackupEntrySchema),
  lastSyncedAt: z.string().nullable(),
  degradedReason: z.string().nullable(),
});

export type GameStatus = z.infer<typeof GameStatusSchema>;

export const SyncReceiptSchema = z.object({
  ok: z.boolean(),
  syncedAt: z.string(),
  itemsPath: z.string(),
  configPath: z.string(),
  enabledCount: z.number().int(),
  iconsCopied: z.number().int(),
  backupId: z.string().nullable(),
  bytesWritten: z.number().int(),
  readyForGameLaunch: z.boolean(),
  runtimeLoaded: z.literal(false),
  degradedReasons: z.array(z.string()),
});

export type SyncReceipt = z.infer<typeof SyncReceiptSchema>;

export const WorkspaceUndoStatusSchema = z.object({
  available: z.boolean(),
  createdAt: z.string().nullable(),
  reason: z.string().nullable(),
});

export type WorkspaceUndoStatus = z.infer<typeof WorkspaceUndoStatusSchema>;

export const PresetDefinitionSchema = z.object({
  id: z.string(),
  name: z.string(),
  subtitle: z.string(),
  badge: z.string(),
  accent: z.string(),
  itemIds: z.array(z.number().int()),
});

export type PresetDefinition = z.infer<typeof PresetDefinitionSchema>;
