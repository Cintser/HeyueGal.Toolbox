# module-api.md — 模块接口草案 v1.1（v2.0 阶段 1，第一轮审查后修订）

> 修订：2026-12-30 02:12 ｜ 线程 C ｜ 依据：第一轮审查意见 6 条（IPC 兼容 / 签名 / 隔离边界 / 顺序 / manifest 与包 / 阶段 2 拆分）+ 实验实测
> 本文件：**协议 + manifest + 签名 + 路径安全 + 权限** 的公共契约（进程外/进程内两案共用）；进程模型仍并列未定（见 proposal §4）。
> 标注：【事实】【决策】【待验证】【待确认】沿用；本草案**未实现**。

---

## 0. 版本字段各自管什么（审查点 1-3）

| 字段 | 管什么 | 谁定义 | 取值/规则 |
|---|---|---|---|
| `protocolVersion` | **宿主 ↔ 前端（WebView2）报文信封**的版本 | 本文 §1 | `1`（旧，默认，不带该字段=1）/ `2`（新信封） |
| `apiVersion` | **模块 ↔ 宿主**的模块契约版本（manifest 字段 / RPC 方法 / capability 集合） | 本文 §2–§6 | 整数 `1`；module `apiVersion` 必须 == 宿主支持值；与 protocolVersion **互不换算、各自演进** |
| `hostVersion` | 主程序版本（`AppInfo.Version` 读 csproj `<Version>`） | csproj | 与 `minHostVersion` / `maxHostVersion` 比较 |
| `version` | 模块自身版本（semver） | 模块 manifest | 只允许升级，不允许降级 |
| `dataSchemaVersion` | 模块私有数据 `data/` 结构版本 | 模块自管 | 模块自行迁移；宿主不读写在 `data/` 内容 |
| `schema` | 仓库清单 JSON 自身结构版本（`manifest.json` / `modules.json`） | 仓库 | 现有 `manifest.json` 为 `schema:1` |

---

## 1. 宿主 ↔ 前端 IPC：新旧双协议 + 向后兼容硬规则（审查点 1）

### 1.1 v1 协议（现状，**完全不变**）
- 请求 `{ id:number, action:string, payload:object }`（`app.js:10 callHost` → `postMessage`，`MainWindow.xaml.cs:581 OnWebMessage`）
- 响应：成功 `{ id, ok:true, data }`；失败 `{ id, ok:false, error:"string" }`（`:607-621`）
- 事件：`{ event:string, data:any }`（`:576 PostEvent`；前端 `app.js:1856 handleHostEvent`）
- 现有 44 个 action 的**语义、参数、返回结构一律不改**（只允许追加新 action）。

### 1.2 v2 协议（新增，按请求 opt-in）
```json
// 请求（前端 → 宿主）
{ "type":"request", "protocolVersion":2, "requestId":17, "action":"module.list", "params":{} }
// 成功响应（宿主 → 前端）
{ "type":"response", "protocolVersion":2, "requestId":17, "status":"ok", "data":{}, "error":null }
// 失败响应
{ "type":"response", "protocolVersion":2, "requestId":17, "status":"error", "data":null,
  "error": { "code":"module_not_found", "message":"…" } }
// 事件（宿主 → 前端）
{ "type":"event", "protocolVersion":2, "event":"moduleState", "data":{ "id":"gamecenter", "state":"updating", "progress":42 } }
```

