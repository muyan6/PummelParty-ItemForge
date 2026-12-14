# Changelog

## 2026-12-14 — ItemForge Studio v1.2.4（一步到位安装同步闭环 + 启动居中强更弹窗）

- **彻底合并「安装 Mod」与「写入游戏」两步流程（`item-manager/{server/gameSync.ts,server/app.ts,src/App.tsx,src/components/SyncPanel.tsx}`）**：
  - `POST /api/game/install-full` 在部署 BepInEx + `ItemForge.dll` 的同一次原子事务内自动同步当前工作区道具载荷（加固态加密 `items.ifdat` / 开发态 `items.json`）、当前设置 `config.json`（含音效音量与扩展模式开关）与自定义 PNG 图标，并同步刷新 `.itemforge-manifest.json` 哈希；首次点 **「一键安装并启用 Mod」** 装完直接 `inSync = true` 变绿 **「已就绪 · 去 Steam 启动」**，不再要求再点第二遍写入。
  - 已安装态点击 **「一键同步到游戏」** 时若检测到游戏内 `ItemForge.dll` 落后，自动先升级 DLL 再同步道具配置，一次点击全对齐。
- **新增启动居中强更模态弹窗（`item-manager/{src/components/UpdateModal.tsx,src/contracts/remote.ts,scripts/build-release.mjs}`）**：
  - `latest.json` 契约新增 `forceUpdate`（默认 `true`）；启动或手动检查更新发现新版客户端或 Mod 时，在屏幕正中央弹出高对比度红底模态强更弹窗（优先于新手引导弹窗，拦截 `Esc` 误关，展示 `当前版本 → 最新版本` 与全部更新亮点，提供一键下载升级、错误重试与底部低权重逃生口）。
- **v1.2.4 最终验真产物（`release/`，`VERIFIED`）**：
  - `ItemForge.dll`：`518,656 bytes`，SHA-256 `f81d941eca5af79169d92f3355a9ba55c2347b14b964553399df807132cd9b11`（`PROTOCOL_VERSION = 10204`）
  - `ItemForgeStudio_1.2.4_x64-setup.exe`：`24.12 MB` (`25,287,327 bytes`)，SHA-256 `f411691a05d3afaddd084fbd5972f2a5bad84b2bf6cd51d65f95e86d6cba7856`
  - `ItemForge-Payload_1.2.4.ifpkg`：`0.97 MB`，SHA-256 `b1a1f7a99d8ee970d79d5ebf8609a7a7b2e4e660c44651f5365c839560b329b0`
  - `tsc --noEmit` exit 0、`vitest` **44/44 passed**、隔离静默安装 6 受管文件 + `uninstall.exe` 零明文泄漏与安全卸载全通。

## 2026-12-14 — ItemForge Studio v1.2.3（紧急修复：客户端内一键升级安装器进程树自杀空目录 Bug）

- **热修复客户端内覆盖升级闪退留空目录问题（`item-manager/desktop-shell/installer.nsi`、`item-manager/server/remoteUpdate.ts`）**：
  - 根因：从旧版 `ItemForgeStudio.exe` → `ItemForgeServer.exe` 内点击「下载新版客户端」拉起安装程序时，安装程序位于旧客户端进程树下；原 NSIS 脚本先 `SetOutPath "$INSTDIR"` 建出空目录后执行 `taskkill /F /IM ItemForgeStudio.exe /T`，`/T` 终止整棵进程树导致安装程序当场误杀自身，后续释放文件未执行，原地只剩空文件夹。
  - 修复：`installer.nsi` 安装与卸载段均移除 `/T`，改为先精准结束 `ItemForgeStudio.exe` 与 `ItemForgeServer.exe` 再 `SetOutPath` 释放文件；`remoteUpdate.ts` 在 Windows 下改为通过系统外壳 `explorer.exe` 脱钩拉起安装程序，彻底脱离旧客户端进程树。
- **v1.2.3 最终验真产物（`release/`，`VERIFIED`）**：
  - `ItemForge.dll`：`518,656 bytes`，SHA-256 `dda116db6cad7ce69f90989af1b0096e32e6502bbfc2feea5b77ace6b86190f9`（`PROTOCOL_VERSION = 10203`）
  - `ItemForgeStudio_1.2.3_x64-setup.exe`：`24.10 MB` (`25,266,761 bytes`)，SHA-256 `118b40055b139da2bd35b3a1faf7fe36d617c606c0fa672c3adf07ec143dfbe0`
  - `ItemForge-Payload_1.2.3.ifpkg`：`0.97 MB`，SHA-256 `fee71b7e64408354c3d2d64ded3c85b74ef6366dcc8760656aef9e4cf0647445`
  - 实机进程树回归验证通过：由运行中的模拟 `ItemForgeStudio.exe` 直接作为父进程拉起 `ItemForgeStudio_1.2.3_x64-setup.exe /S /D=<隔离目录>`，确认旧父进程被精准终止、安装器完整存活并释放全部 6 受管文件 + `uninstall.exe`（0 明文泄漏）、静默卸载完整保留无关文件。

## 2026-12-14 — ItemForge Studio v1.2.2（收割者/弹窗卡死根治 + 强制真脱困 + 黑匣子诊断日志 + 音效混音缩放正式版）

- **收割者/交互弹窗卡死根治与 6 项深层防软锁加固（`pummel_re/ItemForge/{ItemForge.cs,ItemForge.BoardModes.cs}`）**：
  - `CoTriggerTileArrival`：触发任何落格交互前主动关闭残留 `InventoryUI.Hide()`；道具位移落格（含飞天摔 `sky_drop`、彩虹踹飞 `arc_yeet`、弹簧跳跳鞋 `boing_bounce`、传送门/换位等）落入无主收割者格（`IsUnownedReaperNode`）或挂有 `ReaperInteract` / `CannonInteraction` / `BoardPopupActionInteraction` 的格子时统一安全跳过弹窗并记录守卫日志，保留宝箱与武器库正常交互。
  - `Patch_GameBoardController_EndInteractionSession`：拦截原生结束时安全出栈 `cur.FinishCurrentInteraction()`，杜绝 `IsInInteractionSession` 长期卡满 35 秒。
  - 联机客机点击「木马山寨假神装」补齐立即关背包与 5 秒超时兜底，普通客机施法等待升级至 5 秒并在收到房主 `MSG_HOST_EXEC_SYNC` / `MSG_CAST_REJECT` 时立即取消兜底；新增 `CoRecoverDeadTurnOwner` 自动推进因自伤死亡导致的停滞回合；新增 `SessionGeneration` 跨场景/切小游戏代次隔离；`BoardModesManager` 大富翁与流动黑市弹窗强绑定 `TurnActionEpoch` 与 `BoardState`。
- **重写 `Ctrl+Shift+F9` 强制真脱困 & 飞行黑匣子诊断体系（`pummel_re/ItemForge/ItemForge.Diagnostics.cs`、`item-manager/{server/gameSync.ts,server/app.ts,src/components/SyncPanel.tsx}`）**：
  - 按 `Ctrl+Shift+F9` 先自动转储完整卡死现场快照至明文 `BepInEx\plugins\ItemForge\diagnostics.log`（最近 400 条玩法轨迹，限额 `<= 256 KB`），随后直接关闭背包/弹窗、循环清空卡死的原生 `InteractionSession` 并恢复 `CurPlayer` 回合控制；新增 `Ctrl+Shift+F10` 随时手动留存现场快照。
  - 工坊同步页新增 **「导出诊断日志」**（`GET /api/diagnostics/export`），自动合并 `diagnostics.log` + `BepInEx\LogOutput.log` + Unity `Player.log` 尾部并脱敏本机用户名路径，一键导出单文件 `.txt`。
- **Mod 道具音效混音缩放与设置页音量滑块（`ItemForge.cs`、`item-manager/{src/contracts/config.ts,src/components/SettingsPanel.tsx}`）**：
  - `ChaosVisuals.PlayPitchedClip` 接入原生 `AudioSystem.GetMixerGroup(SoundType.Effect)` 自动跟随游戏主音量/音效设置；配置四点一线新增 `sfxVolume`（默认 `0.55`，`0%–100%` 可调/静音）。
- **开源协作基建与 v1.2.2 最终验真产物（`release/`，`VERIFIED`）**：
  - 正式开源于 https://github.com/muyan6/PummelParty-ItemForge （GPL-3.0），配套 `scripts/setup-deps.ps1`、`Build-ItemForge.ps1 -NoObfuscate -Deploy`、`docs/DEVELOPMENT.md`、Bug/PR 模板与 Windows GitHub Actions CI。
  - `ItemForge.dll`：`518,656 bytes`，SHA-256 `e9bfa591765cfb64fb76af7f2e4bcc6f3dfcc9c60a974e5de2f58b57a1f99791`（`PROTOCOL_VERSION = 10202`）
  - `ItemForgeStudio_1.2.2_x64-setup.exe`：`24.11 MB` (`25,276,977 bytes`)，SHA-256 `45973f91d083533ed71457154a3f649a435a7cf5c6843f6851355b2e8d6d2341`
  - `ItemForge-Payload_1.2.2.ifpkg`：`0.97 MB`，SHA-256 `896994943b4fb4c89f403d0d7ffc8050b876ae6f7b60f72f7358ec6c782548fb`
  - `tsc --noEmit` exit 0、`vitest` **43/43 passed**、隔离静默安装/零裸资源/安全卸载保留用户文件全通。

## 2026-12-12 — ItemForge Studio v1.2.1（全链路四层防逆向与防篡改安全加固正式版）

- **Layer 1 + Layer 2 游戏端插件与内置资产金库加固（`pummel_re/ItemForge/{ItemForge.Vault.cs,ForgeObfuscator.cs,ItemForge.cs,Build-ItemForge.ps1}`）**：
  - 新增基于 `Mono.Cecil` 的零误报构建期加固器 `ForgeObfuscator.cs`：将 `ItemForge.dll` 全部 `1509` 处 `ldstr` 字符串常量加密入内嵌资源 `if_s.bin`（`IFS1` + 16B 随机盐 + XOR-SHA256），同时将内部 `54` 个类、`315` 个方法、`341` 个字段混淆为 `_0xXXXX`（严格白名单保护 `[BepInPlugin]`、`MonoBehaviour`/`Item`、26 个 `[HarmonyPatch]` 的 `Prefix/Postfix` 形参及 Newtonsoft.Json DTO 字段）。
  - 48 件默认道具定义（`items.json`）与 48 张 `128×128` 默认图标经 `pack-vault` 加密打入 `ItemForge.dll` 内嵌资源 `if_vault.bin`（`IFVT`）；运行时 `Forge.LoadDefs()` 按 `items.ifdat` → `items.json` → `if_vault.bin` 优先级加载，`ItemIcons.Get()` 按磁盘自定义 PNG → `if_vault.bin` 内置加密图回退。
  - `Build-ItemForge.ps1` 增加自动化 `[HardeningGate]`，拦截任何明文 QQ 群号、内部类名或裸 PNG 魔数残留；CLR 实测 26/26 Harmony 补丁、字符串动态解密与金库资产加载全部通过。
