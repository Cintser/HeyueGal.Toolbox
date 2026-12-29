# migration-roadmap.md — 分阶段迁移计划（v2.0，v1.1 第一轮审查后修订）

> 修订：2026-12-30 02:18 ｜ 线程 C ｜ 依据：第一轮审查意见（**阶段 2 拆为 2A/2B**）+ `architecture-proposal.md` v1.1 + 实验实测 + 顾问 01:49 裁决
> 约束：.NET 8 / WPF / WebView2 不动；不重写解包解密核心；不引过度复杂框架；第一阶段只做官方第一方模块；不加载任意第三方 DLL；不破坏 v1.0 配置与数据；**未经授权不 commit/push/发布**。

## 阶段总览

| 阶段 | 目标 | 性质 | 状态 | 进入下一阶段的硬条件 |
|---|---|---|---|---|
| 阶段 0 | 现有项目调查 | 只读 | 完成：`architecture-current.md` | 确认 |
| 阶段 1 | 架构方案五件套 + 两项 WebView2 实验 | 文档+实验代码 | **文档 v1.1 修订完成**；**实验已完成**（`experiment-webview2.md`） | 五份文档经复审 + 实验落点（§3 判定矩阵）被接受 + §12 待确认项答复 |
| **阶段 2A** | **基础整理**（测试基线 + Core 边界；**不引入模块功能**） | 小改、行为不变 | 待批 | 2A 验收全过（见下） |
| **阶段 2B** | **模块接缝预留**（IPC 兼容层 + 模块接口 + 前端导航钩子） | 追加钩子/空实现，默认零可见变化 | 待批 | 2B 验收全过；v1 回归 + v2 新信封断言通过 |
| 阶段 3 | 模块管理系统（测试模块 + PoC 定进程模型） | 新代码 | — | 六类演练 + 指南 §9.2 五条 + PoC 数据 + 实机清单 |
| 阶段 4 | 游戏中心 | 独立立项 | — | 模块回归 + 实机验收 |
| 阶段 5 | 汉化中心 | 独立立项 | — | 同上 |
| 阶段 6 | 第三方插件生态 | 仅评估（非 v2.0 强制交付） | — | 另行立项 |

## 阶段 1（当前）——方案 + 实验（已产出）

- 交付文档（`docs/architecture/`）：`architecture-current.md`、`architecture-proposal.md`、`module-api.md`、`module-lifecycle.md`、`migration-roadmap.md`、`risk-assessment.md`（v1.1，按第一轮审查意见修订）。
- 实验（A16，已完成，允许实验代码 `.workbuddy/tmp/exp/`）：
  - 实验 1 → **隔不住**：同源 iframe 可读写父页 DOM / 调父页函数 / 拿到 `chrome.webview`；`sandbox="allow-scripts"` 时 DOM 被拦但 `chrome.webview` 仍可读、postMessage 调用不抛错（宿主收不到，实测 count=0）。
  - 实验 2 → **可映射**：`WebRoot`=`C:\Users\Administrator\AppData\Roaming\HeyueGal\wwwroot`；新增第二虚拟主机（`app-modules.local`）→ modules 目录可加载 `modules/<id>/web/...`（200）。
  - 落点：**默认候选 B（独立 WebView2 控件）**；候选 A（iframe）默认否决；sandbox iframe 变体需实验 1b（宿主 `Source` 校验）通过才可重评。
  - 报告：`docs/architecture/experiment-webview2.md`。
- **未决（不阻塞 2A，但阻塞 2B 的 IPC 部分以外事项）**：签名私钥保管/轮换（待确认）；实验 1b（阶段 3 前置）；数据目录确认（默认维持 `%APPDATA%`）。

---

## 阶段 2A — 基础整理（**不引入任何模块功能**）

**目标**：建测试基线；把 Core 边界讲清楚并做最小抽取。**不改用户可见行为、不加任何新 action/字段/页面。**

