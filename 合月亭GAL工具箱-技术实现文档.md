# 合月亭｜GAL工具箱 v1.0 — 技术实现文档

> 本文档用于向其他 AI / 评审者说明本软件的技术原理、模块划分、关键算法与当前局限。
> 编写依据：仓库当前源码（.NET 8 WPF 宿主 + WebView2 前端 + 内置二进制内核），行号引自当前版本，若后续有改动可能漂移。

---

## 0. 一页纸摘要

- **是什么**：面向 Galgame 资源「解压 / 解密 / 运行环境」「密码恢复」「文件分析」的一体化 Windows 桌面工具。v1.0，仅支持 Windows x64。
- **核心交互**：用户只拖入一个文件，程序按**文件头魔数**识别真实格式，逐层剥离 / 解密 / 解包，直到没有可继续处理的归档层；全过程不要求用户理解格式、分卷、加密方式。
- **宿主**：.NET 8 WPF（无边框窗口）承载 WebView2，界面是纯 HTML/CSS/JS（无框架），通过 `postMessage` JSON 协议与 C# 通信；界面不可用时同一份 HTML 可在浏览器里以演示模式运行。
- **内核**：全部随程序分发——自研 ZIP（ZipCrypto / WinZip AES 解包、ZIP64 基础支持、文件名编码）、自研 LZ4 帧解码器、图种/OLE 拆包、分卷合并、分析器、密码恢复引擎；外部二进制只保留 3 个：`7z.exe`（RAR4/5、7z、BZIP2、XZ、ZSTD）、`ssefenc.jar` + 精简 JRE（S.S.E./ENC 解密）。GPU 模式在检测到本机 `hashcat.exe` 时桥接调用（可选）。
- **分发**：自包含单文件发布；另有「外部资源」打包形态 `resources.pak`，首次启动时释放到 `%APPDATA%\HeyueGal\{wwwroot,engine}` 并自删资源包，使程序目录在首次运行后变小。附带 WinForms 卸载工具（按 `appfiles.txt` 清单校验，目录内有非本工具文件时禁用自动删除）。
- **代码规模（约）**：宿主 C# ≈ 4,500 行（其中 `Core.cs` 1,782 行）、前端 `index.html` 1,198 行 + `app.js` 1,579 行、卸载工具 222 行；设计稿 `ui-mock.html` 约 1,800 行。

---

## 1. 产品定位与设计约束

1. **一层入口**：不做嵌套式工具栏或人工选格式。格式识别、分卷、图种、OLE 打包、ZipCrypto、LZ4、ENC、RAR/7z 等全部由同一条流水线自动处理。
2. **内置优先**：解压、S.S.E. 解密、Java 运行时全部内嵌；报错文案不出现第三方软件名。
3. **密码恢复对标 ARCHPR**：字典 / 掩码 / 暴力 / 规则变换 / 断点续跑 / 多线程；RAR5 哈希内置提取（用户无需准备哈希文件）。
4. **自包含**：目标机器不要求预装 .NET 或 Java；首次运行释放资源。
5. **可解释的文件分析**：分析页用「思维导图 + 分步推理」形式展示识别过程，默认完整深度（旧的简单/深度两档已收敛为单一默认深度）。
6. **UI**：PCL 风格暗色界面、三套预设主题 + 自定义背景裁切（5:3）、窗口默认锁定 5:3 可取消、原生重绘站点导航与离线 Wiki。

---

## 2. 技术栈与交付形态

| 层 | 技术 | 说明 |
|---|---|---|
| 宿主 | C# / .NET 8 (`net8.0-windows`) / WPF | 窗口、WebView2、所有业务逻辑 `Services/*` |
| 界面 | 原生 HTML + CSS + JavaScript | 单页，无构建工具；`wwwroot/index.html`（内联 CSS）+ `wwwroot/app.js` |
| Web 容器 | Microsoft.Web.WebView2 1.0.* | 虚拟域名 `https://app.local` 映射到本地 `wwwroot` |
| 编码支持 | System.Text.Encoding.CodePages 8.0.0 | `GBK`/CP936（ZIP 文件名与 OEM 密码） |
| 解压内核 | 内置 `7z.exe` + `7z.dll` | RAR4/RAR5/7z/BZIP2/XZ/ZSTD |
| ENC 解密 | 内置 `ssefenc.jar` + JNI DLL + `pwsr_model.bin` + jlink JRE | 模块 `java.base, java.desktop, java.logging`（约 47 MB） |
| 词表 | 内置 `wordlist.txt` | 147 条常见口令 |
| 卸载工具 | WinForms 单 exe（`卸载工具.exe`） | 独立项目 `src/HeyueGalUninstall` |
| 发布 | 自包含单文件（可按 `ExternalResources=true` 拆出资源包） | `win-x64`，见第 13 节 |

**进程模型**：单进程（`HeyueGalToolbox.exe`）+ 若干临时子进程（7z、java、hashcat、explorer、cmd）。WebView2 自身有独立渲染/GPU 子进程，属运行时正常现象。未见单实例互斥锁。

---

## 3. 仓库与目录

```
src/
  HeyueGal.Toolbox/                 # 主程序
    App.xaml(.cs)                   # 启动入口：日志、临时清理、CLI 分支
    MainWindow.xaml(.cs)            # 窗口、WebView2、拖放注入、消息分发（全部 IPC 动作）、更新检查
    Services/
      Core.cs                       # 格式识别、加密 ZIP、LZ4、分析器、解包流水线、外部内核调用
      RecoveryService.cs            # 密码恢复（ZIP 多线程 / RAR / 选项解析）
      RecoveryExtras.cs             # 规则引擎、续跑存储 RecStore、GPU 桥接 GpuBridge
      Rar5Hash.cs                   # RAR5 加密头解析 → $rar5$ 哈希
      FileInspector.cs              # Logger / AppAssets（资源释放）/ 文件属性与哈希
      EngineLocator.cs              # 内置引擎路径定位
      AppSettings.cs                # 设置模型、AppPaths、SettingsStore
      WikiService.cs                # 内置/缓存 Wiki 加载、同步、HTML 清洗
      RuntimeService.cs             # VC++ / DirectX 检测与安装
      CliRunner.cs                  # --cli 批量回归
    tools/                          # 打进资源包的二进制内核（不进 Git）
    wwwroot/                        # index.html / app.js / wiki-data.json / assets
  HeyueGalUninstall/                # 卸载工具（WinForms）
ui-mock.html                        # 浏览器设计稿（演示模式，不经宿主）
promo.html                          # 宣传页（同步到 GitHub 仓库 docs/index.html）
```

GitHub 仓库 `Cintser/HeyueGal.Toolbox`：源码、`ui-mock.html`、`promo.html`、`docs/`、README、LICENSE（非商用自定义许可，须署名原作者 Cintser，禁止商用）；`tools/` 二进制与 `bin/obj/logs` 被 `.gitignore` 排除。

---

## 4. 总体架构

```
┌──────────────────────────── 浏览器层（WebView2，虚拟源 https://app.local）────────────────────────────┐
│  index.html（结构+CSS+主题变量）  app.js（状态、渲染、事件）                                            │
│    callHost(action,payload) ──► window.chrome.webview.postMessage({id, action, payload})                 │
│    window.chrome.webview 'message' ◄── {id, ok, data|error}  或  {event, data}                           │
└──────────────────────────────────────────────────────┬──────────────────────────────────────────────────┘
                                                       │ C# ↔ JS
┌──────────────────────────────────────────────────────▼──────────────────────────────────────────────────┐
│ MainWindow (WPF)                                                                                         │
│   DispatchAsync(action, payload)  ── 动作分发（init/settings/task/analyze/pw.recover/nav/wiki/update…）   │
│   PostEvent(event, data)          ── 事件推送（task/askPassword/pw.progress/analyze/filesDropped/toast）  │
│   窗口特性：DWM 圆角、5:3 比例锁定、OLE 拖放注入、WebView2 设置、截图钩子                                │
└───────┬───────────────┬──────────────────┬───────────────────┬───────────────┬──────────────────────────┘
        │               │                  │                   │               │
   ExtractionRunner  RecoveryService     Analyzer          WikiService    RuntimeService
   （解包流水线）     （密码恢复）        （分析步骤）       （Wiki）       （运行库）
        │               │                  │
        ├── 7z.exe      ├── RecStore       └── Formats（魔数/熵/尾部ZIP/内嵌归档/HexDump）
        ├── java+ssefenc├── GpuBridge→hashcat.exe
        └── 自研 ZIP/LZ4/图种/OLE/分卷
```

数据存储（全部在用户目录）：

```
%APPDATA%\HeyueGal\
  settings.json         # 设置（camelCase，缩进）
  wiki-data.json        # Wiki 缓存（同步后写入）
  recover\<sha1>.json   # 密码恢复断点 {Key, Next, Tries}
  wwwroot\              # 从资源包/嵌入资源释放出的界面
  engine\               # 释放出的内核：7zip\ ssefenc\ wordlist.txt
  WebView2\             # WebView2 用户数据目录
<程序目录>\logs\yyyy-MM-dd.log   # 运行日志
```

---

## 5. 资源与部署模型

### 5.1 两种构建形态

- **默认（嵌入）**：`wwwroot/**` 与 `tools/**` 以 `EmbeddedResource` 编入程序集（`LogicalName` 分别为 `wwwroot/…`、`tools/…`）。运行时 `AppAssets.ExtractWebRoot()/EnsureEngines()` 按前缀读取资源流写入 `%APPDATA%\HeyueGal\wwwroot|engine`，以 `.stamp`（`版本号 + 主 exe 最后写入时间 Ticks`）判断是否需要重建。
- **外部资源（`-p:ExternalResources=true`）**：不嵌入，改为在程序目录放一个 ZIP 形态的 `resources.pak`（条目同样以 `wwwroot/`、`tools/` 开头）。

### 5.2 首次启动释放 `resources.pak`（`FileInspector.cs: AppAssets.TryInstallFromPack`）

1. 查找 `AppContext.BaseDirectory\resources.pak`，不存在则回退嵌入资源逻辑。
2. 计算 `token = "pack-" + SHA256(pack)`。
3. 若 `wwwroot\.stamp` 与 `engine\.stamp` 均等于 token 且关键文件（`index.html`、`engine\7zip\7z.exe`）存在 → 视为已安装，跳过解压。
4. 否则删除旧 `wwwroot`/`engine` 目录并重建，遍历 ZIP 条目：`wwwroot/*` → `DataDir\wwwroot`，`tools/*` → `DataDir\engine`（其余路径忽略），写 `.stamp`。
5. 无论是否需要解压，最后 `File.Delete(pack)`（失败则吞掉异常），并置进程内状态位，后续调用直接返回。
6. 启动时 `CleanupLegacyLoose()` 会删除程序目录下的 `wwwroot`、`tools`（旧版遗留的散文件）；`CleanupTemp()` 清理 `%TEMP%\heyue_*` 中 1 小时前的临时文件。

> 评鉴提示：stamp 只用于判定「是否需要重装」，不是安全校验；pak 完整性没有签名验证。若程序目录对普通用户不可写（如装在 `Program Files`），删除 pak 与写 logs 会静默失败（均被 try/catch 吞掉）。

### 5.3 卸载工具（`src/HeyueGalUninstall/Program.cs`）