- **Layer 3 桌面全栈混淆、前端内存托管与启动防篡改自校验（`item-manager/{server/app.ts,server/gameSync.ts,src/components/SettingsPanel.tsx,desktop-shell/ItemForgeStudio.cs,desktop-shell/installer.nsi,scripts/build-release.mjs}`）**：
  - `build-release.mjs` 使用 `javascript-obfuscator`（base64 字符串数组 + 字符串切片 + 标识符混淆）对前端 Vite 产物与后端 `esbuild` CJS 同时加固；前端 `dist/` 直接以 `globalThis.__ITEMFORGE_EMBEDDED_DIST__` 注入 `ItemForgeServer.exe` 内存托管，安装目录彻底消除 `resources/dist/` 与 `resources/payload/`，全安装目录仅保留 6 个受管二进制 + `uninstall.exe`。
  - `SettingsPanel.tsx` 将作者署名与 QQ 群信息输入框设为防篡改只读。
  - `ItemForgeStudio.exe` 引入编译期生成的 `BuildIntegrity.g.cs` 与 `VerifyRuntimeIntegrity()`，并同样经 `ForgeObfuscator.exe` 加密全部字符串与预期 SHA-256 常量；启动前强制校验 `ItemForgeServer.exe` 与 `resources/payload.ifpkg` 真实 SHA-256，任意 1 字节被改立即阻断后端启动并弹窗告警；窗口图标直接取自 EXE 自身资源，零外置 PNG 依赖。
- **Layer 4 载荷与热更新包 AES-256-GCM 加密与游戏目录零裸图同步（`item-manager/server/cryptoVault.ts`、`server/remoteUpdate.ts`、`server/runtimePaths.ts`、`server/index.ts`）**：
  - 发行载荷与 Gitee Tier 1 热更新包由明文 `.zip` 升级为 `IFPK1` AES-256-GCM 加密容器（`ItemForge-Payload_1.2.1.ifpkg` 与 `resources/payload.ifpkg`），压缩软件无法直接浏览内部文件，任意 1 字节篡改被 GCM AuthTag 拦截；`remoteUpdate.ts` 兼容 `.ifpkg` 与历史 `.zip`。
  - 加固模式下 `gameSync.ts` 向游戏目录写入加密 `items.ifdat`（`IFDT1`）、自动清除旧版遗留明文 `items.json`，且仅部署用户自行上传的自定义 PNG（不再铺放 48 张裸默认图），卸载时一并清理 `items.ifdat`。
- **v1.2.1 最终验真与发行产物（`release/`，`VERIFIED`）**：
  - `ItemForge.dll`：`506,880 bytes`，SHA-256 `db97deca743fc4e189eac6b0d50bd853f016c4d94749cb8e3289bfadfd0057cf`
  - `ItemForgeStudio_1.2.1_x64-setup.exe`：`24.09 MB` (`25,264,826 bytes`)，SHA-256 `c6a4f5356e91b3fde32c8160dc0e1fdb730cc34bccba751cb9eed8ce7822fd37`
  - `ItemForge-Payload_1.2.1.ifpkg`：`0.96 MB` (`1,008,453 bytes`)，SHA-256 `b6246eb13d18a510cdd277a66031097062cfce943a2f1c703d3793b195a209b5`
  - `tsc --noEmit` exit 0、`vitest` **42/42 passed**（新增 Layer 2/3/4 加密容器、内存前端托管与加固模式同步回归用例）；隔离静默安装验证仅 7 文件零裸资源、`.ifpkg` 拒绝 Zip 浏览、Node 生成的 `items.ifdat` 由混淆后 C# `ItemForge.dll`（`_0x3301._0x336A`）在真实 CLR 中成功互解、翻转 `payload.ifpkg` 或 `ItemForgeServer.exe` 任意 1 字节均成功阻止后端启动、强杀 0 孤儿、静默卸载保留 `portable.flag` 全部通过。

## 2026-12-12 — ItemForge Studio v1.2.0（AI 节奏与 HUD 重叠修复 + 可选大富翁/流动黑市 + 全 48 件 Low-Poly 3D 模型库与 `.obj` 加载器）

- **实测问题修复（`pummel_re/ItemForge/ItemForge.cs`）**：
  - **AI 用完自定义道具后停顿过久**：实查 `Assembly-CSharp.dll` 与 `Player.log` 定位为三段叠等——① `CoFinishAiItem` 对瞬发/自身类道具（如 `exact_dice`）硬等 `1.25s` 且期间隐藏骰子；② 归还 `GetTurnInput` 时原生 `BoardPlayer.SetState` 无条件重置 `AIDelayTimer` 再等 `0.5~1.5s`；③ `aiPlan == null` 分支未设 `HasUsedItem = true` 导致重复开关背包。现改为瞬发 `0.35s` / 远程 `0.75s` 分级等待、归还后收紧 `AIDelayTimer(0.15f, 0.30f)`，并在 `aiPlan == null` 时立即标记跳过道具阶段直接掷骰。
  - **右上角状态 HUD 遮挡原生「回合顺序」栏**：`TurnStatusManager.DrawStatusHUD` 由固定 `y = 168f` 改为 `Mathf.Max(236f, Screen.height * 0.255f)`，避开原生面板且适配多分辨率。
- **v1.2 可选扩展玩法（默认关闭，工坊设置一键开关，房主开关全员同步，`pummel_re/ItemForge/ItemForge.BoardModes.cs`）**：
  - **配置四点一线全链路打通**：`src/contracts/config.ts`、`server/storage.ts`、`server/gameSync.ts`、`src/components/SettingsPanel.tsx`、`ForgeConfig`、`ItemForge-Pack/payload/ItemForge/config.json` 新增 `landlordModeEnabled` 与 `roamingShopEnabled`（均默认 `false`），完整参与差异检测与原子写入。
  - **大富翁买地收租模式 (`landlordModeEnabled`)**：踩中普通安全格（自动排除奖杯/武器库/起点/墓地/收割者/创意工坊交互格）可花 `10` 钥匙买地并升至 `Lv3`（棋盘实时渲染 3D 玩家配色光环与等级旗帜/金冠），对手踩中自动扣 `6/12/20` 钥匙过路费（2v2 队友免租）并可选强行收购；人类走 `EndTurn` 门控 + 10 秒倒计时自动继续防死锁，AI 自动决策，接入 `MSG_BOARD_MODES_SYNC/ACT_REQ`（`PROTOCOL_VERSION = 10200`）与 `ForgeCompanionSave` 伴生存档及 `Ctrl+Shift+F9` 脱困。
  - **流动黑市道具商店 (`roamingShopEnabled`)**：每 3 回合在棋盘随机空地刷新 3D 紫金黑市摊位与旋转水晶，上架 3 件来自当前全生效池（含 48 件内置及 DIY 道具）的限时商品（按稀有度定价 `8/12/18` 钥匙），踩中即可用钥匙选购，AI 自动捡漏，支持联机同步与伴生存档。
- **全 48 件自定义 Low-Poly 3D 道具模型引擎与 `.obj` 外挂加载器（`pummel_re/ItemForge/ItemForge.Models.cs`）**：
  - 核验原生 `BoardPlayer.GiveItemEffects`、`MagnetFlyingItem.Setup`、`Item.Setup` 均直接 `Instantiate(details.recievePrefab / heldPrefab)`；新增 `ForgeModelLibrary` 通过失活容器 `_vault` + 激活态子预制体，将全部 48 件道具与 70 种效果的手持模型与获得/武器库展示模型替换为 30+ 套专属程序化 Low-Poly 3D 造型（大公鸡、平底锅煎饼、双喷火箭筒、彩虹拳套、跳跳弹簧、缩小射线枪、陨石、地雷/炸弹、丝带礼盒、引力黑洞、核弹桶、仙人掌盆栽、左轮/狙击枪、死神镰刀、遥控精准骰、金色怀表、倒车路牌、八卦反弹镜、替死稻草人、紫电锁链、红白收费栏杆、幽灵斗篷、双色传送门、急救箱、荆棘盾、黄金奖杯、大转盘、黄金钥匙、圣杯蛊罐、封印大锁等），复用 `ForgeMaterialPool` 零材质泄漏。
  - 支持直接将 Blender 导出的低模放至 `BepInEx/plugins/ItemForge/models/<道具ID>.obj`，内置零依赖 OBJ 解析器自动三角化、居中归一化并替换模型。
- **v1.2.0 最终验真与发行产物（`release/`，`VERIFIED`）**：
  - `ItemForge.dll`：`259,584 bytes`，SHA-256 `a6acb3d244fe66cc7fb6f3f240c0294fbe5e67c43ab078423f444fd6fb3cdd29`（`Build-ItemForge.ps1` 静态门禁 + 26/26 Harmony 补丁 IL 核验全过）
  - `ItemForgeStudio_1.2.0_x64-setup.exe`：`23.32 MB`，SHA-256 `93e200ea4f353368a5077fc0519511883a0f8e1e2edd03048dd0288f545a8efb`
  - `ItemForge-Payload_1.2.0.zip`：`0.94 MB`，SHA-256 `97d62b85fca28476ec4e8fb642909c2dc2334154e16f19c05788cd1f4109c41a`
  - `tsc --noEmit` exit 0、`vitest` **39/39 passed**（含 v1.2 配置四点一线回归测试）、1440×900 真浏览器验证设置页双开关保存/刷新持久化且 0 Console/Network 报错、隔离 NSIS 安装→启动（`WindowTitle=ItemForge Studio v1.2 · 揍击派对道具工坊`）→强杀 0 孤儿→安全卸载保留用户文件与便携标记全通。

## 2026-12-12 — ItemForge Studio v1.1.0（全量审计 P0/P1/P2 + 架构级联机/安全加固收口正式版）

