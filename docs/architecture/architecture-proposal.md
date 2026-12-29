# architecture-proposal.md — 目标架构设计（v2.0 阶段 1，v1.1 第一轮审查后修订）

> 修订：2026-12-30 02:14 ｜ 线程 C ｜ 依据：`architecture-current.md`（阶段 0）+ v2.0 指南 + 顾问 01:49 裁决 + **第一轮审查意见（6 项）+ 两项 WebView2 实验实测**
> 标注：【裁决】= 老板/顾问已明确；【决策】= 本文设计结论；【事实】= 实测/代码依据；【待验证】= 需实验/实测；【待确认】= 待老板拍板
> 修订说明：本版**未改变** §0 的既有裁决；新增 §2.5（发布安全/签名）、§2.6（三类隔离边界）、回填实验结论到 §3、阶段 2 拆 2A/2B 见 roadmap。

---

## 0. 已生效的上层裁决（01:49，**本次修订不得改变**）

| 项 | 裁决 |
|---|---|
| Host / Core | **继续留在主程序进程** |
| 资源中心 / 分析中心 | **第一阶段继续使用现有代码和调用方式**（不拆、不重写） |
| 游戏中心 / 汉化中心 | 先做到**独立部署、独立生命周期、明确接口**；**进程内/进程外两案并列，根据 PoC 实测决定** |
| 未来第三方插件 | **优先独立进程**；本阶段不做 |
| 数据目录 | `%APPDATA%\HeyueGal` 保持不变（模块数据放其下 `modules\`） |
| 核心流水线 | 不重写解包、解密、恢复主流程 |
| 纪律 | 不擅自 commit / push / 发布；不覆盖/清理仓库未提交修改 |
| 实验 | 允许实验代码（限 `.workbuddy/tmp/exp/`）；**已完成**（见 §3） |

---

## 1. 目标逻辑分层（指南 §4 映射）

| 层 | 职责 | 落在哪 | 处理 |
|---|---|---|---|
| Host | 窗口、WebView2 宿主、生命周期、IPC 入口、模块管理入口 | 主进程 `MainWindow.xaml.cs` + 未来 `ModuleHost/ModuleManager` | 主进程；阶段 2B 预留接缝 |
| Core | 配置、日志、路径、文件、哈希、任务、下载/校验、IPC 协议层、模块接口 | 主进程 `Services/*` | 主进程；阶段 2A 整理边界 |
| Resource 资源中心 | 识别、解包、解密、恢复、预览、批量 | `Core.cs`（Formats/ZipCryptoExtractor/Lz4/ExtractionRunner）+ `RecoveryService`/`RecoveryExtras`/`Rar5Hash`/`FileInspector` | 沿用现有代码 |
| Analyzer 分析中心 | 分析、引擎识别、编码、目录诊断、版本比较、指纹 | `Analyzer`（`Core.cs:1101`）、`FileInspector`、`SystemInfo`、`RuntimeService`、`EngineLocator` + 新增 | 沿用 + 后续补 |
| GameCenter / Translation | 官方可选模块 | **独立部署单元** `%APPDATA%\HeyueGal\modules\<id>\`（程序 + `web/` + `data/`） | 接口/生命周期见 module-api/lifecycle |
| ModuleManager | 发现、清单、验签、安装、更新、卸载、兼容、状态、导航注册 | 新增 `Services/ModuleHost.cs` | 阶段 3 |
| Data | 核心数据 + 模块数据 | `%APPDATA%\HeyueGal\`（不变）+ `modules\<id>\data\` | §5 |
| wwwroot | 主前端 | `wwwroot/index.html + app.js` | 追加动态导航 + 管理页 |
| Plugins | 第三方 | — | 阶段 6（本阶段不做） |

---

## 2. 阶段 1 的 12 个问题（逐条回答，v1.1 更新）

| # | 问题 | 【决策】结论 | 为什么 / 依据 | 更简替代 / 风险 |
|---|---|---|---|---|
| 1 | 是否拆分多个 `.csproj`？ | 阶段 1–3 不拆主程序（1 主 csproj + 1 卸载器；可选补 `.sln`） | 戒律「不为目录整齐过度拆分」；裁决主进程内 | 备选：拆 Core 类库（暂不做） |
| 2 | 是否需要独立程序集？ | 游戏中心/汉化中心为**独立可执行工程**（独立 csproj/发布）；主程序不引用之 | 裁决「独立部署 + 独立生命周期」 | 若进程内方案胜出 → 改为独立 DLL + 接口（见 #3/#11） |
| 3 | 是否需要 ALC？ | 第一阶段不用；若进程内胜出才评估（仅官方 DLL） | ALC 复杂、卸载语义差、WPF 亲和 | — |
| 4 | 哪些服务归入 Core？ | `AppSettings/AppPaths/AppInfo/MetaStore/SettingsStore`、`Logger`、`AppAssets`、`FileInspector`、下载校验（`FetchFirstAsync/GetManifestDigestAsync/Sha256`）、`CliRunner`、IPC 协议层（v1/v2 信封）、模块签名验签（新增）、`ModuleHost` 公共接口 | 四中心共用基础能力 | — |
| 5 | Resource / Analyzer 边界？ | Resource=内容变换（识别→解包→解密→恢复→预览）；Analyzer=只读分析，可调 Resource 基础识别/哈希；**Resource 不依赖 Analyzer** | 指南 §3.2；沿用现有调用方式 | 文件级重构推迟到阶段 4 |
| 6 | 模块前端方案？ | **实验已做**：同源 iframe 隔不住（可读写父页 DOM、可拿 `chrome.webview`）→ **默认候选 B（独立 WebView2 控件）**；sandbox iframe 变体（需 `sandbox="allow-scripts"` + 宿主 Source 校验 1b 通过）留作备选；静态资源经第二虚拟主机映射（实验 2 可行） | 见 §3 与 `experiment-webview2.md` | 风险 R1 已实测定标 |
| 7 | 模块间如何通信？ | 模块不互调；模块↔宿主走统一消息协议（v1/v2 双信封兼容，`module-api.md` §1）+ capability 白名单 | 指南 §4.2 | 不设模块间总线 |
| 8 | 是否需要 SQLite？ | 第一阶段不用（JSON 文件，与现状一致） | 无收益、增迁移面 | 未来模块自管再引入 |
| 9 | 安装/卸载/更新事务性？ | 临时解压→校验→原子换名→失败回滚；安装后「启动→initialize→health 通过→才注册导航」；失败保留安装可重试（`module-lifecycle.md`） | 审查点 4；指南 §5.2/§5.3/§9.2 | 不保留旧版直接覆盖：不采用 |
| 10 | WebView2 权限边界？ | ① 统一协议：v1 请求必得 v1 响应、v2 请求得 v2 响应、旧 action 语义不变（`module-api.md` §1 R1–R9）；② **权限在宿主端强制**（capability 白名单 + 来源校验）；③ 模块页不直连 `callHost`；④ 不向模块开放核心 action；⑤ 宿主端 `WebMessageReceived.Source` 校验（待验证 1b） | 审查点 1；指南 §6 | 让 iframe 直调 `callHost`：否决 |
| 11 | 是否需要独立进程？ | **两案并列不提前定死**（§4 成本比较）；阶段 3 在测试模块上 PoC 实测后选型；第三方插件（阶段 6）按裁决走独立进程 | 裁决「根据实测决定」 | — |
| 12 | 版本兼容与数据迁移？ | `hostVersion=AppInfo.Version`；`apiVersion` 整数（模块契约）≠ `protocolVersion`（前端信封）≠ `version`（模块）≠ `dataSchemaVersion`（模块数据）——四者独立（`module-api.md` §0）；核心数据只增不改；目录不变 | 审查点 1-3；指南 §5.3 | — |

---

## 2.5 模块发布安全：第一方签名（审查点 2；**不再推迟到阶段 6**）

**必须做**：主程序内置**可信公钥**；发布端用私钥对**模块发布清单 `data/modules.json`** 签名（分离 `.sig` 文件）；主程序每次安装/更新/查更新前**先验签，后解析**；**验签不过一律拒装/拒更新**。
- 算法：**ECDSA P-256 / SHA-256**（.NET 8 内置 `ECDsa`，零新依赖）。签名格式、验签步骤、错误码见 `module-api.md` §4。
- 信任根：主程序编译期内置 `keyId → 公钥` 表（支持轮换：可多把）；`keyId` 不在表内 → `untrusted_key` 拒绝。
- **SHA-256 只保完整性，签名保身份**；`publisher=="official"`、HTTPS、域名白名单**均不可替代验签**（审查明示）。
- **正式 vs 测试**：正式模块必须通过生产公钥验签；测试包可用测试密钥（`hy-test-*`）+ `channel:"test"`，只有显式 `allowTestKeys`（默认关，仅测试构建）才接受；正式构建不启用测试密钥。
- 现有数据通道（wiki/nav 的 manifest sha256 校验）暂时不强制签名——**待确认**是否扩面；本阶段至少 `modules.json` 强制。
- 残余：私钥保管与轮换流程待定；无吊销列表（后续）。

---

## 2.6 三类隔离的边界（审查点 3，措辞已收紧）

| 概念 | 是什么 | 不做什么 |
|---|---|---|
| **API capability（宿主 API 级权限）** | 只约束「模块 → 宿主」经 `module.call/host.call` 请求的宿主能力（白名单 4 项 + 宿主端校验） | 不阻止模块直接调 OS API、不阻止读写用户可访问文件 |
| **进程崩溃隔离** | 独立进程：模块崩溃/卡死不拖垮主程序（心跳/超时/退避/强杀） | **不是**权限隔离、**不是**安全沙箱；进程内候选连这也弱 |
| **OS 级权限隔离（沙箱）** | 受限令牌/作业对象/AppContainer/低完整性级别等 | **第一阶段不实现** |

→ **如实声明**：第一阶段模块进程以**当前用户权限**运行，可读写该用户可读写的一切文件；`--data-dir` 只是**约定**的数据目录，**宿主无法强制模块只访问它**。唯一被强制的是「经宿主通道的能力调用」。文档/UI/评审中不得出现「模块只能访问 data-dir」的表述（已从 risk 与 api 中按此修改）。

---

## 3. 模块前端方案：两项实验已出结果（【事实】）

- 实验报告：`docs/architecture/experiment-webview2.md`（A16；实验器 `.workbuddy/tmp/exp/`；WebView2 Runtime 159.0.4402.78）。我（C）的独立复跑 `result.json` 与 A 报告互相印证。
- **实验 1 结果：隔不住**。
  - 同源 iframe（无 sandbox）：可读写父页 DOM（父页 title 被改 `MUTATED_BY_CHILD`）、可调父页函数、可读父页全局变量、`chrome.webview` 对象存在（`postMessage` 可调用不抛错/直接调用未送达宿主）；
  - `sandbox="allow-scripts"`（无 allow-same-origin）：父页 DOM/变量/localStorage/`top.chrome` 全被拦（SecurityError）；`chrome.webview` 对象仍可读、`postMessage` 不抛错但**宿主收不到**（WebMessageReceived count=0）。
- **实验 2 结果：可映射**。`AppPaths.WebRoot` 实测 `C:\Users\Administrator\AppData\Roaming\HeyueGal\wwwroot`；新增第二虚拟主机（如 `app-modules.local` → modules 目录）或映射 DataDir 根均可加载 `modules/<id>/web/…` 静态页（200）。
- **落点（更新判定矩阵）**：

| 实验 1（隔离） | 实验 2（映射） | 结论 |
|---|---|---|
| ~~隔得住~~ | ~~可映射~~ | — |
| **隔不住（实测）** | **可映射（实测）** | **候选 B（独立 WebView2 控件）为默认方案**；候选 A（iframe）**默认否决**。仅当评审接受「sandbox iframe 变体」且实验 1b（宿主 `WebMessageReceived.Source` 校验）通过，才可把 A 作为低成本备选重评 |

- **实验 1b（待验证）**：`WebMessageReceived.Source` 对主框架/子框架/独立控件的区分；sandbox iframe postMessage 的宿主侧可见性。→ 列入阶段 3 PoC 前置。

---

## 4. 独立进程 vs 进程内模块 — 两候选成本比较（不提前定死）

| 维度 | 候选 I 独立进程（`<id>.exe` + JSON-RPC over stdio） | 候选 II 进程内（DLL + 接口 + ALC） |
|---|---|---|
| 崩溃隔离 | 强 | 弱（同进程异常可致主程序退出/卡死） |
| 依赖/版本冲突 | 无（各自程序集） | 有（共享运行时版本碰撞） |
| 更新替换 | 停模块进程即可换文件 | 程序集被加载锁定 → 需重启主程序 |
| 性能/内存 | 每模块多进程几十 MB + IPC 序列化 | 同进程最快 |
| 实现复杂度 | 中（进程监管+超时/心跳/退避+JSON-RPC） | 中（`IModule` 接口 + ALC + 强类型数据） |
| 安全边界 | 崩溃隔离强；**仍非 OS 权限隔离**（见 §2.6） | 无任何隔离（同进程=完全信任） |
| 调试 | 独立日志、可单跑 | 与主程序混在一起 |
| 与「独立部署/生命周期」契合 | 高 | 中（更新需重启主程序） |
| 与「第三方优先独立进程」一致性 | 高（一套通吃） | 低（将来第三方还得再补） |
| 成本粗估 | 宿主多 ~400–600 行 + 1 模板工程 | 宿主多 ~200–300 行 + 1 DLL 模板工程 |

**当前不写死**：契约（manifest/`runtime`/接口/生命周期）两案共用；最终选型 = 阶段 3 测试模块 PoC 实测（启动/内存/更新/崩溃/隔离）后由老板/顾问拍板。`manifest.runtime` 已设计为同时兼容两案（`module-api.md` §2.1）。

---

## 5. 数据目录与配置（维持不变）

- `%APPDATA%\HeyueGal\` 保持不变，新增 `modules\` 子目录（`modules-state.json` + `modules\<id>\{程序,web,data}` + `<id>.new/.old/.databak` 过渡目录）。不迁 `%LOCALAPPDATA%`（零迁移/兼容最优；指南 §7 允许）。
- 不写程序安装目录；临时与数据分离；卸载默认保留 `data\`；核心不引 SQLite；`settings.json` 只加字段（缺省补默认，现有 `SettingsStore.Load` 模式）。

---

## 6. 统一消息协议（与 `module-api.md` §1 对齐的摘要）

- **v1（现状）完全不变**：`{id,action,payload}` → `{id,ok,data|error:string}`；事件 `{event,data}`；**v1 请求必得 v1 响应**。
- **v2（新增，按请求 opt-in）**：`{type:"request",protocolVersion:2,requestId,action,params}` → `{type:"response",protocolVersion:2,requestId,status,data,error:{code,message}|null}`；事件 `{type:"event",protocolVersion:2,event,data}`。
- 事件按该窗口 `clientProtocol` 单发不混发；同一 action 的 data 语义两版一致；v1 分支长期保留；新 action 双形态皆可调；未知 action 行为不变。详见 `module-api.md` §1 R1–R9。
- 权限：capability 白名单 + 宿主端校验（见 §2.6、`module-api.md` §6）。

---

## 7. 阶段 2 拆分预告（详见 `migration-roadmap.md`）

- **2A 基础整理**：建测试基线、Core 服务清单与纯函数抽取（不改语义）；**不引入任何模块功能**。
- **2B 模块接缝预留**：IPC v1/v2 兼容层、`ModuleHost` 空骨架 + `module.list` 桩、`init.modules=[]`、前端 `registerModulePages` 空钩子、隐藏模块管理分区。
- 两子阶段各自有验收与回滚（roadmap 内）。

---

## 8. 每项设计的「更简替代」与风险

| 设计 | 更简替代 | 过度设计风险 |
|---|---|---|
| 不拆 csproj / 不引框架 | 保持现状 | 顾问明确反对复杂分布式 |
| 两进程候选并列 | — | 提前定死选错 |
| v1/v2 双信封 | 保持 v1 单信封 | 不统一：今后改协议无路可走（审查要求） |
| 签名（P-256 + 分离 .sig） | 无签名（现状） | 审查否决「推迟到阶段 6」；须做 |
| 不进 SQLite / 不迁目录 | — | 无必要迁移面 |

风险与回滚见 `risk-assessment.md`（v1.1）。
