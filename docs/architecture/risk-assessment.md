# risk-assessment.md — 风险与回滚方案（v2.0 阶段 1，v1.1 第一轮审查后修订）

> 修订：2026-12-30 02:20 ｜ 线程 C ｜ 依据：第一轮审查意见（隔离边界措辞、签名不再推迟、实验落点）+ `architecture-proposal.md` v1.1 `module-api.md` v1.1
> 概率/影响定性；「待验证」= 需实验/实测/确认。依据尽量指向代码/实验/文档。

## 0. 三个「隔离」概念必须先分清（审查点 3 的硬要求）

| 概念 | 能做到什么 | **做不到什么（不得宣称）** |
|---|---|---|
| **API capability 权限**（宿主端白名单：`files.pick/open.external/notify/app.info`，仅 4 项） | 只约束「模块 → 宿主」经 `module.call / host.call` 的调用：未授权 capability 一律拒（宿主端强制） | 不阻止模块直接调用 OS API；不阻止模块读写文件系统；**不是**沙箱 |
| **进程崩溃隔离**（候选 I 独立进程） | 模块崩溃/卡死/死循环不拖垮主程序（心跳+超时+退避重启+强杀） | **不是权限隔离、不是安全沙箱**；进程内候选连崩溃隔离都弱 |
| **OS 级权限隔离**（受限令牌 / 作业对象 / AppContainer / 低完整性级别） | — | **第一阶段不实现**；因此模块进程以当前用户权限运行，**可读写该用户可读写的一切文件**；`--data-dir` 仅是**约定**，宿主无法强制 |

> **修正记录**：v1.0 稿及 `module-lifecycle.md` 初版中「模块只许写 `--data-dir`」的表述已按审查意见降级为「约定 + 无法强制」，全文档链统一（api §6 / lifecycle §6 / 本文件 R4）。

## 1. 风险清单