- **版本号全链路切换至 `v1.1.0`**：统一 `ItemForge.cs`（`[BepInPlugin(..., "1.1.0")]`、`PROTOCOL_VERSION = 10100`）、`package.json`、`remoteUpdate.ts`、`gameSync.ts`（`detectDllVersionHint` 优先识别 `ItemForge v(\d+\.\d+\.\d+)`）、`ItemForgeStudio.cs`、`installer.nsi`、`build-release.mjs`、`ItemForge-Pack/说明.txt` 与全部 UI；保持 `P2-11` 默认启用全部 48 件内置道具（14 武器库专属 + 34 常规/小游戏池）。
- **C# 模块化与架构级联机/体验加固（`pummel_re/ItemForge/{ItemForge.cs,ItemForge.NetExtensions.cs,Build-ItemForge.ps1}` → `ItemForge.dll` `224,768 bytes`，SHA-256 `257b7a5197b365c90cb294e5f26cff1e271d545cfc0bdc2f779382a4e43f38c9`）**：
  - **收割者弹窗卡死精准修复（方案 A）**：`BoardNavigationHelper.CoTriggerTileArrival` 新增 `IsUnownedReaperNode(node)` 守卫，仅精准跳过「非当前回合玩家被轰入无主收割者格（`RecruitEventManager`）」的占领弹窗（避免原生 `ActionInteractionChoice` 绑定 `CurPlayer` 引发永久弹窗卡死）；已有主人收割者格与其他 13 种原生陷阱（捕兽夹/喷火/校车/长矛等）全部保留 100% 正常触发；`Ctrl+Shift+F9` 脱困同步隐藏 `BoardPopupDialog.window` 防残留挡屏。
  - `R-01`：客机施法请求附带单调 `reqId` 由房主按 `(casterGid, reqId)` 幂等去重；非法/拒收时房主立即回发 `MSG_CAST_REJECT` 解锁客机输入。
  - `R-02`：房主与客机同版本但 `items.json` 配置不同时，房主自动通过 `MSG_ITEMS_SYNC_CHUNK` 分片下发内存态 `Forge.CachedDefs` 至客机实现零配置冲突联机（不污染客机本地磁盘，退房自动还原）。
  - `R-04`：`CoReverseWalk` 新增节点访问计数与防回跳环路保护，防止创意工坊单向/循环边反复折返。
  - `R-06`：`TrySafeUnstuck`（`Ctrl+Shift+F9`）对正常移动/交互态增加 3 秒连按两次防误触保护；联机客机按脱困时同步发送 `MSG_UNSTUCK_REQ` 通知房主协助。
  - `R-07`：新增 `ForgeMaterialPool` 共享 3D 材质缓存池，`ChaosVisuals.MakePart` 改用 `sharedMaterial` 消除长局重复材质分配。
  - `U-01`：`TurnStatusManager.DrawStatusHUD` 新增当前回合步数修正组合预览（倒车/精准骰/极值鬼骰/加速/减速/纸片/缩小）；同格叠放地雷与收费站时给出组合提示。
  - `U-03`：新增 `Build-ItemForge.ps1` 一键编译与静态反回归门禁（禁 `GameManager.rand` 旁路、强检 `SpawnKeys` `IsServer` 守卫）。
- **全栈会话令牌安全与前端细节收口**：
  - `R-05`：`ItemForgeStudio.cs` 每次启动生成 32 字节加密随机 `ITEMFORGE_SESSION_TOKEN`；`server/app.ts` 注入 `<meta name="itemforge-token">` 至 `index.html` 并在所有写接口通过 `timingSafeEqual` 强校验 `X-ItemForge-Token`；`src/api/client.ts` 自动透传该请求头。
  - `P1-14 / P2-02 / P2-06`：`WelcomeGuideModal.tsx` 升级为原生 `<dialog>` + `bindDialogFocusRecovery` 完整焦点陷阱；`ItemEditorDrawer.tsx` 连招步使用稳定 `_uid` key 且主副数字框支持清空中间态；`ItemIconBadge.tsx` 补齐全部 8 个缺失 `iconKey`（`portal/banish/shuffle/swap/target/vampire/coin/flame`），达成 **54/54** 全覆盖。
- **v1.1.0 最终验真与发行产物（`release/`，`VERIFIED`）**：
  - `ItemForge.dll`：`224,768 bytes`，SHA-256 `257b7a5197b365c90cb294e5f26cff1e271d545cfc0bdc2f779382a4e43f38c9`（`Build-ItemForge.ps1` 静态门禁 + `AuditIL.exe` 26/26 补丁全过）
  - `ItemForgeStudio_1.1.0_x64-setup.exe`：`23.32 MB` (`24,453,301 bytes`)，SHA-256 `ece522d6bb4e2e96f7129d9d8cd9950c54cda300b66409054e93a1197455cbba`
  - `ItemForge-Payload_1.1.0.zip`：`0.93 MB`，SHA-256 `c9ccce6eb2aa4d18e6c9b5607df38c8e425c14882aa82bd4626945f2247c30da`
  - `tsc --noEmit` exit 0、`vitest` **38/38 passed**（含 `R-05` 会话令牌测试）、`54/54` SVG 覆盖、隔离目录安装→启动实测无令牌 403→强杀 0 孤儿→安全卸载保留便携与无关文件全通。

## 2026-12-12 — ItemForge Studio v5.0.3 发版前全量审计缺陷集中修复（10 P0 + 19 P1 + 核心 P2 清零）

- **C# 联机与状态机引擎加固（`pummel_re/ItemForge/ItemForge.cs` → `ItemForge.dll` `217,600 bytes`，SHA-256 `47ab1dfa34219c7dcc37807c3e280947a0af3adaf5714e9dfa40edc12d1252fb`）**：
  - `P0-01/02`：`ForgeRand.NextSeed()` 在种子上下文内确定性派生，新增 `RngRange`/`RngValue` 独立实例 PRNG 透传 `CoKeyRain`、`CoChaosRoulette`、`CoGambleWheel`、`CoBoingBounce`、`CoRussianRoulette`、`CoReverseWalk` 与 `CoTriggerTileArrival`，彻底消除协程 `yield` 后脱种及 `trojan_item`/`GetRandomItem` 直调 `GameManager.rand` 引发的联机分叉。
  - `P0-03/04`：新增 `TrojanItemManager.PeekTrap` 解决客机点击木马假货预消费本地表死锁在 `InventoryOpen(15)` 的致命问题，并在 `MSG_HOST_EXEC_SYNC` 补兜底归还控制；`CoKeyRain` 仅房主调用 `KeyController.SpawnKeys` 杜绝客机双倍幽灵钥匙。
  - `P1-01~07 / P1-19 / P2-10`：`ExecuteStepWithReflect` 对 `random` 目标一次性解析防双抽绕过反弹镜；地雷行进中 1 HP 钳位为 0 伤并由房主权威判定经 `MSG_MINE_DETONATE` 广播；`CoRestoreTurnOnly` 增加 `_restoreTurnGen` 代次守卫；`extra_turn` 增 `MSG_EXTRA_TURN_CONSUME` 客机同步清理；2v2 `TrojanItemManager` 按队最小 `GlobalID` 归并共享背包；`trophy_steal` 按实际可偷数量执行并调用 `CheckPlayersForWinningTrophyAmount()`；`ForgeCompanionSave` 拦截非 `BoardGame` 写盘并新增 `MSG_COMPANION_STATE_REQ` 客机主动拉取；`CoNativePortalSwap` 等待目标布娃娃结束；`SetGoldCount`/`SetTrophyCount`/`SetInventory`/`GiveItem` 补齐 `IsServer` 守卫；`ghost_cloak` 非 `self/auto` 目标正常进入瞄准预览。
- **全栈后端安全、热更新与容错加固（`item-manager/server/`）**：
  - `P0-05 / P1-10`：`openExternalUrl` 与新增 `openSteamGame` 改用 `rundll32.exe url.dll,FileProtocolHandler` 彻底消除 `cmd.exe /c start` 命令注入与 `&` 截断；`RemoteUpdateService` 改用 `redirect: 'manual'` 逐跳强制校验 HTTPS 与禁止内网/本机 SSRF。
  - `P0-06 / P0-07 / P1-07`：`gameSync.ts` 对 `.itemforge-manifest.json` 全部路径与 `restorePath` 强制白名单归属校验；`applyRemoteModPayload` 与 `deployBundledDll` 原子同步更新 DLL、受管图标、未自定义 `items.json` 及 `.itemforge-manifest.json` 哈希（热更后非强制卸载零 409）；`uninstallFullMod` 与 `ItemForge-Pack/uninstall.ps1` 同步清理运行期 `turn-saves.json` 与 `.itemforge-sync-manifest.json`。
  - `P1-08 / P1-09 / P1-11 / P1-13 / P2-03`：`server/index.ts` 启动先 `await restorePersistedModOverride`；`storage.ts` 损坏 `workspace.json` 自动隔离 `.corrupt.*.bak` 并重建 48 件默认库；`fileTransactions.ts` 自动回收已退出进程遗留的僵死 `.lock` 文件；`rollbackBackup` 补齐游戏运行态与写权限校验；PNG 上传允许 `application/octet-stream`/空 MIME 并以二进制魔数 + IHDR 校验为准；应用预设记录明确 `undoReason`。
- **前端五态与交互修复（`item-manager/src/`）**：
  - `P0-09`：`SyncPanel.tsx` 独立红色警示卡完整呈现 `status.degradedReason`，不再误显「游戏还是纯净原版」；未安装态禁用「从游戏导入」，快照支持展开全部。
  - `P1-12 / P1-14~17 / P2-01~07`：顶栏「已就绪 · 去 Steam 启动」真实调用 `/api/remote/launch-steam`；`WelcomeGuideModal` 支持 `Escape` 关闭与锁滚，离线信任本地已验证 64 位暗号哈希；`SettingsPanel` 自动识别不覆盖未保存草稿并在高级折叠区补全 4 项署名/横幅配置（配置四点一线达标）；热更横幅展示内联失败原因与重试按钮、移除硬编码版本号；`768×900` 窄屏表格视图零裁切并补齐批量勾选/复制/删除；移除 `index.html` 外部 Google Fonts 外链实现纯离线零网络报错；`RemoteReleaseManifest`/`RemoteStatusResponse` 收敛至单点契约 `src/contracts/remote.ts`。
- **桌面壳、安装器与发版一致性门禁（`desktop-shell/`、`ItemForge-Pack/`、`scripts/build-release.mjs`）**：
  - `P0-08 / P0-10 / P1-18 / P2-08 / P2-09`：`installer.nsi` 卸载段废除 `RMDir /r "$INSTDIR"`，改为白名单逐项删除并实测非空目录与便携 `data/` 100% 保留，`taskkill` 后增 `Sleep 600`；`ItemForgeStudio.cs` 释放 GDI `hIcon`；`install.bat`/`uninstall.bat` 双击自动 `pause`；`build-release.mjs` 新增源码/载荷 SHA-256 一致性门禁，同步 `pummel_re/ItemForge/{items,config}.json` 与 dev `workspace.json` 并清理 13 张历史废弃 PNG；废弃旧 Tauri 计划文档并更新 `docs/{ARCHITECTURE,features/item-manager}.md`。
