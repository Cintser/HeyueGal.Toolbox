# 合月亭｜GAL 工具箱 1.1.3 · Windows x64

原作者 Cintser（合月亭）。本次修改保留原许可，限非商业使用，见 LICENSE.txt。

## 下载与使用

从 [GitHub Releases](https://github.com/Cintser/HeyueGal.Toolbox/releases/tag/v1.1.3) 下载 `HeyueGalToolbox-v1.1.3-win-x64.zip`，解压整个压缩包。GitHub 自动生成的 Source code 仅用于开发。

## 1.1.3 更新

- 导航分类、分组标题和当前选中项随字体亮度同步变化。首次启动使用内置站点列表，点“更新数据”后从官方站点获取并核对摘要。Wiki 支持手动同步和可选的启动同步。
- 右上角“关于”新增反馈和新功能投票。确认打开后使用默认浏览器访问 GitHub。
- 设置中可选择自动下载并安装、自动下载并在安装前询问或关闭自动更新。默认关闭，手动检查后确认再下载。安装会重启程序。已下载的更新包在设置中可重试，每次进入设置与安装前都会核对版本。过时包需确认，无法核验时保留文件，联网后再试。
- 密码仅在勾选“记住此密码”且任务成功后保存。下次处理同一路径、大小、修改时间和层级的文件时，可点击“使用已保存的密码”。设置可停用或清除记录。记录用 AES-256-GCM 加密，密钥独立保存在用户数据内，持有密钥和记录的人均可读取，切勿分享用户数据目录。
- 公告、分析日志和解包可靠性变更见下方。公告仅从官方仓库读取。

## 安装与数据

Windows x64，需 Microsoft Edge WebView2 Runtime。将发行目录放在有写入权限的本地磁盘，保留 catalog 及同级文件，打开 HeyueGalToolbox.exe。不要把新版覆盖到旧目录。新版数据保存到程序旁的“用户数据”，不自动导入 G39。卸载工具按清单和文件内容核对，仅移除未变更的程序文件。用户数据、日志、卸载工具及清单保留。

主程序 1.1.3，游戏库 0.5.1，汉化工具 0.1.0。保留 G39 交互。分析功能仍面向单个文件。汉化为 TXT、KS、RPY 单文件提取、校对与 JSON 草稿导出。本项目不宣称完成 v2.0。

## 在 Windows 构建

GitHub 仓库不保存第三方引擎二进制文件。先在 `src/HeyueGal.Toolbox/tools/` 放入经授权的 7zip 目录（7z.exe 与 7z.dll）、ssefenc 目录（ssefenc.jar、原生库、模型文件及 jre/bin/java.exe）。安装 .NET 8 SDK，NuGet 依赖和 win-x64 运行时包可用后，在项目根目录的 PowerShell 中执行以下命令。Destination 必须是不存在的目录。

```powershell
.\Build-Portable.ps1 -Destination (Join-Path $PWD 'release-1.1.3')
```

离线复验使用 SDK 8.0.303、本机运行时包 8.0.7 和 Microsoft.Web.WebView2 1.0.4443.33。已缓存依赖时可设置环境变量 HEYUE_LOCAL_NUGET 指向本地 NuGet 源。本地模式不调用在线审计。普通 build 仅供开发，禁止将 bin 目录作为发行目录。旧 ExternalResources 发布方式已停用。

构建脚本分别编译两个独立进程、生成并验证离线目录和模块文件摘要、编译卸载工具、内嵌主页面与引擎、生成 appfiles.txt 并核对发行目录。中间文件在目标目录旁的 build-随机标识 目录。主机只信任编译进去的公钥。每次离线打包即时生成独立的 ECDSA 密钥，私钥不保存。该签名用于当前套件内部一致性，不能证明作者身份，不具备跨版本生产签发能力。未签 Windows Authenticode。分发包附有 SHA-256 校验文件。首次安装时请核实 GitHub 仓库和发布版本，旧版本数据请先备份。

用 `New-ReleaseArchive.ps1 -Source <发行目录> -Output <输出目录>` 仅打包清单中的程序、模块和许可证，生成 ZIP 和同名 .sha256 文件。发布时保持 `v主版本.次版本.修订号` 的标签及生成文件名。更新器只接受官方仓库中与标签匹配的安装包。通过 HTTPS 获取发布校验文件，缺失时查询 GitHub 的资产摘要。解包后再次核对清单、文件内容和主程序版本。替换前逐个备份，发生文件替换或重启调用失败时回退。

## 回归测试

更新测试使用 `tests/UpdateRegression`，参数依次为 1.1.3 发行 ZIP 和一份 1.1.2 便携程序目录，复制到隔离目录后执行。桌面回归可加 online 参数实测导航、Wiki 与公开版本读取。测试的更新提示使用模拟新版，确认不会写入正式发布页面。

在 Windows PowerShell 中逐个构建 tests 下的 HostRegression、DesktopOutputRegression、ModuleRegression 和 BusinessModules。前三个直接运行生成的 exe。BusinessModules.exe 的参数为本次 build-随机标识 目录，测试会重打两个模块并替换包内页面脚本以验证宿主页面隔离。所有写入均应使用测试副本和模拟文件。

有独立验收报告随附的 audit 原件时，依次用发行目录的主程序 --cli 处理 audit/matrix/files、audit/extra 和 audit/matrix/vol，输出到一个全新目录下的 files、extra 和 vol。前两组含预期失败，退出码均为 1，第三组为 0。用 node tests/Check-Audit.cjs <audit目录> <输出父目录> 逐条复核状态、文件集合与内容。测试不依赖实际游戏或存档。原始审计材料不在此源包中。

## 改动索引

- Services/Core.cs、ExtractionTask.cs、DesktopOutput.cs、CliRunner.cs 负责按任务暂存、校验和提交，累计条目与大小限制，嵌套目录避让，以及数字分卷去重。
- Services/FileInspector.cs、MainWindow.xaml.cs、App.xaml.cs 和 Services/AppSettings.cs 负责内嵌资源、后台初始化与新版数据目录。
- Services/ModuleInstaller.cs、ModuleSignature.cs 和 packaging 负责独立离线目录与验签。
- src/modules/GameCenter/PatchStore.cs 适配长路径备份。src/HeyueGalUninstall/OwnedFiles.cs 限制卸载范围。
- tests/DesktopOutputRegression/Reliability.cs 覆盖合成异常归档、跨层预算、复制取消和模拟卸载。


## 1.1.2 新功能

- 分析页支持在层墙视图和结构树之间切换，保持推理依据、内包选择和任务页偏好相互独立。只读预览支持 ZIP、图种尾部 ZIP、TAR 及 GZIP 内容探测，预览最多 5 层、48 个节点、256 次探测、每层 32 项目录名称，内包最多 8 MiB，累计内层读取预算 16 MiB。预览不对整包作完整性保证。
- TXT 日志由桌面程序根据当次分析生成。日志含文件名、时间、证据、目录和结论，和源文件分开保存。
- 字体亮度 50% 对应主题默认值。标题、侧栏文字和图标针对自定义背景加强对比。业务页面保留原动作并更新汉化工具按钮。
- 公告源为原仓库主分支 data/announcement.json。每次启动、每天本地时间 00:00 和手动查看时请求。休眠跨日后补查。支持单对象、数组或 announcements 数组字段。每条含 id、title、body、publishedAt、level 和 mode。once 关闭后不再弹，confirm 需勾选后关闭才不再弹，省略 mode 按 once 处理。相同 id 沿用历史关闭偏好。缓存最近 30 条，文本按纯文本展示。离线时可手动回看。公告内容由 GitHub 维护，客户端不向仓库写入任何信息。
- 用 Build-Portable.ps1 构建后，可在单独的全新测试输出目录编译 tests/AnalysisRegression，复制同批 catalog 到测试程序旁。运行一次再带 restart 参数运行。该测试只对 HY_PORTABLE 编译的主 DLL 执行，使用测试目录中的模拟数据与 WebView2。零点逻辑以注入日期模拟。公众公告只读访问。测试阶段不会发送公告。