- 读取同目录 `appfiles.txt`（构建目标 `BundleUninstaller` 在 Build 后生成，列出输出目录内除 `appfiles.txt` 外的全部文件）。
- 递归列出自身目录文件，`logs\*` 与清单内文件视为合法；其余为「不明文件」。
- 有不明文件：红字提示、禁用「卸载并删除本工具」，只能手动删整个文件夹；仍可点「清理注册表与用户数据」。
- 清理项：`%APPDATA%\HeyueGal` 整目录删除 + `HKCU\Software\HeyueGal`、`HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\HeyueGalToolbox`（本工具正常运行时并不写这两处注册表，属于为未来安装器预留的清理位）。
- 卸载动作：确认后清理用户数据，再启动隐藏的 `cmd.exe /c timeout /t 2 /nobreak >nul & rmdir /s /q "<目录>"` 完成自删（因运行中 exe 无法删除自身目录）。

### 5.4 命令行模式（`App.xaml.cs: OnStartup`，不创建窗口）

| 参数 | 作用 |
|---|---|
| `--rarhash <rar> <out>` | 输出 `Rar5Hash.Extract` 结果或 `NULL` |
| `--recover <file> <out> [dict\|mask <mask>\|brute <charset> <min> <max>]` | 跑一次密码恢复，写 `found=… password=… tries=… msg=…` |
| `--cli` / `--selftest <in> <out> [result]` | 对文件或目录逐个跑解包流水线，自动用「文件名猜测候选的第一个」应答密码询问；检查输出目录 `*.txt` 是否含「提取成功」；写 `_cli_result.txt`，全成功退出码 0 |

---

## 6. 宿主—前端通信协议（`MainWindow.xaml.cs: OnWebMessage / DispatchAsync`）

### 6.1 报文格式

- 前端 → 宿主（请求）：`{ id: number, action: string, payload: object }`（`callHost()` 递增 id 并挂在 `pendingReqs`）。
- 宿主 → 前端（响应）：`{ id, ok: true, data }` 或 `{ id, ok: false, error }`。
- 宿主 → 前端（事件）：`{ event: string, data }`。
- 未知 action 返回错误「未知操作：xxx」；每个 action 写一行日志 `action <name>`。
- **协议版本预留（B22，阶段 2B 前端接缝）**：`callHost(action, payload, protocolVersion)` 默认 `protocolVersion=1`，全部既有调用点（57 处）仍发 v1 旧信封 `{id, action, payload}`（不带 `protocolVersion` 字段）；显式传 `>=2` 时发 v2 请求信封 `{type:"request", protocolVersion, requestId, action, params}`，响应侧识别 `{type:"response", requestId, status:"ok"|"error", data, error:{code,message}}`（错误对象挂 `.code`）；事件 `{type:"event", protocolVersion:2, event, data}` 与 v1 事件共用 `event/data` 字段解析。契约见 `docs/architecture/module-api.md` v1.1 §1。

### 6.2 请求动作（前端已使用的全部 action）

| action | payload | 返回 / 说明 |
|---|---|---|
| `init` | – | `{version:"1.0", settings:{theme,aspectLocked,outputDir,rememberPassword,autoCheckUpdate,autoSyncWiki,updateRepo,customBg,afterAction}, wiki, runtime, engines}` |
| `window` | `{op: min\|max\|close\|drag}` | 最小化/最大化切换/关闭/无边框拖拽 |
| `settings.save` | 任意上述设置字段 | 逐字段更新并落盘；`aspectLocked` 变化时立即调整窗口并 toast |
| `pickFile` | – | 多选文件对话框，返回路径数组 |
| `pickFolder` | – | 文件夹选择 |
| `task.start` | `{path}` | 校验输出目录（未设置返回 `{ok:false, code:"NO_OUTPUT_DIR"}`）；生成 8 位 taskId、建 CTS，后台 `Task.Run(ExtractionRunner.RunAsync)`；完成后按 `AfterAction` 打开输出目录 |
| `task.cancel` | `{id}` | 取消对应 CTS，并放行挂起的密码等待 |
| `password.answer` | `{value}` | 结束 `askPassword` 等待（`null` = 用户取消） |
| `task.open` | `{path}` | 用 explorer 打开目录 |
| `analyze.start` | `{path}` | 启动 `RunAnalysisAsync(path, "deep")`（固定深度） |
| `analyze.cancel` / `analyze.answer` | `{go}` | 取消分析 / 回答「是否继续分析」 |
| `analyze.hex` | `{path, offset, count}` | 十六进制转储（count 夹在 16–4096，默认 512） |
| `file.props` / `file.hash` | `{path}` | 详细属性行 / SHA-256 |
| `open.external` | `{tool:"folder", path}` | 在资源管理器中定位文件或打开目录 |
| `pw.recover` | `{path, options}` | 见第 8 节；运行期以 `pw.progress` 事件回报 |
| `pw.recoverCancel` | – | 取消恢复 CTS |
| `nav.fetch` | – | 宿主 GET `https://heyue-org.github.io/web/assets/nav-pages/data.json`（20 s 超时） |
| `nav.ratings` | `{keys:[...]}` | 宿主 POST `https://heyue-rating-worker.heyue-rating-api.workers.dev/ratings`，body `{"keys":[...]}`（15 s 超时） |
| `runtime.scan` / `runtime.install` | `{key}` | 见第 10 节 |
| `wiki.sync` | – | 拉取设置中的 Wiki 源，写缓存并返回 |
| `update.check` / `update.download` | `{url}` | 见第 10 节；download 仅用系统浏览器打开地址 |
| `open.archpr` | `{path}` | **历史遗留**：前端已无入口；宿主仍保留，`EngineLocator` 还有硬编码兜底路径 `F:\备用工具\ARCHPR.exe` |
| `module.list` | `{}` | `{modules:[{id,name,version,state,runtime,icon,navOrder,webEntry,runtimeState,error}]}`（B24 前端用于模块管理页；`error` 为字符串错误码，可为空串） |
| `module.install` / `module.update` | `{id}` | `{ok,state,error?}`；异步进度经 `moduleState` 事件，失败态 `install_failed` / `update_failed` + `error` 错误码 |
| `module.uninstall` | `{id,purgeData?}` | `{ok,state,error?}`；前端默认 `purgeData:false`（保留 `data/`） |
| `module.setEnabled` | `{id,enabled}` | `{ok,state,error?}`；启用失败回 `installed` + `error`（如 `module_start_failed`） |
| `module.checkUpdate` | `{}` | `{updated,modules:[{id,name,description,version,latestVersion,installedVersion,size,icon,runtime,publisher,navOrder,webEntry,state,updateAvailable,error}],registryUpdated}` 或 `{error}`；**前端当前未调用**（B24 按任务只用 `module.list`；字段差距见 §14.3 备注） |

### 6.3 事件（宿主 → 前端）

| event | data | 前端处理 |
|---|---|---|
| `task` | `TaskSnapshot` | 更新任务卡（状态/进度/日志/层列表） |
| `askPassword` | `{file, layer, path}` | 打开密码弹窗；`path` 用于「破解密码」按钮 |
| `pw.progress` | `{tries, speed, current, msg}` | 更新破解进度文案（次数/速率） |
| `analyze` | `{type: status\|leaf\|ask\|done, branch, text}` | 驱动思维导图逐步展开 |
| `filesDropped` | `{paths:[]}` | 当前页为分析页 → 填入并开始分析；否则 → 启动解包任务 |
| `toast` | 字符串 | 轻提示 |
| `moduleState` | `{id,state,progress?,error?,runtimeState?}` | 模块管理页实时更新：`handleModuleStateEvent` 更新内存中对应模块的 state/progress/error，按终态清理进度、同步导航页注册/注销，重绘卡片并尽量保持焦点；未知 id 触发一次 `module.list` 刷新（B24） |

---

## 7. 解包流水线（核心）

### 7.1 文件头识别（`Core.cs: Formats.Detect`）

只读取前 512 字节做魔数匹配，顺序与判定：

| 格式 | 判据 |
|---|---|
| ENC（S.S.E.） | 前 5 字节 `SSEFE`，或前 4 字节 `ENC1`/`ENC0` |
| PNG / JPEG / GIF / BMP / WEBP | 标准签名（PNG 8 字节、JPEG `FF D8 FF`、GIF87a/89a、`BM`、`RIFF….WEBP`） |
| OLE 复合文档 | `D0 CF 11 E0 A1 B1 1A E1` |
| ZIP | `PK` 且第 3–4 字节为 `03 04`/`05 06`/`07 08` 组合（即 `PK\x03\x04`、`PK\x05\x06` 等） |
| RAR4 / RAR5 | `Rar!\x1A\x07` + 第 7 字节 `0x01` 为 RAR5，否则 RAR4 |
| 7z | `37 7A BC AF 27 1C` 前 4 字节 `37 7A BC AF` |
| GZIP / BZIP2 / XZ / ZSTD / LZ4 | `1F 8B` / `BZh` / `FD 37 7A 58 5A 00` / `28 B5 2F FD` / `04 22 4D 18` |
| TAR | 偏移 257 处为 `ustar`（需 ≥262 字节） |
| PE | `MZ` |

辅助：`Entropy(byte[])`（香农熵，属性面板与分析步骤使用）、`ExpectedExt(fmt)`（后缀与魔数是否一致的对照表）。

### 7.2 主流程（`ExtractionRunner.ProcessAsync`，递归参数 `depth`，上限 5）

`RunAsync(path, outputDir, push, askPassword, ct, taskId)`：建 `TaskSnapshot`（Id/File/Status/Progress/Log/Error/OutputDir/SourcePath/Layers[]），`ProcessAsync` 完成后若 `Layers.Count==0` 报「未识别为压缩 / 加密容器，未产生输出」，成功置 `done/100%/已输出至 …`；`OperationCanceledException` → `failed` + `Error="已取消"`；其它异常 → `failed` + 异常消息。

`ProcessAsync(src, outDir, depth, …)` 的判定顺序：

1. **分卷合并**（`TryCombineVolumes`）：文件名匹配 `^(.+)\.(\d{3})$` 或 `^(.+)\.part(\d+)\.(rar)$`（不区分大小写）。要求 `<前缀>.001` 或 `<前缀>.part1.rar` 存在，连续打包 001、002… 直到断号；至少 2 卷才合并。合并到 `%TEMP%\heyue_vol_<guid>_<name>.bin`，写层「分卷合并（N 卷）」，递归处理后删除临时文件。
2. 读 512 字节 → `Formats.Detect`。
3. **图种**：图片类且 `FindTrailingZip` 找到尾部 ZIP → 层「图种拆分」，`CarveTrailingZip` 把 `[start, EOF)` 复制为临时 `.zip`，递归。
4. `switch (fmt)`：

| 分支 | 处理 |
|---|---|
| OLE | 层「PPT / Office 打包」→ `FindEmbeddedZip` 扫描内嵌 ZIP → 递归；找不到即抛错 |
| ZIP | 层「ZIP 解包」→ `ExtractZipAutoAsync`（见 7.5）→ `RecurseAsync` |
| GZIP | `GZipStream` 解到 `outDir\<去扩展名>`，再对该输出在 `…_unpacked` 子目录继续 `ProcessAsync` |
| TAR | `System.Formats.Tar.TarReader` 逐条落盘（校验路径前缀），再 `RecurseAsync` |
| LZ4 | 自研 `Lz4.DecompressFrame` 解到 `outDir\<去扩展名>`，再对输出继续 `ProcessAsync` |
| ENC | 层「ENC 解密（S.S.E.）」→ `askPassword(file, "ENC")`；用户取消 → 取消异常（任务显示已取消）；否则 `TrySsefDecryptAsync`，对每个新产出文件，若魔数为归档则递归 |
| RAR4/RAR5/7z/BZIP2/XZ/ZSTD | 层「XX 解包」→ `TryExternalAsync`（7z）；RAR 失败且错误以「内核执行失败」开头 → 询问「RAR 密码」→ 带密码重试一次；成功后 `RecurseAsync` |