- **最新校验与最终发行产物（`release/`，`VERIFIED`）**：
  - `ItemForge.dll`：`217,600 bytes`，SHA-256 `47ab1dfa34219c7dcc37807c3e280947a0af3adaf5714e9dfa40edc12d1252fb`（`AuditIL.exe` 26/26 Harmony 补丁全过）
  - `ItemForgeStudio_5.0.3_x64-setup.exe`：`23.32 MB` (`24,450,032 bytes`)，SHA-256 `685868d1407818c47aae2332b0188c03cddccef9238ec6f9f5dc5a1c75a8fd16`
  - `ItemForge-Payload_5.0.3.zip`：`0.92 MB`，SHA-256 `de4491e1953b70cb1b08554b958217d56e9194cd1a0cee623d518d4db445a7a3`
  - 自动化测试：`tsc --noEmit` exit 0、`vitest` **37/37 passed**；隔离非空+便携目录 NSIS 安装/卸载冒烟全通（`sourceLeaks=0`、`payloadFiles=81`、用户无关文件与便携 `data/` 100% 存活）。

## 2026-12-12 — ItemForge Studio v5.0.3 独立桌面发行版（F8 沙盒默认收口 + 工坊一键装卸 + Windows 原生 WebView2 `.exe` 打包）

- **Mod 公开版收口（`pummel_re/ItemForge/ItemForge.cs` → `ItemForge.dll` `212,992 bytes`，SHA-256 `78e5ee2d69cbff7dcc9f29a609957ded1b6571134220051bcb0e3c2dcc4d21f0`）**：
  - `ForgeConfig` 与 `config.json` 新增 `sandboxEnabled`（默认 `false`），`ItemForgePlugin.CanOpenSandbox` 硬锁仅在显式开启且单机房主局（`NetSystem.IsServer && 真人数 <= 1`）时响应 `F8`；默认隐藏 `按 [F8] 开沙盒` 提示，改为 5 秒轻量 `ItemForge v5.0.3 已就绪 · 脱困 [Ctrl+Shift+F9]`；`VerifyPlugin.exe` 升级至 **`298/298 FAILURES=0`**，4 处 DLL（含 Steam 目录）完全一致。
- **工坊打包改造与一键装卸集成（`item-manager/`）**：
  - 新增 `server/runtimePaths.ts` 与 `server/steamDetect.ts`，清零全部打包阻断：`distDir` 显式注入彻底脱离 `process.cwd()`、资源目录统一内置 81 文件载荷、默认 `gamePath` 清空并支持 `POST /api/game/detect` 自动扫描 Steam 注册表与 `libraryfolders.vdf`、打包态数据目录落盘 `%APPDATA%\ItemForgeStudio\data`（支持 `portable.flag` 切便携）、支持动态端口与父进程看门狗、写入前探针友好提示 `Program Files` 权限不足。
  - 新增 `POST /api/game/install-full` 与 `POST /api/game/uninstall-full`（与 `ItemForge-Pack` `.itemforge-manifest.json` 与 `.itemforge-operation.lock` 100% 互通），设置页补齐 `sandboxEnabled` 开关与自动识别按钮，同步页补齐一键完整安装/重装/安全卸载按钮；`vitest` 升级至 **`32/32 passed`**。
- **单文件 Windows 安装程序、Gitee 双层热更新与 Q 群暗号引导（`pnpm run pack:exe`）**：
  - 严格对齐 `docs/plans/desktop-release-plan.md` Stage 2 & Stage 3：新增 `server/remoteUpdate.ts` 与 5 个 `/api/remote/*` 路由，实现 **Tier 1 Mod 资产免重装热更（下载校验 `ItemForge-Payload_<ver>.zip` 后原子替换 `ItemForge.dll` 并持久化热更目录）** 与 **Tier 2 客户端覆盖升级（下载校验 `ItemForgeStudio_<ver>_x64-setup.exe` 后自动拉起安装向导）**；强制 HTTPS + `https://gitee.com/huasjj/pummel-toybox-release/` 域名白名单 + 64 位 SHA-256 校验，离线 5 秒静默降级不阻塞使用。
  - **QQ 群 `903635610` 柔性启动引导与暗号 SHA-256 永久关闭**：替换本地勾选框为正式暗号校验流——内建「一键加入 Q 群 903635610」（系统拉起 `https://qm.qq.com/q/9zBi43SJLG`）、「复制群号」、折叠「我已进群，输入群公告暗号永久关闭提示」（仅存 SHA-256，绝不明文入仓；验证通过持久化 `communityVerifiedPasscodeHash` 至 `workspace.json`，支持 `latest.json` 远程轮换暗号）及「暂不加入，先用工具」（永不锁功能）；`vitest` 升级至 **`33/33 passed`**。
  - 统一输出全部发布件至 `release/`：`ItemForgeStudio_5.0.3_x64-setup.exe`（`23.31 MB`，SHA-256 `ac497e3ab75bba9923152437648d8d5f0075c6afa9970c68a9d9186d0c9d6ce0`）、`ItemForge-Payload_5.0.3.zip`（`0.92 MB`，SHA-256 `00c507c99e2fd439f25562967890dfa2bc9d2022c685c37309b1671f120104fd`）、可直接推送 Gitee 的 `latest.json` 与 `SHA256SUMS.txt`。
  - 隔离目录全流程实测通过：`PayloadZipOK=True (48=14+34)`、`ManifestCheck ExeHashMatch=True ZipHashMatch=True`、静默安装（`SourceLeaks=0`）→ 启动原生窗口 → `WM_CLOSE` 优雅关窗（`LeftStudio=0 / LeftServer=0`）→ 静默卸载。

## 2026-12-12 — Pummel Toybox v5.0.3（三大公开发布防翻车护栏：无作弊脱困 + 联机版本/哈希校验 + 跨读档伴生存档）

- **C# 引擎升级（`pummel_re/ItemForge/ItemForge.cs` → `ItemForge.dll` `212,480 bytes`，SHA-256 `9fbbfa2d141a0279912c24b53bec0111fea2ff053f721af54ec4b7a7b6e2e2b9`）**：
  1. **无作弊安全脱困键（`Ctrl+Shift+F9` → `ItemForgePlugin.TrySafeUnstuck`）**：不改血量、钥匙、道具与使用状态，仅强制归零 `Time.timeScale`、关闭瞄准/精确骰 UI、复位异步锁并恢复当前回合玩家视角与操控，防极端工坊图或异常状态卡死整局。
  2. **联机版本号 + `items.json` 清单哈希自动握手（`ForgeNetSync` `MSG_HANDSHAKE_HOST=5` / `MSG_HANDSHAKE_MISMATCH=6`）**：房主在开局/回盘时自动广播协议版本（`v5.0.3`）、启用道具数与 FNV-1a 道具配置哈希；客机若版本或 `items.json` 不一致，客机与房主屏幕顶部同时弹出可关闭红底告警条并指明不一致玩家名称与差异细节。
  3. **跨官方 `TurnSave` 伴生存档与联机同步（`ForgeCompanionSave` + `Patch_GameBoardController_Save` / `Patch_GameBoardController_Load` + `MSG_COMPANION_STATE_SYNC=7`）**：随官方每回合 `Save(true)` 原子落盘至 `BepInEx\plugins\ItemForge\turn-saves.json`（按 `SaveTime|CurrentTurnNumber` 保留最近 24 条，升级重装 `install.bat -Force` 不覆盖），读档时自动重建棋盘地雷、收费站、木马假神装、小游戏赌约及全部玩家活跃回合状态/3D 特效，并由房主广播给联机客机同步还原。
- **回归验证**：`VerifyPlugin.cs` 增补 `H04` 护栏断言，**26/26** Harmony 补丁与真实 `Assembly-CSharp.dll` 签名完全匹配，**`ASSERTIONS=297 FAILURES=0`**；`parameter-rules.py` `70/70` 全过；4 处 `ItemForge.dll`（含 Steam 目录）SHA-256 100% 一致。

## 2026-12-12 — Pummel Toybox v5.0.2（倒车路过工坊双事件格边界隔离）

- **C# 引擎修复（`pummel_re/ItemForge/ItemForge.cs` → `ItemForge.dll` `199,680 bytes`，SHA-256 `2b4fd93790dcca66e8f8fe1ed2f2e193f38fe1f63ca1a2ede2b8c9182a5cfc0a`）**：
  - `BoardNavigationHelper.CoTriggerTileArrival` 新增 `bool isPassThrough = false` 参数；`CoReverseWalk` 倒车经过中间格（`remaining > 0`）时显式传 `isPassThrough: true`，严格只触发路过交互（`CurInteractionScript`），绝不提前触发创意工坊格子的落格 `OnEnter`（`StartOnLandEvent`）。
  - `VerifyPlugin.cs` 增补 `H03` 参数守卫断言并全量通过（**`291/291 FAILURES=0`**）；4 处 `ItemForge.dll`（含 Steam 游戏目录）已同步一致。

## 2026-12-11 — Pummel Toybox v5.0.1（全链路 IL 深度审计 33 项缺陷集中修复）

