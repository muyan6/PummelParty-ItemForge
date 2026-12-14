# 开发者与修 Bug 排障指南（Development & Debugging Guide）

本指南面向希望**排查/修复游戏内 Bug、优化联机体验、或扩展新道具机制**的社区贡献者。常规二次开发与修 Bug **无需反编译游戏**，按本文步骤 5 分钟即可跑通本地调试闭环。

---

## 一、5 分钟跑通「改代码 → 无混淆编译 → 进游戏测 Bug」闭环

### 1. 一键拉取第三方构建依赖
仓库本身不含第三方二进制。首次克隆后，在仓库根目录执行：

```powershell
powershell -ExecutionPolicy Bypass -File scripts/setup-deps.ps1
```

该脚本会自动从官方源拉取并校验：
- **BepInEx `5.4.23.3` (win_x64)**（21 个核心文件 + `Mono.Cecil.dll`）
- **Microsoft.Web.WebView2 `1.0.2903.40`**（仅打包独立桌面端时需要；如果只修 Mod，可加 `-SkipWebView2`）

### 2. 编译无混淆调试版 `ItemForge.dll` 并直接部署到游戏
> **重要**：默认发布构建会执行 `ForgeObfuscator` 混淆，导致报错堆栈变成 `_0xXXXX`。**修 Bug 时务必加 `-NoObfuscate`**！

```powershell
# 自动识别 Steam 游戏目录，生成带明文符号与 .pdb 的调试版 DLL 并覆盖进游戏插件目录
powershell -ExecutionPolicy Bypass -File pummel_re/ItemForge/Build-ItemForge.ps1 -NoObfuscate -Deploy
```

如果游戏装在非标准路径，可显式传参或设环境变量：
```powershell
powershell -ExecutionPolicy Bypass -File pummel_re/ItemForge/Build-ItemForge.ps1 `
  -GameDir "D:\Games\Pummel Party" -NoObfuscate -Deploy