### 1.3 处理规则（**旧请求必得旧响应**）
| # | 规则 |
|---|---|
| R1 | 宿主以**收到请求的报文形态**决定响应形态：请求**没有 `protocolVersion` 字段**（或 `protocolVersion <= 1`）→ 视为 v1 请求 → **必须回 v1 响应** `{id, ok, data | error:string}`，绝不回 v2 信封；`error` 仍为字符串（文案与 v1 既有语义一致）。 |
| R2 | 请求带 `protocolVersion:2`（且 `type:"request"`）→ 按 v2 处理 → 回 v2 响应（`requestId` 回填、`status`、`error:{code,message}`；`message` 与 v1 同场景的 `error` 文案一致）。 |
| R3 | 请求带不支持的版本（如 `protocolVersion:3`）→ 回 v2 形态错误 `{type:"response", protocolVersion:2, requestId, status:"error", error:{code:"protocol_unsupported"}}`（若连 `requestId` 都没有则无法回填，按 v1 失败语义丢弃并记日志）。 |
| R4 | **事件按客户端版本发**：宿主为每个 WebView2 记 `clientProtocol`（初值 1；取该 webview 最近一次成功解析的请求所带的 protocolVersion）。`clientProtocol==1` → 发 v1 事件 `{event,data}`；`==2` → 发 v2 事件 `{type:"event",protocolVersion:2,event,data}`。**同一窗口内不混发**。 |
| R5 | **同一 action 的 data 语义 v1/v2 完全一致**；差异只在信封（`id` vs `requestId`、`ok` vs `status`、`error:string` vs `error:{code,message}`）。不得为 v2 改变任何现有 action 的参数或返回结构。 |
| R6 | v1 解析/响应路径在整个 v2.x 周期内**长期保留**（不是过渡临时）；任何版本不得删除 v1 分支。 |
| R7 | 新 action（`module.*` 等）**同时**接受 v1/v2 两种请求形态、各自回对应信封；v1 客户端调用新 action 得到的 `data` 结构与 v2 相同。 |
| R8 | 未知 action：与现状一致返回失败（v1 调用回 `{id,ok:false,error:…}`；v2 调用回 `status:"error"` + `method_not_found`，文案一致）。 |
| R9 | 兼容回归测试（阶段 2B 实施时必做）：用 v1 请求走遍现有 action 断言响应形态=旧信封；用 v2 请求调同一 action 断言 data 相等；混合序列（v1→v2→v1）断言 `clientProtocol` 切换正确。 |

---

## 2. 模块清单 `manifest.json`（审查点 5；指南 §5 字段全含）

```json
{
  "id": "gamecenter",
  "name": "游戏中心",
  "version": "1.0.0",
  "minHostVersion": "2.0",
  "maxHostVersion": "3.0",
  "apiVersion": 1,
  "publisher": "official",
  "dependencies": [],
  "permissions": ["files.pick", "open.external", "notify", "app.info"],
  "runtime": "process",
  "entry": "gamecenter.exe",
  "entryType": "",
  "args": ["--data-dir", "{dataDir}"],
  "webEntry": "web/index.html",
  "icon": "gamepad",
  "dataSchemaVersion": 1,
  "files": [
    { "path": "gamecenter.exe", "size": 12345678, "sha256": "…" },
    { "path": "web/index.html", "size": 2048, "sha256": "…" }
  ]
}
```

### 2.1 `runtime` 与 `entry` 语义（不提前定死进程模型）
| `runtime` 取值 | `entry` 语义 | 其他字段 | 说明 |
|---|---|---|---|
| `process`（进程外） | **相对模块根的可执行文件名**（如 `gamecenter.exe`）；存在且为 PE 可执行；宿主以 `entry` + `args`（`{dataDir}` 占位替换）启动 | 忽略 `entryType` | 候选 I |
| `inproc`（进程内） | **相对模块根的程序集文件名**（如 `gamecenter.dll`，.NET 程序集）；`entryType` 必填 = 实现 `IModule` 的类型全名 | `entryType` 必填 | 候选 II（仅当 PoC 选它时启用） |

- manifest 设计**同时容纳两种候选**（`runtime` 字段 + 双字段并存）；阶段 3 选型后，校验只放行被采纳的 `runtime` 值（另一个值按 `bad_request` 拒绝，或在 `allowRuntime` 配置里切换）。
- 禁止：`runtime` 缺省/其他值 → 拒装。

