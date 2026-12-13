# 功能文档 · 揍击派对道具管理器（ItemForge Studio v1.2.1）

> 更新：2026-12-12。`VERIFIED`：当前代码、单点契约（含 `src/contracts/remote.ts` 与 v1.2 可选扩展玩法配置）、42 项自动化测试（`vitest` 42/42）、54/54 贴纸图标覆盖、26/26 Harmony 补丁与 CLR 金库/字符串解密核验、四层加固单文件安装/1 字节篡改拦截/跨语言 `items.ifdat` 互解/安全卸载实测全部通过；真实 Steam 单机/双机联机与创意工坊地图实测仍标记 `UNRESOLVED` 待真机验收。

## 1. 为什么与范围外

- **解决什么问题**：提供零技术门槛且具备四层防逆向/防篡改保护的独立 Windows 桌面工坊（IL 混淆 Edge WebView2 自校验桌面壳 + 前端内存托管混淆 Node 24 SEA + AES-256-GCM `.ifpkg` 载荷 + NSIS 单文件安装器），自动识别 Steam《揍击派对》目录并支持一键完整安装/安全卸载 Mod、Gitee 双层热更新（Tier 1 免重装热更 `.ifpkg` Mod 载荷 / Tier 2 覆盖升级客户端）、QQ 群 `903635610` 暗号 SHA-256 引导、默认全开 48 件内置道具（14 件武器库专属 + 34 件常规/小游戏池）、70 种机制底座、1~3 段复合连招、7 套一键预设、64 槽位实时警戒、自定义 PNG 管理，以及 v1.2 可选扩展玩法开关（**大富翁买地收租模式** / **流动黑市道具商店**，默认关闭，房主开关全员同步）。
- **发行资产**：`pummel_re/ItemForge/ItemForge.dll`（内嵌加密 48 件道具与 48 张默认图标金库 + IL 混淆）与 `ItemForge-Pack/payload/ItemForge/ItemForge.dll` 通过发版前哈希与加固双门禁强一致，统一打包产出 `release/{ItemForgeStudio_1.2.1_x64-setup.exe, ItemForge-Payload_1.2.1.ifpkg, latest.json, SHA256SUMS.txt}`；安装目录仅含 6 个二进制文件 + `uninstall.exe`，零 `dist/`、零明文 `items.json`、零 48 张裸默认 PNG。
- **范围外**：不修改 Steam 工坊发布流程；不探测/窃取用户本地 QQ 凭证；管理器磁盘文件回执不代表 Unity 进程内已动态热加载（修改后须重启游戏生效）。

## 2. 主流程表

