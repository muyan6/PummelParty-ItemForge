# Contributing to PummelParty-ItemForge

欢迎提交 Bug 报告、联机同步修复、UI 优化与新道具创意！

## 快速上手

1. 阅读 [开发者与修 Bug 排障指南](docs/DEVELOPMENT.md)。
2. 克隆仓库并安装依赖：
   ```powershell
   # 1) 拉取 C# Mod 所需的 BepInEx 5.4.23.3 与 WebView2 依赖
   powershell -ExecutionPolicy Bypass -File scripts/setup-deps.ps1

   # 2) 安装 item-manager 依赖并运行测试
   cd item-manager
   pnpm install
   pnpm run typecheck
   pnpm test
   ```
3. 调试 Mod 时请使用无混淆构建，以便在 `BepInEx\LogOutput.log` 查看完整堆栈：
   ```powershell
   powershell -ExecutionPolicy Bypass -File pummel_re/ItemForge/Build-ItemForge.ps1 -NoObfuscate -Deploy
   ```

## 提交 PR 前自检

- [ ] 如改动 `item-manager/`：`pnpm run typecheck`、`pnpm test`、`pnpm run build` 全部通过。
- [ ] 如改动 `pummel_re/ItemForge/`：至少通过 `Build-ItemForge.ps1 -NoObfuscate` 编译及 `[StaticGate]` 联机红线检查；如改动涉及游戏内行为，请在 PR 中写明单机或联机实测结果。
- [ ] 未提交任何游戏本体程序集（`Assembly-CSharp.dll`）、第三方二进制（`BepInEx`、`WebView2`）或本地编译产物（`.dll` / `.exe` / `.pdb`）。
- [ ] 修改契约或新增效果机制时，同步更新 `item-manager/src/contracts/` 与相关文档。

## 报 Bug 时请尽量附带

- 游戏模式（单人 / 多人联机房主 / 多人联机客机 / 2v2 团队）
- 地图类型（原版地图名 / 创意工坊地图名）
- 触发道具或操作步骤
- `BepInEx\LogOutput.log` 或 `Player.log` 中的报错堆栈片段