### 2.2 `manifest.json` 与 `files[]` 的关系（审查点 5）
- **`files[]` 不包含 `manifest.json` 自身**（否则自引用循环）。
- `manifest.json` 的完整性由两级保证：① **已签名的 `modules.json`**（§4）里的包级 `sha256` 覆盖整个 zip（含 manifest.json）；② 解压后宿主做**结构校验 + 全量对账**：
  - `manifest.json` 必须存在、`id`/`version` 与清单条目一致、`files[]` 每项（path/size/sha256）与包内实际文件逐一相符；
  - **包内实际文件集合必须与 `files[]` ∪ `{manifest.json}` 完全相等**（多出未登记文件 → 拒装；登记了但缺失 → 拒装）。
- 结论：任何对 `manifest.json` 的改动都会破坏包级 sha256 或被对账当场拒掉。

### 2.3 包结构
```
<id>-<version>.zip
├─ manifest.json
├─ <runtime entry>（exe 或 dll；inproc 必带 entryType）
├─ <其余 files[] 文件…（web/、依赖等）>
└─ （无其他文件）
```
`webEntry` 必须落在 `files[]` 中且以 `web/` 开头（防越界引用）。

---

## 3. 路径与包结构安全规则（审查点 5，Windows 专项）

解压每个 entry 之前先做规范化校验；**任一条不满足 → `path_traversal_blocked` / `path_invalid`，整包拒装**：
1. **绝对/越界**：拒绝盘符前缀（`C:`、`C:\`）、UNC（`\\server\share`）、以 `\` 或 `/` 开头、含驱动器相对路径（`C:foo`）、任何 `..` 段、空段、`.` 段。
2. **路径分隔与规范化**：`/` 与 `\` 统一；拼接后用 `Path.GetFullPath` 规范化，结果必须 `StartsWith(stagingDir + separator, OrdinalIgnoreCase)`。
3. **大小写碰撞**：NTFS 默认不区分大小写 → 用 `OrdinalIgnoreCase` 建集合检测「同一路径不同大小写」（`A.txt` 与 `a.txt` 同包出现 → 拒）。
4. **重复路径**：规范化 + 忽略大小写后去重，任一重复 → 拒。
5. **Windows 保留/非法名**：任一段命中 `CON、PRN、AUX、NUL、COM1–COM9、LPT1–LPT9`（不含/含扩展名均拒）、非法字符 `< > : " | ? *`、控制字符（<0x20）、以空格或点结尾的段 → 拒。
6. **长度**：单段 >255 字符、相对总路径 >240 字符 → 拒。
7. **符号链接 / 重解析点**：zip entry 的 Unix 模式含 `S_IFLNK`（0xA000）→ 拒；解压时与解压后遍历 staging 目录，任何 `FileAttributes.ReparsePoint`（符号链接/联接点）→ 拒绝并清理。
8. **条目数 / 总量限额**：沿用 `ExtractLimits`（`Core.cs:13`）思路设：条目 ≤ 2000、单文件解压后 ≤ 512 MB、总展开 ≤ 2 GB、压缩比阈值；超限即中止并清理。
9. **大小写/保留名同样应用于 `files[]` 的 `path` 字段**（manifest 里写非法路径 → 结构校验拒）。

---

## 4. 模块发布清单签名（审查点 2；**不再推迟到阶段 6**）

- **签什么**：仓库 `data/modules.json`（模块注册表，包含各模块 `version / apiVersion / minHostVersion / maxHostVersion / sha256 / size / url / webEntry / runtime …`）。签名**分离存放**于 `data/modules.json.sig`（避免自引用）：
  ```json
  { "alg":"ES256", "keyId":"hy-official-2026a", "value":"<base64(ECDSA P-256 / SHA-256 over modules.json 原始字节)>" }
  ```
