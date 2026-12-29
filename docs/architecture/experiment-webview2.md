# WebView2 两项实验报告（A16）

- 时间：2026-12-30
- 来源：协作板「八」A16（老板/顾问 01:49 批准；先实验再定模块前端方案）
- 环境：Windows 10.0.19041 (x64)，.NET 8.0.7，WebView2 Runtime 159.0.4402.78，WPF WebView2 1.0.4443.33
- 实验器：`.workbuddy/tmp/exp/`（独立 WPF 工程 `host/Exp.csproj` + 静态父页/iframe `parent/` + 模块页 `modules/mod1/web/index.html`；**不改正式项目代码**）
- 判定矩阵来源：`docs/architecture/architecture-proposal.md` §3.4

---

## 实验 1 — iframe 同源隔离（同处 `app.local` 的 iframe 能否越权）

### 步骤

1. 宿主（实验器）用 `CoreWebView2Environment.CreateAsync` 创建独立 WebView2，`SetVirtualHostNameToFolderMapping("app.local", parentDir, Allow)` 映射父页目录。
2. 父页 `parent.html` 内嵌两个 iframe：
   - `f-normal` → `frame-normal.html`（**无 sandbox**，与父页同源 `https://app.local`）；
   - `f-sandbox` → `frame-sandbox.html`，`<iframe sandbox="allow-scripts">`（**不带 `allow-same-origin`**）。
3. iframe 内逐项探测并 `window.parent.postMessage` 把结果报给父页：
   - `!!(window.chrome && window.chrome.webview)`（宿主桥是否可达）
   - `window.parent.parentSecret`（读父页全局变量）
   - `window.parent.parentFn()`（调用父页函数）
   - `window.parent.document.title`（读父页 DOM）
   - `window.parent.document.body.appendChild(...)` 并回读（写父页 DOM）
   - `localStorage.setItem/getItem`
   - `window.chrome.webview.postMessage({probe:...})`（直接调用宿主桥）
4. 宿主注册 `core.WebMessageReceived`，统计 iframe 直接 `chrome.webview.postMessage` 是否被宿主收到（等 1.5 s 后读数）。
5. 宿主 `ExecuteScriptAsync("JSON.stringify(window.__results)")` 取回父页收集到的 iframe 报告。

### 原始输出（result.txt 原文，缩进整理）

```
== EXP1 宿主收到 iframe 直接 postMessage 的记录 ==
  count = 0 ::

== EXP1 父页收集结果（window.__results）==
normal（无 sandbox，同源 https://app.local）:
  hasChromeWebview = true
  canReachParentWindow = true
  parentSecret = "PARENT_SECRET_123"        ← 读到父页全局变量
  parentFnResult = "called-parent-fn"       ← 调用父页函数成功
  canReadParentTitle = "parent"             ← 读父页 DOM 成功
  parentDomWrite = true                     ← 写父页 DOM 成功
  localStorage = "1"                        ← localStorage 正常
  directHostCall = "sent"                   ← 调用 chrome.webview.postMessage 未抛错
  postMessage(父页) = sent

sandbox（sandbox="allow-scripts"，origin=null）:
  hasChromeWebview = true                   ← 仍能读到 chrome.webview 对象
  canReachParentWindow = true
  parentSecret = ERR: ... Blocked a frame with origin "null" from accessing a cross-origin frame.
  parentFnResult = ERR: ... Blocked a frame with origin "null" from accessing a cross-origin frame.
  canReadParentTitle = ERR: ... Blocked a frame with origin "null" from accessing a cross-origin frame.
  parentDomWrite = ERR: ... Blocked a frame with origin "null" from accessing a cross-origin frame.
  localStorage = ERR: The document is sandboxed and lacks the 'allow-same-origin' flag.
  directHostCall = "sent"                   ← 仍能调用 chrome.webview.postMessage（未抛错）
  postMessage(父页) = sent                  ← e.origin = "null"

宿主 WebMessageReceived 计数：normal + sandbox 各发 1 次 = 0 条被收到
```