- **C# 引擎 12 项 P0 + 9 项 P1 + 2 项 P2 + 音画/协程收口全清零（`pummel_re/ItemForge/ItemForge.cs` → `ItemForge.dll` `199,168 bytes`，SHA-256 `709eaafccf7de4b4ac65f6c07f6a8edd65610351f656555c5a12ebecc690f86f`）**：
  - `P0-01`：新增 `BoardNavigationHelper.CustomFlightPlayers` 与 `Patch_BoardPlayer_Update`，在 `CoReverseWalk`/`CoRocketFlyToNode`/`CoSkyDrop` 期间拦截原生 `MoveArc` 残值 `endLerp` 瞬移与次帧切 `Idle` 提前 `EndTurn()` 问题。
  - `P0-02/P0-03`：取消在无 `EquippedItem` 时进入 `BoardPlayerState.ItemUsing (8)`，改为 `Idle + CastingLock` 并新增 `Patch_BoardPlayer_RevivePlayer` 修正异常 `preKillState`，根治施法自杀死锁与击杀对手时 `ActionKillPlayer` 持续 `NullReferenceException`。
  - `P0-04`：`mute`/`mass_mute`/`cursed_present` 统一接入 `TurnStatusManager` 定时 `"muted"` 状态（1 轮到期经 `RecomputePlayerState` 自动解除），根治整局永久禁魔。
  - `P0-05/P0-06`：`TurnStatusManager.OnBeforeDamage` 镜像原生 `Dead/Dying/CactusScript/PresentScript` 守卫；`execute` 改为先过仙人掌再走 `HurtRaw/ApplyDamage`，严格遵守幽灵免伤与替死偶转嫁。
  - `P0-07/P0-08`：`CoTriggerTileArrival` 显式透传 `triggeredBeforeRoll` 修复工坊同回合标记复位死代码；`ForgeAimSession.Tick` 与 `ExactDiceSession.Tick` 响应限时回合 `ForceTurnEnd` 防止超时软锁。
  - `P0-09`：基于原生 `GameBoardController.RPCRelayEventWithData` (`NetRPCSecurity.ALL`, 魔数 `0xF09E` + `"IF50"`) 新增 `ForgeNetSync` 与确定性种子 `ForgeRand.BeginSeed/EndSeed`，打通联机客机施法请求、房主权威执行广播与 `exact_dice` 选步同步。
  - `P0-10`：新增 `ForgeItem.DedupeByTeamIfTeamMode`，修复 2v2 团队模式下 `drain`/`tax_redistribute`/`bag_shuffle`/`key_rain`/`chaos_roulette`/`minigame_wager` 按人头重复扣税、背包互覆盖与队友覆盖反弹镜问题。
  - `P0-11/P0-12`：`ghost_cloak` 在 `target="manual"` 时正常进入手动瞄准且偷钥匙接入反弹镜；`smite` 补齐 `TryReflectGlobalHit`；`trojan_item` 尊重仙人掌/幽灵并关闭重复掉钥匙（精确 6 把）。
  - `P1-01~P1-09`、`P2-01~P2-02`、`RISK-01`、`OPT-03`：注入道具 `enumReference=(Items)255` 防淹没工坊 `GiveItemAction`；`Patch_GetIsActive` 尊重规则集用户显式关闭；`ModifyMoveSteps` 修复火箭靴+铁球抵消跳过纸片/缩小；`RecomputePlayerState` 保持变鸡隐藏人形且 `CoGiantPopNow` 走统一重算；团队小游戏补齐 `m_sameItemsForTiedPlayers`；地雷/收费站补 1.5m Y 轴高度差校验与行进中保底 1HP 防僵尸走路；修复复合连招反弹串目标、AI 连招评分与异步后延迟连招防抢镜；修复三人 `soul_link` 解绑旧链；`NativeAssetVault` 音效统一走 `PlayPitchedClip` 去重并新增 4 通道并发上限与 3 槽 `ShowBanner` 排队防音画糊屏；新增 `AutoDestroyMaterial`/`TrackMaterial` 显式回收全部动态 `Material`；新增 `BoardNavigationHelper.TurnActionEpoch` 代号守卫防止跨回合异步协程误切状态；补齐 `OnDisable` 整局清理、动态 HUD 宽度与非常驻 F8 提示。
- **管理器、生成器与打包链路修复（`P0-13/14`、`P1-10~13`、`P2-03~06`、`RISK-03/04/05`）**：
  - `gameSync.ts` / `storage.ts` / `app.ts`：损坏 `.itemforge-sync-manifest.json`/`undo.json`/游戏 `items.json` 全部安全降级且支持一键重写自愈；完整载荷导入省略 `comboEffects` 时显式清空旧连招、切 `kind` 同步分类；v9→v10 迁移保留内置道具用户改动并防 ID 碰撞；校验 `import-from-game` 空 `gamePath`、静态目录 `path.sep` 前缀与跨源写请求 CSRF `403` 防护；清理孤儿 `.tmp` 文件；`start-manager.bat` 增补源码相对 `dist\index.html` 新旧检测自动触发重新构建。
  - `SettingsPanel.tsx` / `ItemEditorDrawer.tsx` / `App.tsx`：同步更新 v5.0.0 控制台预览、主/子效果切换自动重置并禁用未读参数、放宽 PNG 文件扩展名预检、移动端窄屏取消 220px `sticky` 顶栏。
  - `ItemForge-Pack/{installer-common.ps1,install.ps1,uninstall.ps1,说明.txt}`：新增 `-Force` 开关解除与管理器同步后的升级/卸载死锁、补齐 `PummelParty.exe` 运行态拦截与和 `item-manager` 共用的 `.itemforge-operation.lock` 跨进程互斥锁并修正文档字节数；`GenIcons.cs` 补齐 `snipe`/`vampire`/`gold`/`blood_pact` 专属图标并将全部内联 GDI+ `Pen`/`SolidBrush` 纳入 `using` 释放。
- **回归套件、全仓校验与 Steam 实机目录同步**：`VerifyPlugin.cs` 升级至 **290 项 IL/Harmony 类型+ref/反射/材质与世代不变量断言 0 失败**；`parameter-rules.py` 验证 **70/70 机制全通过**；`item-manager` `typecheck / build / vitest (31/31)` 全绿；`ItemForge-Pack` 安装→锁冲突→修改→默认拦截→`-Force` 升级/卸载隔离实测全通；实机浏览器宽/窄屏零 Console/Network 报错；已通过 `install.ps1 -Force` 同步至 Steam 游戏目录并清理 13 张 v4.4 以前遗留旧 PNG（4 处 `ItemForge.dll` SHA-256 100% 一致、Steam 图标精确 48 张）。真实 Steam 单机/双机联机运行表现列为 `UNRESOLVED` 待实机验收。

## 2026-12-11 — Pummel Toybox v5.0.0（8 大新机制 + 70 种效果底座 + 复合积木连招 + 64 槽位警戒）

- **C# 引擎升级（`pummel_re/ItemForge/ItemForge.cs` → `ItemForge.dll` v5.0.0）**：
  - **复合效果积木引擎（`ForgeEffectStep` + `ForgeDef.comboEffects`）**：单件道具支持主效果 + 最多 2 条附加子效果（每段独立 `kind / target / amount / secondaryAmount / chance`），使用 `GameManager.rand` 判定概率并强制单件最多 1 个异步位移演出防回合死锁，完全向后兼容单效果 `items.json`。
  - **新增 8 大零重叠机制（全配 3D 视觉/音效/飘字与 AI 战术评估）**：
    - **因果律反弹镜 (`spell_reflect`)**：3D 青银晶体护盾持续 N 轮，单次拦截单体自定义技能原样反噬施法者（带 `isReflected` 防无限互弹）。
    - **老千遥控精准骰 (`exact_dice`)**：弹出非阻塞选数条（支持数字键 1–9/0 与鼠标点击，AI 按 BFS 自动算距宝箱精确步数），覆写本轮摇骰步数。
    - **木马山寨假神装 (`trojan_item`)**：往目标背包混入随机外观伪装道具，拦截 `GameBoardController.ClickedItem`（兼容伪装成原版道具）于目标点开时原地爆炸喷钥匙。
    - **黑心过路费收费站 (`toll_gate`)**：升级 `BoardMineManager` 增设 3D 金色栏杆收费站，其他玩家路过自动向站主飞钥匙（按回合去重防双扣，站主免单）。
    - **宝箱乾坤大挪移 (`move_goal`)**：武器库专属，调用原生 `ClosestGoalIndex` + `SpawnNewGoal` 一键搬走真宝箱。
    - **时间管理连动表 (`extra_turn`)**：武器库专属，Harmony Postfix `GameBoardController.EndTurn` 回退 `curPlayerIndex` 实现再动一回合（每轮限触发 1 次防死循环）。
    - **小游戏生死赌约 (`minigame_wager`)**：挂钩 `GameBoardController.ShowMinigameResults` 读取 `GameManager.minigame_results`，冠军额外领钥匙、末位倒扣钥匙（平局不误扣，最多叠 3 层）。
    - **倒车请注意魔咒 (`reverse_move`)**：挂钩 `BoardPlayer.Move` 沿原生 `BoardNode.GetBackNodes()` 车尾朝前逐格倒走并安全收口回合。
- **管理器与打包链路（阶段 1 + 阶段 2）**：
  - 共享契约 `ITEM_KINDS` 扩至 **70 种**，`BUILTIN_ITEMS` 扩至 **48 件**（10 武器库 + 38 常规），`WorkspaceStorage` 升至 Schema v10 平滑迁移；新增 `v5_mindgames` 等 7 套一键预设组合（含「全 48 件全开」与「精简腾槽 DIY」）。
  - 编辑器抽屉新增「复合效果积木」可视化编排区与异步位移互斥提示；新增 8 套贴纸 SVG 与 48 张 128×128 PNG；顶部与同步页新增 **64 槽位容量指示条**，超 49 件自定义时高亮预警并阻断同步。
  - `ItemForge-Pack` 升至 81 个 payload 文件（含 48 张 PNG）。
- **跨系统联动深度加固（X01–X16，二轮深扫补修）**：
  - `X01/X12`：小游戏赌约改为在 `ShowMinigameResults` 快照排名、`EnableBoard` 棋盘重新激活淡入后结算；`CoTriggerTileArrival` 的 `IsForgeInteractionActive` 改为 `try/finally`，切回棋盘时强制复位异步锁与临时交互态防卡死。
  - `X02`：木马假神装补齐 `CanUseOwnedItem` 门禁校验、新增 `Item.Use` 拦截让 AI 同样中招、`bag_shuffle` 同步轮转木马、`rob_item` 偷到木马转移给偷包者。
  - `X03/X13/X14/X15`：倒车魔咒改用独立 `IsReverseWalking` 正常踩雷/交过路费并在暴毙时中止协程；新增每玩家基准缩放表与 `RecomputePlayerState` 杜绝纸片/蚂蚁/气球/变鸡互相踩踏及跨小游戏隐身；`KillPlayer` 真实死亡清理冲突状态；`OnBeforeDamage` 加 `_damageHookDepth` 防 `soul_link`/`scapegoat`/`thorns` 级联循环。
  - `X04–X11/X16`：`spell_reflect` 抵消对称技（`swap/hp_swap/soul_link`）并整套反弹连招；`ForgeAimSession` 为 `manual` 子连招升格选人；`ExactDiceSession` 受 `GetTurnInput` 约束并防鼠标点穿；`move_goal` 改 `CoMoveGoal` 异步等动画与 `NetSystem.IsServer` 守卫；全文件统一 `ForgeRand`（优先 `GameManager.rand`）；编辑器子连招补实际参数提示；`VerifyPlugin` 扩至 188 项 IL/资产断言全过（DLL 172,032 bytes）。