| 场景 | 正常流与真实副作用 | 非法参数 / 无权限 / 故障表现 |
|---|---|---|
| 冷启动与加载 | schema 10 工作区读取或平滑迁移；48 件内置与自创项回显 | 同进程写队列和目录文件锁协调；锁冲突 `409`；文件权限等内部错误 `500`，错误可见 |
| 编辑参数与复合连招 | 单点 Schema 校验后写工作区；展示 70 种 C# 实际默认/限制；支持追加最多 2 条复合子效果与独立目标/概率 | 主副值须 0–999 整数，权重须 0.05–5，概率须 1–100；单件含 >1 个异步位移演出拒绝 `400` |
| 上传/恢复图标 | 先验证道具存在；PNG 魔数、CRC/完整解码、2 MB、边长 1–2048、总像素最多 4,194,304；图标与工作区标志同事务提交 | 未知道具 `404` 且不留孤儿文件；坏图 `400`；写失败恢复原图；同 ID 回执不覆盖未保存草稿 |
| 导入/导出 | 导入完整预检后一次提交；同 ID 显式游戏字段更新，未提供字段保留；导出为游戏载荷 JSON | 越界/重复 ID、未知 kind/target、非法字段 `400`，工作区不部分改写；导出不包含管理器分类/标签和 PNG |
| 删除/出厂与撤销 | 危险操作确认，前置保存完整工作区及图标；`POST /api/workspace/undo` 恢复单级快照并消耗记录 | 取消确认无请求；内置道具不可删除；无撤销记录 `400`；游戏目录快照不能代替工作区撤销 |
| 配置保存 | `author`/`communityText`/`creditSuffix`/`banner`/`gamePath`/`autoBackup`/`sandboxEnabled`/`landlordModeEnabled`/`roamingShopEnabled` 保存工作区并刷新；公告/后缀可清空；v1.2 扩展玩法默认关闭 | author 空值 `400`；工作区保存不立即改游戏配置；同步和重启后插件主流程读取 |
| 状态诊断 | 比较 items 字段、config、PNG 哈希/归属、DLL 哈希、exe/core/Doorstop 与未完成事务 | 逐项显示 `diff.runtime` 和 `degradedReason`；无环境或文件差异时才显示磁盘一致，始终无运行加载承诺 |
| 同步 | 对有效游戏根加锁；计划 items/config、启用图标和归属增改删；开启 autoBackup 时先做清单快照；事务写入并逐文件回读 | 缺 loader 可写数据但 `readyForGameLaunch:false`、`runtimeLoaded:false`；中途写失败补偿所有已触文件，包括原先不存在状态；补偿失败保留恢复记录并报错 |
| DLL 部署 | 验证 loader、内置 DLL；备份旧 DLL，写入和哈希回读 | 缺 core/Doorstop、路径非法拒绝；不把复制 DLL 视为 Unity 已加载 |
| 游戏快照回滚 | 校验 ID/清单/备份内容，再同事务恢复 items/config/DLL/图标/归属；尊重文件存在位 | 非法 ID `400`、缺失快照 `404`；损坏内容拒绝且不部分恢复；旧格式快照只恢复原来实际保存的文件 |
| 超时/中断 | 前端 `busy` 与同步 ref 防重入；请求失败保留可读错误 | 当前浏览器 HTTP 没有单独应用层超时，持续等待时不显示成功；进程中断留下锁/恢复记录时检查真实进程与记录，不能盲删继续 |

## 3. 契约与权限

- 单点源为 `item-manager/src/contracts/{item,config,sync,catalog,effectParameters,remote}.ts`。`sync.ts` 规定 `diff.runtime`、`synchronizationReady`、`readyForGameLaunch`、`runtimeLoaded:false` 和 `WorkspaceUndoStatus`；`remote.ts` 统一远端清单与社区暗号状态；`effectParameters.ts` 说明引擎实际语义，不裁剪持久化输入。
- 默认开发 API 监听 `127.0.0.1:4788`，桌面壳优先 `127.0.0.1:39393` 并在端口冲突时自动切随机空闲端口，带父进程看门狗；支持 `PORT`、`ITEMFORGE_DATA_DIR`、`ITEMFORGE_DIST_DIR`、`ITEMFORGE_PAYLOAD_DIR`、`ITEMFORGE_DLL_PATH`、`portable.flag`。
- `fileTransactions.ts` 限定受管根及内部路径、拒绝重解析链接，并自动回收已退出进程遗留的陈旧锁文件；`gameSync.ts` 对 `.itemforge-manifest.json` 全部路径与 `restorePath` 强制白名单归属校验；`remoteUpdate.ts` 使用逐跳手动重定向守卫拦截非 HTTPS / 内网 SSRF，并通过 `rundll32 url.dll,FileProtocolHandler` 安全打开外链与 `steam://rungameid/880940`。
- 图标清单 `.itemforge-sync-manifest.json` 的 `icons/customIcons` 区分受管默认与自定义图片；仅清理受管旧图，保留无归属文件。默认图在插件端按 `color` 换色，自定义图像素保持；无清单旧图保持原样。
- 单级 `undo.json` 在删除、出厂、导入前产生；撤销完整恢复此前工作区与 PNG，包含其配置与同步时间，不执行游戏目录回滚。后续破坏性操作会替换这份记录，普通修改也可能被撤销一起覆盖，执行前显示确认。