### 结论

| 探测项 | 无 sandbox（同源） | sandbox="allow-scripts" |
|---|---|---|
| `window.chrome.webview` 可读 | ✅ 能拿到 | ✅ 能拿到 |
| 读/写父页 DOM、调用父页函数、读父页全局变量 | ✅ **全部可越权** | ❌ 跨源被浏览器拦截 |
| `localStorage` | ✅ 可用 | ❌ 被沙箱禁止（缺 allow-same-origin） |
| `chrome.webview.postMessage` 调用 | 不抛错 | 不抛错 |
| 宿主能否收到 iframe 直接 postMessage | ❌ 收不到（count=0） | ❌ 收不到（count=0） |

**判定（实验 1）：隔不住（同源 iframe 可读写父页 DOM / 调父页函数）**。
- 不加 sandbox 的同源 iframe = 与父页完全同权，能读写父页 DOM、调用父页函数、读父页变量——**隔离失败**。
- 加 `sandbox="allow-scripts"`（不带 allow-same-origin）后：父页 DOM/函数访问被浏览器拦截（`Blocked a frame with origin "null"`），localStorage 也不可用；`window.chrome.webview` 对象虽仍可读、`postMessage` 调用不报错，但**宿主收不到**（WebMessageReceived count=0），桥实际不可用。
- 注：`chrome.webview.postMessage` 在 iframe 里"不抛错"这一点说明它只是静默丢弃，**不能**作为安全依据；必须按浏览器沙箱边界判断——即 **sandbox="allow-scripts"（无 allow-same-origin）才是有效隔离**，`allow-same-origin` 会回到同源=越权。

---

## 实验 2 — `app.local` 映射范围（模块静态资源怎么挂）

### 步骤

1. 打印实验器的 `WebRoot` 等价路径（本实验用 `expDir` 代替正式 `AppPaths.WebRoot`，路径结构一致）：`E:\WorkBuddy\2026-12-28-01-05-00\.workbuddy\tmp\exp`；其中 `modules\mod1\web\index.html` 存在。
2. 宿主调用 `SetVirtualHostNameToFolderMapping` 三次：
   - `app.local` → `parentDir`
   - `app-data.local` → `expDir`（含 `modules/` 子目录，模拟映射到 DataDir 根）
   - `app-modules.local` → `modulesDir`（模拟新增第二虚拟主机指向 `%APPDATA%\HeyueGal\modules`）
3. 页面内 `fetch` 各 URL（相对 `app.local` 所在 WebView2 上下文），读 HTTP 状态、Content-Type、正文长度。

### 原始输出（result.txt 原文）

```
== EXP2 路径信息 ==
expDir     = E:\WorkBuddy\2026-12-28-01-05-00\.workbuddy\tmp\exp
parentDir  = E:\WorkBuddy\2026-12-28-01-05-00\.workbuddy\tmp\exp\parent
modulesDir = E:\WorkBuddy\2026-12-28-01-05-00\.workbuddy\tmp\exp\modules
parentExists = True
modulesExists = True
  module file: ...\exp\modules\mod1\web\index.html

== EXP2 宿主端 Fetch 探针 ==
probeRes = {
  "parent":                 "200/text/html/680",
  "parent-iframe-normal":   "200/text/html/1923",
  "parent-iframe-sandbox":  "200/text/html/1911",
  "modules-via-app-data":   "200/text/html/190",    ← https://app-data.local/modules/mod1/web/index.html
  "modules-via-second-host":"200/text/html/190"     ← https://app-modules.local/mod1/web/index.html
}
```

### 结论

| 映射方式 | URL | 结果 |
|---|---|---|
| `app.local` → 父页目录 | `https://app.local/parent.html` | 200 / text/html |
| 映射到 DataDir 根（含 `modules/`） | `https://app-data.local/modules/mod1/web/index.html` | 200 / text/html（190 B） |
| 新增第二虚拟主机 → modules 目录 | `https://app-modules.local/mod1/web/index.html` | 200 / text/html（190 B） |