5. **`RecurseAsync(outDir, depth)`**：只扫描 `outDir` 顶层文件（非递归）；若魔数为归档、或图片带尾部 ZIP，且文件名不以 `heyue_` 开头，则在 `outDir\<原名>_unpacked` 继续 `ProcessAsync(depth+1)`。深度达到 5 停止。

**进度模型**：`Bump(add)` 每次加少量进度并封顶 92；外部内核按 `-bsp1` 输出的百分比回调 `basePct + pv*0.14`（封顶 95）并更新日志 `"XX 解压中 {pv}%"`；全部完成置 100。

**取消**：所有循环/等待点检查 `ct`；`TryExternalAsync` 用 `CancelAfter(2 分钟)` 联动，取消或超时会 `Kill(true)` 子进程。

### 7.3 外部内核调用细节

- **7z**（`TryExternalAsync`）：
  参数 `x -y -bsp1 [-p"密码"] -o"outDir" "src"`；`UseShellExecute=false`、`CreateNoWindow`、重定向三路流并关闭 stdin（避免挂起）。读取 stdout 逐行解析 `%` 给进度回调。退出码 `0` 或 `1` 视为成功。失败时记录 `engine fail: exit=…`（截取 stdout/stderr 末尾 400 字符入日志）并返回「内核执行失败：退出码 N（可能是密码保护、分卷缺失或文件损坏，详情见 logs）」。超时（2 分钟）时若外部 ct 未取消 → 返回「内置内核超时」。
- **S.S.E.**（`TrySsefDecryptAsync`）：
  `java.exe -Djava.library.path="<jar 目录>" -Dfile.encoding=UTF-8 -jar ssefenc.jar dec --password "<pw>" -o "<outDir>" "<src>"`，工作目录为 jar 目录；等待 20 分钟；`ExitCode==0` 且 `outDir` 出现新文件才算成功；stderr/stdout 末尾 300 字符写日志。参数以整串 `Arguments` 拼接，密码含 `"` 时存在转义风险。

### 7.4 图种与 OLE 的扫描算法

- **`FindTrailingZip(path, out start)`**：读文件最后 `min(65557, len)` 字节（EOCD 最大窗口）；从倒数第 22 字节向前找 `PK\x05\x06`；`eocdAbs = len - window + eocd`；取 EOCD 中 `cdSize`、`cdOffset`，计算候选起点 `candidate = eocdAbs - cdSize - cdOffset`（自解压前缀偏移量）；若 `candidate>0`、该处 4 字节为 `PK\x03\x04`、且 `ZipOpensAt(candidate)`（用 `SubStream` 在 `FileStream` 上开 `ZipArchive` 且条目数 >0）→ 命中。否则回退：在 `cdStart` 之前最多 4 MB 范围从后向前搜索 `PK\x03\x04`，取第一个能 `ZipOpensAt` 的位置。返回值语义为 EOCD 绝对偏移，`start` 为 ZIP 起点。
- **`HasEmbeddedArchive`**：读前 64 MB，从偏移 2 起分别找 `Rar!\x1A\x07`、`PK\x03\x04`、`37 7A BC AF 27 1C`，取偏移最小者，输出类型名。
- **`FindEmbeddedZip`**：读前 64 MB，依次尝试每个 `PK\x03\x04` 位置构造 `MemoryStream` + `ZipArchive`；首个能解析且至少含一个带文件名条目的位置即命中，再把该位置到 EOF 复制为 `%TEMP%\heyue_ole_<guid>.zip`。仅验证中心目录可读，不做 OLE 流级解析。

### 7.5 内置 ZIP 引擎（`Core.cs: ZipCryptoExtractor` 等）

**条目读取 `ReadEntries`**：自解析 EOCD 与中央目录（签名 `PK\x01\x02`，46 字节固定头）：Flags、Method、CRC32、CompSize、UncompSize、LocalOffset、`TimeCheck = (modTime>>8)&0xFF`、Name。再按 LocalOffset 读本地文件头（30 字节）得到 `DataOffset = LocalOffset + 30 + 本地文件名长 + 本地 extra 长`。Method==99 时解析本地 extra 字段中的 `0x9901`（WinZip AES）取 `AesStrength`。`RawName` 以 Latin1 保存（供 ASCII token 猜测）。

**文件名解码 `DecodeName`**：flags bit11（0x800）为 UTF-8；否则先严格 UTF-8（`throwOnInvalid`）失败再回退 CP936（GBK），再失败回退宽松 UTF-8。

**ZipCrypto 算法**（经典 PKWARE 流密码）：三个 32 位密钥初值 `0x12345678/0x23456789/0x34567890`；每字节 `Update(c)`：`k0 = crc32(k0 ^ c)`，`k1 = (k1 + (k0 & 0xFF)) * 134775813 + 1`，`k2 = crc32(k2 ^ (k1 >> 24))`，CRC 表为 `0xEDB88320` 反射表；解密字节 `temp = (k2 | 2) & 0xFFFF; p = c ^ ((temp*(temp^1))>>8); Update(p)`。
**密码字节**：默认 UTF-8；勾选 OEM 时按 CP936（GBK）编码。

**判定（避免 1/256 误报）**：
- `CheckPassword`：只解密数据区前 12 字节，比较第 12 字节与 `(Flags & 8) ? TimeCheck : (Crc>>24)`（快速筛）。
- `TryExtract`：解密全部压缩数据，校验第 12 字节、拒绝 `Flags & 8`（数据描述符/流式）条目；Method 0 直接取 12 字节之后，Method 8 用 `DeflateStream` 解压；再校验 `payload.Length == UncompSize` 且 `Crc32(payload) == Crc`。只有全过才返回明文。解包与恢复共用它：恢复时 ZipCrypto 命中条件为 `CheckPassword && TryExtract`。

**WinZip AES 校验 `AesCheckPassword`**（仅密码验证，不产出明文）：`saltLen = 8 + 4*(strength-1)`（8/12/16），`keyLen = 16 + 8*(strength-1)`（16/24/32）；读 `saltLen + 2` 字节（2 字节为密码校验值）；`PBKDF2-HMAC-SHA1(password, salt, 1000 iter, keyLen*2+2)`，先比对派生的后 2 字节；再读 `encLen = CompSize - saltLen - 2 - 10` 字节密文与 10 字节 HMAC，用 `derived[keyLen .. keyLen*2)` 作 HMAC-SHA1 密钥覆盖密文计算并比对前 10 字节。

**自动解包 `ExtractZipAutoAsync`**：
1. `ReadEntries`；若不存在 `(Flags & 1)` 的条目 → `ExtractZipEntriesPlain`（Store/Deflate 手工解，Method 99 记日志跳过），若 entries 为空则回退 `ZipFile.OpenRead`（`ExtractZipPlain`）。
2. 有加密条目：生成候选密码列表（先对每个条目名做 `PasswordGuesser.FromText`，再做 `FromAsciiTokens`，最后对压缩包文件名做 `FromFileName`，全程去重）。用 **`entries[0]`** 作为验证对象顺序尝试 `TryExtract`。
3. 未命中则循环弹出密码框，用户输入后只测这一个候选；用户取消 → 抛取消异常（任务显示已取消）；密码错误时层详情显示「密码错误」并继续询问。
4. 找到密码后逐条解密写出：加密条目走 `TryExtract`，明文条目现场读 Store/Deflate；每条都做 `GetFullPath` 前缀校验，越界直接抛「压缩包包含非法路径」。返回「N 个条目 · ZipCrypto 已解密」。

> 能力边界（重要，2026-12-29 A1/A2 后）：内置引擎**解包** Store/Deflate 的 ZipCrypto（以及未加密 ZIP）与 WinZip AES（AE-1/AE-2，`TryExtractAes`：PBKDF2→AES-CTR→HMAC→Store/Deflate→CRC；CTR 密钥流用 `CreateEncryptor`、计数器 little-endian 初值 1；0x9901 原始方法为 0 时回退外层 `Method`、CRC 为 0 时不校验），并支持基础 ZIP64（EOCD64/locator + 中央目录 extra `0x0001`）。不支持：数据描述符（Flags&8）的加密条目、Deflate64/BZip2/LZMA 等压缩方法。`ExtractZipAutoAsync` 固定用 `entries[0]` 验证密码，若第一条目未加密则会出现「密码永远错误」的逻辑缺陷（仍存在）。

### 7.6 内置 LZ4 帧解码（`Lz4.DecompressFrame`）

- 校验魔数 `0x184D2204`；解析 FLG/BD，按标志跳过 8 字节内容长度、4 字节字典 ID，读 1 字节头校验（不校验）。
- 循环读取 4 字节块头：`0` 结束；`0xFFFFFFFF` 判为不支持的独立块并抛错；bit31 为未压缩标志，低 31 位为块长；未压缩直接写出，压缩则 `DecompressBlock`：token 高 4 位 literal 长度（15 时续读 255 累加）、复制字面量、读 2 字节小端偏移、低 4 位 match 长度（15 时续读、再 +4），从输出缓冲回拷（允许重叠复制）。
- 按 FLG 跳过块校验和（0x10）与内容校验和（0x04）各 4 字节；不做 xxHash 校验，不支持 legacy/可跳过帧。

### 7.7 路径安全

- TAR、ZIP 明文/加密条目均在写盘前做 `Path.GetFullPath(Path.Combine(root, …))` 并以 `root + 分隔符` 前缀比较，越界抛出或跳过（ZIP 加密路径抛异常，明文路径记日志跳过，TAR 跳过）。
- 7z 输出路径由 7z 自身控制，本程序不二次校验。

---

## 8. 密码恢复（自研，对标 ARCHPR）

入口 `RecoveryService.Recover(path, opt, progress, ct)`：`Mode=="gpu"` → `GpuBridge`；ZIP → `RecoverZip`；RAR4/5 → `RecoverRar`；其它格式返回「当前支持 ZIP（ZipCrypto / WinZip AES）与 RAR 的密码恢复」。

### 8.1 选项模型（`RecoverOptions`）

`Mode(dict|mask|brute|gpu)`、`WordlistPath`、`Mask`、`Charset`、`MinLen/MaxLen(1..20)`、`Threads(1..64)`、`StartFrom/EndAt`（同长度时限定区间）、`DictStartLine`、`SmartMutations`、`CasePerms`、`Oem`、`RulesText`、`AutoSave`、`HashFilePath`（前端已移除，保留字段）、`Rules`。

前端攻击类型已不再用独立分段按钮，而是按当前页签推断模式：「字典」→ dict；「范围」→ 填了掩码则 mask，否则 brute；「长度」→ brute；「选项」沿用上一个页签的模式。

### 8.2 候选空间（`BuildSpace` → `Space.At(idx)`）

统一用 `long idx ∈ [0, Total)` 表示候选，三种空间共用同一套多线程调度与续跑坐标：