- **全原生子系统枚举级审计与联动加固（N2/N4–N7 + S01–S06）**：
  - `N2/N4–N7`：倒车经过任意交互格（奖杯/武器库/商店/收租/大炮/死神/工坊交互）统一正常触发；瞄准期 `[M]` 一键切换居中全图俯瞰（按激活格子包围盒算地图中心）；`CoFocus` 拒绝在 `ViewingMap`/`Interacting`/`MakingInteractionChoice` 或切人后抢镜头；`_enemyFocusLockUntil` 防连招自我增益打断敌方特写。
  - `S01`（团队模式/友军伤害）：新增 `ForgeItem.IsHostileTarget` 读取 `GameManager.PlayingSoloMode`、`GameManager.IsBoardItemTeamFriendlyFireEnabled`、`GamePlayer.GameTeam.TeamID`，瞄准选人/单体/全图/AI/地雷/收费站/热土豆/替死偶全面遵守队友友伤开关。
  - `S02`（整局生命周期与纯小游戏模式）：挂钩 `GameBoardController.FinishGame` 与 `OnDestroy` 调用 `ResetEntireMatch()` 杜绝第 1 轮退出或连开第 2 局残留状态；`ItemForgePlugin.OnGUI/Update` 按 `PartyGameMode.BoardGame` 与活跃 `GameBoardState` 门控，避免在纯小游戏模式、结算与颁奖界面误绘 HUD/F8 横幅。
  - `S03`（创意工坊大富翁二次买地/双重触发）：`CoTriggerTileArrival` 支持同格同时触发 `CurInteractionScript`（`OnPass`）与 `StartOnLandEvent`（`OnEnter`），并在摇骰前道具瞬移触发工坊事件后复位 `HasRunModdedOnLandEventThisTurn = false` 防本轮后续正常摇骰买地被跳过。
  - `S04`（手柄/Rewired 原生输入）：`compile.ps1` 引入 `Rewired_Core.dll`，`ForgeAimSession` 与 `ExactDiceSession` 同步轮询 `GamePlayer.RewiredPlayer`（`ViewMap/UITabLeft/UITabRight/Horizontal/UseBoardItem/CancelBoardItem`），手柄玩家可完整切人、切全图、选精准骰步数与确认/取消。
  - `S05/S06`：`BoardNavigationHelper.GetWalkableBackNodes` 直接按 `BoardNodeConnection.IsEnabled` / `connection_type` / `transition` 过滤禁用连线与单向大炮/传送门并兼容 `Both` 双向路；`Patch_BoardPlayer_Move` 守卫 `BoardState == PlayTurns`。
- **首轮 Steam 实机阻断根因修复（H01 + R01–R04）**：
  - `H01`：修复 `Patch_ItemList_GetRandomItem` 参数名 `itemIndices`→`itemPool` 导致的 `Awake()` 异常中断；`Awake()` 改为单补丁 `try/catch` 隔离并在 `VerifyPlugin.cs` 新增面向真实 `Assembly-CSharp.dll` 的全量 Harmony 签名核验（21/21 全过）。
  - `R01`（点击背包道具无反应）：`ItemForgePlugin.CanUseOwnedItem` 补齐 `BoardPlayerState.InventoryOpen (15)` 放行（原生 `InventoryUI.OnClick` 调用 `ClickedItem` 时角色处于 `InventoryOpen`），并防拒点后滞留 `InventoryOpen`。
  - `R02/R03`（小游戏结算未发放自定义道具）：挂钩 `ItemList.GetItemWithID(ulong)` 实现 `128 + enabledItemIndex` 单字节编码桥接，并挂钩 `MinigameResults.CalculateItemsForPlayers` 与 `GiveTeamsNthItemDrop` 按常规池（含稀有度权重与防重复）向个人/团队小游戏结算发包注入自定义道具（同时适配结算图标、下轮 3D 发包、神秘图鉴解锁与联机字节流）。
  - `R04`（武器库二次刷新字节截断）：挂钩 `GameBoardController.SpawnNewWeaponGoal` 保留完整 64 位 `itemID` 派发 `ActionSpawnWeapon`。
  - `D01–D04`（全链路 5 层深度审计补修）：
    - `D01`：`CoTriggerTileArrival` 落到简单道具格（`NodeEventAction.GiveItem`）时改传 `ItemList.GetRandomItem(landingPlayer, false).itemIndex` 作为 `seed`（对齐原生 `DoAction`），修复传送/飞跃落道具格给不出道具的问题。
    - `D02`：AI 触发 `ClickedItem` 立即清空 `GameBoardController.AIItemToUse = -1`、切换 `BoardPlayerState.ItemUsing`（放弃时归还 `GetTurnInput`），并校验 `board.CurPlayer == ai` 后再收口，杜绝 AI 卡死在 `InventoryOpen` 或下帧重复点击。
    - `D03`：`ForgeItem.GetTarget` 在团队模式下对自身/全图技能改传 `player = null`，绕过原生 `GameBoardController.Update` 把同队目标（含自己）直接丢弃的限制。
    - `D04`：玩家 `ConfirmAndFire` 立即切 `ItemUsing`，`CoRestoreTurnOnly` 归还骰子前校验 `CurPlayer == owner` 且未切入移动/交互/死亡态。
  - `F01–F03`（实机岔路/地雷/倒车冻死根因修复）：
    - `F01`：反编译 `BoardPlayer.ExternalSpawnRagDoll` 发现其会强制把目标 `PlayerState` 覆盖为 `Ragdolling(16)` 并在 1.7s 后改回 `Idle(0)`，作用在当前回合/走路/选岔路玩家身上（如地雷、木马、热土豆、轮盘自伤）会直接冻死岔路箭头或锁死摇骰；新增 `ChaosVisuals.SafeRagdoll` 统一替换全部 15 处调用，仅对非当前回合且 `Idle` 的旁观对手放真布娃娃。
    - `F02`：`CoReverseWalk` 不再手动重复调 `board.EndTurn()` 撞原生 `ActionMovePlayer`，改为在 `MoveArc` 下跑完终点交互弹窗后切回 `Idle(0)` 交给原生 `DoAction` 自动触发 `OnLandEvent + EndTurn + FinishCurrentAction`。
    - `F03`：移除未初始化的 `InputActions.UIBack(=0)` 轮询，消除 Rewired 警告。
  - `F04 + A01 + M01/M02`（倒车+收割者弹窗卡死修复 + 音效大修 + 道具互搏规则补齐）：
    - `F04`：`Patch_BoardPlayer_Move` 仅在 `steps > 0 && PlayerState == GetTurnInput` 首次摇骰时介入，不再拦截 `EndInteractionSession` 派发的 `Move(0)` 或 `CompletedInteraction` 续步；`CoReverseWalk` 若中途交互已提前结束 `ActionMovePlayer`，收口时按原生范式派发 `ActionMovePlayer(0)` 完成回合。
    - `A01`：`ChaosVisuals.PlayPitchedClip` 音高钳位 `[0.88, 1.18]`、音量柔化（上限 `0.72`）、所有音效封顶 `1.15s` 并加 `0.22s` 平滑淡出协程，且 `80ms` 同音效去重防全图炸耳。
    - `M01`：`ForgeItem.TryReflectGlobalHit` 让全图攻击类道具（核爆/全场时停/全场禁魔/全场收租/均富扣钱/黑洞）命中佩戴反弹镜的玩家时免疫并反噬施法者，其他未戴镜对手仍正常受击。
    - `M02`：`TurnStatusManager.ModifyMoveSteps` 改为确定性优先级（精准骰 → 鬼骰/陀螺 → 火箭靴+大铅球互抵消 → 减速/加速 → 变鸡上限 → 倒车翻转方向），彻底与施加顺序解耦。
  - `VerifyPlugin` 扩至 **258 项 IL/Harmony/反射/资产断言 0 失败**（DLL `185,344 bytes`，SHA-256 `0DEE36FD33F396045D16D5FDCCBBF779A2CC7F3950275216947D14EC81C9A06E`），已同步至 `ItemForge-Pack` 并重新注入本机 Steam 游戏目录。
- **验证与边界**：`pnpm typecheck / test (27/27) / build` 全过；`ItemForge.dll` 真实引用编译与 `VerifyPlugin` 201 项 IL/48 图资产断言全过；`install.bat` / `uninstall.bat` 隔离回归通过；真实浏览器端到端验证零 Console/Network 报错。已升级注入本机 Steam 游戏目录；8 新机制、复合连招、团队/手柄/工坊地图与联机 Host+Guest 实机表现仍待 Steam 局内实测（`UNRESOLVED`）。

## 2026-12-08 — v4.5 修复最终复验与UI补修

- **追加修复**：Toast子卡片点击穿透，解决提示尚未消失时挡住快照回滚；编辑器草稿基线由ref改为状态，解决保存后重开未修改也要求放弃草稿。
- **最终验证**：最后一次业务修改后 `pnpm typecheck/test/build` 全过（25项测试）；源码与payload DLL各150条IL/图像回归全过；安装器23次真实BAT调用及失败补偿通过；最终页面重做上传/清图、焦点循环、删除撤销、部署/同步/两级回滚，三尺寸四页及五态通过。
- **证据与边界**：[完整修复报告](audit/2026-12-08/resume-fix/2026-12-08_itemforge-fixes-report.md) 逐项覆盖B01–B22、两项追加UI修正与遗留候选/实机项。上一聊天与本轮隔离夹具均恢复原文件集合及工作区字节，验收服务停止；真实Unity、host/guest联机、地图与长局性能仍未验收。

## 2026-12-08 — v4.5 修复批次（安装事务、工作区撤销与真实磁盘状态）

- **安装与卸载**：BAT 改调用邻接 PowerShell，共用 `installer-common.ps1`；修复 Steam 多库自动查找、缺 payload 假成功和遗漏 40 张 PNG。安装前核对 73 个文件、40 个 ID/有效图标，写入后 SHA-256 回读；可捕获写入失败补偿原字节与不存在状态。卸载按安装 manifest 逐文件处理，保留其他插件/模板/用户文件；检测受管文件修改时 exit 2，其他失败 exit 1，不递归删除 BepInEx。
- **同步与回滚**：新增 `item-manager/server/fileTransactions.ts`，统一目录锁、内部重解析链接拒绝、多文件恢复记录与失败补偿。快照包含 items/config/DLL/图标/同步归属清单的存在位、大小与哈希；恢复前完整校验，不把原先不存在文件留在磁盘。
- **状态与回执**：`GET /api/game/status` 比较完整游戏载荷、配置、PNG/归属、DLL 身份、core/Doorstop 及未完成事务；UI 展示 `diff.runtime`。工作区保存、磁盘写入、启动条件和游戏运行加载分开表达；同步回执固定 `runtimeLoaded:false`，缺加载环境时显式降级。
- **工作区与输入**：修复越界/重复 ID 毒化、未知 kind 静默改回血及两条同 ID 导入丢字段；图标真实解码/CRC/尺寸校验，错误请求不留孤儿 PNG。图标与工作区按同事务提交；出厂恢复清理自定义图。新增单级完整工作区与 PNG 撤销 API/UI，删除、出厂、导入前保存记录。
- **插件与跨端语义**：普通局默认关闭无限连放/沙包；净化无自定义状态时仍清原生禁魔与跳回合；self、auto、手动目标保持一致。默认游戏徽章读取主题色，自定义 PNG 按归属保持像素；62 种机制的实际默认、限制、单位与目标由共享参数说明展示，合法权重不再被表单截断。当前两处发行 DLL 均为 v4.5.0、142,848 bytes。
- **编辑与可访问性**：上传/清图保留未保存草稿；危险动作明确确认与对象数量，取消无写入；两弹层支持 Esc、模态焦点、焦点恢复及 dirty 退出确认；补表单/switch/图标按钮名称，内置数量改动态统计。
- **影响面与证据**：`ItemForge-Pack/`、`pummel_re/ItemForge/`、`item-manager/server/`、共享契约、UI 与回归测试；更新架构/功能/安装文档。验证命令与实际结果记录于 [本轮证据目录](audit/2026-12-08/resume-fix/)，最终全量结果由总报告给出。真实 Unity、联机、工坊地图与跨小游戏生命周期仍为 `UNRESOLVED`；文件/IL 验证不作为游戏实机通过证据。

