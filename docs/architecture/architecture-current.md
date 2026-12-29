# architecture-current.md — 现有项目调查报告（v2.0 阶段 0）

> 生成：2026-12-30 01:50 ｜ 调查者：线程 C ｜ 范围：**阶段 0 只读调查，未修改任何项目代码**
> 依据：工作区 `E:\WorkBuddy\2026-12-28-01-05-00` 实际代码；快照 01:44（与 01:08 盘点一致，01:08→01:44 无源文件变动）
> 标注：【事实】= 直接读代码/文件所得（附 文件:行号 或命令证据）；【推断】= 由代码结构得出、未实跑；【待验证】= 需实机/实测确认；【待确认】= 需老板/顾问拍板
> 行号基于上述快照；引用一律带「文件 + 类/方法名」，便于行号漂移后定位

---

## 0. 一页结论（TL;DR）

- 【事实】主程序是**单 exe、单窗口**的 .NET 8 WPF + WebView2 应用（`csproj` 35 行）；另一个工程是单文件卸载器；**没有 .sln、没有单元测试工程、没有 CI 配置**。
- 【事实】后端 = `MainWindow.xaml.cs`（1,297 行，`DispatchAsync` 一个 switch 含约 44 个 `case`）+ `Services` 12 个**静态类**（合计约 4,340 行，最大 `Core.cs` 2,291 行）；无接口、无 DI、无「模块」概念。
- 【事实】前端 = 单页 6 页面（`page-tasks/analyze/env/wiki/nav/settings`）+ 11 个遮罩层，`app.js` 2,269 行 / 100 个函数 / 57 处 `callHost`；另有演示版 `ui-mock.html` 双份维护。
- 【事实】通信协议已成型：请求 `{id, action, payload}` → 回复 `{id, ok, data|error}` → 事件 `{event, data}`（`MainWindow.xaml.cs:576-622`、`app.js:10-40`）。
- 【事实】数据在 `%APPDATA%\HeyueGal\`（`AppPaths`，`AppSettings.cs:90-111`），仓库数据在 `.ghrepo/data/{manifest,nav-data,wiki-data}.json`，走多源竞速 + sha256 校验。
- 【推断】v2.0「四个中心 + 动态模块」可落地，但前提是新建 Module Host 层；**解包/解密核心不需要拆进程、不建议重写**。① 见 §10、§11。

---

## 1. 当前项目真实目录结构【事实】

```
E:\WorkBuddy\2026-12-28-01-05-00\
├─ src\
│  ├─ HeyueGal.Toolbox\               主程序（.NET 8 WPF，单 exe）
│  │  ├─ App.xaml / App.xaml.cs       57 行：启动 + 4 个命令行模式
│  │  ├─ MainWindow.xaml(.cs)         1,297 行：窗口 / WebView2 / IPC / 全部编排
│  │  ├─ HeyueGal.Toolbox.csproj      <Version>1.0</Version>；EmbeddedResource；BundleUninstaller 目标
│  │  ├─ Services\                    12 个 .cs（全部 static class，见 §4）
│  │  ├─ wwwroot\                     index.html(1,368 行) / app.js(2,269 行) / wiki-data.json(204 行) / assets\biglogo.png
│  │  └─ tools\                       ~55 MB：7zip\、ssefenc\、wordlist.txt（外部引擎/词表）
│  └─ HeyueGalUninstall\              卸载器（WinForms；Program.cs 222 行 + csproj 12 行）
├─ .ghrepo\                           正式 Git 仓库工作副本（origin Cintser/HeyueGal.Toolbox，main @ ea88b88）
│                                     + data\ + docs\ + 同步后的 src\ / ui-mock.html / 文档
├─ release\                           发布产物：合月亭GAL工具箱-v1.0-win-x64.zip(107,922,650 B)、解压目录、Release-notes-draft.md、RC-同步验证记录.md
├─ publish_new\                       外部资源版输出（exe 67,090,284 B + resources.pak 38,243,699 B + 卸载工具.exe + 平台 DLL×5 + LICENSE/使用说明/appfiles.txt）
├─ uninst_pub\                        卸载器单文件发布输出
├─ .workbuddy\                        协作临时区（tmp\c-verify\ 43 个验证截图；tmp\ 其他历史脚本）
├─ *.md                               协作板.md / AGENTS.md / 问题小本子.md / 技术实现文档.md / 项目交接报告.md / 模块化架构方案.md（+6 分册）/ WebView2实机测试清单.md / 开工说明×2
└─ docs\architecture\                 ← 本阶段产出目录（本文件）
```

**仓库现状（`.ghrepo`，C 01:44 只读核查）**：HEAD `ea88b88`（`main`）之下有 **20 条未提交变更**：16 个跟踪文件修改（`+2580 / −337`：LICENSE、README、docs/index.html、docs/tech.md、promo.html、csproj、MainWindow.xaml.cs、AppSettings.cs、Core.cs、FileInspector.cs、RecoveryExtras.cs、SystemInfo.cs、WikiService.cs、wwwroot/app.js、wwwroot/index.html、ui-mock.html）+ 4 个未跟踪新文档（docs/README.md、协作板.md、技术实现文档.md、问题小本子.md）。**未 commit、未 push**（等授权）。根目录 `.git` 是空仓（0 commit），不使用。

---

## 2. 技术栈与依赖关系【事实】

| 项 | 内容 | 依据 |
|---|---|---|
| 目标框架 | `net8.0-windows` | `HeyueGal.Toolbox.csproj` |
| UI | WPF（`UseWPF=true`）+ WebView2（`Microsoft.Web.WebView2 1.0.*`） | 同上 |
| 其它包 | `System.Text.Encoding.CodePages 8.0.0`（中文编码 / OEM 代码页） | 同上 |
| 输出 | `WinExe`，`AssemblyName=HeyueGalToolbox`，`RootNamespace=HeyueGal.Toolbox`，`Version=1.0` | 同上 |
| 两种构建形态 | 嵌入版：`ExternalResources != true` 时 `wwwroot/**`、`tools/**` 作为 `EmbeddedResource`；外部资源版：publish 出 `publish_new/` + `resources.pak`，首启释放到 `%APPDATA%\HeyueGal\wwwroot`（`AppAssets`，`FileInspector.cs:74`） | `csproj:19-23`；`FileInspector.cs:74,213,233` |
| 卸载器 | 独立工程：`net8.0-windows` + `UseWindowsForms`，`AssemblyName=卸载工具`；主工程 `BundleUninstaller` 目标在 Build 后 `Restore;Publish` 单文件（win-x64、SelfContained、PublishSingleFile）并生成 `appfiles.txt` | `HeyueGalUninstall.csproj`；`HeyueGal.Toolbox.csproj:24-35` |
| 外部二进制 | `tools\7zip`、`tools\ssefenc`、`tools\wordlist.txt`（目录存在，~55 MB） | `ls` |
| 解决方案 | **无 .sln**（`ls *.sln` 无结果） | 命令证据 |
| 测试工程 | **无**（无 tests 项目；唯一自动化入口是 `--cli` 题库回归） | 目录 + `CliRunner.cs:6` |

【待验证】`tools\` 内部文件精确清单与版本号；WebView2 运行时在目标机的版本分布（安装器/驱动探测逻辑见 `RuntimeService.cs:17`）。

---

## 3. 当前功能清单

### 3.1 已实现（有代码依据）

| 域 | 能力 | 代码依据 |
|---|---|---|
| 识别 | 文件头魔数识别与真实格式推断（`Fmt` 枚举 10+ 种：Zip/Gzip/Tar/Rar4/Rar5/SevenZip/Bzip2/Xz/Zstd/Lz4/Enc/Png/Jpg…，`Formats.Detect`） | `Core.cs:10`（`Fmt`）、`Core.cs:23`（`Formats`） |
| 解包 | 内置 ZIP 引擎：ZipCrypto、WinZip AES 完整解包（AES-128/192/256，Store+Deflate）、ZIP64 基础、数据描述符（Flags&8）、分卷合并（`.NNN`、`.partN.rar`、`.rar+.rNN`、`.zNN+.zip`） | `ZipCryptoExtractor`（`Core.cs:553`）、`ZipEntryInfo`（`Core.cs:536`）；协作板六 A1–A4 |
| 解包 | GZIP / TAR / LZ4 帧解码（xxHash32 校验和 + 输出重名去冲突）、OLE 图种拆分、外部 7z / RAR / bz 调用、ENC（ssefenc） | `Lz4`（`Core.cs:931`）；`ExtractionRunner`（`Core.cs:1322`）；协作板六 A6/A10 |
| 解包 | 递归扫描子目录（已访问集防循环，深度 ≤5）、解压限额（`ExtractLimits`：条目数/单条目/总大小/压缩比/磁盘空间）、7z 超时动态计算 + 外部解包二次校验 | `ExtractLimits`（`Core.cs:13`）；协作板六 A5/A6 |
| 密码恢复 | 字典 / 掩码 / 暴力 / 规则变异（`RuleEngine`）、多线程、分段续跑（`RecStore`）、GPU 桥（`GpuBridge` 调 hashcat）；RAR5 头哈希（`Rar5Hash`）；ZipCrypto 约 119–175 万次/秒、AES 约 4 千次/秒（技术文档 §14 记录） | `RecoveryService.cs:44`、`RecoveryExtras.cs:9/94/154`、`Rar5Hash.cs:6` |
| 分析器 | 规则模板式分析 + 推理展示（head/tail/ext/rule/concl 分支；前端可点叶子跳到 hex 头尾 / 文件属性 / Wiki 疑难 / 结论卡） | `Analyzer`（`Core.cs:1101`）；`app.js:1243 jumpEvidence` |
| 文件工具 | 文件属性（`PropRow`/`FileInspector`）、哈希（`file.hash`）、临时文件清理（`CleanupTemp`） | `FileInspector.cs:252`，`FileInspector.cs:213` |
| 内容/数据 | Wiki（HTML 白名单清洗 `HtmlSanitizer`、搜索、同步 `wiki.sync`）、导航（`nav.cache`/`nav.fetch`/`nav.ratings`，多源竞速 + sha256 校验 + 缓存回退）、更新检查（`update.check`/`update.download`）、运行环境检测/安装（`runtime.scan`/`runtime.install`） | `HtmlSanitizer.cs:12`、`WikiService.cs:20`、`MainWindow.xaml.cs:881-886/942-944/1093/1147/1246`、`RuntimeService.cs:17` |
| 设置 | 主题（night/yin/day/custom）、背景裁切、三滑条、afterAction、输出目录、记住密码等；`settings.save`；恢复默认设置（B14 前端） | `AppSettings.cs:28/113`；`SettingsStore.Load` 含旧配置迁移（`AppSettings.cs:113-140`） |
| 日志/环境 | 启动日志 `app start` + `env` 行；日志程序目录不可写兜底 `%LOCALAPPDATA%\HeyueGal\logs`（A11） | `App.xaml.cs:11-19`；`Logger`（`FileInspector.cs:10`） |
| CLI | `--rarhash`、`--recover`、`--cli`/`--selftest`（题库回归 `SUMMARY ok=8 fail=3 total=11`） | `App.xaml.cs:22-51`、`CliRunner.cs:6` |
| 前端 UI | 任务中心（批量拖入预检 `batchMask`、任务卡步骤/耗时/失败原因、四色状态 chip、取消语义）、密码弹窗增强（显隐/粘贴/清空/失败三动作）、证据跳转、弹层 Esc/遮罩/焦点一致、无障碍第一轮、帮助弹层、设置页「数据与更新」分区、导航/Wiki 搜索、复制结论、Wiki 图片兜底 | 协作板六 B1–B18（均有 dump-dom 留痕与截图 `.workbuddy/tmp/c-verify/b9..b18`） |
| 卸载器 | 单文件卸载工具（`appfiles.txt` 清单核对，未知文件禁删） | `HeyueGalUninstall/Program.cs`；技术文档 §5.3 |

### 3.2 v2.0 指南中「规划但当前未实现」的能力（不得当作现状）

- 引擎识别（Kirikiri / Kirikiri Z / Ren'Py / NScripter / Unity / RPG Maker 等带置信度的引擎判定）——【待验证】现有 `Analyzer` 是否已含引擎规则表（见 §12）。
- 图片/音频/文本**预览**、重复文件识别、批量重命名/分类/格式转换、目录版本差异分析、汉化文件定位（资源中心规划项）——grep 与页面结构未见对应实现（页面仅 6 个；无 preview 弹层）→【推断】未实现。
- **游戏中心**（游戏库/封面/启动器/存档/统计/VNDB）与**汉化中心**（文本提取/编码转换/术语/补丁/翻译辅助/OCR）全部功能：**当前 0 实现**。
- 模块管理系统（manifest 解析、模块发现/状态/安装/卸载/更新、动态导航注册、模块管理页）：**当前 0 实现**。
- 数据库（SQLite）：当前**未使用**（所有状态为 JSON 文件）。

---

## 4. 后端服务结构

### 4.1 入口 `App.xaml.cs`（57 行）
`OnStartup` → `Logger.Write("app start")` → `SystemInfo.Describe()` 写 `env` 日志（`:11-19`）→ `AppAssets.CleanupTemp()`（`:21`）→ 按参数分流：`--rarhash`（`:22-27`）/ `--recover`（`:28-43`）/ `--cli|--selftest`（`:44-51`）→ 默认 `new MainWindow().Show()`（`:52-55`）。

### 4.2 宿主 `MainWindow.xaml.cs`（1,297 行，全部编排在此）
- WebView2：`EnsureCoreWebView2Async`（`:353`）→ `SetVirtualHostNameToFolderMapping("app.local", AppPaths.WebRoot)`（`:359`）→ `WebMessageReceived += OnWebMessage`（`:366`）→ `NavigationStarting` 守卫（`:373-378`，仅放行 `https://app.local/`，其余交系统浏览器）→ `Navigate("https://app.local/index.html")`（`:430`）。
- 拖放：Win32 `RegisterDragDrop`/`IDropTarget`（`:67-70`、`:213-214`、`:469`）+ `WM_DROPFILES` 兜底 → `filesDropped` 事件。
- 业务编排（按 action 分区）：`init` / `settings.save`（读 `AppSettings.cs:113`）/ `task.*`（起 `ExtractionRunner`、取消 CTS、`_pendingPassword` 等待/放行）/ `analyze.*`（`RunAnalysisAsync :1196`、`analyze.hex`）/ `pw.recover*`（`RecoveryService`）/ `nav.*`、`wiki.sync`、`data.check`（`FetchFirstAsync :1093`、`GetManifestDigestAsync :1147`）/ `update.*`（`UpdateCheckAsync :1246`）/ `runtime.*` / `pick*`、`file.*`、`open.external`、`window`。
- 状态：会话级状态挂在窗口实例字段（如 `_pendingPassword`、取消用 CTS、拖放目标等）；业务调用全部为 `Services` 静态类直调。

### 4.3 `Services` 12 文件（行号 = 声明行）

| 文件（行数） | 关键类型（行号） | 职责 |
|---|---|---|
| `Core.cs`（2,291） | `Fmt`:10、`ExtractLimits`:13、`Formats`:23、`SubStream`:359、`PasswordGuesser`:408、`Crc32`:460、`ZipCrypto`:484、`ZipEntryInfo`:536、`ZipCryptoExtractor`:553、`Lz4`:931、`AnalyzeStep`:1091、`Analyzer`:1101、`TaskLayer`:1302、`TaskSnapshot`:1309、`ExtractionRunner`:1322 | 识别 / 解包流水线 / 密码猜测 / 分析器 / 任务快照模型 |
| `RecoveryService.cs`（518） | `RecoverOptions`:7、`RecoverProgress`:28、`RecoverResult`:36、`RecoveryService`:44 | 密码恢复引擎（字典/掩码/暴力/规则/多线程/续跑） |
| `RecoveryExtras.cs`（276） | `RuleEngine`:9、`RecoverState`:87、`RecStore`:94、`GpuBridge`:154 | 规则变异 / 恢复进度持久化 / hashcat 桥 |
| `Rar5Hash.cs`（191） | `Rar5Hash`:6 | RAR5 加密头哈希提取 |
| `FileInspector.cs`（332） | `Logger`:10、`AppAssets`:74、`PropRow`:246、`FileInspector`:252 | 日志（含兜底）/ 资源释放（pak、wwwroot、engine、临时）/ 文件属性 |
| `HtmlSanitizer.cs`（215） | `HtmlSanitizer`:12 | Wiki HTML 白名单清洗（自研正则分词） |
| `RuntimeService.cs`（173） | `RuntimeItem`:8、`RuntimeService`:17 | 运行环境检测 / 安装 |
| `SystemInfo.cs`（112） | `SystemInfo`:8 | 硬件/环境描述行 |
| `WikiService.cs`（113） | `WikiPage`:7、`WikiState`:13、`WikiService`:20 | Wiki 数据模型 / 状态 |
| `AppSettings.cs`（155） | `AppInfo`:7、`AppSettings`:28、`DataMeta`:50、`MetaStore`:57、`AppPaths`:90、`SettingsStore`:113 | 版本/UA（`AppInfo.Version` 读程序集）；设置模型；数据 meta；**统一路径**（`%APPDATA%\HeyueGal\`：settings、wiki/nav data+meta、ratings-cache/meta、WebView2、见 `:105-111`）；Load（含旧配置迁移）/Save |
| `CliRunner.cs`（70） | `CliRunner`:6 | `--cli/--selftest` 题库回归 |
| `EngineLocator.cs`（51） | `EngineInfo`:5、`EngineLocator`:15 | 外部引擎定位（含遗留 `F:\备用工具\ARCHPR.exe` 兜底） |

### 4.4 服务依赖（读取代码得出）【事实】
- 依赖方向：`MainWindow` → 全部 `Services`；`Services` 内部：`Core` → `EngineLocator/FileInspector`（经编排）；`RecoveryService` → `Core`+`RecoveryExtras`；`RecoveryExtras.GpuBridge` → 外部 hashcat；`FileInspector` → `AppSettings(AppPaths)`；`RuntimeService` → `EngineLocator/SystemInfo`；`CliRunner` → `Core`；`WikiService` → 数据模型。
- 无接口抽象；`AppPaths`/`Logger`/`SettingsStore` 为全局静态单点（【推断】不利于单元测试与替换实现）。

---

## 5. 前端页面结构

- 【事实】单 HTML（`wwwroot/index.html`，1,368 行，内联 1 个 `<style>`），CSS 变量主题（`data-theme="night|yin|day|custom"`；`--accent`、`--bg-dim`、`--card-tint`、`--card-blur`），`app.js` 2,269 行。
- 页面（6）：`page-tasks`、`page-analyze`、`page-env`、`page-wiki`、`page-nav`、`page-settings`；侧栏 `data-page` 同名；`app.js:42-44` 的 `pageIds = { tasks:0, analyze:1, env:2, wiki:3, nav:4, settings:5 }`。
- 遮罩/弹层（11）：`pwMask、recMask、dirMask、propMask、imgMask、cropMask、batchMask、helpMask、guideMask、groupMask、nvDetailMask`。
- 关键函数（`app.js` 行号）：`callHost`:10、`currentPage`:47、`go`:48、`openMask`:67、`closeMask`:76、`setTheme`:162、`applyResetDefaults`:294、`dismissPw`:531、`handleHostAskPassword`:733、`taskState`:759、`applyTaskSnapshot`:866、`probeBatchFile`:923、`startTasks`:972、`jumpEvidence`:1243、`copyText`:1370、`wikiFixImages`:1623、`handleHostEvent`:1856、`refreshDataStatus`:2166。
- 状态：模块级 `let` + DOM 直写（`currentPage`、`hostPwPending`、`pwSubmitted`、`cancelPending`、`taskTiming`、`maskFocusBack`、`batchSelected` 等，散在各功能区）；**无框架**（原生 JS）。
- `ui-mock.html`（演示版）：与宿主版双份维护，需人工同步（问题小本子 #9；B3 已把元素 id / CSS 差异归零）。
- 【事实】`localStorage`：`app.js` 当前 0 处使用（grep 未命中）。

---

## 6. WebView2 通信结构

### 6.1 报文（【事实】，`MainWindow.xaml.cs:576-622`、`app.js:10-40`）

| 方向 | 形状 | 说明 |
|---|---|---|
| 前端 → 宿主（请求） | `{ id:number, action:string, payload:object }`，`chrome.webview.postMessage` | `callHost(action,payload)`（`app.js:10`）自增 `reqSeq`，`pendingReqs` Map 等待；全文件 **57 处** `callHost(` 调用 |
| 宿主 → 前端（应答） | `{ id, ok:true, data }` / `{ id, ok:false, error:string }` | `OnWebMessage` 解析 `id/action/payload` → `DispatchAsync`（`:624`）→ `Post(...)`；错误转 `error` 文本 |
| 宿主 → 前端（事件） | `{ event:string, data:any }` | `PostEvent(name,data)`（`:576`）；前端 `handleHostEvent`（`app.js:1856`） |
| 宿主日志 | 每请求 `Logger.Write("action "+action)`（`:596`）；失败 `action … failed: …`（`:612`） | `logs\` |

### 6.2 现有 action（`DispatchAsync` 的 `case`，约 44 个）
`init、settings.save、task.start/cancel/open、analyze.start/cancel/answer/hex、password.answer、pw.recover/recoverCancel、nav.cache/nav.fetch/nav.ratings、data.check、wiki.sync、runtime.scan/install、update.check/download、window、pickFile、pickFolder、file.props/hash、open.external、open.archpr（遗留）、drag、close/min/max、theme/aspectLocked/autoCheckUpdate/autoSyncWiki/outputDir/rememberPassword/customBg/afterAction/bgBrightness/cardBrightness/cardBlur`（后若干为 `settings.save` 的字段子分支）。

### 6.3 现有事件（宿主 → 前端）
`task、askPassword、pw.progress、analyze、filesDropped、toast、ratings`（前端 `handleHostEvent` 的 `case` 在 `app.js:1858-1882`）。

### 6.4 特征与边界【推断】
- 协议是**无鉴权**的「前端可调任意 action」模型：宿主不做来源/权限校验，任何能执行 `chrome.webview.postMessage` 的页面逻辑都能调 `settings.save`/`task.start` 等（`MainWindow.xaml.cs:581-622` 无校验）。
- 单向 `app.local` 虚拟映射（`:359`）覆盖 `AppPaths.WebRoot`；【待验证】能否直接映射到 `%APPDATA%\HeyueGal`（以挂载模块目录）。
- 无请求超时/取消机制（`callHost` 只等回包）；无版本字段。

---

## 7. 主要业务调用关系【事实（按代码路径）】

1. **解包任务**：前端 `task.start {path, password?}` → `DispatchAsync` → 构造 `TaskSnapshot`（`Core.cs:1309`）→ `ExtractionRunner`（`Core.cs:1322`）流水线 → 期间 `PostEvent("task", snapshot)` / `askPassword`（等 `password.answer`）/ `pw.progress` → 前端 `applyTaskSnapshot`（`app.js:866`）→ 完成后 `afterAction`。
2. **分析**：`analyze.start` → `RunAnalysisAsync`（`MainWindow.xaml.cs:1196`）→ `Analyzer`（`Core.cs:1101`）→ `analyze` 事件；`analyze.hex` 取头/尾 hex；前端 `jumpEvidence`（`app.js:1243`）。
3. **密码恢复**：`pw.recover {path, mode, …}` → `RecoveryService.Recover`（`RecoveryService.cs:44`）→ `pw.progress` 事件 → `RecoverResult`；`RecStore` 续跑；`GpuBridge` 调 hashcat（可选）。
4. **数据/更新**：`nav.cache`（读 `%APPDATA%\HeyueGal\nav-data.json`）→ 无缓存 `nav.fetch` → `FetchFirstAsync`（多源竞速）→ `GetManifestDigestAsync` 校验 sha256 → 写缓存+meta → `{text,version,updatedAt}`；`wiki.sync` 同型；`data.check` 比对 `latest/current/hasUpdate`；`update.check` → `UpdateCheckAsync` 读 GitHub Releases/Tags 对比 `AppInfo.Version`。
5. **启动**：`MainWindow` 初始化 → `init` 返回 `settings` + 数据 + `version` 等 → 前端 `IS_HOST` 判定（`app.js:1` 有 `chrome.webview` 即宿主模式，否则演示模式）。
6. **设置**：`settings.save {theme…}` → 写 `settings.json`（`SettingsStore.Save`）；`init` 读回（`SettingsStore.Load` 含旧 `wikiSourceUrl` 迁移）。

---

## 8. 可复用代码清单（按 v2.0 四中心视角）

| 现有资产 | 复用方式 | 目标归属 | 结论 |
|---|---|---|---|
| `Formats.Detect`（`Core.cs:23`）、`ZipCryptoExtractor`（`:553`）、`Lz4`（`:931`）、`ExtractionRunner`（`:1322`）、`ExtractLimits`（`:13`） | 原样复用，不重写 | 资源中心（内置核心） | 直接复用 |
| `RecoveryService`、`RecoveryExtras`、`Rar5Hash` | 原样复用 | 资源中心 / 分析中心 | 直接复用 |
| `Analyzer`（`:1101`）、`FileInspector`（`:252`）、`SystemInfo`、`RuntimeService`、`EngineLocator` | 复用；引擎识别等新能力后续补在分析中心 | 分析中心（内置核心） | 直接复用（新增能力另议） |
| `HtmlSanitizer`、`WikiService` | 复用 | 分析中心 / Core（Wiki 展示） | 直接复用 |
| `AppSettings`/`AppPaths`/`MetaStore`/`SettingsStore`、`Logger`、`AppAssets` | 复用并作为 Core 基础服务整理（Phase 2） | Core | 复用（需整理边界） |
| `FetchFirstAsync`（`:1093`）、`GetManifestDigestAsync`（`:1147`）、`PostEvent/DispatchAsync` 管线 | 复用 | Core / ModuleManager | 直接复用（扩展模块 action 即可） |
| `CliRunner`（`--cli` 回归） | 复用为回归门槛 | 测试 | 直接复用 |
| 前端设计体系：`.mask/.popup/.btn/.card/.done-chip`、主题变量、`openMask/closeMask`、`toast`、`callHost`、`handleHostEvent` | 复用 | 模块管理页 / 模块页面容器 | 复用（需评估 iframe 隔离） |
| `ui-mock.html` 演示框架 | 复用（新增模块 UI 也需同步 mock） | 测试/演示 | 复用（注意双份同步） |
| 卸载器工程 | 复用 | 发布 | 直接复用 |

**按 v2.0 指南新增（当前无）**：ModuleManager（manifest/安装/更新/状态）、模块进程宿主、模块管理页、模块导航动态注册、游戏中心、汉化中心、单元测试工程、CI。

---

## 9. 现有架构问题（事实 + 推断）

| # | 问题 | 依据 | 性质 |
|---|---|---|---|
| 1 | **上帝窗口**：`MainWindow.xaml.cs` 1,297 行，WebView2/IPC/拖放/设置/数据/更新/分析/recovery 编排/打包协调全在一个类，44 个 action 巨型 switch | `:353-430`、`:576-624`、44 个 `case` | 【事实】 |
| 2 | **巨型 `Core.cs`**：2,291 行，识别/压缩格式/AES/分卷/LZ4/Analyzer/TaskSnapshot/ExtractionRunner 混装同一文件 | `Core.cs:10-2291` 类清单 | 【事实】 |
| 3 | **全静态类、无接口/DI**：`Logger`/`AppPaths`/`SettingsStore`/`CliRunner` 全局静态；服务间直调 | `Services` 12/12 为 static class | 【事实】 |
| 4 | **前端单文件巨型化**：`app.js` 2,269 行 / 100 函数 / 57 处 callHost；状态散落模块级 let；页面与遮罩硬编码 | §5 | 【事实】 |
| 5 | **前端双份维护**：`wwwroot/index.html + app.js` 与 `ui-mock.html` 手工同步 | 问题小本子 #9；B3 | 【事实】 |
| 6 | **重复实现**：评分键生成前后端各一份（`nvRatingKey` vs `RatingKeyOf`）；遗留 `open.archpr` + `F:\备用工具\ARCHPR.exe` 兜底 | 问题小本子 #13、#10 | 【事实】 |
| 7 | **无单元测试 / 无 CI**：只有 `--cli` 题库回归（依赖外部目录）+ 无头 Chrome 脚本（临时，未入库） | `CliRunner.cs:6`；目录 | 【事实】 |
| 8 | **数据目录在 Roaming**：`%APPDATA%\HeyueGal\`（`Environment.SpecialFolder.ApplicationData`），与 v2.0 指南示例的 `%LOCALAPPDATA%` 不一致 | `AppSettings.cs:90-111` | 【事实】→ 决策项【待确认】 |
| 9 | **无模块概念**：无 manifest、无模块目录、无模块导航、无安装/更新器、无签名校验（sha256 仅用于数据文件） | 全局 grep 无 module 相关代码 | 【事实】 |
| 10 | **发布链路依赖临时脚本**：GitHub 提交/Release 走 `.workbuddy/tmp/api_*.py`（未入库）；打包参数靠手工 | `.workbuddy/tmp/`；技术文档 §13 | 【事实】 |
| 11 | **版本号**：代码侧已统一 `AppInfo.Version`（A8），`csproj Version=1.0`，但 `README.md:44` 还有「当前 1.0」字样（v2.0 需改） | `AppSettings.cs:7`；README | 【事实】 |
| 12 | **IPC 无权限边界**：前端可调任意 action；`app.local` 同源 | §6.4 | 【事实】 |
| 13 | **无 `.sln`**：需靠 `dotnet build src/HeyueGal.Toolbox/HeyueGal.Toolbox.csproj` 显式指定工程 | 目录 | 【事实】 |

---

## 10. 模块化改造可行性

【推断，依据 §4–§9】

- **可行**，且现有「预留接缝」充足：`DispatchAsync` 的 switch 可追加 `module.*` action；`init` 返回对象可追加 `modules` 字段（旧前端忽略未知字段）；`FetchFirstAsync`+`GetManifestDigestAsync` 可复用于模块清单/下载校验；`AppPaths` 可加 `ModulesDir`；`app.local` 映射可扩到模块目录（【待验证】）。
- **不需要**为了模块化拆核心进程或重写解包/解密；核心继续内置于主程序（v2.0 指南亦要求「资源中心/分析中心随主程序内置」）。
- **可选模块（游戏中心/汉化中心）推荐独立进程 + 受控 IPC**（理由见 `architecture-proposal.md` 草案：崩溃隔离、依赖互不干扰、可独立更新；第一阶段不加载任意第三方 DLL）。
- **需要新建的最小集合**：Module Host（进程监管 + JSON-RPC）、`data/modules.json` 清单、前端 `init.modules` → 动态导航（iframe 容器）、模块管理页（设置页内分区）、模块状态存储（`modules-state.json`）。
- **成本大头**：Module Host（约 400–600 行）+ 前端管理页/iframe 桥 + 测试（目前测试缺口最大）。
- **不建议**：DI 框架/插件框架/数据库（现阶段 JSON 足够）；为「目录整齐」拆 .csproj 或 AssemblyLoadContext（官方可选模块走独立进程，主程序内部无需 ALC）。

---

## 11. 潜在迁移风险（摘要，详见 stage 1 `risk-assessment.md`）

| # | 风险 | 依据 | 等级 |
|---|---|---|---|
| R1 | WebView2 同源 iframe 隔离强度未知：模块页与宿主前端同属 `app.local`，可能触达宿主桥 | §6.4；技术文档 §15 A.1 | 高（安全）→【待验证】实机 |
| R2 | 数据目录策略不一致：现有 `%APPDATA%\HeyueGal`（Roaming）vs 指南建议 `%LOCALAPPDATA%/HeyueGal` → 迁移需兼容旧数据 | `AppSettings.cs:90-111` | 中→【待确认】 |
| R3 | v1.0 用户配置/数据兼容：任何字段删除/重命名都会破旧配置；当前 `SettingsStore.Load` 只做加字段式迁移 | `AppSettings.cs:113-140` | 高（必须只增不改） |
| R4 | 测试缺口：无单测、无 CI、WebView2 实机未验收（B19 清单 00:44 才产出） | §9-7；`WebView2实机测试清单.md` | 高 |
| R5 | 包来源与完整性：无签名体系；sha256 只证明完整不证明来源 | 技术文档 §15 | 中 |
| R6 | 双份前端同步成本：新增模块页/管理页要在 `ui-mock.html` 同步 → 漂移风险放大 | 问题小本子 #9 | 中 |
| R7 | 工程化缺口：无 .sln / 无 CI / 发版脚本在 `.workbuddy/tmp` 未入库 | §9-13、9-10 | 中 |
| R8 | 行号漂移：本文档基于 01:44 快照，后续改动需按「文件+符号名」重定位 | 说明 | 低 |

---## 12. 尚待验证的问题 / 需要人工确认的事项

### 12.1 【待验证】（代码/静态阅读无法确认，需实机或实测）

1. WebView2 中同源 iframe 内 `chrome.webview` 的可达性与实际隔离强度（R1）。
2. `SetVirtualHostNameToFolderMapping("app.local", AppPaths.WebRoot)` 的 `WebRoot` 实际路径；能否直接以 `%APPDATA%\HeyueGal` 作为映射根（挂 `modules\<id>\web`）→ 需实机打印/截图确认。
3. `Analyzer` 内部规则表是否已含具体引擎识别（KiriKiri/RenPy 等）——本次未逐行读 `Analyzer`（`Core.cs:1101` 起 ~200 行）。
4. `tools\` 目录精确文件清单/版本（7zip 版本、ssefenc、jre、wordlist 词条数）。
5. 评分接口线上可达性（本机 HTTP 000，问题小本子 #2）。
6. >4 GB ZIP64 实盘、AES+ZIP64 组合样本（未测试）。
7. 题库 3 个 fail 样本的确切归因（协作板判定为「题目性质」：10 需真密码、9 仅模板、3/5 纯文本——未逐题复核）。
8. `settings.json` 新增字段后回到旧版的读回行为（理论 JSON 忽略未知字段，未实测）。
9. 界面在 WebView2 实机下的全部前端行为（B19 清单 00:44 产出，尚未勾选执行）。
10. 本机 `raw.githubusercontent.com` 直连不通 / Pages 404 对模块清单下载源的影响（问题小本子 #1）。

### 12.2 【待确认】（需要老板/顾问决定）

1. 数据目录：**保持 `%APPDATA%\HeyueGal`** 还是迁 `%LOCALAPPDATA%\HeyueGal`（指南建议后者；迁移成本 + v1.0 兼容）。
2. 是否补 `.sln` 与单元测试工程/CI（阶段 2 前？）。
3. `docs/architecture/` 的落点：本文件同时放在 工作区 `docs\architecture\` 与 `.ghrepo\docs\architecture\`（仓库内，未跟踪），是否以 `.ghrepo\docs\architecture\` 为唯一权威位置。
4. 阶段 1 的五份文档是否直接写入 `docs/architecture/`（指南路径）并替代工作区根目录现有的 6 份早期分册（`模块化架构方案.md`），还是保留两者。
5. 模块 manifest 字段沿用指南列表（id/name/version/minHostVersion/maxHostVersion/apiVersion/publisher/dependencies/permissions/entry + 文件清单/哈希）与现有 `module-api.md` 草案字段的对齐。
6. 是否允许阶段 1 开始前先做最小实测（如：确认 WebView2 映射根与 iframe 隔离）——这需要动实验代码/实机，超出「阶段 0 只读」。

### 12.3 缺失信息（仓库里没有的）

- 无 `.sln`；无 tests 目录；无 CI 配置文件；无 LICENSE 之外的第三方清单之外的法务文件确认（许可口径见 README/LICENSE）。
- `.ghrepo` 之外的「GitHub Release 线上状态」本次未联网核对（不臆测）。

---

## 13. 现有测试、构建与发布流程（事实）

| 环节 | 现状 | 证据 |
|---|---|---|
| 构建 | `dotnet build -c Debug`（或指定 csproj）；`ExternalResources=true` + `dotnet publish` 出外部资源版；A 每次登记「编译 0 错误」 | 协作板六；A12 登记 |
| 回归 | `--cli` 题库（11 样本）`SUMMARY ok=8 fail=3 total=11`（A1–A12 每次改动后复跑「不变」） | 协作板六；`CliRunner.cs:6` |
| 前端检查 | `node --check`（app.js + mock 内联）；无头 Chrome `dump-dom` 断言；截图 `.workbuddy/tmp/c-verify/b9..b18`（43 文件） | 协作板六；B 留痕 |
| 实机验收 | **未做**；清单 `WebView2实机测试清单.md`（19,309 B，00:44 产出）待勾选 | 文件存在 |
| 发布产物 | `release\合月亭GAL工具箱-v1.0-win-x64.zip` 107,922,650 B，sha256 `7e98dcb2…4471`；`publish_new\`（exe 67,090,284 B + resources.pak 38,243,699 B，154 条目） | 协作板六 A12；文件 mtime |
| 仓库同步 | A13 完成：`.ghrepo` 同步 16 文件改动 + 4 未跟踪文档（+2580/−337），仓库内 build/CLI 复验记录在 `release\RC-同步验证记录.md` | 01:44 git status 只读核查 |
| 推送/Release | **未做**（等老板授权） | 协作板七 v5-17 |

---

## 14. 结论与下一步

1. 阶段 0 完成：本文件为唯一交付物；**未修改任何项目代码**，未 commit/push/发布。
2. 事实层面：现有 v1.0+ 功能代码可全部复用（解包/恢复/分析器/前端/卸载器），模块化需要新增 Module Host / 模块管理 / 动态导航 / 数据清单四件套；核心无需拆进程、无需重写。
3. 悬而未决 10 项【待验证】+ 6 项【待确认】已列于 §12，等待老板/顾问确认。
4. **暂停**：等确认后再进入阶段 1（产出 `docs/architecture/` 下 `architecture-proposal.md`、`module-api.md`、`module-lifecycle.md`、`migration-roadmap.md`、`risk-assessment.md`，按本指南 11 问与结构要求重写/对齐；工作区根目录现有的早期 6 份分册作废或降为参考，由老板定）。