- **dict**：`LoadDictionary` 生成有序去重列表。顺序：① 压缩包文件名猜测候选（`PasswordGuesser.FromFileName`）；② 用户词表（若存在）；③ 内置 `engine\wordlist.txt`。逐行从 `DictStartLine` 起 trim 后加入；若 `SmartMutations || Rules`：另加原词全大写/全小写/首字母大写，以及追加后缀 `0..9, 00, 11, 66, 88, 99, 123, 1234, 2024, 2025, 2026, !`；若 `CasePerms` 且字母数 1..10：展开全部 `2^n` 种大小写组合；最后解析 `RulesText`（按行，`#` 开头忽略），对「规则应用前的列表快照」逐词套 `RuleEngine.Apply` 追加（规则对规则产物不二次应用）。
- **mask**：`MaskTotal` 将掩码解析为槽位数组：`?d` 数字、`?l` 小写、`?u` 大写、`?s` 符号（空格+ASCII 标点）、`?a` 小写+大写+数字，其它 `?x` 视为字面量 x，普通字符为单元素槽。总数做上溢保护（超过 `10^12 / 槽长` 封顶 `long.MaxValue`）。`MaskAt(idx)` 按混合进制从末槽向前取字符（末位变化最快）。
- **brute**：字符集去重；长度区间 `[min, max]` 每档计算 `|charset|^len` 与累计偏移（溢出保护为 `long.MaxValue/2`）；`StartFrom`/`EndAt` 等长且字符合法时，把区间折算为「固定长度 Range」模式：`RangeOffset=a0`，`Total=b0-a0+1`，`At(idx)` 直接按 `a0+idx` 做进制展开；否则按长度桶定位后进制展开。

### 8.3 多线程调度与续跑（`RecoverZip`）

1. 取第一个加密条目为目标；`aes = target.IsAes`。
2. `key = RuleEngine.Key(opt)` = SHA1(模式|掩码|字符集|长度|词表路径|起始行|Smart|CasePerms|Oem|StartFrom|EndAt|RulesText|Rules) 十六进制。`AutoSave` 开启时 `RecStore.Load(path, key)`：仅当 Key 相同且 `0 < Next < Total` 才从 `Next` 续跑。
3. 线程数 `clamp(1..64)`，每线程独立 `FileStream`（共享读，缓冲区 64 KB）。
4. 共享变量 `claimed`（已领取到的位置）由 `gate` 锁保护；每次领取一个 `chunk = 2048` 的区间 `[s0, e0)`；循环内 `Space.At(idx)` 生成候选，命中判断：
   - AES：`AesCheckPassword`
   - ZipCrypto：`CheckPassword && TryExtract`（双重确认，杜绝 1/256 误报）
   命中时 `Interlocked.CompareExchange(ref found, pw, null)` 并取消内部 CTS，其他线程在当前区间结束后退出。
5. 监视循环 `Task.WaitAll(workers, 250ms)`：约每 250 ms 触发一次 `pw.progress`（累计 tries 与 tries/elapsed 速率）；每 3 秒把 `{Key, Next=claimed, Tries}` 写入 `%APPDATA%\HeyueGal\recover\<sha1(path|length|mtime)>.json`；外部取消时置内部 CTS 退出。
6. 结束：命中 → `RecStore.Clear`，消息含次数、耗时、速率、加密类型；未命中且 `AutoSave && claimed < Total` → 再存一次断点，消息提示已停止/未找到；否则清断点。
7. 已知数值（本机实测）：ZipCrypto 约 119–175 万次/秒（8 线程量级）；WinZip AES（PBKDF2-HMAC-SHA1 ×1000）约 4 千次/秒；实例：`000123` 在 5131 次命中。

### 8.4 规则引擎（`RecoveryExtras.cs: RuleEngine.Apply`）

逐字符解释规则，支持：`:` 空操作、`l` 全小写、`u` 全大写、`c` 首字母大写其余小写、`C` 首字母小写其余大写、`t` 逐字符反转大小写、`T<pos>` 反转指定位置（0–9）、`r` 反转字符串、`d` 复制一份追加、`$<c>` 末尾追加字符、`^<c>` 开头插入字符、`s<a><b>` 把 a 替换为 b、`[` 去首字符、`]` 去末字符、`D<pos>` 删除指定位置字符。未知字符忽略。

**`GpuBridge`（`RecoveryExtras.cs`）**：查找顺序 `程序目录\tools\hashcat.exe`、`程序目录\hashcat.exe`、`DataDir\engine\hashcat.exe`、`PATH` 各目录。未找到 → 「未检测到 GPU 加速组件，已跳过 GPU 模式」。若未提供哈希文件，则仅调用 `Rar5Hash.Extract(压缩包)` 自动提取；失败 → 「当前文件不支持 GPU 模式，请使用内置的字典 / 掩码 / 暴力模式」。按哈希前缀选 `-m`：`$rar5$`→13000、`$zip2$`→13600、`$pkzip2$`→17200。命令：`-m {mode} "{hash}" ["{wordlist}" | -a 3 ?d?d?d?d?d?d] -o "{out}" --potfile-path "{pot}" --force --quiet`，200 ms 轮询并支持取消（`Kill(true)`）；从输出文件每行最后一个 `:` 之后取密码。所有临时文件写入 `%TEMP%\heyue_*`。

### 8.5 RAR 恢复（`RecoverRar`）

- 仅支持 `dict`；其它模式直接返回说明（RAR5 为 AES-256 + KDF，不适合 CPU 穷举）。
- 候选来自 `LoadDictionary`，逐个调用 `7z.exe t -p"pw" "archive"`：关 stdin、`WaitForExit(3500ms)`，未退出则杀进程判失败；退出码 0 为命中。
- 总计超过 90 秒或用户取消即停；每 3 个候选回报一次进度。速度取决于 7z 启动开销（每条一个进程），实际吞吐很低，定位是「小字典快速试验」而非真正的 RAR 破解。

### 8.6 内置 RAR5 加密头哈希提取（`Rar5Hash.Extract`，参照 openwall rar2john 思路）

- 识别 `Rar!\x1A\x07\x01\x00`；若文件以 `MZ` 开头（SFX），按 64 KB 分块带 8 字节重叠搜索魔数定位起点。
- 自起点 +8 开始顺序解析 RAR5 块：4 字节 CRC（未校验）、vint 头部大小、1 字节类型、vint 通用标记（bit0 有 EXTRA、bit1 有 DATA）、按需读 extraSize/dataSize；`headSize = blockSize + 4 + vint字节数`。
- 类型 4（HEAD_CRYPT）：读加密版本 vint、加密标记 vint、`lg2`（1 字节）、`salt` 16 字节；若标记 bit0 置位，再读 `pswCheck` 8 字节并跳过 4 字节校验和；置 `encrypted=true` 并跳到下一块。
- 进入「后续块被加密」状态后遇到下一个块：读 16 字节 IV，直接产出 `$rar5$16$<salt hex>$<lg2>$<iv hex>$8$<pswcheck hex>` 返回。
- 类型 2/3（文件/服务头）带 extra 时：按格式定位 extra 区，遍历 extra 记录，`fieldType==1`（FHEXTRA_CRYPT）且标记 bit0 → 读 `lg2`、16 字节 salt、16 字节 IV、8 字节 pswCheck，输出 `$rar5$16$<salt>$<lg2>$<iv>$8$<pswcheck>`。
- 类型 5（结束块）停止。解析失败/异常返回 `null`。**局限**：不校验块 CRC32；文件头 extra 分支里对 `s2.Length==16` 等做了长度校验但主分支没有完整校验；文件开头有一小段无效的读取死代码；只覆盖 RAR5，RAR4 不提取。

---

## 9. 分析器与推理展示（`Core.cs: Analyzer` + `MainWindow.RunAnalysisAsync`）

- **本质**：基于魔数、后缀比对、熵值、尾部/EOCD 探测、内嵌归档扫描、关键字扫描的**规则引擎**，叠加固定节奏（每步 `Task.Delay(650ms)`）在界面逐条播放，不是模型推理，也不是真正的任意文件解析。
- `BuildPlan(path, deep)` 产出 `AnalyzeStep{Status, Branch, Text, Deep, Ask, Stop}` 序列：
  1. 文件头：前 16 字节十六进制 → 「可能是 X 格式」或「未命中已知魔数」；
  2. 后缀比对：`ExpectedExt(fmt)` 不含当前后缀 → 「后缀不可信」；大小格式化；
  3. （深度）熵值：读最多 1 MB 计算，>7.2 高熵、>5 中等、否则低熵；
  4. 尾部结构：图片/PE + 尾部 ZIP → 「图种」；已是 ZIP；OLE；否则「未发现 ZIP 结束记录、无分卷标记」；
  5. **中途询问点（Ask）**：若命中图种 / ENC / SFX（PE 内嵌归档）/ OLE / 后缀伪装归档之一，插入 `Ask="当前分析结果为「…」，是否继续分析？"`。宿主 `RunAnalysisAsync` 遇到 Ask 时 `PostAnalyze("ask", …)` 并等待 `analyze.answer`（`TaskCompletionSource<bool>`，受取消令牌约束）；用户选「采用当前结果」→ 直接以 `step.Stop` 结束。
  6. 继续按规则输出：尾部 ZIP 偏移、命中规则（SSEFE 魔数 → S.S.E.；ENC 魔数；OLE 内嵌 ZIP 扫描结果；SFX 内嵌类型；后缀伪装）、关键字扫描（前 4 MB Latin1 文本中 `Paranoia Works`/`SSEFE`/`ENC1`/`ENC0`）。
- 结束：`ComposeFinal(path, …)` 再按规则生成「建议流程」结论，作为 `concl` 叶子推到思维导图，随后 `done`。
- 界面：`handleAnalyzeEvent` 将 `leaf` 挂到思维导图对应分支（head/ext/tail/rule/concl），`ask` 显示内置的询问条（「采用当前结果」/「继续分析」），状态行显示 `status`。

---

## 10. 其它服务模块

### 10.1 设置（`AppSettings.cs`）

默认值：`Theme="night"`、`AspectLocked=true`、`OutputDir=""`、`RememberPassword=true`、`AutoCheckUpdate=true`、`AutoSyncWiki=true`、`UpdateRepo="Cintser/HeyueGal.Toolbox"`、`WikiSourceUrl="https://heyue-org.github.io/web/WIKI-data.json"`、`CustomBgData=""`、`ArchprPath=""`、`AfterAction="仅通知"`。读写 `%APPDATA%\HeyueGal\settings.json`（camelCase、缩进）。`init` 不下发 `archprPath`/`wikiSourceUrl`。

### 10.2 检查更新（`MainWindow.UpdateCheckAsync`）

- `GET https://api.github.com/repos/{UpdateRepo}/releases/latest`（UA `HeyueGalToolbox/1.0`，Accept `application/vnd.github+json`，15 s）。
- 200：解析 `tag_name`、`body`、`html_url`；`latest = tag.TrimStart('v','V')` 与**硬编码的 current `"1.0"`** 做 `Version.TryParse` 比较，仅当更新时返回 `latest`，否则 `latest=null`（非静默时 toast「当前已是最新版本」）。
- 404：回退 `GET /tags?per_page=1`，取第一个 tag 名按同样方式比较，返回 `notes="来自仓库 Tag：…"` 与 `url=仓库/code/tree/tag`。
- 前端：`udot` 红点 + 弹层；「立即更新」= `update.download` → 宿主用默认浏览器打开 Release 页面（应用内不下载、不验签、不自动替换）。