| 项 | 内容 | 文件 |
|---|---|---|
| 测试基线固化 | 逐条记录：`--cli` 题库 `SUMMARY ok=8 fail=3 total=11`；`node --check wwwroot/app.js`；B 的 dump-dom 断言清单（哪些脚本/断言以何为准）；`dotnet build -c Debug` 0 错误；WebView2 实机清单基线 | `docs/architecture/` 或 `release/RC-同步验证记录.md` 追加基线章节（不改代码） |
| Core 服务清单 | 把 `Services/*` 里属 Core 的（AppSettings/AppPaths/AppInfo/MetaStore/SettingsStore、Logger、AppAssets、文件哈希/属性、下载与校验、CliRunner）定名并注释文档化 | 文档 + 注释（不改逻辑） |
| 纯函数抽取（可测） | `MainWindow.xaml.cs` 内可独立成纯函数的：设置读写映射、下载/校验小工具（`Sha256Hex` 等）；**语义、签名外行为完全一致** | `MainWindow.xaml.cs`（小改）/ 可新建 `Services/CoreUtils.cs` |
| 统一日志/异常外观 | 仅统一日志前缀与 `action … failed:` 既有格式（现状已一致）；**不加新协议字段** | `MainWindow.xaml.cs` |
| `.sln`（可选） | 仅把现有两个 csproj 加入解决方案；不改工程属性 | `*.sln`（新）【待确认】 |
| 单元测试工程（可选） | 为 2A 抽出的纯函数建 `tests/`（仅当老板同意引入） | 【待确认】 |

**2A 验收**：
1. `git diff` 仅涉及上表点；**无新增 action、无新增 settings 字段、无前端行为变化**；
2. `--cli` 结果与基线一致；`dotnet build` 0 错误；`node --check` 通过；dump-dom 基线全过；
3. 旧 `settings.json` 读入与现状一致（逐字段比对）。

**2A 回滚**：2A 改动为逐 commit 可 revert 的纯整理；回滚 = `git revert` 对应 commit；无数据层变更。

## 阶段 2B — 模块接缝预留（默认零可见变化）

**目标**：把「以后接模块」的接缝埋好，默认关闭/空实现；对用户不可见。

| 项 | 内容 |
|---|---|
| IPC 兼容层（审查点 1 落地） | `OnWebMessage`/`DispatchAsync` 增 v1/v2 判别：**v1 请求 → v1 响应（必须）**；v2 请求 → v2 信封；事件按 `clientProtocol` 单发；不支持的 protocolVersion → `protocol_unsupported`；**现有 action 语义/返回不变**；加协议回归断言（v1 走全部现有 action 响应形态=旧信封、v2 同 data、v1→v2→v1 切换正确） |
| 模块接口骨架 | `Services/ModuleHost.cs` 空骨架（只定义接口/数据模型/状态枚举 + `module.list` 返回 `{modules:[]}` 的桩；不做安装/进程/验签逻辑）；`AppPaths.ModulesDir`（只加属性不建目录） |
| 前端导航钩子 | `init` 返回追加 `modules: []`；`app.js` `registerModulePages(modules)`/`removeModulePages(id)` 空实现；设置页隐藏「模块」分区容器（`display:none` 除非有模块）；`ui-mock.html` 同步空实现 |
| 设置预留 | `settings.json` 可选字段 `modulesEnabled`（默认 false，不下发 UI；供阶段 3 开关） |
| 签名验签（接口预留） | `Services/ModuleSignature.cs` 骨架（公钥表结构 + `Verify(bytes, sig)` 签名；先只放单元自检/测试向量，不接任何网络调用）【可选放 2B 或 3，评审定】 |

**2B 验收**：
1. v1 兼容断言全绿：所有现有 action 的 v1 响应形态与 2A 基线**逐字段一致**（旧信封）；v2 请求同 action 的 `data` 逐字段相等；`clientProtocol` 切换序列通过；
2. `init.modules == []` 时前端 **0 可见变化**（dump-dom 基线 + 截图对比）；
3. `module.list` 空数组返回；隐藏分区不渲染；`modulesEnabled=false` 时无任何模块代码路径被触发；
4. `.ghrepo` 不被碰（不 commit/push）；回归全绿。

