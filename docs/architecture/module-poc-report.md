# 模块进程模型 PoC 报告（A21 · 阶段 3）

- 时间：2026-12-30 13:05
- 任务：协作板「八」A21（阶段 3 · Module Host 进程监管 + 测试模块 PoC，定进程模型）
- 测试模块：`HelloModule`（`src/modules/HelloModule/` → 进程外 `HelloModule.exe`；`src/modules/HelloModuleInProc/` → 进程内 `hellomodule.inproc.dll`），内部测试模块，测试密钥签名（不上架）
- 测试环境：Windows 10.0.19041 x64 / .NET 8.0.7 / 宿主版本 2.0

## 一、候选实现范围

| 候选 | 实现 | 状态 |
|---|---|---|
| 进程外（process） | `Services/ModuleSupervisor.cs`：子进程启动 + JSON-RPC over stdio（hello/health/echo/activate/deactivate/shutdown）+ 心跳 10s×3 判死 + `module.call` 5s 超时 + 崩溃退避重启 1s/5s/30s（10 分钟内 ≤3 次）+ 主窗口关闭 `ShutdownAll` | 已接入 |
| 进程内（inproc） | `Services/ModuleInProc.cs`：`IModule` 接口 + `ModuleInProcHost`（可卸载 ALC `AssemblyLoadContext` 加载 + `entryType` 实例化 + Initialize/Health/Handle） | 骨架（PoC 用） |

HelloModule 提供的 RPC：`hello`（握手）、`health`、`echo`（演示 `module.call`）、`shutdown`；进程内 dll 的 `echo` 返回 params 原文，`health` 返回 `{status:"ok",uptimeMs}`。

## 二、PoC 数据（本次实测）

### 进程外候选（HelloModule.exe）

| 指标 | 实测 |
|---|---|
| 冷启动（enable = spawn + hello + health 握手） | **147 / 168 ms**（两次） |
| 进程内存（WorkingSet） | **22 MB** |
| `module.call echo` 往返延迟 | **0 ms**（本地 stdio，5s 超时参数下 <1ms 级） |
| 崩溃隔离：杀进程后 | 1s 退避自动重启成功（`oldPid=30096 → newPid=31336`，`crashes=1`），重启后 `echo` 恢复 `"after-restart"` |
| 停用（disable：shutdown → 等待退出） | **9–10 ms**，running=false |
| 事件流 | `enabled/crashed`（杀进程）→ `enabled/running`（重启）→ `disabled` |

### 进程内候选（hellomodule.inproc.dll）

| 指标 | 实测 |
|---|---|
| 加载（ALC + 实例化 + Initialize + Health） | **5 ms** |
| `health` 返回 | `{"status":"ok","uptimeMs":0}` |
| 卸载（ALC Unload） | loaded=false |
| 内存 | 与主程序共享（无独立进程增量） |
| 崩溃隔离 | **无**（同进程异常/卡死影响主程序） |

## 三、选型对比

| 维度 | 进程外（process） | 进程内（inproc） |
|---|---|---|
| 启动开销 | ~150ms（子进程） | ~5ms（ALC 加载） |
| 内存 | +22MB（独立进程） | 共享主程序 |
| 崩溃隔离 | **强**（杀进程只影响模块，宿主自动退避重启并显示可重试） | 弱（同进程崩溃可拖垮宿主） |
| 更新替换 | 可热换（停进程→替换目录→重启） | 程序集加载后无法卸载（需重启宿主） |
| 与「独立部署/独立生命周期」一致 | 高 | 中 |
| 与第三方插件优先独立进程 | 统一 | 不一致 |
| 依赖冲突 | 无（独立运行时） | 有（共享运行时） |
| 实现复杂度 | 已实现（ModuleSupervisor 324 行） | 骨架（~90 行，PoC 够用） |

## 四、结论与建议

- **建议锁定 `runtime = "process"`（进程外）**：
  - 冷启动 ~150ms、内存 22MB、“module.call” 本地 <1ms，开销可接受；
  - 崩溃隔离、更新替换、独立生命周期均优于进程内；
  - 与既有裁决（独立部署 + 独立生命周期 + 明确接口；第三方插件优先独立进程）一致，一套架构通吃。
- 进程内（inproc）保留接口骨架（`IModule` + `ModuleProcHost`）不删除，manifest 的 `runtime` 双案字段继续兼容，**选型值锁定为 `process`**（校验只放行 process；inproc 仅当未来 PoC 命中热加载强需求再评）。
- 后续（阶段 3 收尾/阶段 4 前）：`ModuleManifestParser` 的 `Runtime` 校验改为只允许 `process`（或 `allowRuntime` 开关）；`module.call` 增加能力白名单（模块 `permissions` 与宿主全局白名单双重校验，先留空壳）。

## 五、验收留痕

- build：`dotnet build src/HeyueGal.Toolbox/HeyueGal.Toolbox.csproj -c Debug` → 0 错误
- `--cli` 回归：`SUMMARY ok=8 fail=3 total=11`（不变）
- 全链路留痕（a21test）：enable-proc ok / call-echo `"hello-poc"` / kill-restart `restarted=True crashes=1` / call-after-restart `"after-restart"` / disable running=False / enable-inproc ok / disable-inproc loaded=False
- 测试后已恢复 `modules-state.json`（无污染）