### 10.3 站点导航

- 数据源硬编码在宿主：`GET https://heyue-org.github.io/web/assets/nav-pages/data.json`（20 s）；评分接口硬编码：`POST https://heyue-rating-worker.heyue-rating-api.workers.dev/ratings`，body 仅含 `{"keys":[...]}`（15 s），宿主原样透传响应。
- 前端按原站布局原生重绘：左侧分类、标题/计数、搜索、排序、列数切换、卡片网格（`repeat(N,minmax(0,1fr))`）；评分只读展示（星+分值+人数），点击评分提示「仅可在网页端参与评分」；「详情页」在应用内弹层 `nvDetailMask` 显示（不发外链跳转；弹层内按钮外链用系统浏览器打开）。

### 10.4 Wiki（`WikiService.cs`）

- `Load()`：优先 `%APPDATA%\HeyueGal\wiki-data.json`（解析成功则用，`SyncedAt` = 文件修改时间）；否则内置 `wwwroot\wiki-data.json`（9 页，`SyncedAt="内置快照"`）；再否则「无数据」。
- `SyncAsync(url)`：`GET` 设置中的 URL（20 s），校验 `pages` 数组（非空、每页有 title），写缓存文件并返回。
- `Sanitize`：委托 `HtmlSanitizer.Sanitize`（`Services/HtmlSanitizer.cs`）做严格白名单重建：仅保留展示标签/属性/CSS 声明/URL 协议（http/https/mailto；img 允许相对路径），整段移除 script/style/iframe/object/embed/svg/form 等标签及其内容，移除全部事件属性；`a` 统一追加 `target="_blank" rel="noopener noreferrer"`；清洗异常时返回空串。页面侧另加 CSP（`index.html` meta），Wiki 链接点击改为系统浏览器打开；宿主侧 `NavigationStarting` 阻止 WebView 离开 `https://app.local/`。

### 10.5 运行环境（`RuntimeService.cs`）

- 扫描：VC++ 2015–2022 查 `HKLM\SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64|x86` 的 `Installed`（DWORD=1）；VC++ 2013/2012/2010/2008/2005 查三处 Uninstall 键（HKLM 原生、WOW6432Node、HKCU）的 `DisplayName` 是否同时含 `Visual C++` 与年份；DirectX 9 检查 `%System%\d3dx9_*.dll` 是否存在。
- 安装：`vc2022` → 从 `https://aka.ms/vs/17/release/vc_redist.x64.exe` 与 `x86` 下载到 `%TEMP%`，`Verb=runas` 以 `/install /quiet /norestart` 启动（未做哈希/签名校验）；其余项打开对应微软官方页面（`learn.microsoft.com` 兜底）。

---

## 11. 桌面窗口与拖放（`MainWindow.xaml(.cs)`）

- **窗口**：`WindowStyle=None`、`WindowChrome`（`CaptionHeight=0`、`ResizeBorderThickness=6`、`GlassFrameThickness=0`、`UseAeroCaptionButtons=False`），默认 1100×660，最小 860×516；背景 `#11151d`。
- **圆角**：`OnSourceInitialized` 调 `DwmSetWindowAttribute(hwnd, 33 /*DWMWA_WINDOW_CORNER_PREFERENCE*/, 2 /*ROUND*/)`；若失败（旧系统）回退 `CreateRoundRectRgn + SetWindowRgn`（半径 16×DPI），窗口尺寸变化/状态变化时重算，最大化时清除区域。
- **比例锁定**：`AspectLocked` 且窗口 Normal 时，`OnSizeChanged` 比较宽高变化量，宽变化大则 `Height = Width*3/5`（结果 ≥MinHeight 才生效），高变化大则 `Width = Height*5/3`；`_adjusting` 防止递归；`ApplyAspectLock` 在切换设置/恢复时强制回到 5:3 并 toast。
- **拖拽**：前端在标题栏 `mousedown` 调 `window{drag}` → 宿主 `ReleaseCapture()` + `SendMessage(hwnd, 0xA1, 2, 0)`。
- **文件拖放（三层兜底，最终都走 `PostEvent("filesDropped", {paths})`）**：
  1. OLE `IDropTarget`：`InstallDropTarget()` 枚举 `Web.Handle` 子窗口中类名以 `Chrome_WidgetWin` / `Chrome_RenderWidgetHost` 开头的窗口（找不到则退回 `Web.Handle`），`RevokeDragDrop` 后 `RegisterDragDrop` 注册自定义 `DropTargetImpl`（`QueryGetData` 检查 CF_HDROP=15，`GetData` 后 `DragQueryFile` 取路径，`ReleaseStgMedium`；`Drop` 时 `effect=1`）。
  2. Win32：`DragAcceptFiles(hwnd, true)` + `HwndSource.AddHook` 拦截 `WM_DROPFILES(0x0233)`，取路径后 `DragFinish`。
  3. WPF 事件：Window 与 WebView2 控件的 `Drop`。
  - 日志记 `dropped(ole|wm|wpf)` 与注册结果 `dnd register cls=… hr=…`。
- **WebView2**：`CoreWebView2Environment.CreateAsync(null, DataDir\WebView2)`；关闭默认右键菜单、DevTools、状态栏、缩放；`SetVirtualHostNameToFolderMapping("app.local", AppPaths.WebRoot, Allow)`；`DefaultBackgroundColor=#11151d`；`AllowExternalDrop=false`、`AllowDrop=true`；`NewWindowRequested` 用系统浏览器打开并 `Handled=true`；`NavigationCompleted` 中置 `_ready`、应用比例、安装拖放、可选 1.2 s 后静默检查更新、处理截图环境变量。
- **截图钩子（调试用）**：`HEYUE_SHOT=<png 路径>`、`HEYUE_SHOT_WAIT`（默认 2500 ms）、`HEYUE_SHOT_PAGE=<页面 id>`、`HEYUE_SHOT_PAGEWAIT`；执行 `go(page)` 后 `CapturePreviewAsync` 并 `Close()`。

---

## 12. 前端界面（`wwwroot/index.html` + `app.js`）