- **算法**：ECDSA P-256（`SHA256`）——.NET 8 内置 `ECDsa`，不引新依赖；不用 Ed25519（.NET 8 BCL 无内置）。备选说明：RSA-4096 也可，但密钥/签名字节更长，不选。
- **信任根（主程序内置）**：主程序编译期内置**可信公钥表**（`keyId → 公钥`，至少 1 把生产公钥；允许以后追加以支持轮换）。验签步骤：
  1. 取 `modules.json` 原始字节 + `modules.json.sig`；
  2. `keyId` 必须在宿主内置公钥表内 → 否则 `untrusted_key`，**拒绝**；
  3. 用该公钥验 `value` 对原始字节的签名 → 失败 `signature_invalid`，**拒绝**（不解析、不安装、不更新）；
  4. 通过后才解析 `modules.json` 并信任其中每个模块条目的 `sha256/size/url/...`。
- **完整性 vs 身份**：`sha256`（包级 + `files[]` 逐文件）继续只负责**完整性**；签名负责**发布者身份**（确认清单来自官方发布端）。**`publisher=="official"` 字段、HTTPS、可信域名白名单都不能替代验签**——它们只是辅助约束（防误配/降级）。
- **正式 vs 测试**：
  - 正式模块安装/更新**必须**验签通过（生产公钥）；
  - **测试包**可用测试密钥（`keyId:"hy-test-*"`）签发；宿主只有显式开启 `allowTestKeys`（默认关，仅开发/测试构建可用）才接受测试公钥；正式发布构建不启用测试密钥；
  - 清单条目可带 `"channel":"test"` 标签，正式通道安装流程对 `channel!=stable` 的包拒装，除非 `allowTestKeys=true`。
- **验签时机**：`module.install` / `module.update` / `module.checkUpdate` 每次拉取清单都要验签；验签失败→状态回 `install_failed` / `update_failed`，错误码 `signature_invalid` / `untrusted_key` / `signature_missing`。
- **待确认**：私钥保管（离线机器/CI secret）与轮换流程；签名是否同时覆盖 `data/manifest.json`（wiki/nav 数据）——本阶段只要求 `modules.json`，扩大范围留待评审。
- **残余风险**：若私钥泄露可伪造清单；依赖离线保管 + 可轮换 `keyId`；无吊销列表（待后续）。

---

## 5. 宿主新增 action（模块管理面，阶段 3 实施；v1/v2 双形态均可调用）

| action | params | 返回 | 说明 |
|---|---|---|---|
| `module.list` | `{}` | `{ modules:[{id,name,version,state,runtime,icon,navOrder,webEntry,runtimeState?,error?}] }` | 永远成功；`state` 取 lifecycle 状态集 |
| `module.call` | `{ id, method, params }` | `{ ok, result }` 或错误 | 转发到模块；超时 30 s |
| `module.install` / `module.update` / `module.uninstall` / `module.setEnabled` | `{ id }`（uninstall 可带 `purgeData`） | `{ ok, state, error? }` | 异步进度走 `moduleState` 事件 |
| `module.checkUpdate` | `{}` | `{ updated, modules:[…] }` | 拉 `modules.json`（**先验签**）对比版本 |

`init` 返回追加字段：`modules: [ {id,name,icon,version,state,runtimeState,webEntry} ]`——**只列「已启用且运行健康」的模块**（见 lifecycle §1/§2）；无模块时为 `[]`，旧前端忽略未知字段。
事件：`moduleState { id, state, runtimeState?, progress?, error? }`。

---

## 6. 权限与隔离边界（审查点 3；措辞按审查意见收紧）