> 下方保留历史变更描述；涉及“已同步游戏”“联机保证”等运行结论，应以本轮及后续实测证据边界为准。

## 2026-12-08 — Pummel Toybox v4.5.0（武器库专属分流 + 稀有度加权掉率引擎）

- **原生武器库宝箱分流 (`ItemDetails.weaponSpaceItem`)**：
  - 将 8 件最逆天核武级神装（`明抢夺杯奇袭令`、`宝箱高空空降兵`、`绝对零度·时停`、`末日核爆汽油桶`、`天降 3D 炽热陨石`、`全员背包大挪移`、`命运疯人院大事件`、`残血断头台铡刀`）划入地图红色「武器库宝箱 (Weapons Cache)」专属掉落池，不再从小游戏排名奖励或普通道具格歪出。
  - 其余 32 件通过小游戏排名奖励与棋盘普通道具格获取。
- **稀有度加权抽签补丁 (`Patch_ItemList_GetRandomItem`)**：
  - Harmony 拦截 `ItemList.GetRandomItem(BoardPlayer, int[])`，完整保留原生 `ObtainedInventory` 防重复衰减 (`1.0 / 0.1 / 0.03 / 0.01`)，再乘以每件道具的 `dropWeight`（常规 `1.4` / 稀奇 `1.0` / 史诗 `0.65` / 友尽神物 `0.35`，原版道具基准 `1.0`），并复用 `GameManager.rand` 保证联机同步。
- **管理器四点一线闭环**：
  - 契约 `item.ts`、编辑器抽屉 `ItemEditorDrawer.tsx`、卡牌/表格与筛选器 `App.tsx`、同步器 `gameSync.ts`（含 Diff 比对）全链路支持查看和自定义每件道具的掉落池与掉率权重。
  - 修复旧进程驻留 4789 端口导致读取新版 `workspace.json` 触发 `invalid_enum_value` 报错的问题。

## 2026-12-08 — Pummel Toybox v4.4.0（全面去同质化重塑 · 40 件零重复独立机制 + 11 大全新脑洞道具）

- **彻底清理 13 件严重同质化/换皮道具**：
  - 移除重复变鸡（双倍变鸡毒药）、多件撞车减速禁魔（蚂蚁缩小射线、沉重铅球锁脚镣）、重复下轮炸弹（充气定时胖胖球）、原版换皮与平淡直伤/控场（恶作剧仙人掌、自爆飞天火箭、大风车重拳、天罚连锁雷暴、嗜血茄子、爆散钥匙炸弹、全场闭嘴禁魔阵、铁皮解控救命盾、赌狗命运大转盘）。
  - 全部 40 件内嵌道具实现 **40 件 = 40 种独一无二 `kind` 机制（单元测试强制锁定零重复）**。
- **重做升级 1 件招牌道具**：
  - **真·击鼓传花热土豆 (`hot_potato_bomb`)**：改为 2 轮引信自动甩锅机制，持弹者回合结束自动把炸弹传给棋盘上最近的倒霉蛋，引信归零时在持弹者头顶核爆扣 9 血并喷物理钥匙。
- **新增 11 件高趣味性原创机制（全部完整落地 C# 3D 演出 + AI 战术评估 + 贴纸/PNG 图标）**：
  - **同命鸳鸯锁链 (`soul_link`)**：3D 紫色灵魂光柱实时连接两人 2 轮，双向 100% 伤害共享（带防循环护栏）。
  - **乾坤血条互换仪 (`hp_swap`)**：与自选对手直接对调当前生命值（保底 ≥1 血），残血 1 HP 极限换满血。
  - **祸水东引替死偶 (`scapegoat_doll`)**：净化解控 + 3D 稻草替身偶 2 轮，下次受伤自己 0 伤并 100% 转嫁给当前榜一。
  - **棋盘隐形踩雷器 (`board_mine` + `BoardMineManager`)**：在当前棋盘格埋下真实 3D 闪烁红灯地雷（本轮免疫，离开后敌我不分），任何人路过或停下立刻核爆扣 7 血。
  - **赖皮顺风车牵引绳 (`hitchhike_leash`)**：拴住大佬 2 轮，对方每轮走完落地时你自动高空飞到同一格白嫖搭便车并薅走 4 把钥匙。
  - **全员背包大挪移 (`bag_shuffle`)**：全场所有玩家的完整道具库存顺时针整包大交换。
  - **盗版神装复印机 (`item_clone`)**：扫描自选大佬背包免费复印 2 件真实道具归己用（空包则随机印 1 件+补 8 钥匙）。
  - **老千两极鬼骰子 (`extreme_dice`)**：头顶悬浮 3D 魔骰 2 轮，掷骰 50% 只走 1 格 / 50% 爆冲 12 格冲过宝箱。
  - **全图天女散花钥匙雨 (`key_rain`)**：震出全员 35% 钥匙，调用原生 `KeyController.SpawnKeys` 撒满棋盘多格引发全图抢钱大战。
  - **吸血地主收租蛊 (`key_parasite`)**：寄生首富 2 轮，每轮他开始行动时自动抽走 25%（保底 4 把）钥匙飞进你兜里。
  - **命运疯人院大事件 (`chaos_roulette`)**：3D 炫彩转盘 5 选 1 全图名场面（众生平等 / 首尾位置钥匙大颠倒 / 全员热土豆 / 天降盲盒雨 / 全员仙人掌大乱飞）。
- **平滑数据迁移**：`WorkspaceStorage` 升级至 v8，自动保留用户 `config` 与自定义非内置道具，并将内置池刷新为新 40 件库。
- **影响面**：更新 `pummel_re/ItemForge/ItemForge.cs` -> `ItemForge.dll` (v4.4.0, 136,704 bytes)、`GenIcons.cs/.exe`、`item-manager/` 契约/前后端/测试、`ItemForge-Pack/` 与游戏目录同步、`docs/ARCHITECTURE.md`。

## 2026-12-07 — Pummel Toybox v4.3.0（Batch 4 最终收口 · 原生 AI 战术引擎 + 经济/控制/终结技全演出）

- **原生级 AI 智能战术引擎 (`ForgeItem.GetTarget` + `EvaluateAIUse`)**：
  - 完整重写 `Item.GetTarget(BoardPlayer)`，AI 不再盲目乱放自定义道具：够 40 把钥匙才发射火箭冲箱 (`warp_goal`)、有人持杯才抢/砸奖杯 (`trophy_steal`/`trophy`)、残血才开斩杀 (`execute`)、低血/中诅咒才用回血与净化 (`heal`/`shield`/`cleanse`)、落后于全场均值才用均富天平 (`tax_redistribute`)、仅在对手更接近宝箱时换位/流放 (`swap`/`banish_start`/`arc_yeet`)。
  - AI 释放自定义道具时自动传入战术最优目标，并在屏幕弹出官方大横幅播报「机器人名 使用了【道具名】!」。
- **Batch 4 全部剩余经济/控制/终结技补齐原生级演出**：
  - **赌狗命运大转盘 (`gamble_gold`)** 新增 `CoGambleWheel` 3D 黄金转轮悬念旋转 + 官方引信声 + 胜出大横幅暴富 vs 翻车爆炸喷满地物理 3D 钥匙。
  - **均富共产天平 (`tax_redistribute`)** 补齐官方大横幅、双向官方 3D 飞钥匙及全员盈亏头顶飘字。
  - **明抢夺杯 / 砸杯 / 残血斩杀 / 吸血 / 时停 / 禁魔 / 摸包 / 盲盒 / 卖血契约 / 爆散钥匙炸弹 / 仙人掌派对** 全部接入官方大横幅、头顶 3D 飘字、官方枪火/爆炸/电流音效与 3D 飞钥匙。
- **影响面**：更新 `pummel_re/ItemForge/ItemForge.cs` -> `ItemForge.dll` (v4.3.0, 115,712 bytes)、`item-manager/` 同步器/测试/文档并全量同步至游戏目录。

## 2026-12-07 — Pummel Toybox v4.2.0（Batch 3 精修 · 回合诅咒/潜伏陷阱原生交互闭环）

- **直连游戏官方头顶 3D 飘字与居中大横幅 (`GameUIController.SpawnWorldText` / `ShowLargeText`)**：
  - 每次诅咒挂上、回合开始触发（变鸡掉钥匙/热土豆引爆/毒奶反水/气球撑爆）、摇骰步数改写（公鸡/纸片人/蚂蚁/铅球/火箭鞋/陀螺）、以及伤害钩子触发（幽灵闪避/纸片易伤/荆棘反伤/通缉赏金 +3 钥匙）均弹出原生 3D 飘字与官方音效/飞钥匙演出。
  - 新增棋盘右上角紧凑型 **当前棋盘回合状态栏 (`TurnStatusManager.DrawStatusHUD`)**：实时显示每位玩家身上生效的诅咒与剩余轮数（无状态时自动完全隐藏）。
- **10 件回合诅咒与潜伏陷阱逐件打磨 + 原生仙人掌互克**：
  - **毒奶潜伏礼盒 (`cursed_present`)** 新增独立红金蝴蝶结 3D 礼盒模型 (`BuildCursedPresentModel`)，与黑球热土豆 (`BuildBombModel`) 视觉彻底区分；下轮开始伴随官方引信声与官方火球爆炸反水禁魔。
  - **热土豆 (`hot_potato_bomb`) / 定时气球 (`giant_inflate`)**：接入官方引信声、充气膨胀音、大爆炸火球与物理 3D 钥匙掉落。
  - **全场赏金通缉令 (`bounty_mark`)**：任何人打通缉目标都会飞出 3 把官方 3D 旋转赏金钥匙。
  - **变鸡 / 压扁 / 缩小 / 铅球 / 陀螺 / 热土豆 / 气球** 全面接入原版战术仙人掌反制（`TryConsumeCactusShield` 震碎仙人掌并弹出「仙人掌格挡!」）；**救命盾 / 净化** 弹出「圣光净化!」一键清诅咒。
