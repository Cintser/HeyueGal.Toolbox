# module-lifecycle.md — 模块生命周期设计（v2.0 阶段 1，v1.1 第一轮审查后修订）

> 修订：2026-12-30 02:16 ｜ 线程 C ｜ 依据：第一轮审查意见（安装/初始化顺序、installed/disabled/enabled/runtimeState 区分、签名、隔离边界）+ `module-api.md` v1.1
> 与 01:49 裁决一致：独立部署 + 独立生命周期 + 明确接口；进程外/进程内两候选共用本状态机（进程外=启停真进程；进程内=加载/初始化程序集）。

## 1. 状态与「配置意图 / 运行实态」的区分（审查点 4）

**两维模型**（不再含糊）：
- **`state`**（对用户显示的状态，由下列持久意图 + 派生）：
  1. `not_installed` 未安装
  2. `downloading` 下载中（`progress 0–100`）
  3. `pending_install` 待安装（下载完、待解压落位）
  4. `installing` 安装中（解压 + 校验 + 落位）
  5. `updating` 更新中
  6. `installed` **已安装·未启用**：文件已正确落位并通过全部校验；**未启用**（无进程/无程序集加载、无导航注册）。首次安装完成、或启动/初始化失败回落均落此态（后者带 `error`，支持「重试」）
  7. `enabled` **已启用且运行健康**：配置为启用 且 `runtimeState=="running"` 且 `health` 通过 且 **导航已注册**（=「可用」的唯一状态）
  8. `disabled` **已停用**：曾启用、被用户主动停用（`userDisabled=true`）；可「启用」
  9. `install_failed` 安装/更新失败（带 `error.code`；保留旧版本与数据）
  10. `incompatible` 不兼容（`apiVersion` 不等 / `hostVersion` 不在 `[minHostVersion,maxHostVersion]` / `runtime` 不被允许）
  11. `uninstalling` 卸载中（短暂态）
- **`runtimeState`**（运行期子状态，仅存在被启用意图的模块上）：`stopped`（未启动）/ `starting`（启动+初始化中）/ `running`（initialize+health 通过）/ `error`（启动/初始化/健康检查失败，带 `error`）。
- 关系：`state == enabled ⇔ 配置启用 且 runtimeState == running 且 导航已注册`；`state == installed` 或 `disabled` 时 `runtimeState == stopped`；`runtimeState == error` 时 `state` 落 `installed`（带 error，可重试）或 `install_failed`（安装阶段失败）。
- 持久文件 `modules-state.json` 只存 **意图**：`{ enabled:bool, userDisabled:bool, installedVersion, previousVersion?, ... }`，`state`/`runtimeState` 为运行时派生（重启后按文件+意图重建）。
- **不靠文件夹是否存在判态**：由 `modules-state.json` + 目录存在 + `manifest.json` 校验 + 兼容检查 + 运行探测 交叉推导（state 说 enabled 但目录没了 → `not_installed`；目录在但校验/兼容/签名记录不过 → `incompatible` / `install_failed`）。

## 2. 转移（含审查点 4 的顺序修正）

```
not_installed --install-->
  downloading → pending_install → installing → installed            （装完默认"未启用"，不注册导航）
      │ 兼容/验签/完整性/对账失败 → install_failed / incompatible
installed --enable-->
  starting → initialize → health 通过 → enabled（此时才【注册导航】）
      ├─ initialize 或 health 失败 → 不注册导航，state 回 installed（带 error），**保留安装文件**，[重试] 重新走 enable
enabled --disable（用户）--> disabled（停止+注销导航）
disabled --enable--> starting → … → enabled
enabled/installed/disabled --update--> updating → installing → installed（新版落位）
      → 若原本 enabled：重新 starting→initialize→health；全过→enabled（导航重注册）；任一失败→用 <id>.old 回滚旧版
任意已装态 --uninstall--> uninstalling → not_installed（data\ 默认保留；purgeData 才删）
enabled --崩溃/心跳超限--> runtimeState=error；自动重启退避 1s/5s/30s、10 分钟≤3 次；超限 → 注销导航，state=installed（带 error，可重试）
```

**审查点 4 明确：顺序 = 安装 → 启动 → initialize → health 检查成功 → 再注册导航**。
- 导航注册条件 = `state==enabled`（即 配置启用 + runtimeState==running + health 通过）。
- 初始化失败：**不显示可用模块页面**（不注册导航；`init.modules` 不含它），**保留安装文件**，状态 `installed` + `error:{code:"module_start_failed"|"module_init_failed"|"module_health_failed"}`，前端显示「已安装·启动失败：[重试]」。
- 重试 = 重新走 `enable` 流程（start→initialize→health→注册导航），不重新下载安装。

## 3. 安装流程（审查点 4 重排；审查点 2/5 纳入）

