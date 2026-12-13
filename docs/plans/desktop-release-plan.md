> 状态：已废弃（2026-12-12）· 替代方案：实际已采用 **C# WinForms + Edge WebView2 + Node 24 SEA (`ItemForgeServer.exe`) + NSIS 单文件安装器**（数据目录 `%APPDATA%\ItemForgeStudio\data` / `portable.flag`），详见 [架构地图](../ARCHITECTURE.md) 与 [变更日志](../CHANGELOG.md)。本文保留仅作 Stage 2/3（双 Gitee 仓库热更新与 Q 群暗号 SHA-256 引导）需求背景参考。

# Pummel Toybox 桌面单 EXE + 双 Gitee 仓库远程更新 + Q 群引导实施计划

> 制定日期：2026-12-08 · 状态：**待启动（等待局内功能全部打磨完毕后执行）**
> 署名：`春风肩上停` · 交流反馈群：`903635610`

---

## 1. 目标与边界

### 核心目标
1. **Tauri v2 桌面端（方案 B）**：将现有 `item-manager`（React 19 道具工坊）升级为独立桌面客户端（支持单文件便携 EXE 与 NSIS 安装包双形态），内嵌 `BepInEx`、`ItemForge.dll`、`items.json` 与 40+ PNG 图标，玩家打开即可**自动识别 Steam 下的 Pummel Party 目录 → 一键注入 / 一键还原 / 自定义道具与掉率**。
2. **双 Gitee 仓库远程自动更新（零服务器成本）**：
   - 私有源码仓：`https://gitee.com/huasjj/pummel-toybox`
   - 公开发布仓：`https://gitee.com/huasjj/pummel-toybox-release`（匿名直链可下）
   - 支持**两层热更新**：仅道具包/DLL 更新时秒级热下 `ItemForge-Payload.zip`；客户端主程序更新时走 Gitee Release 直链下载新 EXE + SHA-256 校验后自动替换重启。
3. **启动进群引导（方式 1 · 零报毒）**：
   - 每次启动检测本地验证状态：未验证时弹出非阻塞友好卡片，引导加入 QQ 群 `903635610` 提交反馈与投稿新道具脑洞。
   - 提供 **「一键加入 QQ 群」**（拉起专属 `https://qm.qq.com/q/...` 直链 + 复制群号兜底）、**「暂不加入，继续使用」** 以及 **「输入群公告暗号永久免打扰」**（暗号托管在公开仓 `latest.json` 中，可随时远程轮换，不碰用户 QQ 凭证、零杀软误报）。

### 范围外（明确不做）
- 不自建独立后端更新服务器（全部依赖 Gitee 公开仓直链与 Release 附件）。
- 不探测/窃取用户本机 QQ `clientkey` / `skey` / Cookie，避免触发火绒/360/Defender 启发式报毒。
- 进群提示为**软引导**，绝不强制锁死或阻断未加群玩家使用核心注入功能。

---

## 2. 仓库与分发拓扑

| 仓库 | 地址 | 可见性 | 内容 |
|---|---|---|---|
| 源码仓 | `gitee.com/huasjj/pummel-toybox` | **私有** | 全部源码（`pummel_re/`、`item-manager/`、`src-tauri/`、`scripts/`、`docs/`） |
| 发布仓 | `gitee.com/huasjj/pummel-toybox-release` | **公开** | `latest.json`（主版本清单 + 暗号哈希 + 公告）与 Releases 附件（`PummelToybox_<ver>_x64.exe` / `ItemForge-Payload_<ver>.zip`） |

### 公开仓 `latest.json` 契约示例
```json
{
  "appVersion": "1.0.0",
  "modVersion": "4.5.0",
  "releasedAt": "2026-12-08T12:00:00Z",
  "changelog": [
    "内置 40 件零同质化独立机制道具",
    "新增武器库专属池与稀有度加权掉率"
  ],
  "appDownloadUrl": "https://gitee.com/huasjj/pummel-toybox-release/releases/download/1.0.0/PummelToybox_1.0.0_x64.exe",
  "appSha256": "<64-hex>",
  "payloadDownloadUrl": "https://gitee.com/huasjj/pummel-toybox-release/releases/download/1.0.0/ItemForge-Payload_4.5.0.zip",
  "payloadSha256": "<64-hex>",
  "community": {
    "qqGroup": "903635610",
    "joinUrl": "https://qm.qq.com/q/9zBi43SJLG",
    "passcodeSha256": "3e4ad1cbdbaab414805af236bfeba513c91c989d87632b7faf7b64acd435a8c9",
    "notice": "加入交流群 903635610 反馈 Bug 或投稿你的整蛊道具脑洞！"
  }
}
```

---

## 3. 分阶段实施路线（纵向切片）