- **单页结构**：`.window > (.custom-img + .custom-scrim + .app)`；`.app` 内为 `.titlebar`（logo、名称、版本、更新/设置/关于按钮、窗口控制）、左侧 `.nav` 6 个页面（`tasks / analyze / env / wiki / nav / settings`，`pageIds` 控制高亮滑块 `translateY(i*66px)`）、`.main` 内 6 个 `.page`。页面切换 `go(name)` 切换 `.active`；进入导航页触发 `loadNav()`。
- **宿主/演示双模式**：`IS_HOST = !!window.chrome?.webview`；`IS_HOST` 为假时（直接打开 `ui-mock.html` 或 index.html）各功能走内置演示逻辑。宿主模式下 `html[data-host="1"] .window{position:fixed;inset:0;border-radius:0}` 铺满窗口。
- **主题**：CSS 变量按 `html[data-theme]` 切换：`night`（默认）、`yin`（合月紫）、`day`（昼白）、`custom`（自定义底图）。自定义背景：`customBg = {url,fx,fy,zoom}`，用 `<img class="custom-img">` + `transform: translate(px,py) scale(zoom)` 拖动/缩放，`custom-scrim` 为渐变暗化层（`rgba(12,16,26,.62)→.5`）；设置页裁切弹层固定 5:3 比例，应用后把裁剪结果（dataURL）随 `settings.save{customBg}` 存入 `settings.json`。
- **关键组件**：
  - 任务页：拖放区 + 任务卡列表（状态 chip：进行中=accent / 已完成=ok / 已取消=muted / 失败=err，`failed` 且 `error==="已取消"` 判为已取消；进度条、日志、层级列表；`step-line` 当前步骤（running 取 `layers[last]` 的 Label·Detail）、`fail-line` 失败原因（failed 且 error≠已取消）、耗时（`taskTiming` 从首个快照计时到终态，显示在 `fmeta`）；取消任务→取消中…（`cancelPending` 集合保证重绘后仍保持禁用态）、已取消/失败可重试、已完成可打开目录）；`task` 事件 → `applyTaskSnapshot`。
  - 批量预检 `batchMask`：`startTasks` 收到多个文件时打开（单文件仍直接开始）；每项用 `analyze.hex{offset:0,count:16}` 读 16 字节头与 `total` 大小，前端 `parseHeadHex/magicFmt/extFmt/fmtSize` 识别格式与大小；「全部开始」忽略勾选入队全部，「逐个选择」只入队已勾选项，「取消」不入队；`Escape` 也可关闭。
  - 密码弹窗 `pwMask`：`askPassword` 事件 → `handleHostAskPassword` 设置标题（`pwChip` 加密类型：`pwEncLabel`；`pwSub` 文件名·格式·需要输入密码：`pwFmtLabel/setPwHeader`）；输入框内 `pwEye` 显隐切换、`pwPaste` 读剪贴板（失败降级提示 Ctrl+V）、`pwClear` 清空；密码未通过（`pwSubmitted` 记忆的 file/layer 再次收到 `askPassword`）显示 `pwFailActions`：重新输入 / 打开密码恢复 / 跳过此文件（等价 `password.answer{value:null}` → 任务已取消）；任务卡点取消时若 `hostPwPending` 则自动 `closeMask('pwMask')` 并复位；`recoverBtn` 打开破解面板。
  - 破解面板 `recMask`：页签 范围/长度/字典/选项；规则文本框、GPU 按钮等；`recStart` 收集选项调用 `pw.recover`；`recStop`/`recClose` 触发 `pw.recoverCancel`；`pw.progress` 更新提示行（次数、速率）。
  - 分析页 `page-analyze`：顶栏（文件选择/示例 chip/模式切换/开始分析）、思维导图卡（`mind`、`mroot`、`mbranches`，`leaf` 按分支挂载）、结果卡、属性弹层（`file.props`）、16 进制查看（`analyze.hex`）。证据跳转：叶子 `.mleaf` 可点击（末尾 ↗）→ `jumpEvidence(branch)`：`head` 定位十六进制头部（偏移 0）、`tail` 定位最后一页、`ext` 打开文件属性（宿主 `file.props`；演示提示）、`rule` 跳 Wiki「疑难杂症」分类（`gotoWikiCategory`）、`concl` 聚焦结果卡；结果卡 `#resEvidence` 由 `renderEvidenceChips` 按本轮实际出现的分支生成依据 chips（文件头·十六进制 / 后缀与体积·属性 / 尾部结构·十六进制 / 规则匹配·Wiki）。
  - Wiki 页：分类侧栏、搜索框、同步按钮（`wiki.sync`）、正文 `#wcontent`（链接统一淡蓝 `--wlink`：暗色主题 `#9ec8ff`、昼白主题 `#3565d8`，用 `!important` 覆盖原站内联的深蓝 `rgb(57,100,254)`）；图片点击进入全屏预览 `imgMask`（半透明暗化 `rgba(10,14,22,.5)` + 右上角 38px 圆形关闭按钮 `#imgClose`，点遮罩或 Esc 也可关）。
  - 导航页 `page-nav`：原站布局重绘；`nv-grid` 卡片、星标评分（只读）、分类筛选、搜索、排序、列数；详情弹层 `nvDetailMask`。
  - 环境页、设置页（主题卡、比例锁定开关、输出目录选择、完成后动作循环切换、检查更新、更新源显示、自定义背景选择/清除）。
  - 关于弹层 `helpMask`：版本、访问官网、交流群入口 → `groupMask` 三张外链卡片（qm.qq.com）。
  - **模块接缝（B22，阶段 2B）**：`applyHostState` 读取 `init.modules`（缺失或 `[]` 均零效果）；`registerModulePages(modules)` 仅在非空时按模块创建侧栏 `.nav[data-page="mod-<id>"]` 与 `<section class="page" id="page-mod-<id>">`，`removeModulePages(id)` 反向移除并回设置页；`go(name)` 对动态页用 `moduleNavIndex(name)` 计算滑块位置（既有 6 页仍查 `pageIds`，位移不变）。设置页新增默认 `display:none` 的 `#moduleSection`（含 `#moduleList`），仅在已注册模块页数 > 0 或已渲染模块列表非空时显示，无模块时不可见、不可 Tab。ui-mock.html 同步同一套容器与函数。
  - **模块管理页（B23，阶段 3 静态 UI + mock）**：`renderModuleSection(modules)` 渲染 `#moduleList` 中的 `.mod-card[data-mod-id][data-state]`：图标（`icon` → `MODULE_ICONS`：gamepad/palette/sync/box 兜底）、名称 `.mod-name`、版本 `.mod-ver`（`v` 前缀）、大小 `.mod-size`（`fmtSize`）、状态 chip `.mod-chip`（`MODULE_STATE_META` 11 态：未安装 done / 下载中 accent / 待安装 accent / 安装中 accent / 更新中 accent / 已安装 accent / 已启用 ok / 已停用 done / 安装失败 err / 不兼容 warn / 卸载中 accent）、描述 `.mod-desc`、新版本提示 `.mod-note.update`（`updateAvailable`+`latestVersion`）、进度条 `.mod-progress`（`moduleProgressInfo`：downloading 按 `progress` 百分比、pending_install 100%、installing/updating 无进度/uninstalling 为不确定态 `.indet`）、失败原因行 `.mod-err`（`moduleErrorText`：安装失败/不兼容/启动失败 + 文案（错误码））、底部说明 `.mod-note` 与按钮 `.mod-acts`（`moduleActions`：未安装→安装；已安装/已停用→启用+卸载（有更新时先「更新」）；已启用→停用+卸载（有更新时先「更新」）；安装失败/已安装带 error→重试+卸载；不兼容→卸载；过渡态无按钮）。按钮带 `aria-label="<模块名> <动作>"`，焦点环走全局 `:focus-visible`，无新弹层（Esc/焦点沿用 B8）。`ui-mock.html` 内置 3 个演示模块（游戏中心 not_installed、主题工坊 enabled+可更新、存档同步 install_failed）并内置 `mockModuleAct` 状态流转（安装/启用/停用/更新/卸载/重试，含进度计时）；`window.__mockModuleSetState(id,state,patch)` 仅供测试切态。
  - **模块管理页接真数据（B24）**：`#moduleSection` 显示条件改为仅 `moduleData.length`（由 `module.list` 结果驱动；空数组/失败保持隐藏且不报错）。`refreshModules()`：`modulesEnabled === false` 时直接隐藏不调用；否则 `callHost('module.list')` → `syncModulePages(list)`（`state==='enabled'` 注册导航/页，其余注销）→ `renderModuleSection(list)`；竞态用 `moduleRefreshSeq` 丢弃过期响应；`module.list` IPC 失败 catch 后隐藏不 toast。调用时机：`hostInit` 完成后、`go('settings')` 时。卡片按钮委托 `#moduleList` click → `handleModuleAction(id, act)`：安装 `module.install{id}`、更新 `module.update{id}`、卸载 `module.uninstall{id,purgeData:false}`（两段式确认：首次点击按钮变「确认卸载」+ `.armed`，3 秒内再点才执行，超时自动复位）、启用/停用 `module.setEnabled{id,enabled}`、重试按前态分派（`update_failed`→`module.update`；`install_failed`→`module.install`；`installed` 带 error→`module.setEnabled{enabled:true}`）；执行期间 `moduleBusy[id]` 置位（卡片按钮禁用、底部显示「处理中…」），结果按动作 toast（`{name} 安装完成` / `安装失败：…` / `更新失败：…` / `已启用：{name}` / `启用失败：…` / `已停用：{name}` / `{name} 已卸载` / `卸载失败：…` / `操作失败：…`），随后 `refreshModules()`。`MODULE_ERROR_LABELS` 把后端字符串错误码（`signature_invalid`、`integrity_failed`、`module_start_failed` 等 25 个）映射为中文；`MODULE_STATE_META` 兼容后端额外状态 `update_failed`（更新失败 err）及 `starting`/`stopping`（忙碌态）；未知状态原样显示 chip 且不给按钮。`ui-mock.html` 同步状态文案/错误码映射，保留 B23 演示交互（`mockModuleAct` + `__mockModuleSetState`）。
  - 通用：`toast`、`openMask/closeMask`（`maskFocusBack` 记录触发元素，关闭后回退焦点）、`Escape` 分层关闭：`recMask`→`closeRecMask()`、`pwMask`→`dismissPw()`（有 `hostPwPending` 时按取消处理：复位并 `password.answer{value:null}`）、`dirMask`→`finishDir(null)`，其余（`batchMask/helpMask/cropMask/propMask/imgMask/nvDetailMask/groupMask`）逐个 `closeMask`；遮罩点击：`pwMask`=dismissPw、`recMask`=closeRecMask，其余弹层既有遮罩点击关闭；全局 `drop`/点击事件细节。
- **卡片玻璃效果（当前实验值）**：`.card`（分析页三张卡、任务卡）与 `.nv-card` 使用 `background: color-mix(in srgb, var(--panel) 62%, transparent)` + `backdrop-filter: blur(14px) saturate(1.25)`。

---

## 13. 构建、发布与仓库

### 13.1 工程文件要点（`HeyueGal.Toolbox.csproj`）

- `OutputType=WinExe`、`TargetFramework=net8.0-windows`、`UseWPF=true`、`Nullable=disable`、`ImplicitUsings=enable`、`AssemblyName=HeyueGalToolbox`、`RootNamespace=HeyueGal.Toolbox`、`Version=1.0`、`ApplicationIcon=assets\app.ico`、`SatelliteResourceLanguages=zh-Hans`。
- 依赖：`Microsoft.Web.WebView2 1.0.*`、`System.Text.Encoding.CodePages 8.0.0`。
- 资源：`EmbeddedResource Include="wwwroot\**\*.*" LogicalName="wwwroot/%(RecursiveDir)%(Filename)%(Extension)" Condition="'$(ExternalResources)' != 'true'"`；`tools\**\*.*` 同理（前缀 `tools/`）。
- 目标 `BundleUninstaller`（AfterTargets=Build）：处理绝对/相对 `OutDir` 后，`MSBuild` 构建 `..\HeyueGalUninstall\HeyueGalUninstall.csproj`（Restore;Build，传入 Configuration 与 OutDir），最后把 `$(OutDir)**\*.*`（排除 `appfiles.txt`）写成 `appfiles.txt`（UTF-8）。

### 13.2 发布命令（两种形态）

```bash
# 嵌入版（默认，单 exe，体积较大）
dotnet publish src/HeyueGal.Toolbox -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true

# 外部资源版：exe 约 64 MB + resources.pak 约 36.5 MB + 卸载工具.exe + WPF 原生 dll + appfiles.txt
dotnet publish src/HeyueGal.Toolbox -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true \
  -p:ExternalResources=true
```

- `resources.pak` 是在发布流程中把 `src/HeyueGal.Toolbox/tools/**`（以 `tools/` 前缀）与发布目录的 `wwwroot`（以 `wwwroot/` 前缀）打成的 ZIP（stored/deflate 均可，运行时用 `ZipFile.OpenRead` 遍历）。`resources.pak` 的生成与打包命令不在仓库脚本中，属于手工/流水线步骤。
- 发布物组成：`HeyueGalToolbox.exe`、`resources.pak`（仅外部资源版）、`卸载工具.exe`（单文件，约 62 MB）、`D3DCompiler_47_cor3.dll`、`PenImc_cor3.dll`、`PresentationNative_cor3.dll`、`vcruntime140_cor3.dll`、`wpfgfx_cor3.dll`、`appfiles.txt`、`使用说明.txt`。
- 打包分发包：把上述目录压成 `合月亭GAL工具箱-v1.0-win-x64.zip`（外部资源版 zip 约 102.9 MB，解压后约 117.7 MB；`resources.pak` 154 条目解压约 54.7 MB），通过 GitHub Releases 发布（仓库 `Cintser/HeyueGal.Toolbox`，tag `v1.0`）。宣传页 `promo.html` 同步为仓库 `docs/index.html`。

### 13.3 Git 仓库说明

- `.ghrepo/.gitignore` 排除 `bin/ obj/ publish/ .vs/ *.user *.suo logs/`、`tools/7zip/`、`tools/ssefenc/*.jar|*.dll|*.bin`、`tools/ssefenc/jre/`——即第三方内核二进制不入库，由发布包携带。
- `ui-mock.html` 与 `wwwroot/index.html` 是两份同步维护的界面（前者带演示脚本与内联数据，后者由前端脚本经宿主取数）。**两处样式/结构需人工保持一致**，存在漂移风险。

---

## 14. 测试与验证记录（截至本文档编写时）

**已验证**
- CLI 回归（`--cli`，题库 `E:\电子扫盲-九年解压3年模拟V4.1\题目`，11 个样本）：`SUMMARY ok=8 fail=3 total=11`。通过项：ZIP（题目1）、MP4 实为 ZIP→内层 `题目11.zip`（题目2）、分卷合并（题目4）、ZipCrypto 文件名猜密码 `@114#514`（题目6）、LZ4（题目7）、S.S.E./ENC `HYT`（题目8）等；未通过：题目10（图种 + 真实加密无密码，需人工口令）、题目9（内嵌对象仅模板无载荷）、题目3/5（为纯文本题，非压缩）。
- RAR5 哈希提取：`level6.rar` 输出 `$rar5$16$f49ba4fee482fdc28a4a653b6d269904$15$a179c16f06e7ca948afdc01797fa06d2$8$f524a993bfd354b5`（与 rar2john 算法一致）。
- WinZip AES 密码校验：`000123` 5131 次命中（PBKDF2+HMAC 完整校验）。
- 速率：ZipCrypto 约 119–175 万次/秒；AES 约 4 千次/秒（本机多线程）。
- 中文文件名解码（UTF-8 严格→GBK 回退）、OEM/GBK 密码校验经单元级实测；GZIP、TAR 分支与「OLE 含真实载荷」未被题库样本单独覆盖。
- 界面：无头 Chrome + 真实 CSS/标记渲染验证了弹窗结构、半透明卡片、Wiki 链接淡蓝、图片预览遮罩与关闭按钮（点击后 class 由 `mask show` 变为 `mask`）。
- `dotnet build -c Debug` 通过（0 错误；已知 1 条既有警告 `Core.cs CS0219`）。
- 阶段 A 加固验证：`HtmlSanitizer` 13 个恶意/边界用例全部通过，真实 Wiki 9 页清洗后 0 危险残留（图片 11、链接 56 保留并补 `target/rel`）；40 MB 零字节压缩（压缩比 1029 倍）被拒（`压缩比异常，疑似压缩炸弹`），正常 ZIP 正常解出；题库 CLI 回归仍为 `ok=8 fail=3`。
- 内置 ZIP 扩展（2026-12-29 线程A，A1/A2）：WinZip AES 解包用 5 个 7z 样本（AES-128/192/256 的 Store+Deflate、ZipCrypto）全部解包成功，解出 `hello.txt`/`sub.bin` 与 7z 输出逐字节一致；ZIP64 基础支持用手工 ZIP64 样本（EOCD 哨兵 + locator + EOCD64 + CD extra）解包 2 条目成功，7z 普通 ZIP / ZipCrypto 加密 ZIP 正常；题库 CLI 回归 `ok=8 fail=3 total=11` 不变。