| # | 风险 | 来源/依据 | 概率 | 影响 | 缓解 | 回滚 |
|---|---|---|---|---|---|---|
| R1 | **iframe 同源隔离不成立**（实测：同源 iframe 可读写父页 DOM、可拿 `chrome.webview`；sandbox 下 DOM 被拦但桥对象仍在、宿主收不到消息） | `experiment-webview2.md`（实验 1 实测） | **已发生（定标）** | 高（若仍用无 sandbox iframe） | **默认改候选 B（独立 WebView2 控件）**；若用 sandbox iframe 变体须 `sandbox="allow-scripts"`（不带 allow-same-origin）+ 宿主 `WebMessageReceived.Source` 校验（**实验 1b 待验证**） | 关闭模块功能回路（`modulesEnabled=false`） |
| R2 | **模块静态资源映射**：实验 2 实测**可映射**（第二虚拟主机 `app-modules.local` → modules 目录 200；`WebRoot`=`…\AppData\Roaming\HeyueGal\wwwroot`） | `experiment-webview2.md`（实验 2 实测） | 已解除 | — | 采用「第二虚拟主机 → `ModulesDir`」（不扩大 `app.local` 根，避免同源面扩大）；正式接入时实机复核 | 回退内联/临时映射 |
| R3 | **破坏 v1.0 配置/数据** | `AppSettings.cs:90-131`；指南 §9.1 | 低 | 高 | 核心数据目录不变（`%APPDATA%\HeyueGal`）；只增字段（缺省补默认）；不再动既有 `settings.json` 语义；不写程序安装目录 | 数据布局未变可回旧版（v1.0 zip 在 `release\`） |
| R4 | **隔离边界被误称/误解**：把 capability 当 OS 沙箱；或文档/UI 宣称「模块只能访问 data-dir」 | 审查点 3 | 中 | 中–高（误导评审/用户） | 按 §0 表统一措辞；api §6 / lifecycle §6 已改；评审/发布前 grep 全文档「只能/data-dir/沙箱」字样核查；对外说明如实写「以当前用户权限运行」 | 文档勘误；后续版本研究 OS 级沙箱（不承诺） |
| R5 | **包来源/身份伪造**：无签名时 `modules.json` 与包同仓，仓库账号或源被篡改即可利用 | 审查点 2；指南 §5.5 | 中 | 高 | **纳入第一阶段**：主程序内置公钥 + 发布端签 `modules.json`（分离 `.sig`，ECDSA P-256/SHA-256）；验签在 install/update/checkUpdate 前强制执行；测试密钥仅测试构建 + `allowTestKeys`；**`publisher=official`/HTTPS/域名白名单不算签名替代** | 验签失败拒装/拒更新，保留现状；私钥泄露 → 轮换 `keyId`（多公钥表） |
| R5a | 签名私钥保管与轮换无流程；无吊销列表；若私钥泄露可伪造清单 | 审查点 2 衍生 | 低–中 | 高 | 私钥离线保管/CI secret【待确认】；内置公钥表支持多个 `keyId` 便于轮换；吊销留待后续；**不把签名扩到 wiki/nav 数据（本阶段）** | 清单修正 + 新 `keyId` 发布 |
| R6 | **过度设计/改造成分布式** | 顾问 01:49 警示 | 中 | 中 | Host/Core 留主进程；Resource/Analyzer 沿用；不拆 csproj；不用 ALC（除非进程内胜出）；不引 SQLite/DI；进程模型两案对比后定 | 停当前阶段；开关可退 |
| R7 | **模块进程/线程失控**：崩溃循环、卡死、僵尸 | 阶段 3 新机制 | 中 | 中 | 心跳 10 s×3；调用超时 30 s；退避 1/5/30 s、10 分钟≤3 次超限→`installed`+error（注销导航，可重试）；退出统一 `shutdown` 3 s 强杀；进程内候选必须 try/catch+超时（死循环拦不住→选择成本） | `modulesEnabled=false`；删 `modules\` |
| R8 | **安装/更新事务性失败**：半安装、更新中断、初始化失败留脏 | 指南 §5.2/§5.3/§9.2；审查点 4 | 中 | 中 | 安装→启动→initialize→health→**才注册导航**（失败保留安装，重试）；临时解压→校验→`.new/.old` 原子换名；`transition{from,to}` 启动恢复；更新前 `data\` 备份；health 失败自动回滚旧版 | `.old`/`.databak` 可还原；最坏删模块目录重装（data 保留） |
| R9 | **路径穿越/Windows 路径怪癖**：`..`、盘符、UNC、保留名、大小写碰撞、重复、重解析点 | 审查点 5 | 中 | 中–高 | `module-api.md` §3 九条规则 + 限额；解压前校验 + staging 遍历复查 | 拒装并清理 staging |
| R10 | **双份前端漂移**（wwwroot 与 ui-mock 手工同步） | 小本子 #9 | 中 | 中 | 每任务 node --check + 双份 dump-dom 断言 + diff=0 检查 | 以宿主版为准回补 mock |
| R11 | **测试缺口**：无单测/CI；WebView2 实机未验收 | current §9；B19 清单 | 高 | 高 | 阶段 2A 先固化测试基线（`--cli`/node --check/dump-dom 清单/实机清单）；阶段 3 六类演练；建议 2A 补 tests 工程（【待确认】） | 门槛不过不推进 |
| R12 | **工程化缺口**：无 .sln / CI；发布脚本在 `.workbuddy/tmp` 未入库 | current §1/§9 | 中 | 中 | 2A 可选 `.sln`；回归命令文档化；发版脚本入库（【待确认】） | — |
| R13 | **文档/行号漂移**：基于 01:44–02:20 快照 | 生成说明 | 高 | 低 | 引用带「文件+类/方法名+行号」；各阶段开工刷新 | 文档修订 |
| R14 | **性能/体积**：每模块多进程内存/启动时延；包体积大（主程序 exe 67 MB） | A12 体积 | 中 | 低–中 | 模块包独立按需下载；按需初始化（activate 懒加载）；不静默更新 | 不装即无影响 |
| R15 | **授权/纪律**：未授权 commit/push/release；破坏 `.ghrepo` 未提交改动 | 协作板 v5-17/18 | — | — | 发布动作需明确授权；`.ghrepo` 禁 reset/checkout--/clean；每步留痕 | 越权前停手回报 |

## 2. 回滚方案（三档）

- **档 A 功能开关（分钟级）**：`settings.json.modulesEnabled`（默认 false，阶段 2B 预留）→ 关闭即模块链路休眠；`modules\` 目录整体可删，核心数据不动。
- **档 B 阶段回退（小时级）**：每阶段/子阶段独立 commit（2A、2B 分开）与独立候选包；回退上一阶段构建（`release\` 留旧包，v1.0 包也在）；数据只增不改，旧版读 `settings.json` 忽略新字段（`SettingsStore.Load` 反序列化——【待验证】实测）。
- **档 C 版本回滚（发布级）**：Release 保留旧附件；说明写清回退方式；不删用户 `%APPDATA%\HeyueGal`。

## 3. 阶段门禁（Go / No-Go，含 2A/2B 拆分）

| 里程碑 | 必须满足 |
|---|---|
| 阶段 1 → 2A | 五份文档 v1.1 经复审通过；两项实验报告被接受且落点（候选 B 默认；A 需 1b）被认可；§12【待确认】项（数据目录维持/` .sln` 等）有答复 |
| 2A → 2B | 2A 验收：测试基线落档 + 行为零变化（无新 action/字段/页面）+ `--cli` 与 build/`node --check`/dump-dom 基线全过 + 旧 `settings.json` 读入一致 |
| 2B → 3 | 2B 验收：**v1 请求→v1 响应**（全现有 action 逐字段一致）、v2 请求→v2 信封且 data 相等、v1↔v2 切换正确、`init.modules==[]` 零可见变化、`module.list` 空数组、`modulesEnabled=false` 无触发；回归全绿 |
| 阶段 3 → 4 | 验证：验签强制（错签/缺签/未知 key 均拒装）；六类演练（杀进程/断网/篡改包/错签/更新中断/磁盘不足）+ 指南 §9.2 五条 + 实机清单相关项 + **PoC 进程模型数据齐、选型有结论** + 实验 1b 回填 |
| 阶段 4/5 → 发布 | 实机验收 + 安全复核（R1/R4/R5/R9）+ 老板授权 |
| 任意阶段 | R1（若启用 A）/R3/R5/R9 触发 → 停线回滚复盘 |

## 4. 待验证 / 待确认

【待验证】① 实验 1b（`WebMessageReceived.Source` 主框架/子框架/独立控件区分）；② 独立 WebView2 控件（候选 B）实操（共享 UDF、消息转发的实机验证）；③ 旧版读新增 `settings.json` 字段行为实测；④ 模块源下载可达性（raw/Pages/Release assets）；⑤ JSON-RPC（若进程外）大 payload/编码稳定性；⑥ 独立虚拟主机指向真实 `%APPDATA%\HeyueGal\modules` 的正式接入复核；⑦ `Analyzer` 是否已含引擎规则（阶段 4 前复核）。
【待确认】① 签名私钥保管/轮换流程；是否把 `data/manifest.json` 也签名；② `.sln`/单测/CI 是否引入；③ 模块包存 `data\packages\` 还是 Release assets；④ 备份目录 `modules\<id>.databak` 还是统一 `Backups\`；⑤ 阶段 5 文本提取 capability 方案；⑥ sandbox iframe 变体（A′）是否保留为低成本备选（取决于 1b）。