**2B 回滚**：`modulesEnabled=false`（默认）即整链路休眠；或逐 commit revert（2B 全是追加，不改既有分支语义）；无数据迁移。

## 阶段 3 — 模块管理系统（测试模块 + PoC）

1. **验签**：主程序内置生产公钥表 + 测试密钥（`allowTestKeys` 仅测试构建）；`modules.json` 签名校验（ECDSA P-256，分离 `.sig`）。
2. manifest 解析/校验 + 路径安全（`module-api.md` §2–§3）。
3. 模块发现 + 状态机（`module-lifecycle.md` 11 态 + `runtimeState`）→ **安装 → 启动 → initialize → health → 再注册导航**；失败保留安装可重试。
4. 安装（验签→兼容→下载→完整性→解压→对账→落位）/ 更新（备份、回滚、中断恢复）/ 卸载（默认留 data）。
5. 模块导航注册/注销 + 模块管理页（设置页「模块」分区：状态 chip/进度/失败原因/按钮/重试）。
6. **测试模块** `HelloModule`（内部，不上架）：跑通 装/启/停/更/卸/崩溃/篡改包/错签/断网/磁盘不足 演练；**并在同一测试模块上分别实测进程外与进程内两案**（启动/内存/IPC/更新替换/崩溃隔离）→ 产出 PoC 数据 → 老板/顾问拍板进程模型与 `runtime` 锁定值（manifest 已兼容两案）。
7. 实验 1b（`WebMessageReceived.Source` 校验）并回填：候选 A 复活与否。
8. 进程模型定案后完成 `ModuleHost` 对应实现（公共契约不变）。

**阶段 3 验收**：指南 §9.2 全部（安装失败回滚/卸载不破坏数据/更新失败恢复旧版/不兼容不启动/模块损坏不阻止主程序启动）；六类演练通过；v1/v2 回归全绿；实机清单相关项。

**回滚**：`modulesEnabled=false` / 删 `modules\` 目录；核心数据在根下不受影响。

## 阶段 4 — 游戏中心 / 阶段 5 — 汉化中心 / 阶段 6 — 第三方

- 阶段 4（按指南顺序）：目录扫描 → 游戏库 → 信息管理 → 启动 → 元数据（VNDB 可选）→ 存档备份/恢复 → 游玩统计。遵守独立部署/独立数据/独立生命周期/离线可用/不改原文件与系统区语。
- 阶段 5（按指南顺序）：文本提取 → 编码检测 → 文本导出 → 术语管理 → 日中对照 → 补丁安装与验证 → 补丁生成与比较。**架构决策点**：文本提取若需复用核心解包 → 不得直连 `Core.cs`；方案二选一：① 主程序把「只读文本提取」做成内置 capability 经 `module.call` 白名单暴露；② 模块自备独立解包。阶段 5 前评审。
- 阶段 6（不做）：第三方 SDK/文档/审批/独立进程/通信协议/兼容管理/签名体系。

## 全阶段红线（不变）

不改 `Core.cs` 解包/解密/恢复主流水线语义；不改 `%APPDATA%\HeyueGal\` 既有路径与 `settings.json` 既有字段含义（只增不改）；现有 6 页前端结构与 action 语义只允许追加；版本号读取（`AppInfo.Version`）与发布链路不变；未授权不 commit/push/不建 Release；`.ghrepo` 现有未提交改动不得 reset/丢弃。

## 未决（随阶段清理）

1. 签名私钥保管/轮换（阶段 3 前必须有结论）；是否把 `data/manifest.json` 也签名。
2. 实验 1b 结论（阶段 3 前）。
3. 阶段 3 PoC 后进程模型定案（`runtime` 锁定值）。
4. 数据目录确认（默认维持 `%APPDATA%\HeyueGal`）。
5. `.sln`/单测工程/CI 是否引入（2A 选项）。
6. 阶段 5 文本提取 capability 方案。