**未验证 / 未做**
- 外部资源版（`resources.pak`）在干净机器上的首次启动完整实测：代码路径已实现并编译通过，但「释放 → 自删 → 全功能可用」未做端到端干净环境回归；当前 GitHub Release v1.0 附件仍是旧的嵌入版产物。
- GPU 模式真实跑通：本机无 `hashcat.exe`/未做驱动验证，仅验证了哈希提取与参数拼装；且目前只为 RAR5 自动提取哈希，ZIP 的 `$zip2$/$pkzip2$` 只能靠外部提供哈希文件（前端已去掉该入口 → 实际等价于仅 RAR5 可用）。
- RAR 字典恢复的真实命中率/速率仅做了小规模试验（内置 147 条词表未命中 `level6.rar`）。
- ~~WinZip AES 的**解密解包**未实现（只做密码校验）。~~ 已实现（2026-12-29 A1）；**仍未验证**：>4 GB 真实大文件与 AES 加密的 ZIP64 组合样本（磁盘空间不足未生成）、GUI 实机。
- 未在多种分辨率/DPI、多显示器、Windows 10（DWM 圆角回退）上做系统回归；未做长时间大文件（>2 分钟 7z 超时）压力测试。
- 未做代码签名；无自动化单测/集成测试工程，`--cli` 是唯一的回归入口。

### 14.1 前端回归基线（dump-dom 断言清单，B22 固化）

> 方法：`node --check app.js` + 提取 ui-mock 内联 `<script>` 逐个 `node --check`；无头 Chrome（`--headless=new --disable-gpu --allow-file-access-from-files --window-size=1298,816 --virtual-time-budget=4000 --dump-dom`）运行测试副本（移除 CSP meta、注入 `*{transition:none!important;animation:none!important}`、index 注入 `window.chrome.webview` 桩模拟 `init` 返回），断言结果写入 `#logic-result` 后提取比对。行号/函数名以当前 `app.js` 为准。

| # | 断言项 | 基线期望值 |
|---|---|---|
| 1 | 静态语法 | `node --check app.js` 通过；ui-mock 两个内联脚本 `node --check` 通过 |
| 2 | 宿主 `init`（`modules:[]` 与旧宿主无 `modules` 字段两种）可见快照 | 可见元素数 / 元素签名哈希 / `#win` 可见文本哈希 / 文本长度 与改动前基线一致：`86 / 1b5d5d8f / 8fd93309 / 106`；DOM 全文 diff 仅新增隐藏 `#moduleSection` 块（6 行），`removed=0` |
| 3 | `#moduleSection` 默认隐藏 | 元素存在；computed `display:none`；`offsetParent=null`；`getClientRects().length=0`；不进入 `#win` 的可见 `innerText` |
| 4 | 导航与页面数 | `.rail .nav` = 6；`[id^="page-mod-"]` = 0；`#pill` `transform=translateY(0px)`（初始页任务页） |
| 5 | 接缝空操作 | `registerModulePages([])`、`removeModulePages('nope')` 后可见快照与导航数均与基线一致 |
| 6 | 默认信封不变 | `callHost('probe',{a:1})` 发出的报文严格为 `{id, action:"probe", payload:{a:1}}`（无 `protocolVersion`、无 `type`）；v1 成功 `{id,ok:true,data}` 解析为 `data`，v1 失败 `{id,ok:false,error}` reject 为 `Error(error)` |
| 7 | v2 预留路径 | `callHost('probe',{a:2},2)` 发出 `{type:"request", protocolVersion:2, requestId, action:"probe", params:{a:2}}`；v2 成功响应解析为 `data`；v2 错误响应 reject 且 `.code` 为 `bad_request`、`.message` 为「参数错误」 |
| 8 | 演示模式（ui-mock.html） | 可见快照与基线一致：`173 / 84edfeb6 / fb95270f / 316`（**B22 时点**；B23 起 mock 演示模式新增可见模块管理分区，此条仅适用于 B22 前基线，index 宿主 `init.modules=[]` 路径不受影响仍为 #2） |
| 9 | 接缝非空路径（临时变体，`init.modules=[{id:'demo',name:'演示模块'}]`） | 导航 7 项且含 `mod-demo`（文本「演示模块」）；`#page-mod-demo` 存在；`#moduleSection` 显示；点击模块导航 `#pill=translateY(396px)`、`page.active=page-mod-demo`；`removeModulePages('demo')` 后导航 6、模块页 0、`#moduleSection` 恢复 `display:none`、当前页回 `page-settings`、`#pill=translateY(330px)` |

### 14.2 模块管理页验证记录（B23）

- 语法：`node --check app.js` 通过；ui-mock 内联脚本 2 个均 `node --check` 通过。
- 状态矩阵 15 例（11 态 + 已安装带 error/启动失败、已安装有更新、已启用有更新）：`renderModuleSection` 在 index（注入 15 个模块，`#moduleSection` 由 `none`→`block`，渲染 15 张卡；再传 `[]` 恢复 `none`、卡片 0）与 mock（`__mockModuleSetState` 逐态切换）**全部 PASS**；字段/图标/版本/大小/描述/`aria-label` 断言通过。
- mock 初始 3 张卡：游戏中心 `not_installed`（未安装，安装*）；主题工坊 `enabled`（已启用，有新版本 1.0.0 可用，更新*/停用/卸载）；存档同步 `install_failed`（安装失败：安装包校验失败（sha256 不一致）（integrity_failed），重试*/卸载）。
- mock 点击流程（虚拟时间）：游戏中心 安装→下载中 0%→50%→待安装 100%→安装中（不确定条）→已安装（启用*/卸载）→启用→已启用（停用/卸载）→停用→已停用（启用*/卸载）→卸载→卸载中→未安装；主题工坊 更新→更新中 0%→已启用 v1.0.0（新版本提示消失）；存档同步 重试→下载中→已安装（失败原因行清空）。
- index 宿主基线（`init.modules=[]`）复跑仍为 `86/1b5d5d8f/8fd93309/106`，`#moduleSection` `display:none`、卡片 0、导航 6。
- 截图 14 张：`.workbuddy/tmp/c-verify/b23/`（`b23-state-01…11-*.png` 11 态 + `b23-theme-{night,yin,day}.png` 三主题）；留痕文本 5 份同目录。

### 14.3 模块管理页接真数据验证记录（B24）

- 语法：`node --check app.js` 通过；ui-mock 内联 2 个脚本 `node --check` 通过。
- 初始化/隐藏分支（index 宿主桩）：`modulesEnabled=false` → **0 次** `module.list`、分区 `display:none`、卡片 0、导航 6；`init` 不含该字段且 `module.list` 返回 `[]` → 1 次调用、隐藏、卡片 0、无 toast；`module.list` IPC 失败 → 1 次调用、隐藏、卡片 0、无 toast。三者可见快照均为 `86/1b5d5d8f/8fd93309/106`（与 B22 基线一致，无回归）。
- 后端形态 `module.list` 渲染（3 模块：gamecenter 未安装 / theme-studio enabled / save-sync install_failed `integrity_failed`）：分区显示、3 卡；错误码映射为「安装失败：安装包完整性校验失败（integrity_failed）」；`enabled` 模块自动注册导航（导航 7，含「主题工坊」+ `page-mod-theme-studio`，切换 pill `translateY(396px)`、回设置页 `330px`）；进入设置页再次刷新（`module.list` 调用 2 次）。
- 扩展字段兼容（带 description/size/updateAvailable/latestVersion）：描述、`12.0 MB`、`有新版本 1.0.0 可用`、主按钮「更新」均渲染。
- 动作流程（脚本化宿主桩，逐动作断言调用报文与卡片）：安装 `{id}`→ 锁定禁用+「处理中…」→ `moduleState{downloading,progress:40}` 卡片「下载中 40%」→ `moduleState{installed}` → 解锁 + toast「游戏中心 安装完成」；启用 `setEnabled{enabled:true}` → 已启用 + 导航 8 + toast；停用 `setEnabled{enabled:false}` → 已停用 + 导航 7 + toast；更新 `module.update` → 更新中 50% → 已启用 v1.0.0（更新提示消失）+ toast；重试（install_failed）→ `module.install` → 失败事件更新错误行「清单签名校验失败（signature_invalid）」+ toast「安装失败：清单签名校验失败」；已安装带 `module_start_failed` 渲染「启动失败：…」且重试发 `module.setEnabled{enabled:true}` → 已启用；卸载两段确认（首点变「确认卸载」`.armed` 不调用、二点发 `module.uninstall{id,purgeData:false}`、3 秒超时复位为「卸载」不调用）；`update_failed` 渲染「更新失败：…」且重试发 `module.update`；`moduleState` 重绘后焦点保持在原按钮（`uninstall`/`gamecenter`）；未知 id 事件触发 1 次 `module.list` 刷新。
- mock：`ui-mock.html` 仍渲染 3 个演示模块，点击安装进入下载中 0%，`__mockModuleSetState('installing')` 正常，`renderModuleSection([])` 后分区隐藏、卡片 0。
- 截图 3 张：`.workbuddy/tmp/c-verify/b24/`（宿主数据全量卡 `b24-shot-host-full.png`、宿主下载中 40% `b24-shot-host-downloading.png`、mock 设置页 `b24-shot-mock.png`）；文本留痕 4 份同目录。
- 备注（字段差距）：`ModuleHost.List()` 当前返回 `id/name/version/state/runtime/icon/navOrder/webEntry/runtimeState/error`，不含 `description/size/updateAvailable/latestVersion`（这些字段在 `module.checkUpdate` 的 `modules[]` 中）；前端已兼容：字段存在即显示描述/大小/新版本提示/更新按钮，缺省仅显示名称/版本/状态/动作。`init.settings` 当前未返回 `modulesEnabled`；前端已支持显式 `false` 短路隐藏。



---

## 15. 已知局限与评鉴关注点

> 这部分故意写细，供评审者挑问题。

