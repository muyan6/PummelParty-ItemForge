import { z } from 'zod';

/** 内置兜底社区引导配置（明文暗号绝不入仓，仅存 SHA-256，支持由 latest.json 远程轮换） */
export const DEFAULT_COMMUNITY_CONFIG = {
  qqGroup: '903635610',
  joinUrl: 'https://qm.qq.com/q/9zBi43SJLG',
  passcodeSha256: '3e4ad1cbdbaab414805af236bfeba513c91c989d87632b7faf7b64acd435a8c9',
  notice: '加入交流群 903635610 反馈 Bug 或投稿你的整蛊道具脑洞！进群看公告输入暗号可永久关闭弹窗。',
} as const;

export const RemoteCommunitySchema = z.object({
  qqGroup: z.string().trim().min(5).max(20).default(DEFAULT_COMMUNITY_CONFIG.qqGroup),
  joinUrl: z.string().trim().url().default(DEFAULT_COMMUNITY_CONFIG.joinUrl),
  passcodeSha256: z
    .string()
    .trim()
    .regex(/^[a-fA-F0-9]{64}$/)
    .default(DEFAULT_COMMUNITY_CONFIG.passcodeSha256),
  notice: z.string().trim().max(300).default(DEFAULT_COMMUNITY_CONFIG.notice),
});

export const RemoteReleaseManifestSchema = z.object({
  appVersion: z.string().trim().regex(/^\d+\.\d+\.\d+$/),
  modVersion: z.string().trim().regex(/^\d+\.\d+\.\d+$/),
  releasedAt: z.string().optional().default(''),
  changelog: z.array(z.string()).optional().default([]),
  appDownloadUrl: z.string().trim().optional().default(''),
  appSha256: z.string().trim().optional().default(''),
  payloadDownloadUrl: z.string().trim().optional().default(''),
  payloadSha256: z.string().trim().optional().default(''),
  forceUpdate: z.boolean().optional().default(true),
  community: RemoteCommunitySchema.optional(),
});

export type RemoteReleaseManifest = z.infer<typeof RemoteReleaseManifestSchema>;

export interface RemoteStatusResponse {
  localAppVersion: string;
  localModVersion: string;
  remoteChecked: boolean;
  remoteError: string | null;
  remoteManifest: RemoteReleaseManifest | null;
  hasAppUpdate: boolean;
  hasModUpdate: boolean;
  community: {
    qqGroup: string;
    joinUrl: string;
    passcodeSha256: string;
    notice: string;
  };
  communityVerified: boolean;
}