- **capability（API 级权限）**：仅约束「模块 → 宿主」通过 `module.call` / `host.call` 请求的宿主能力；白名单第一阶段仅 `files.pick`、`open.external`、`notify`、`app.info`；校验在**宿主端**执行（声明 `permissions` + 宿主全局白名单 + 参数校验）。**未授权能力一律拒绝**。
- **这不是 OS 级隔离**：capability 不阻止模块进程/程序集直接调用 OS API 或访问文件系统。
- **进程崩溃隔离**：独立进程只保证「模块崩溃/卡死不拖垮主程序」；**不等于**权限隔离或安全沙箱；进程内候选则连崩溃隔离都弱（见 proposal §4）。
- **OS 级权限隔离**：第一阶段**不实现**复杂沙箱（受限令牌 / 作业对象 / AppContainer / 低完整性级别等均不做）。→ **不得声称「模块只能访问 data-dir」**：真实情况是——模块以当前用户权限运行，能读写该用户可读写的文件；`--data-dir` 只是**约定**的私有数据位置，宿主无法强制。唯一被强制的是「经宿主通道的能力调用」。
- 模块页前端（按实验结论，见 proposal §3.4）：sandbox iframe 或独立 WebView2 控件；模块页**不应**直接调用宿主 `callHost`；宿主端对 `WebMessageReceived` 建议增加 `Source` 校验（实验 1b 待验证）。

---

## 7. 模块前端 API（按实验 1 结论修订）

- **同源 iframe（无 sandbox）已证不可用**（可读写父页 DOM、可拿 `chrome.webview`）。默认方案 = **候选 B：独立 WebView2 控件**承载模块页；若评审接受「sandbox iframe」变体（需 `sandbox="allow-scripts"` 且**不带** `allow-same-origin` + 宿主 Source 校验实验 1b 通过）则按 proposal §3.4 补充规则。
- 通信（无论 A/B）：模块页 ↔ 宿主 = 命名空间化 `postMessage`/控件桥；父页/宿主校验 `event.source`（A）或控件身份（B）+ `msg.source==='hy-module'` + `msg.id===expectedId`；模块页**不得**出现任何 `callHost('task.start'…)` 等核心 action 调用（宿主端拒绝非白名单来源）。
- 模块页 `localStorage`：A 变体（sandbox）下不可用 → 状态存宿主（模块 `data/`）或内存；B 下按独立控件 userData 存储（命名空间 `hy_mod_<id>_`）。

---

## 8. 仓库数据：`.ghrepo/data/modules.json` + `modules.json.sig`

```json
{
  "schema": 1,
  "updated": "2026-12-30",
  "modules": {
    "gamecenter": {
      "name": "游戏中心", "description": "…",
      "version": "1.0.0", "apiVersion": 1,
      "minHostVersion": "2.0", "maxHostVersion": "3.0",
      "publisher": "official", "channel": "stable",
      "runtime": "process",
      "size": 12345678, "sha256": "<64hex>",
      "url": "https://raw.githubusercontent.com/Cintser/HeyueGal.Toolbox/main/data/packages/gamecenter-1.0.0.zip",
      "webEntry": "web/index.html", "icon": "gamepad"
    }
  }
}
```
- 下载源：`FetchFirstAsync` 多源竞速（raw → Pages → 备用）；**先验签 `modules.json`**，再按 `size`+`sha256` 校验包。
- 包存放位置（`data/packages/` vs Release assets）【待确认】；签名格式见 §4。

---

## 9. 错误码（补充）

`module_not_found / module_not_installed / module_not_running / module_crashed / module_timeout / module_start_failed / protocol_unsupported / host_too_old / host_too_new / capability_denied / capability_failed / bad_request / method_not_found / install_failed / update_failed / uninstall_failed / insufficient_space / integrity_failed / source_untrusted / path_traversal_blocked / signature_invalid / signature_missing / untrusted_key / path_invalid / path_case_collision / path_reserved_name / reparse_point`

---

## 10. 未决 / 待验证

1. **实验 1b**（待验证）：`WebMessageReceived.Source` 对主框架/sandbox 子框架/候选 B 独立控件的区分；sandbox iframe 变体（A′）是否值得保留。
2. 签名私钥保管/轮换/吊销清单；是否把 `data/manifest.json`（wiki/nav）也纳入签名（本阶段不做）。
3. 进程外 vs 进程内 PoC（阶段 3 前）；`runtime` 字段选型后锁定值。
4. 下载源可达性（raw/Pages/Release assets 哪条在本机通）。
5. `module.call` 是否需要流式进度/长任务（当前只 `moduleState` 事件）。