| 步 | 动作 | 失败处理 |
|---|---|---|
| 1 | **验签清单**：拉 `modules.json` + `modules.json.sig`；`keyId` 在宿主内置公钥表 + 验签通过（`module-api.md` §4）→ 才信任清单条目 | `signature_invalid` / `untrusted_key` / `signature_missing` → `install_failed`（不下载） |
| 2 | **兼容性检查**：`apiVersion==1`、`minHostVersion ≤ hostVersion ≤ maxHostVersion`、`runtime` 属于当前启用值、`dependencies` 为 `[]`（第一阶段） | `incompatible` |
| 3 | 下载模块包（`FetchFirstAsync` 多源竞速到 `%TEMP%\heyue_mod_<id>_<ver>.zip`；`sha256/size` 取自已验签清单） | `install_failed`（网络） |
| 4 | **完整性校验**：包级 `size`+`sha256`（必须全过） | `integrity_failed`，删临时包 |
| 5 | 解压到临时 staging（`<id>.new`）→ **路径安全逐条校验**（`module-api.md` §3：绝对路径/`..`/大小写碰撞/重复/保留名/非法字符/重解析点/限额） | `path_traversal_blocked`/`path_invalid` 等，清 staging |
| 6 | **manifest 结构校验 + 全量对账**：`manifest.json` 存在、`id/version` 一致；`files[]` 逐项 size+sha256 相符；**包内文件集合 == `files[]` ∪ `{manifest.json}`**（多/少都拒）；`webEntry` 在 `files[]` 且 `web/` 开头 | `integrity_failed` / `bad_request`，清 staging |
| 7 | **落位**：`<id>`（旧）→ `<id>.old`；`<id>.new` → `<id>`；写 `modules-state.json`（`enabled:false`，`installedVersion`）；状态 = `installed`（未启用、**不注册导航**） | 换名失败回滚 `<id>.old` |
| 8 | 通知：`moduleState{id, state:"installed"}` + toast「已安装 游戏中心 v1.0.0」 | — |
| 9 | （若安装即启用开关打开）走 §2 `enable` 流程：启动 → initialize → health → 注册导航 | 见 §2 |
| — | 成功删 `<id>.old`（更新场景保留一版） | — |

> 注：与 v1.0 稿的差异——把「注册导航 / 初始化」从安装尾部拿出，改为**独立的 enable 流程**；导航注册放到 health 通过之后（审查点 4）。

## 4. 更新流程

- 触发：`module.checkUpdate`（先验签）发现清单 `version` > 已装 → 提示「有更新 [更新]」（仅手动，不做静默）。
- 步骤：验签清单 → 兼容检查 → 停模块（若 running：`deactivate`→`shutdown`，3 s 强杀）→ 备份 `data\` → `modules\<id>.databak` → 下载校验解压对账（同安装 3–6）→ 原子替换（`<id>.old` 留一版）→ 重新走 enable（start→initialize→health）→ 成功：清理 `.old`/`.databak`（保留到下一次启动）；失败：`<id>.old` 换回旧版 + `data\` 还原 → 状态回滚到旧版 `installed/enabled`，报 `update_failed`。
- 中断恢复：`modules-state.json` 记 `transition:{id, from, to, ts}`；启动时发现未完成 transition：存在 `.old` 且 `<id>` 缺失/损坏 → 自动还原 `.old`；`.new` 残留 → 清理；`.databak` 残留 → 若 `data\` 异常则还原。
- 版本分离：主程序版本（`AppInfo.Version`）/ 清单 schema（`schema`）/ 模块版本（`version`）/ 模块数据（`dataSchemaVersion`）各自管理。

## 5. 卸载流程

1. 停模块：`shutdown`（3 s 强杀；进程内候选 `Shutdown`+ALC 卸载）。
2. 注销导航：前端 `removeModulePages(id)`；`init.modules` 不再含它。
3. 删 `modules\<id>\` 程序与 `web\`；删 staging/`.old`/`.new`/`.databak` 残留。
4. **默认保留 `data\`**；仅 `purgeData=true`（用户二次确认）才删 `data\`。
5. 清 `modules-state.json` 条目 → `not_installed`。

## 6. 安全要求对照（审查点 2/3 更新）

| 要求 | 本设计 | 状态 |
|---|---|---|
| 验证下载文件 SHA-256 | 包级 + `files[]` 逐文件（来自**已验签**的 `modules.json`） | 设计内 |
| **验证发布者身份** | **主程序内置公钥验签 `modules.json`（ECDSA P-256）——正式模块必须通过；测试密钥仅测试构建 + `allowTestKeys`** | 设计内（`module-api.md` §4） |
| 防路径穿越 | 解压前逐条校验 + 大小写碰撞/重复/保留名/非法字符/重解析点/长度/限额（`module-api.md` §3） | 设计内 |
| 防模块越权访问宿主功能 | capability 白名单（宿主端强制）；模块页不直连 `callHost`；宿主 `Source` 校验（待验证 1b） | 设计内（边界见 pose §2.6） |
| 限制模块写入权限 | **第一阶段做不到 OS 级**：进程以当前用户权限运行，`data\` 仅约定；如实标注，不宣称「只能访问 data-dir」 | **已知局限**（risk R4/R5） |
| 外部输入严格校验 | manifest/JSON/URL（仅 http/https）校验；Size/哈希上限 | 设计内 |
| 模块错误不导致主程序退出 | 进程外：天然隔离 + 监管；进程内：try/catch + 超时（死循环拦不住 → 选型成本项） | 视候选而定 |

## 7. 存储文件

- `%APPDATA%\HeyueGal\modules\modules-state.json`：`{ schema:1, transition?, modules:{ "<id>":{ enabled, userDisabled, installedVersion, previousVersion?, lastError?:{code,message}, updatedAt } } }`
- 目录：`<id>\`（当前版）、`<id>.new\`（staging）、`<id>.old\`（回滚用，成功后可删/更新场景保留一版）、`<id>.databak\`（更新前数据备份）。
- 【待确认】备份放 `modules\<id>.databak` 还是统一 `Backups\`；保留天数/份数。

## 8. 与现有代码的衔接（阶段 3 实施；阶段 2 不动）

`MainWindow.xaml.cs`：`DispatchAsync` 增 `module.*`、`init` 增 `modules`、窗口关闭统一停模块；`AppPaths` 增 `ModulesDir`；新增 `Services/ModuleHost.cs`（状态机+验签+监管+IPC）；前端 `registerModulePages/removeModulePages` + 管理页 + `ui-mock` 同步。