- **影响面**：更新 `pummel_re/ItemForge/ItemForge.cs` -> `ItemForge.dll` (v4.2.0, 107,008 bytes)、`item-manager/` 同步器/测试/文档并已同步至游戏目录。

## 2026-12-07 — Pummel Toybox v4.1.0（Batch 2 精修 · 原生资产库 + 物理击飞/投射物全联动）

- **新增 `NativeAssetVault` 官方 VFX / 音效 / 仙人掌反制资产库**：
  - 直接从游戏内置 `ItemList` 采集官方预制体与音效：`RocketSkewerItem`（`explosionPrefab` / `explosion` / `rocketSound` / `fuseSound`）、`ShotgunItem`（`shotgunFire` / `smokeTrailPrefab`）、`MagnetItem`（`goldFlyingPrefab` 3D 飞钥匙 / `electricStaticClip`）、`NukeBarrelItem`（`wooshClip`）、`WreckingBallItem`（`swingClip` / `wreckingBallTargeter` 地面红圈预警）、`PunchingGlove`（`m_impactEffect` / `m_impact` / `m_woosh` / `m_pressureRelease`）。
  - 接入原生战术仙人掌反制（`TryConsumeCactusShield`）：目标套着原版仙人掌时，先震碎仙人掌并抵消本次击飞/砸击，与原生武器行为一致。
- **Batch 2 六大物理击飞与投射物道具原生级精修**：
  - **天降 3D 炽热陨石 (`meteor_slam`)**：地面官方红圈预警 + 高空呼啸音 + 22m 陨石砸脸 + 官方大爆炸 + 物理掉钥匙 + 仙人掌反制。
  - **大风车布娃娃重拳 (`ragdoll_launch`)**：3D 巨型弹簧拳套飞冲 + 官方拳击呼啸与爆星特效 + 布娃娃击飞 + 仙人掌反制。
  - **彩虹一脚踹飞 (`arc_yeet`)**：官方挥击/命中特效 + 彩虹粒子拖尾 + 越墙安全飞行 + 落地火球 + 触发落地格事件。
  - **失控弹簧跳跳鞋 (`boing_bounce`)**：脚底 3D 金弹簧 + 升调官方弹簧音 + 严格可行走格 3 连跳 + 最终格事件触发。
  - **紫色黑洞吸星 (`black_hole`)**：官方传送门漩涡 + 磁铁电流嗡鸣 + 吸人坍缩大爆炸 + 脚边震出满地物理钥匙。
  - **俄罗斯轮盘左轮 (`russian_roulette`)**：头顶 3D 黄金六发弹巢 + 官方引信声 + 霰弹枪火烟迹 + 爆炸 + 官方 3D 飞钥匙赏金。
  - 同步增强 Batch 1 的火箭、弹射座椅、劫富济贫、磁铁偷钥匙、核弹、狙击等道具的官方音效、爆炸火球与 3D 飞钥匙演出。
- **影响面**：更新 `pummel_re/ItemForge/ItemForge.cs` -> `ItemForge.dll` (v4.1.0, 101,888 bytes)、`item-manager/` 契约/同步器/测试并已同步至游戏目录。

## 2026-12-07 — Pummel Toybox v4.0.0（原生引擎联动基建 + 第一批 6 件原生级精修）

- **原生棋盘导航与格子/创意工坊事件联动引擎 (`BoardNavigationHelper` + `Patch_GameBoardController_EndInteractionSession`)**：
  - 修复 `warp_goal` / `MoveArc` 因固定延时提前恢复 `GetTurnInput` 导致的半空卡墙问题，改用高空越墙助推火箭 (`CoRocketFlyToNode`) + 全程异步忙碌追踪 (`ActiveAsyncEffects`)，确保落地并同步 `diceEffect.startPos`。
  - 所有随机传送/空投/连跳严格过滤 `BoardNodeType.Pathing`、`Graveyard` 与禁用格，并自动兼容 Steam 创意工坊自定义地图格 (`ModBoardSpace`) 与小游戏，无需为每个工坊单独适配。
  - 落地自动触发目标格的原生交互（宝箱开奖杯弹窗 `CurInteractionScript`、买地/商店交互）与落地事件（加血/加钥匙/陷阱/道具/地图事件/创意工坊事件 `StartOnLandEvent`），并通过 `EndInteractionSession` Harmony 拦截避免交互结束后误跳过玩家本轮掷骰。
- **游戏原生货币口径与物理 3D 钥匙掉落对齐 (`KeyController.SpawnKeys`)**：
  - 全链路 UI、沙盒与 42 件道具说明统一将「金币」修正为游戏真实货币 **钥匙**。
  - `HurtRaw` 开启 `DamageInstance.removeKeys = true`（自残类契约除外），所有伤害型/爆钥匙型道具命中目标时都会像原生武器一样在棋盘上震出可捡、可磁铁吸走的物理 3D 钥匙。
- **原生级传送门复用 (`PortalEffect.Spawn`)**：
  - `teleport`（随机任意门）与 `swap`（摘桃子换位器）改用游戏官方 `PortalEffect.Spawn` + `StartRagdoll` 坠落动画与跟拍镜头。
- **影响面**：更新 `pummel_re/ItemForge/ItemForge.cs` -> `ItemForge.dll` (v4.0.0, 89,600 bytes)、`item-manager/src/contracts/`、`item-manager/server/`、`item-manager/src/components/SyncPanel.tsx` 与 `item-manager/tests/api.test.ts`（6/6 测试通过，已同步至游戏目录）。

## 2026-12-07 — Pummel Toybox v3.1.0（真正回合制大富翁按轮状态引擎）

- **彻底移除“按秒计时”伪设计，全面改为按“轮/回合”结算**：
  - `ItemForge.cs` v3.1.0（53,760 bytes）新增 `TurnStatusManager`（以 `GamePlayer.GlobalID` 持久化，跨小游戏场景切换返回棋盘不丢失）与 4 个 Harmony Hook：`BoardPlayer.StartTurn`、`BoardPlayer.Move(ref int steps)`、`BoardPlayer.EndTurn`、`BoardPlayer.ApplyDamage(ref DamageInstance d)`。
  - **变鸡魔咒 / 纸片人 / 蚂蚁缩小 / 沉重铅球 / 火箭双倍鞋 / 疯癫陀螺** 全部按轮次真实改写摇骰移动步数并在受害者自己 `EndTurn` 扣减剩余轮数；**头顶热土豆炸弹 / 毒奶潜伏礼盒 / 充气定时胖胖球** 延后至受害者自己 `StartTurn` 引爆，绝不阻塞本轮最后一人进小游戏；**幽灵隐身斗篷（1轮免疫伤害）/ 反伤荆棘甲（2轮反弹50%伤害）/ 全场赏金通缉令（2轮易伤+打他领3金）** 全部直连 `ApplyDamage` 拦截。

## 2026-12-07 — Pummel Toybox v3.0.0（全面视觉重塑 + 3D 模型与互坑演出引擎）

- **前端彻底重构（告别暗黑 AI 模板 → 桌游玩具盒印刷风）**：
  - 采用暖桌游纸本底色 (`#F5F0E6`)、纯白硬边纸卡 (`2px solid #181512` + `4px 4px 0` 胶印投影)、顶栏工作台导航与 20+ 套手绘双色粗描边贴纸矢量插画（大公鸡、火箭、纸片人、气球、炸弹、陨石、仙人掌、幽灵、黑洞、弹簧等）。
  - 每张道具卡直显真实绑定的「3D 手持模型」与「动画演出规格」。
- **道具库大换血（42 件全员互坑整蛊）**：
  - 围绕「爆笑变身整蛊 / 飞天物理击飞 / 高能炸裂互殴 / 友尽挑拨离间 / 翻盘控制保命 / 奖杯奇物盲盒」重构 42 件趣味道具与 6 套开黑主题套牌。
- **游戏插件升级 `ItemForge v3.0.0`（48,128 bytes）**：
  - 继承游戏原生 15 套真实 3D 手持/展示模型（`modelTemplate: 0~14`，含 `heldPrefab` / `heldBone` / `recievePrefab`）。
  - 新增 3D 程序化实体与协程演出：3D 变鸡扑腾 (`CoChickenCurse`)、弹射 16 米高空随机坠地摔伤 (`CoSkyDrop`)、压扁纸片人/蚂蚁缩小 (`CoScaleCurse`)、充气 2.35 倍爆裂 (`CoGiantExplode`)、陀螺狂转甩钱 (`CoTornadoSpin`)、20 米天降火陨石 (`CoMeteorSlam`)、头顶倒计时炸弹与毒奶假礼盒 (`CoHotPotatoBomb`)、弹簧连蹦 3 格 (`CoBoingBounce`)、紫色黑洞吸星 (`CoBlackHole`)、真实隐身 (`CoGhostCloak`)、俄罗斯轮盘 (`CoRussianRoulette`)、高空抛物线踢飞 (`MoveArc`)、劫富济贫挑拨 (`robin_hood`)。

## 2026-12-07 — ItemForge Studio v2.0.0 首次交付

- **游戏注入引擎升级（`pummel_re/ItemForge/ItemForge.cs` -> `ItemForge.dll` v2.0.0）**：
  - 效果引擎由 12 种扩展至 32 种原生 `BoardPlayer` / `BoardActor` / `GameBoardController` API 能力（含斩杀、嗜血、均富、金币翻倍、血之契约、命运轮盘、群体时停/沉默、仙人掌、夺杯、全场大洗牌、流放起点、宝箱跃迁、黑洞聚怪、随机盲盒、顺手牵羊等）。
  - 支持 `enabled`、`target`、`secondaryAmount`、`color` 字段，修复 v1.1.0 按 `kind` 复用自定义 PNG 图标缓存的缺陷（改为按 `item.id` 独立缓存）。
- **现代化前后端道具管理器（`item-manager/`）**：
  - 内嵌 42 个精心调优的道具与 6 套派对玩法预设方案。
  - Hono + Zod REST API + 原子写入/并发初始化锁 + 游戏目录实时 Diff + 自动快照与一键回滚 + 一键升级 `ItemForge.dll`。
  - React 19 + Tailwind CSS v4 现代化深色工坊前端（网格/表格切换、多维筛选、滑出编辑抽屉、游戏内 Tooltip 实时预览、PNG 图标上传、配置四点一线闭环）。
- **影响面**：新增 `item-manager/` 独立目录与 `docs/`；更新 `pummel_re/ItemForge/ItemForge.cs` 与 `ItemForge.dll`（未自动覆写游戏本体目录，需在管理器中点击同步/部署生效）。
