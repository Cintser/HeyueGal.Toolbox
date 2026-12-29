# 阶段 2A — 测试基线 + Core 服务清单（A17）

- 时间：2026-12-30
- 任务：协作板「八」A17（阶段 2A 基础整理，行为零变化）
- 范围：只做「测试基线固化」「Core 服务清单文档化」「可测纯函数抽取」「可选 .sln」；**不改用户可见行为、不加新 action/settings 字段/前端变化**

---

## 一、测试基线（A17 前快照，2026-12-30 03:25）

| 项 | 基线 | 采集方式 |
|---|---|---|
| `dotnet build -c Debug` | 0 错误 / 0 警告 | `dotnet build src/HeyueGal.Toolbox/HeyueGal.Toolbox.csproj -c Debug` |
| `node --check wwwroot/app.js` | 通过（无输出） | `node --check` |
| `--cli` 题库回归 | `SUMMARY ok=8 fail=3 total=11` | `HeyueGalToolbox.exe --cli <题库> <输出> <结果txt>` |
| WebView2 实机清单 | 见 `WebView2实机测试清单.md`（B19 产出） | 人工逐项勾，属实机验收非本次改动 |
| 前端 dump-dom 基线 | 见 B 队列/B7/B13 截图回归结论（无头 Chrome） | B 侧产出 |

**--cli 明细（11 个样本）**：
- 通过（8）：题目1.zip、题目2.MP4（实为 ZIP）、题目4.zip.001/002（分卷）、题目6.zip（ZipCrypto 猜密）、题目7.txt.lz4（LZ4）、题目8（ENC 解密）、题目9.ppt（OLE 拆 ZIP 对象）
- 失败（3，预期）：题目10.jpg（图种 + 加密无密码 → 等待密码）、题目3.txt、题目5.txt（纯文本非压缩）

---

## 二、Core 服务清单（`Services/*.cs`，职责定名，不改逻辑）

| 文件 | 类型 | 职责（定名） | 备注 |
|---|---|---|---|
| `AppSettings.cs` | AppInfo / AppSettings / DataMeta / MetaStore / AppPaths / SettingsStore | **设置与路径**：`AppInfo.Version`（程序集版本单一来源）、`AppSettings` 模型、`AppPaths`（DataDir/WebRoot/缓存/元数据路径）、`SettingsStore` 读写 settings.json、`MetaStore` 读写 data-meta | 2A 可测；不改字段 |
| `Core.cs` | Fmt/Formats/PwGuesser/ZipCrypto/ZipCryptoExtractor/Lz4/Analyzer/ExtractionRunner | **解包解密核心**：格式识别（魔数/熵/尾部 ZIP/内嵌归档）、ZipCrypto/WinZip AES、ZIP 读写与限额、LZ4 解码、分析器、解包流水线（分卷/递归/外部内核/7z 超时/路径校验） | 全部核心流水线语义冻结（全阶段红线） |
| `CoreUtils.cs` | CoreUtils | **可测纯函数**（2A 抽取）：`GetString`、`ClampPercent`、`Sha256Hex`、`IsNewer`、`TryReadText`、`RatingKeyOf` | 由 MainWindow 私有实现抽出，签名/行为一致 |
| `EngineLocator.cs` | EngineInfo / EngineLocator | **内置引擎定位**：7zip、ssefenc.jar、java 路径定位与 `Describe()` | — |
| `FileInspector.cs` | Logger / AppAssets / PropRow / FileInspector | **日志与资源**：Logger（日志目录+只读兜底）、AppAssets（wwwroot/engine 释放与资源包自删）、FileInspector（属性/哈希） | 日志格式保持既有 |
| `CliRunner.cs` | CliRunner | **命令行回归**：`--cli` 目录批处理、问答回调、结果 SUMMARY | 回归入口 |
| `HtmlSanitizer.cs` | HtmlSanitizer | **白名单清洗**：远程 Wiki HTML 白名单重建 | 安全边界 |
| `Rar5Hash.cs` | Rar5Hash | **RAR5 加密头哈希提取**（`$rar5$`） | 密码恢复辅助 |
| `RecoveryExtras.cs` | RuleEngine / RecoverState / RecStore / GpuBridge | **密码恢复扩展**：规则引擎、断点存储、hashcat 桥接 | — |
| `RecoveryService.cs` | RecoverOptions / RecoverProgress / RecoverResult / RecoveryService | **密码恢复主流程**：ZIP（多线程/续跑）/ RAR | — |
| `RuntimeService.cs` | RuntimeItem / RuntimeService | **运行库检测与安装**：VC++/DirectX 检测、安装引导 | — |
| `SystemInfo.cs` | SystemInfo | **环境日志**：OS/CPU/内存/GPU/磁盘/WebView2 | 启动写入 `env` 行 |
| `WikiService.cs` | WikiPage / WikiState / WikiService | **Wiki 数据**：加载/缓存/同步/清洗 | 配合 `data/` 仓库数据 |

**主窗口层（`MainWindow.xaml.cs`）**：WebView2 宿主与 IPC（`OnWebMessage`/`DispatchAsync`，44 action）、窗口特性（无边框/圆角/5:3 比例/拖放注入）、更新检查、分析推送。

**Core 边界（2A 结论）**：`Services/*` 中不依赖 `System.Windows`/WebView2 的纯逻辑（CoreUtils、SettingsStore、MetaStore、Logger、FileInspector、Formats、Hash、Sanitizer 等）可作为后续模块的复用边界；`ExtractionRunner`/`RecoveryService`/`Analyzer` 主流水线语义冻结，不对外暴露新入口。

---

## 三、可测纯函数抽取（`CoreUtils.cs`，行为零变化）

| 原 `MainWindow.xaml.cs` 私有方法 | 抽取后 | 行为验证 |
|---|---|---|
| `GetString(JsonElement, string)` | `CoreUtils.GetString` | 转发，签名/语义一致 |
| `ClampPercent(JsonElement)` | `CoreUtils.ClampPercent` | 转发，签名/语义一致 |
| `Sha256Hex(string)` | `CoreUtils.Sha256Hex` | 转发 |
| `IsNewer(string, string)` | `CoreUtils.IsNewer` | 转发 |
| `TryReadText(string)` | `CoreUtils.TryReadText` | 转发 |
| `RatingKeyOf(JsonElement)` | `CoreUtils.RatingKeyOf` | 转发 |

`MainWindow.xaml.cs` 中保留同名私有方法作为一行转发（调用点零改动）。

---

## 四、`HeyueGal.Toolbox.sln`（可选）

按 2A「可选」项新增解决方案文件，仅把现有两个 csproj（`src/HeyueGal.Toolbox/HeyueGal.Toolbox.csproj`、`src/HeyueGalUninstall/HeyueGalUninstall.csproj`）加入，**不改工程属性**。

---

## 五、A17 验收留痕

- `dotnet build -c Debug`：0 错误 / 0 警告（末 2 行）
- `--cli`：`SUMMARY ok=8 fail=3 total=11`（与基线一致）
- `node --check app.js`：通过
- 未做：新增 action / 新 settings 字段 / 前端改动（按 2A 限制不做）；旧 settings.json 读入逐字段比对在 `SettingsStore.Load` 现状不变下由回归覆盖（未建单测工程，属 2A「可选」待老板确认）。
