# 合月亭｜GAL工具箱

全内置的 Galgame 资源解包 / 解密 / 密码恢复桌面工具（Windows x64）。

## 功能

- 任务流水线：拖入文件按文件头识别并逐层剥离（图种、ZIP/GZIP/TAR/LZ4、ZIP/RAR/RAR5/7z、分卷 `.001`/`.partN.rar`/`.r00`/`.z01` 等），加密 RAR/ZIP 弹密码框重试，任务可取消，实时百分比进度；解压限额与有界解压（防压缩炸弹）；递归进入子目录（已访问集合防循环）。
- ZIP 能力：ZipCrypto、WinZip AES（AE-1/AE-2 完整解包：PBKDF2→AES-CTR→HMAC→Store/Deflate）、ZIP64、数据描述符（Flags&8）加密条目、GBK 文件名回退；LZ4 帧解码含 xxHash32 校验和；GZIP 输出重名自动加序号。
- 分析工具：自动分析（魔数、后缀、熵、尾部 ZIP、OLE 内嵌对象、SFX）思维导图推理；十六进制分页、文件属性（哈希/时间/属性/熵）。
- 密码破解：字典（内置词表 + 自定义 + 起始行 + Smart mutations + 全大小写 + OEM/GBK + 规则）、掩码（?d ?l ?u ?s ?a）、暴力（字符集/长度/多线程）、自动存档续跑；ZipCrypto / WinZip AES / RAR 字典；GPU（hashcat）桥接，RAR5 哈希内置提取。
- 站点导航：原生重绘合月亭 ACG 资源站点导航（分类、搜索、排序、列数、评分展示——评分实时拉取并每 24 小时后台刷新，其余数据本地缓存），详情在软件内弹层；导航页头部「更新数据」按钮可强制刷新。
- Wiki / 环境 / 设置：内置 Wiki 离线浏览与同步；VC++/DirectX 检测与安装引导；三套主题 + 自定义背景裁切 + 亮度/模糊滑条；5:3 窗口锁定；GitHub 更新检测（本仓库 Releases/Tags）。
- 安全：Wiki 内容白名单清洗（HtmlSanitizer）、CSP、WebView 导航守卫、外部进程参数结构化（ArgumentList）、数据下载 sha256 校验、日志只读兜底。
- 卸载工具：按 appfiles.txt 清单校验，发现非本工具文件禁止自动删除并提示手动处理，可清理注册表与用户数据。

## 目录

- `src/HeyueGal.Toolbox`：WPF + WebView2 主程序（C# .NET 8）
- `src/HeyueGalUninstall`：卸载工具
- `data/`：离线数据包（`wiki-data.json`、`nav-data.json`、`manifest.json` 含版本号与 sha256）
- `ui-mock.html`：界面设计稿
- `docs/`：GitHub Pages 站点（宣传页 + `data/` 镜像）

## 构建

需要 .NET 8 SDK：

```powershell
dotnet build src/HeyueGal.Toolbox/HeyueGal.Toolbox.csproj -c Release
```

自包含单文件发布（外部资源模式：`resources.pak` 首次运行释放到 `%APPDATA%\HeyueGal` 后自删）：

```powershell
dotnet publish src/HeyueGal.Toolbox -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true ^
  -p:ExternalResources=true -p:DebugType=none -p:DebugSymbols=false -o publish
```

大体积第三方二进制（`tools/7zip`、`tools/ssefenc` 与精简 JRE）不入库，构建前放入 `src/HeyueGal.Toolbox/tools/` 后打进资源包；缺失时对应能力降级。

## 更新

设置 → 更新源默认 `Cintser/HeyueGal.Toolbox`，程序读取 GitHub Releases 最新版本（无 Release 时读取 Tags），版本号大于程序集 `<Version>`（当前 `2.0`）才显示更新红点并提示跳转下载页；版本号统一由 `AppInfo.Version` 读取程序集版本。

## 数据

- 导航 / Wiki / 评分数据由本仓库 `data/` 提供（GitHub Pages 与 raw 双地址，多源并发竞速），`data/manifest.json` 记录版本号与 sha256。
- 软件内已缓存，点击导航页「更新数据」或设置页同步按钮可刷新。

## 许可证

见 `LICENSE`：允许分发与修改，须署名原作者 Cintser（合月亭），禁止商用。内置第三方组件遵循各自许可；站点导航与 Wiki 内容版权归合月亭及原作者所有。
