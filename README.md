# Pummel Party — ItemForge Studio (`v1.3.1`)

> 专为《揍击派对》（Pummel Party）打造的开源自定义道具工坊、游戏内 BepInEx/Harmony 插件引擎与桌面管理工具。

[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](LICENSE)
[![CI](https://github.com/muyan6/PummelParty-ItemForge/actions/workflows/ci.yml/badge.svg)](https://github.com/muyan6/PummelParty-ItemForge/actions/workflows/ci.yml)

## 功能亮点

- **48 件内置创意道具 + 70 种可组合效果机制**：涵盖常规道具、武器库专属神器与小游戏奖励池，支持 1~3 段复合连招编排、自定义图标（54/54 矢量贴纸 + 自定义 PNG）与全参数可视化编辑。
- **全 48 件专属 Low-Poly 3D 模型 & `.obj` 外挂加载器**：`ItemForge.Models.cs` 内置 30+ 套程序化 Low-Poly 3D 道具模型，同时支持将 Blender 导出的低模放入 `BepInEx/plugins/ItemForge/models/<道具ID>.obj` 直接替换。
- **可选扩展棋盘玩法（默认关闭，工坊设置一键开关）**：
  - **大富翁买地收租模式**（`landlordModeEnabled`）：购地升级 Lv1~Lv3、收租/强购与 3D 棋盘归属光环。
  - **流动黑市道具商店**（`roamingShopEnabled`）：定期在棋盘刷出 3D 黑市摊位，使用钥匙抢购池内道具。
- **联机同步与防卡死护栏**：
  - 基于原生 `RPCRelayEventWithData` 实现房主权威执行、请求幂等去重、版本/清单哈希握手与内存态配置自动下发。
  - 随官方回合自动保存伴生存档（地雷、收费站、木马、状态效果、扩展模式状态），支持 `Ctrl+Shift+F9` 无作弊安全脱困。
- **可视化桌面道具工坊（`item-manager`）**：
  - React 19 + TypeScript + Tailwind CSS + Hono + Zod 本地前后端，支持 7 套玩法预设、JSON 导入/导出、单级撤销、快照备份/回滚、Steam 路径自动识别、一键安装/卸载 Mod 与 Windows 原生 WebView2 单文件打包（`pnpm run pack:exe`）。

## 仓库结构

```text
.
├── pummel_re/ItemForge/      # 游戏内 C# BepInEx/Harmony 插件源码与一键编译脚本
│   ├── ItemForge.cs          # 核心引擎、70 种道具机制与 33 个 Harmony 补丁
│   ├── ItemForge.Core.cs     # 零 Unity 依赖纯逻辑核心（回合状态机 / 23 状态目录 / 7 层防御管线 / 决策磁带）
│   ├── ItemForge.Authority.cs # 房主权威预解析计划（HostExecPlanPacket）与统一防御适配层
│   ├── ItemForge.Core.Tests.cs # 110 项纯逻辑无头单测套件（纳入每次构建门禁）
│   ├── ItemForge.BoardModes.cs # 大富翁买地收租 & 流动黑市扩展玩法（房主权威发牌）
│   ├── ItemForge.Models.cs   # 程序化 Low-Poly 3D 模型库与 .obj 加载器
│   ├── ItemForge.NetExtensions.cs # 联机扩展协议与分片同步
│   ├── ItemForge.Vault.cs    # 内置资产金库与字符串加密运行时
│   ├── ForgeObfuscator.cs    # 构建期 Mono.Cecil 资产打包与加固工具
│   ├── GenIcons.cs           # 48 张默认道具图标生成器
│   ├── Build-ItemForge.ps1   # C# 插件构建与静态/无头单测/加固/IL契约校验门禁
│   ├── Verify-ItemForgeContracts.ps1 # 33 个 Harmony 补丁、19 项枚举常量与原生 IL 契约验证门禁
│   ├── items.json            # 48 件内置道具默认定义
│   └── config.json           # 插件默认配置
├── item-manager/             # 可视化道具工坊（Web + Windows WebView2 桌面端）
│   ├── src/                  # React 19 + Tailwind CSS 前端与单点共享契约
│   ├── server/               # Hono 本地后端（工作区、同步、加密容器、热更新）
│   ├── desktop-shell/        # Windows 原生 Edge WebView2 外壳与 NSIS 安装脚本
│   ├── scripts/              # Node SEA + NSIS 一键发行构建脚本
│   └── tests/                # Vitest 自动化测试（API、效果参数、安全容器）
├── ItemForge-Pack/           # 离线安装/卸载 PowerShell 脚本与默认道具图标
└── docs/                     # 架构地图、功能文档、更新日志与桌面发行计划
```

> **说明**：本仓库为**纯源码仓库**，不包含游戏本体程序集（`Assembly-CSharp.dll`）、第三方运行时二进制（BepInEx 5.x、Mono.Cecil、WebView2 SDK）或已编译发行包。

## 快速开始（开发环境）

### 1. 启动道具工坊 Web/本地服务

前置要求：Node.js 22+、`pnpm`

```powershell
cd item-manager
pnpm install
pnpm run dev
```

运行类型检查与单元测试：

```powershell
cd item-manager
pnpm run typecheck
pnpm test
```

### 2. 从源码编译游戏内 Mod (`ItemForge.dll`)

前置要求：Windows + .NET Framework 4.x (`csc.exe`)、已安装正版《揍击派对》。

1. 一键拉取精确版本的第三方编译依赖（BepInEx `5.4.23.3` x64 + Mono.Cecil + WebView2 `1.0.2903.40`）：

```powershell
powershell -ExecutionPolicy Bypass -File scripts/setup-deps.ps1
```

2. **修 Bug / 日常调试构建（推荐，无混淆、带明文报错堆栈并自动部署到游戏目录）**：

```powershell
powershell -ExecutionPolicy Bypass -File pummel_re/ItemForge/Build-ItemForge.ps1 -NoObfuscate -Deploy
```

3. **正式加固构建**（启用 IL 符号与字符串加密并同步到打包载荷）：

```powershell
powershell -ExecutionPolicy Bypass -File pummel_re/ItemForge/Build-ItemForge.ps1
```

> 详细的代码模块索引、Harmony 补丁速查表、F8 沙盒调试与联机红线见 **[开发者与修 Bug 排障指南](docs/DEVELOPMENT.md)**。

### 3. 构建 Windows 独立安装包（可选）

额外前置要求：Node.js 24+（支持 SEA）、NSIS (`makensis`)，并已运行上方 `scripts/setup-deps.ps1`（会自动下载 WebView2 DLL 到 `item-manager/desktop-shell/webview2/`）。

```powershell
cd item-manager
pnpm run pack:exe
```

## 文档索引

- [开发者与修 Bug 排障指南](docs/DEVELOPMENT.md)
- [贡献指南](CONTRIBUTING.md)
- [架构地图](docs/ARCHITECTURE.md)
- [道具工坊功能文档](docs/features/item-manager.md)
- [变更日志](docs/CHANGELOG.md)
- [桌面发行计划](docs/plans/desktop-release-plan.md)

## 开源协议

本项目基于 **[GNU General Public License v3.0 (GPL-3.0)](LICENSE)** 开源。任何基于本项目的修改与再分发须遵守 GPL-3.0 协议并同样公开源码。

> 本项目为社区非官方 Mod，与《揍击派对》（Pummel Party）官方开发商 Rebuilt Games 无关联。