```

- 调试产物输出为 `pummel_re/ItemForge/ItemForge.debug.dll`（与 `.pdb`），**不会污染**正式发布态的 `ItemForge-Pack/payload/ItemForge/ItemForge.dll`。
- 正式发布构建（启用四层混淆 + 门禁校验 + 同步到 payload）仍使用无参命令：
  ```powershell
  powershell -ExecutionPolicy Bypass -File pummel_re/ItemForge/Build-ItemForge.ps1
  ```

### 3. 开启游戏单机 F8 沙盒与查看日志
1. 在游戏目录 `BepInEx\plugins\ItemForge\config.json` 中将 `"sandboxEnabled": true`（或在工坊设置页开启）。
2. 启动游戏进入**单人房主棋盘局**，按 **`F8`** 打开沙盒面板，可直接给自己发任意道具、调血量/钥匙/回合进行复现。
3. 查看完整报错堆栈与 Mod 日志：
   - **BepInEx 实时日志**：`<Pummel Party>\BepInEx\LogOutput.log`（建议在 `BepInEx\config\BepInEx.cfg` 中将 `[Logging.Console] Enabled = true` 以实时开控制台窗口观察）
   - **Unity 引擎日志**：`%USERPROFILE%\AppData\LocalLow\Rebuilt Games\Pummel Party\Player.log`
4. 游戏内遇到状态机软锁时按 **`Ctrl+Shift+F9`** 触发安全脱困，同时日志会记录脱困前的 `BoardPlayerState` 现场。

---

## 二、C# 插件代码地图（`pummel_re/ItemForge/`）

| 文件 | 职责 |
|---|---|
| `ItemForge.cs` | 核心引擎：配置/模型、联机同步、导航/相机、26 个 Harmony 补丁、70 种道具效果执行 |
| `ItemForge.BoardModes.cs` | v1.2 可选扩展玩法：大富翁买地收租 (`landlordModeEnabled`) 与流动黑市商店 (`roamingShopEnabled`) |
| `ItemForge.Models.cs` | 30+ 套程序化 Low-Poly 3D 模型库与 `.obj` 外挂加载器 (`models/<id>.obj`) |
| `ItemForge.NetExtensions.cs` | 共享 3D 材质池 `ForgeMaterialPool`、房主自动分片同步配置、联机拓展包 |
| `ItemForge.Vault.cs` | 内置加密资产金库 `if_vault.bin` 与字符串解密运行时（开发调试时可被磁盘明文 `items.json` 与 `icons/` 优先覆盖） |
| `ItemForge.Diagnostics.cs` | 飞行黑匣子诊断日志（`diagnostics.log`，记录最近 400 条玩法轨迹并在 `Ctrl+Shift+F9` / `Ctrl+Shift+F10` 时转储完整现场快照） |
| `ForgeObfuscator.cs` | 构建期 Mono.Cecil 工具（打包 `if_vault.bin` 及发布态 IL 混淆） |
| `GenIcons.cs` | 48 张内置 128×128 道具贴纸 PNG 生成器 |

### `ItemForge.cs` 核心模块行号索引

| 行号范围（约） | 类 / 入口 | 排障关注点 |
|---|---|---|
| `19–67` | `ForgeConfig` / `ForgeDef` / `ForgePaths` | 插件配置字段、道具 JSON DTO 与路径解析 |
| `68–123` | `ForgeRand` | **确定性联机 PRNG**（所有联机随机逻辑必须走这里） |
| `124–671` | `ForgeNetSync` | 基于 `RPCRelayEventWithData` (`0xF09E`) 的房主权威执行、握手与同步协议 |
| `672–1092` | `BoardCameraDirector` / `NativeAssetVault` | 施法镜头跟随、原生音效/特效缓存与 4 通道限流 |
| `1093–1725` | `BoardNavigationHelper` | 倒车行走、火箭飞行、空降、落格/过格事件触发 (`CoTriggerTileArrival`) |
| `1726–2268` | `ForgeAimSession` | 键鼠/手柄瞄准、选目标、超时强制收口 |
| `2269–2837` | `ItemForgePlugin` | BepInEx 入口、F8 沙盒、`Ctrl+Shift+F9` 脱困 (`TrySafeUnstuck`)、伴生存档 |
| `2838–3455` | `BoardMineManager` / `TrojanItemManager` | 地雷、收费站、木马假神装（含 2v2 共享背包归并） |
| `3456–3725` | `ExactDiceSession` / `MinigameWagerManager` | 精准遥控骰 UI 与小游戏赌约结算 |
| `3726–4796` | `TurnStatusManager` | 回合 Buff/Debuff 状态机、右上角 HUD、免伤/反弹/替死偶判定 |
| `4797–5823` | **26 个 `[HarmonyPatch]`** | 拦截原版游戏生命周期的全部补丁（见下表） |
| `5824–6787` | `Forge` / `ItemIcons` / `ChaosVisuals` | 动态道具注入、图标加载与粒子/3D 视觉特效 |
| `6788–末尾` | `ForgeItem` & `ExecuteCore` (`L7382`) | 道具使用主入口、连招调度、AI 决策与全部 70 种效果实现 |

### 26 个 Harmony 补丁速查表

- **道具池与掉落（7 个）**：`ItemList.Setup` (`4797`)、`ItemList.GetRandomItem` (`4826`)、`ItemList.GetItemWithID` (`4905`)、`MinigameResults.CalculateItemsForPlayers` (`4937`)、`MinigameResults.GiveTeamsNthItemDrop` (`4980`)、`ItemDetails.GetIsActive` (`5032`)、`GameBoardController.SpawnNewWeaponGoal` (`5247`)
- **背包与施法入口（3 个）**：`InventoryUI.OnSelect` (`5059`)、`GameBoardController.ClickedItem` (`5100`)、`Item.Use` (`5701`)
- **棋盘回合、存档与生命周期（8 个）**：`GameBoardController.EndInteractionSession` (`5277`)、`GameBoardController.EndTurn` (`5301`)、`ShowMinigameResults` (`5345`)、`EnableBoard` (`5356`)、`Save(bool)` (`5604`)、`Load` (`5615`)、`FinishGame` (`5626`)、`OnDestroy` (`5641`)
- **联机通信（1 个）**：`GameBoardController.RPCRelayEventWithData` (`5656`)
- **玩家移动、伤害与状态机（7 个）**：`BoardPlayer.Update` (`5666`)、`RevivePlayer` (`5678`)、`StartTurn` (`5729`)、`Move` (`5739`)、`EndTurn` (`5774`)、`ApplyDamage` (`5784`)、`KillPlayer` (`5794`)

---

## 三、修改代码时的 6 条工程红线（必读）

修 Bug 时请务必遵守以下不变量，否则极易引发联机分叉或整局卡死：

1. **严禁直接调用 `GameManager.rand` / `UnityEngine.Random` 做游戏性随机**：必须走 `ForgeRand`（或在协程中显式传递独立 PRNG），否则房主和客机随机结果必然分叉。`Build-ItemForge.ps1` 的 `[StaticGate]` 会自动拦截部分违规调用。
2. **权威修改状态必须加 `ZP.Net.NetSystem.IsServer` 守卫**：凡涉及 `SpawnKeys`、`SetGoldCount`、`SetTrophyCount`、`SetInventory`、`GiveItem` 等会触发网络同步的原生方法，只允许房主执行，避免客机刷出双倍幽灵钥匙或重复扣道具。
3. **倒车/飞行经过中间格时必须传 `isPassThrough: true`**：经过创意工坊双事件格时只允许触发路过交互，禁止提前触发落格 `OnEnter`。
4. **切勿在无 `EquippedItem` 时强切 `BoardPlayerState.ItemUsing`**：会导致施法自杀或击杀对手时 `ActionKillPlayer` 报空指针死锁。
5. **动态 3D 材质必须走 `ForgeMaterialPool` 或挂 `AutoDestroyMaterial`**：防止长局游戏显存/材质泄漏。
6. **所有新机制/参数变更必须同步更新前后端单点契约**（见下一节）。

---

## 四、新增或修改一种道具效果的改点清单

1. **游戏端执行逻辑**：`pummel_re/ItemForge/ItemForge.cs` → `ForgeItem.ExecuteCore`（以及对应的 AI 评分/连招/目标逻辑）
2. **共享效果契约**：
   - `item-manager/src/contracts/item.ts`（效果 ID、分类与校验 Schema）
   - `item-manager/src/contracts/effectParameters.ts`（有效参数范围、默认值、单位与说明）
   - `item-manager/src/contracts/catalog.ts`（预设与中文展示名）
3. **图标与默认库**：`item-manager/src/components/ItemIconBadge.tsx`、`pummel_re/ItemForge/items.json`（同步至 `ItemForge-Pack/payload/ItemForge/items.json`）
4. **单元测试**：运行 `cd item-manager && pnpm run typecheck && pnpm test` 确保 42+ 项测试全绿。

---

## 五、当前已知高优先级实机排查方向（Welcome PRs）

以下场景因自动化测试无法替代完整 Unity 联机环境，仍标记为 `UNRESOLVED` 待持续实机打磨，非常欢迎社区优先提交复现日志与修复 PR：

- **多人联机（Host + Guest）边缘同步**：高延迟下连招施法、`exact_dice` 选步、地雷/收费站同格触发、大富翁买地弹窗超时与房主断线/退房还原。
- **2v2 团队模式边缘情况**：共享背包、木马假神装、群体税/交换类道具对队友与敌方的判定。
- **Steam 创意工坊自定义地图兼容**：单向边、循环回路、自定义脚本事件格与收割者格在倒车/击飞/空降时的边界交互。
- **长局与多分辨率 UI 表现**：超宽屏/低分辨率下右上角状态 HUD、大富翁/黑市交互卡片与原生 UI 的防重叠。
- **游戏本体更新后的补丁核验**：如《揍击派对》未来更新导致启动日志报 `HarmonyException`，可用 ILSpy/dnSpy 打开新版 `Assembly-CSharp.dll` 对照上方 26 个补丁签名逐一修复。
