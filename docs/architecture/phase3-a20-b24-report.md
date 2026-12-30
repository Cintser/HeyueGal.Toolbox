# 阶段 3 交付记录：A20 安装器与状态机 / B24 模块管理页接真数据

- 版本：v1.0（2026-12-30）
- 执行：线程 C 代做
- 配套：A21 进程模型 PoC 见同目录 `module-poc-report.md`

## 1. A20 实现清单

| 文件 | 变更 |
|---|---|
| `src/HeyueGal.Toolbox/Services/ModuleInstaller.cs` | 新增（C 代做）。`CheckUpdateAsync` / `InstallAsync` / `UpdateAsync` / `Uninstall` / `SetEnabled`；`VerifyAndParseRegistry`（`modules` 兼容对象映射与数组两种写法）、`CheckCompat`、`CompareVersions`、`FetchFirstTextAsync` / `FetchFirstBytesAsync`（多源竞速，支持 `file://` 便于离线测试） |
| `src/HeyueGal.Toolbox/Services/ModuleHost.cs` | 增 `StateFileOverride`（仅测试隔离状态文件；生产为空时仍为 `%APPDATA%\HeyueGal\modules-state.json`） |
| `src/HeyueGal.Toolbox/MainWindow.xaml.cs` | `DispatchAsync` 新增 `module.checkUpdate` / `module.install` / `module.update` / `module.uninstall` / `module.setEnabled`；`ModuleCtx()` 组装数据源（Pages 与 raw 双源 `modules.json` / `modules.json.sig`，包镜像 `Pages/packages/`）、事件回调与 `OnEnable` / `OnDisable` 监管钩子；`init.modules` 只返回 `state == enabled` 的模块（对齐 `module-api.md` §5） |

### 1.1 动作契约（实现值）

| action | params | 返回 |
|---|---|---|
| `module.checkUpdate` | `{}` | `{ updated, modules:[{id,name,description,version,latestVersion,installedVersion,size,icon,runtime,publisher,navOrder,webEntry,state,updateAvailable,error}], registryUpdated?, error? }` |
| `module.install` | `{ id }` | `{ ok, state, error? }`；过程推 `moduleState` 事件 |
| `module.update` | `{ id }` | `{ ok, state, error? }`；未安装返回 `module_not_installed` |
| `module.uninstall` | `{ id, purgeData? }` | `{ ok, state, error? }`；默认保留 `module-data/<id>`，`purgeData=true` 才删 |
| `module.setEnabled` | `{ id, enabled }` | `{ ok, state, error? }`；启用经 `OnEnable` 启动并健康检查，通过才置 `enabled`，失败回 `installed` + 错误码 |

安装流程：拉清单与签名 → `ModuleSignature.Verify`（ES256）→ 取条目 → `CheckCompat`（min/maxHost、apiVersion）→ 推 `downloading` → 下载（包级 `size` + `sha256`）→ 推 `pending_install` → 写临时 zip → 读包内 `manifest.json` → `ModuleManifestParser.Parse` + `id/version` 一致性校验 + manifest 兼容校验 → `ReconcileWithZip`（包内集合 == `files[] ∪ {manifest.json}`、逐文件 size+sha256、条目数/大小/压缩比/路径安全）→ 推 `installing` → 逐条 `ValidateUnderRoot` + `ValidatePath` 后解压到 staging → 旧目录移走、staging 换名、失败回滚 → 落盘 `installed` → 推 `moduleState`。事件序列实测固定为 `downloading → pending_install → installing → installed`。失败路径统一置 `install_failed`（更新为 `update_failed`）并记录错误码。

卸载：推 `uninstalling` → 删模块目录（失败时移入 `.staging` 再删）→ 可选删 `module-data/<id>` → 从状态文件移除记录 → 推 `not_installed`。

启用/停用：仅允许 `installed/disabled → enabled`、`enabled/installed → disabled`；`installed` 缺目录时置 `install_failed`。

### 1.2 错误码（本轮实际会返回）

`bad_request`、`module_not_found`、`module_not_installed`、`already_installed`、`signature_missing`、`signature_invalid`、`untrusted_key`、`integrity_failed`、路径类错误码（`ModulePathSafety`）、`host_too_old`、`host_too_new`、`install_failed`、`uninstall_failed`、`module_start_failed`、`module_crashed`。

### 1.3 白盒用例结果