### A. 安全
1. **Wiki HTML 清洗（已加固）**：原正则清洗已替换为 `HtmlSanitizer` 白名单重建（对缓存与内置数据同样生效）；另加 CSP、Wiki 链接外链拦截、WebView 导航守卫（非 app.local 一律取消并交系统浏览器，仅 http/https/mailto）。残余关注点：清洗器为自研正则分词（非标准 HTML 解析器）；Wiki 相对图片路径在 app.local 下 404；远程内容仍与宿主桥共享页面，若后续引入更多远程富内容建议独立浏览上下文。
2. **外部进程参数（已加固）**：7z / ssefenc（java）/ RAR 测试 / hashcat 全部改用 `ProcessStartInfo.ArgumentList` 逐项传参，不再拼接命令行字符串；`explorer/cmd` 与 `Process.Start(url)` 路径未改。
3. **下载安装未校验**：VC++ 运行库下载后直接 `runas /install /quiet`，无哈希/签名校验；`UpdateCheck` 只比较版本号并打开浏览器，无自动下载更新。
4. **解压资源限额（已加固）**：ZIP 增加 条目数 ≤50000、单条目 ≤1 GiB（声明与实测）、总展开 ≤32 GiB、>32 MiB 条目压缩比 ≤200、解压前磁盘空间检查；Deflate 改为有界解压（`InflateBounded`，超限即抛错），GZIP 有界拷贝，LZ4 单块 ≤16 MiB 且总输出 ≤1 GiB。7z 外部分支仍无二次限额（依赖 7z 自身）；ZIP 仍为整条读入内存（已受 1 GiB 上限约束）。
5. **日志与临时文件**：日志落在程序目录 `logs\`（安装到只读目录会静默失败）；临时文件 `%TEMP%\heyue_*` 只在下次启动时清理 1 小时前的（`CleanupTemp`），运行中崩溃会留残留文件；`GpuBridge` 的 hashcat 输出文件读取后未删除。
6. **路径校验覆盖**：ZIP/TAR 内置路径做了前缀校验；7z 分支未做二次校验。`TryCombineVolumes` 按名字直接拼接同名分卷，不做来源校验。
7. **`open.archpr` 宿主动作与 `F:\备用工具\ARCHPR.exe` 兜底路径**为遗留代码，前端无入口，可清理。

### B. 正确性 / 功能边界
1. 内置 ZIP：支持 Store/Deflate 的 ZipCrypto 与 WinZip AES（AE-1/AE-2，2026-12-29 A1）解包；ZIP64 基础支持（EOCD64/locator/CD extra，2026-12-29 A2；>4 GB 真实大文件与 AES+ZIP64 组合未实测）；数据描述符（`Flags&8`）条目仍拒绝；加密 ZIP 用 `entries[0]` 验证密码，首条目未加密时必然失败。
2. `RecurseAsync` 只扫描输出目录顶层，不进入子目录；嵌在子目录内的压缩包不会自动展开（需二次拖入）；深度上限 5。
3. `TryCombineVolumes` 忽略 `startIndex`，强制要求 `.001` / `.part1.rar` 存在；不识别 `.r00` 旧式分卷、`.z01`。
4. `TryExternalAsync` 超时固定 2 分钟，对大型 RAR/7z 偏短，超时直接杀进程。
5. RAR 字典恢复每条启动一个 7z 进程并限时 3.5 s，整体 90 s 截断，效率很低；真正的 RAR5 破解实际依赖 GPU 桥（且需外部 hashcat）。
6. `Rar5Hash` 不校验头部 CRC、只覆盖 RAR5（不含 RAR4）、不处理 `file header` 之外的更复杂变体；输出只是能把 `$rar5$` 交给 hashcat 的简化实现，未与 rar2john 做全样本对比。
7. 分析器是规则模板 + 固定延时动画，`deep` 参数被 UI 固定为 true；`ComposeFinal` 与 `BuildPlan` 的图种判定一处含 Exe 一处仅图片，口径略有不一致。
8. 取消密码输入被当作 `OperationCanceledException` → 任务状态显示「已取消」，语义上把「用户放弃输入」和「取消任务」混在一起。
9. LZ4 不校验内容/块校验和，不支持 skippable/legacy 帧；GZIP 输出文件名只做去扩展名，可能与已有文件冲突。
10. `Resource` 释放以「exe 修改时间 + 版本」为 stamp；多份副本共用同一 `%APPDATA%\HeyueGal` 会互相覆盖 wwwroot/engine；无单实例锁。
11. 前端演示稿 `ui-mock.html` 与 `index.html/app.js` 双份维护，历史已多次出现只改一份导致不同步（需流程约束或构建期检查）。

### C. 工程 / 合规
1. 无单元测试/集成测试工程；唯一自动化是 `--cli`（依赖外部题库目录）。无 CI 配置。
2. 第三方二进制为预编译产物（7z、ssefenc.jar + JNI、jlink JRE），仓库不含其源码与构建脚本；需核对 7-Zip（含 unRAR 限制）与 ssefenc 的许可证随包分发合规性（`tools/ssefenc/LICENSE.txt`、`THIRD-PARTY-NOTICES.txt` 已有）。
3. 自包含单文件发布会在首次运行时解压到 `%TEMP%\.net`（.NET 行为），与外部资源版「释放后自删」并存时需在文档/说明中写清。
4. 宣传页体积数据已按最新外部资源版产物校准（2026-12-30 线程B·B5）：下载包 zip 102.9 MB → 页面「103 MB」；解压后 117.7 MB → 「118 MB」；首次启动释放 `resources.pak`（154 条目，解压 54.7 MB）→「约 55 MB」（与实测一致）；产物构成不变（exe 64.0 MB + pak 36.5 MB + 其他 dll 约 8 MB + 卸载工具 9.2 MB）。
5. 版本号在两处硬编码（`MainWindow init` 返回 `version="1.0"`、`UpdateCheckAsync` 的 `current="1.0"`），升级时容易漏改；应从程序集版本读取。

---

## 16. 关键代码索引（便于对照评审）

| 主题 | 文件:位置（约） |
|---|---|
| 魔数识别 / 熵 / 后缀表 | `Services/Core.cs`：`Formats.Detect` L30、`Entropy` L107、`ExpectedExt` L85 |
| 图种 / OLE 扫描 / 分卷 / 十六进制 | `Core.cs`：`FindTrailingZip` L123、`CarveTrailingZip` L207、`FindEmbeddedZip` L243、`HexDumpRange` L305、`TryCombineVolumes` L1166 |
| 密码候选文本猜测 | `Core.cs`：`PasswordGuesser` L397 |
| ZipCrypto / WinZip AES / ZIP 条目录 | `Core.cs`：`ZipCrypto` L473、`ZipCryptoExtractor` L541（`ReadEntries` L570、`CheckPassword` L647、`AesCheckPassword` L665、`TryExtract` L716） |
| LZ4 帧解码 | `Core.cs`：`Lz4.DecompressFrame` L771、`DecompressBlock` L828 |
| 分析器 | `Core.cs`：`Analyzer.BuildPlan` L888、`ComposeFinal` L1062 |
| 解包流水线 | `Core.cs`：`ExtractionRunner.ProcessAsync` L1215、`ExtractZipAutoAsync` L1387、`RecurseAsync` L1566、`TrySsefDecryptAsync` L1634、`TryExternalAsync` L1680 |
| 恢复选项 / 空间 / 调度 | `Services/RecoveryService.cs`：`RecoverOptions` L7、`LoadDictionary` L71、`MaskTotal` L156、`BuildSpace` L249、`RecoverZip` L317、`RecoverRar` L449 |
| 规则引擎 / 断点 / GPU 桥 | `Services/RecoveryExtras.cs`：`RuleEngine.Apply` L11、`RecStore` L94、`GpuBridge.Run` L156 |
| RAR5 哈希 | `Services/Rar5Hash.cs`：`Extract` L41 |
| 资源释放 / 属性 / 日志 | `Services/FileInspector.cs`：`Logger` L10、`AppAssets` L40（`TryInstallFromPack` L63、`ExtractResources` L127） |
| 引擎定位 | `Services/EngineLocator.cs` L23 |
| 设置与路径 | `Services/AppSettings.cs`：`AppSettings` L6、`AppPaths` L21、`SettingsStore` L39 |
| Wiki / 运行库 / CLI | `Services/WikiService.cs` L39/L73；`Services/RuntimeService.cs` L19/L128；`Services/CliRunner.cs` L8 |
| 窗口 / IPC / 更新 / 分析推送 | `MainWindow.xaml.cs`：`InstallDropTarget` L188、`OnWebMessage` L537、`DispatchAsync` L574、`RunAnalysisAsync` L854、`UpdateCheckAsync` L904 |
| 启动分支 | `App.xaml.cs` L9 |
| 卸载工具 | `HeyueGalUninstall/Program.cs`：`Scan` L83、`CleanUserData` L159、`Uninstall` L198 |
| 前端桥接 | `wwwroot/app.js`：`callHost` L10、`handleHostEvent` L1291、`applyHostState` L1321 |
| 前端样式与弹层 | `wwwroot/index.html`（主题变量 L1–105，解析样式 L240、L520、L863 起） |

---

*文档完。如需针对某一节展开（例如逐条对照 rar2john 的输出、或给出 ZIP 解包状态机图），可在评审意见中指明。*

## 17. v1.0 数据与导航更新（2026-12-29 追加）

- **数据仓库化**：`Cintser/HeyueGal.Toolbox` 新增 `data/`（`wiki-data.json` 38,858 B、`nav-data.json` 71,606 B 13 分类 326 条、`manifest.json` 记录 `wiki`/`nav` 版本 `2026.12.29.1` 与 SHA-256），并镜像到 `docs/data/` 供 GitHub Pages（`https://cintser.github.io/HeyueGal.Toolbox/`）。程序数据源默认优先 GitHub Pages，其次仓库 raw，最后回退官方原址；多源**并发竞速**（导航 10 s、Wiki 12 s、清单 8 s 单源限时），最先成功者胜出并写日志。
- **本地缓存**：导航数据首次拉取后写入 `%APPDATA%\HeyueGal\nav-data.json` + `nav-meta.json`（版本、时间、来源）；再次打开优先读缓存（`nav.cache`），不联网；导航页头部新增「更新数据」按钮（`#nvRefresh`）强制刷新；`data.check` 对比 `manifest.json` 版本给按钮加红点提示。评分仍是唯一实时拉取项。
- **24 小时评分后台刷新**：宿主 `StartRatingsBackgroundRefresh` 创建后台定时器，距上次刷新不足 24 小时则排到剩余时间，否则 5 s 后执行，之后每 24 h 一次；`RefreshRatingsAsync` 读取缓存的导航数据生成全部评分键（`uid:<uid>`，无 uid 用 `site:<name>_<url>`，规则与前端 `nvRatingKey` 一致），每 120 个键一批 POST 评分接口，结果写 `ratings-cache.json` / `ratings-meta.json`，并以 `ratings` 事件推给页面合并渲染。
- **系统环境日志**：新增 `Services/SystemInfo.cs`，启动时写 `env` 行：OS/Windows 版本与 build、.NET 版本、CPU 型号与逻辑核心数、物理内存与可用内存、GPU（注册表 `DriverDesc`）、系统盘剩余/总量、程序目录、AppData 路径、WebView2 版本、主屏分辨率。
- **首次运行（外部资源自包含版）实测**：干净 AppData 下运行 `publish_new\HeyueGalToolbox.exe`：`resources.pak`（154 条目）释放到 `wwwroot`/`engine` 后自删；`engine` 约 55 MB；日志 `resource pack installed to AppData and removed`；导航首次拉取经 Pages 约 4.1 s 成功并写 `nav-meta.json`；(注意宿主处理 `nav.fetch` 期间若用户 3 s 内关窗，响应可能未送达——测试时加载约 4–8 s)。
- **发布说明**：当前 `publish_new\` 为 v1.0 自包含外部资源版（exe 67.1 MB + `resources.pak` 38.2 MB + 卸载工具 + 原生 DLL + 使用说明 + appfiles.txt，约 176 MB 未压缩）。发布包更名建议：`HeyueGalToolbox-v1.0-win-x64.zip`。GitHub Release v1.0 附件仍是旧嵌入版，待替换。