### 阶段 1：Tauri v2 桌面壳搭建与 Rust 本地能力迁移
- **新建目录**：`item-manager/src-tauri/`（复用 `F:\Project\steam\src-tauri` 成熟工程配置与 `CARGO_TARGET_DIR`）。
- **核心 Rust Commands（替代原 Node Hono 本地接口）**：
  1. `detect_game_path`：读取 Windows 注册表 `HKCU\Software\Valve\Steam\SteamPath` + 解析 `steamapps/libraryfolders.vdf`，自动定位 `Pummel Party` 安装目录；保留手动文件夹选择器（`tauri-plugin-dialog`）。
  2. `install_or_sync_mod`：将内嵌/更新缓存的 `BepInEx`（首次自动安装）、`ItemForge.dll`、`items.json`、`config.json`、`icons/*.png` 原子写入游戏目录，并自动创建可回滚快照。
  3. `uninstall_mod`：一键还原纯净游戏（安全移除 `winhttp.dll`、`doorstop_config.ini` 与 `BepInEx/plugins/ItemForge`，不动原版文件）。
  4. `workspace_crud`：完整承接道具增删改查、预设应用、自定义 PNG 图标读写、快照回滚与配置持久化（存放于 `%APPDATA%\PummelToybox\`，升级不丢数据）。
- **前端适配层（`item-manager/src/api/client.ts`）**：
  - 自动探测 `window.__TAURI_INTERNALS__`：桌面模式下调用 `invoke(...)`，浏览器开发模式下仍兼容现有 Hono HTTP API，开发调试无缝衔接。
- **首页增强**：在顶部新增醒目的 **「一键注入游戏」 / 「还原纯净游戏」** 大按钮（小白玩家进门点一下即可，高阶玩家再切到卡组/预设细调）。

### 阶段 2：Gitee 双仓远程自动更新引擎
- **版本检测（`check_remote_update`）**：
  - 启动后台异步请求 `https://gitee.com/huasjj/pummel-toybox-release/raw/master/latest.json`（超时 5 秒，失败静默降级不阻塞启动）。
  - **仅 Mod 资产更新 (`modVersion > localModVersion`)**：提示「发现新道具包」，点击后下载 `ItemForge-Payload_<ver>.zip` → 校验 `payloadSha256` → 解压更新本地缓存并直接一键同步进游戏。
  - **主程序更新 (`appVersion > localAppVersion`)**：弹窗展示更新日志 → 走 Gitee 直链带进度条下载 `PummelToybox_<ver>_x64.exe` → 严格校验 `appSha256` → 写入自替换重启脚本并拉起新版 EXE。
- **安全护栏**：下载 URL 严格白名单校验仅允许 `https://gitee.com/huasjj/pummel-toybox-release/...`，禁任意跳转与未校验 SHA-256 直接执行。

### 阶段 3：Q 群 `903635610` 启动引导与暗号验证（方式 1）
- **交互流程**：
  1. 启动读取本地配置 `communityVerifiedPasscodeHash` 与远端 `latest.json` 的 `community.passcodeSha256`（断网时回退内置默认暗号哈希）。
  2. 若已匹配 → 静默跳过，零打扰。
  3. 若未验证 → 弹出桌游风格居中引导卡片：
     - 文案：邀请加入作者「春风肩上停」交流群 **`903635610`**（反馈 Bug / 投稿新道具脑洞 / 第一时间获取更新）。
     - 按钮 1：**「一键加入 Q 群 903635610」**（调用系统打开 `joinUrl` 直接唤起 QQ/TIM 加群弹窗）。
     - 按钮 2：**「复制群号」**（一键复制 `903635610` 兜底）。
     - 折叠输入栏：**「我已进群，输入群公告暗号永久关闭提示」**（前端/Rust 算 SHA-256 与远端比对，命中即持久化标记已验证）。
     - 按钮 3：**「暂不加入，先用工具」**（直接关闭弹窗进入主界面，绝不卡人）。

### 阶段 4：一键构建与双 Gitee 自动发布脚本
- 参照 `F:\Project\steam\scripts\uploadRelease.mjs` 编写 `scripts/release.mjs`：
  1. 自动编译 `ItemForge.dll` + `GenIcons.exe` 生成全套图标 + 打包 `ItemForge-Payload_<modVer>.zip`；
  2. 执行 `pnpm build` + `tauri build` 生成便携单 EXE 与 NSIS 安装包；
  3. 计算主程序与 Payload 的 `SHA-256`，自动生成并推送 `latest.json` 到 `huasjj/pummel-toybox-release`；
  4. 调用 Gitee OpenAPI v5 自动创建/覆盖 Release 并上传附件，最后 `curl` 校验匿名直链返回 `200`；
  5. 源码仓 `huasjj/pummel-toybox` 设为私有，推送源码。

---

## 4. 启动前需要你准备的材料（就绪后再开工）

1. **游戏内道具与玩法全部定型**（你完成全部功能验证后通知即可）。
2. **Q 群 `903635610` 专属加群链接与暗号（已就绪）**：`https://qm.qq.com/q/9zBi43SJLG`，暗号 SHA-256 `3e4ad1cbdbaab414805af236bfeba513c91c989d87632b7faf7b64acd435a8c9`（明文不入仓）。
3. **两个 Gitee 仓库**：在 `gitee.com/huasjj` 下建好 `pummel-toybox`（私有）和 `pummel-toybox-release`（公开），本地 Git Credential Manager 保持 Gitee 登录态即可（发布脚本会自动读取，无需手填明文 Token）。