执行环境：本机 Windows，`Debug` 构建产物；harness 位于 `E:\WorkBuddy\2026-12-29-23-45-12\.workbuddy\tmp\a20test\`（临时验证物，未入库）。

**SUMMARY pass=33 fail=0**（首轮 32/33；修正「`module.update` 对未安装模块优先返回 `module_not_installed`」后 33/33）。

覆盖用例：验签矩阵 4 条（正常 / 清单改 1 字节 / 缺签名 / 未知 keyId）；空仓库 checkUpdate；安装成功 + 落盘文件 + 状态文件 + `module.list`；重复安装拒绝；未知模块；非法 id `../evil`；启用 / 停用 / 再启用 / 不存在模块；checkUpdate 检出更新；更新成功且文件替换；更新后不再提示；更新不存在模块；卸载（purgeData 删数据目录）与重复卸载；坏 sha 拒绝且不落目录；坏 size 拒绝；包内多出未声明文件拒绝（对账）；清单声明 `../escape.txt` 穿越拒绝且无文件逃逸；`minHostVersion=9.0` 判 `incompatible/host_too_old` 且不落目录；安装事件序列逐项断言。

## 2. B24 前端接线（`wwwroot/app.js`，最终版为线程 B 实现）

并发说明：C 于 12:48 以「代做」身份向 `app.js` 写入过一版实现（`refreshModuleSection` 先调 `module.checkUpdate` + `applyModulePatch/applyModuleEvent/runModuleAction`），与 B 12:45 认领后写入的实现并存。B 于 12:51 收敛为单套并重测通过：**C 版重复定义与重复 `moduleState` case 已全部移除**，最终保留的是 B 版，本轮不再改动前端。最终实现要点（据 B 在协作板 12:53 留痕）：

- `refreshModules()`：由 `callHost('module.list')` 驱动，`modulesEnabled === false` 时短路不调用；空数组或 IPC 失败 → 分区隐藏、卡片清空、不报错；`hostInit` 与 `go('settings')` 触发。
- `handleModuleAction`：发真实 action（`module.install/update/uninstall{id,purgeData:false}/setEnabled{id,enabled}`）；重试按前态分派（`install_failed→install`、`update_failed→update`、`installed` 带 error→`setEnabled true`）；卸载两段式确认（首点变「确认卸载」，3s 复位）；执行期禁用按钮 + 「处理中…」。
- `handleHostEvent` 的 `moduleState` → `handleModuleStateEvent`：实时更新 `state/progress/error`、终态清进度、重绘保持焦点、同步 `enabled` 导航页、未知 id 触发刷新。
- `MODULE_ERROR_LABELS`：25 个后端错误码映射中文，兼容 `update_failed/starting/stopping`。
- `ui-mock.html` 同步错误码映射，保留 B23 演示交互。
- 校验：`node --check app.js` 通过（本次收敛后复检）；B 留痕 3 张截图 + 4 份文本在 `.workbuddy/tmp/c-verify/b24/`。

C 与 B 实现的差异（B 已在协作板说明）：① B 版不做 `checkUpdate` 优先——B24 任务要求 `module.list` 驱动，且每次进设置页联网拉 `modules.json`（单源超时 8s）会拖慢显示；② C 版 `retry` 对 `update_failed` 误发 `module.install`（后端会回 `already_installed`），B 版按前态发 `module.update` 正确。若后续要在模块页展示「未安装但仓库已上架」的目录，需要另开任务（在 `module.list` 增补目录字段或前端异步合并 `checkUpdate`，不阻塞首屏）。

## 3. 验证口径

| 项 | 结果 |
|---|---|
| `dotnet build src/HeyueGal.Toolbox/HeyueGal.Toolbox.csproj -c Debug` | 0 错误，1 个原有警告（`Services/Core.cs(418)` 未使用变量） |
| A20 白盒 | 33/33 PASS |
| A21 PoC | 见 `module-poc-report.md`（进程外 136–154ms 冷启动、22MB、0.076ms 往返、崩溃重启通过；进程内骨架由 A 补测） |
| `node --check app.js` | 通过 |
| `--cli` 题库回归 | 本轮未重跑（未改 CLI/Core 路径，题库目录不在本工作区；A 在 `module-poc-report.md` 记录基线 `ok=8 fail=3 total=11` 不变） |
| 无头 Chrome / 实机 WebView2 | 未做（需要宿主环境或人工） |

## 4. 遗留

1. **仓库侧未发布**：`.ghrepo/data/modules.json`、`modules.json.sig`、`data/packages/*.zip` 尚未生成并推送（正式签名私钥保管属待确认项）。发布前正式环境模块页为空、不报错。
2. **`update_failed` 态**：更新失败时后端状态文件写 `update_failed`；B 版前端已补 `MODULE_ERROR_LABELS`/状态兼容（B 留痕），但 `module.list` 需把该态原样透出（`ModuleHost.List()` 原样返回状态串，已满足）。
3. **启用同步等待**：`OnEnable` 在 UI 线程同步进行（hello 10s + health 5s 上限）；PoC 实测 136ms 无感，但慢启动模块会卡设置页，建议改异步。
4. **导航注册边界**：`enabled` 即注册导航页（由前端 `init.modules` 与事件驱动），模块页真实承载需等 WebView2 实验 1b 与实机验收。
5. `module.call` 与进程内 `ModuleInProc.cs` 由 A 同期补齐，不在本文档验证范围。