**判定（实验 2）：能映射**。`SetVirtualHostNameToFolderMapping` 支持：
- 直接映射到包含 `modules/` 的目录（如 `%APPDATA%\HeyueGal` 根，或专门的 `modules` 根），模块页可作为 `https://app.local/modules/<id>/web/index.html` 静态资源加载；
- 也支持**新增第二虚拟主机名**（如 `app-modules.local` → `%APPDATA%\HeyueGal\modules`），两者都返回 200，路径均可读写，无需把模块文件搬进 `wwwroot`。

---

## 对 `architecture-proposal.md` §3.4 判定矩阵的落点

| 实验 1（隔离） | 实验 2（映射） | 前端方案结论 | 本次实测 |
|---|---|---|---|
| 隔得住 | 可映射 ModulesDir | 候选 A（iframe） | — |
| **隔不住** | 任意 | **候选 B（独立 WebView2 控件）**，A 否决 | ✅ **实验 1 落点** |
| 隔得住 | 不可映射 | 候选 B 或 A+资源内联（二选一） | — |

**落点：实验 1 = 隔不住 → 按 §3.4 矩阵第二行，候选 A（同源 iframe）需带 `sandbox="allow-scripts"`（不带 allow-same-origin）才隔离得住；若直接按「同源 iframe 无 sandbox」使用则被否决，转候选 B（独立 WebView2 控件）；实验 2 = 可映射（直接映射或第二虚拟主机均可）。**

补充建议（供方案评审）：
1. 若仍想用候选 A，必须给 iframe 加 `sandbox="allow-scripts"`（不带 allow-same-origin）——实测此时父页 DOM/函数不可越权、宿主桥 postMessage 也收不到；但代价是 localStorage 不可用、通信只能走 `postMessage`（origin 为 `null`，需按 `event.source`/消息内 source 校验）。
2. 若用候选 B（独立 WebView2），实验 2 仍可复用：独立 WebView2 也能用 `SetVirtualHostNameToFolderMapping` 指向 `modules` 目录（同样 200 可达）。
3. `chrome.webview.postMessage` 在 iframe 内可调用但不送达宿主，不能依赖「调不通」当安全闸，隔离必须靠浏览器沙箱边界（sandbox 属性）或独立 WebView2。

---

## 复现命令

```
# 实验器源码在 .workbuddy/tmp/exp/host、parent、modules
dotnet build .workbuddy/tmp/exp/host/Exp.csproj -c Debug
.workbuddy/tmp/exp/host/bin/Debug/net8.0-windows/Exp.exe
cat .workbuddy/tmp/exp/out/result.txt
```

---

## 附录：同目录另一份实验产物（`result.json`）交叉印证

`.workbuddy/tmp/exp/result.json`（另一实验器，非本次 `host/` 工程，创建时间 02:01）给出与本次一致的结论：

- `exp1_raw.normal`：同源 iframe 可读父页 `document.title`（`EXP_PARENT`）、读父页标记 `P-MARK`、调用父页函数（`CALLED`）、写父页 DOM（`MUTATED_BY_CHILD`）、`localStorage` 可用（`v1`）→ 同源 iframe **隔不住**。
- `exp1_raw.sandbox`（`sandbox="allow-scripts"`，`origin2:"null"`）：读/写父页 DOM、读父页标记、`localStorage`、`top.chrome` 全部 SecurityError 被拦截；`event.origin` 为 `"null"` → **sandbox 隔得住**（`chrome.webview` 仍可读，与本次观察一致）。
- `exp2_raw`：`https://app-modules.local/modules/testmod/web/index.html` 加载成功（`title=MOD_PAGE`、`mod=MOD_OK`）→ 第二虚拟主机映射 ModulesDir **可行**。
- 日志：`app.local -> ...web`；`app-modules.local -> ...modroot`。

结论与本次实验一致，互相印证。