## 4. 实现落点

- 插件：`pummel_re/ItemForge/{ItemForge.cs,ItemForge.Vault.cs,ItemForge.NetExtensions.cs,ItemForge.BoardModes.cs,ItemForge.Models.cs,ForgeObfuscator.cs}` → `ItemForge.dll`（v1.2.1，26 个 Harmony 补丁、70 种效果底座、加密资产金库 `if_vault.bin` + 字符串表 `if_s.bin` + 符号混淆、实例 PRNG 确定性联机协程、`ForgeNetSync`、`ForgeCompanionSave`、大富翁买地收租 + 流动黑市商店、全 48 件专属 Low-Poly 3D 模型库与 `.obj` 外挂加载器、默认关闭单机 F8 沙盒与 `Ctrl+Shift+F9` 无作弊脱困）→ `ItemForge-Pack/payload/ItemForge/ItemForge.dll`。
- 后端：`server/index.ts`（启动自动解密缓存 `resources/payload.ifpkg` 并 `await restorePersistedModOverride`）、`server/app.ts`（支持内存 `embeddedDist` 托管）、`server/cryptoVault.ts`（`IFPK1` AES-256-GCM 与 `IFDT1` 加密编解码）、`storage.ts`、`gameSync.ts`（加固模式写 `items.ifdat` 且零裸默认图）、`remoteUpdate.ts`、`steamDetect.ts`、`runtimePaths.ts`、`fileTransactions.ts`。
- 前端：`src/App.tsx` 与 `src/components/{ItemEditorDrawer,ImportExportModal,PresetsPanel,SyncPanel,SettingsPanel,ItemIconBadge,WelcomeGuideModal}.tsx`；发行态前端 JS 经 `javascript-obfuscator` 加固并内嵌于 `ItemForgeServer.exe` 内存；`SettingsPanel` 锁定作者与 QQ 群字段只读。
- 安装与桌面壳：`desktop-shell/{ItemForgeStudio.cs,installer.nsi}`（IL 混淆 + 启动前强校验 `ItemForgeServer.exe` 与 `resources/payload.ifpkg` SHA-256 + NSIS 覆盖升级自动清理旧版明文 `dist/` 与 `payload/`、白名单精准卸载）+ `ItemForge-Pack/{install,uninstall}.{bat,ps1}`。
- 启动：在 `F:\Project\Party\item-manager` 执行 `pnpm build` 后 `pnpm start`；API 默认 `http://127.0.0.1:4788`。`start-manager.bat` 调用相同构建/启动入口，其控制台标题仍保留历史 v2.0.0，不能用标题判断插件版本。
- 验证：`pnpm typecheck`、`pnpm test`、`pnpm build`；隔离安装回归和插件编译/IL 证据在 [resume-fix](../audit/2026-12-08/resume-fix/)。最终 HTTP、浏览器、完整测试和未解项由该目录总报告记录；不在本功能文档复制易失的测试数量。

## 5. 前端状态与五态表

| 状态 | 表现与落点 |
|---|---|
| 加载态 | 道具库与同步页骨架；写操作 `busy` 禁重复提交，单事件循环另有 ref 闸门；在回执前不报成功 |
| 空态 | 无搜索匹配可清筛选/新建；无快照说明自动备份开关；无撤销记录时按钮禁用 |
| 错误态 | 加载横幅/重试、表单局部错误与全局 Toast；400/404/409/500 对应具体失败，不把拒绝当成功；PNG 读取失败可见 |
| 无权限/越界 | 内置不可删；危险确认取消无副作用；无有效 exe 禁同步；受管路径越界/重解析链接拒绝；没有账户权限系统 |
| 降级态 | 缺 loader、DLL、配置、图标、归属或未完成事务逐条提示；`inSync` 不用 items 数量代替全文件检查；磁盘就绪后提示重启且无运行回执 |
