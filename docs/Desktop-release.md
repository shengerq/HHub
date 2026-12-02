# HHub Desktop 主体发布与更新

主体版本取自 `src/Hhub.Desktop/Hhub.Desktop.csproj`。Windows x64 交付包含桌面程序、原生托盘和运行依赖。插件通过自己的签名包发布。

## 本地构建

在主体根目录运行以下命令。`Dotnet` 指向 `global.json` 对应的 SDK，`CppCompiler` 指向 Windows x64 MinGW `g++.exe`，其同目录需包含 `windres.exe`。

```powershell
./tools/Build-RebuiltHost.ps1 -Dotnet (Get-Command dotnet).Source -CppCompiler (Get-Command g++).Source -Package
```

输出为 `artifacts/HHub-Host-win-x64.zip` 和同名 `.sha256`。包仍自包含。Desktop 及 UI 合同项目通过细分的 WinUI 包引用渲染组件。打包省略调试符号，使用 ZIP 的最大压缩级别。

## GitHub Releases

主体读取公开仓库 `shengerq/HHub` 的 `updates.json`。稳定渠道接受 `vA.B.C`，预览渠道也接受 `vA.B.C-preview.N`。更新版本必须高于当前版本，同一版本优先提供 Windows x64 安装程序。

HHub 1.0.0 的安装包由 [Build-HhubSetup.ps1](../tools/Build-HhubSetup.ps1) 生成。该脚本使用 Inno Setup 6，从 `-PayloadDirectory` 读取准备好的主体目录，从 `-StarterPackagesDirectory` 读取 `hhub.system-monitor.hhub`、`hhub.device-discovery.hhub` 和 `hhub.phone-remote.hhub`。准备主体时使用 [Build-RebuiltHost.ps1](../tools/Build-RebuiltHost.ps1) 的 `-Package -UnifiedRelease` 模式，并指定 `-RuntimeDirectory`。安装版可离线导入已勾选的独立签名插件，便携版通过插件库安装。手机远控默认关闭。

发布前固定源码提交、工具版本和包校验值，签名后将安装包、便携版、SHA-256 校验文件及构建记录上传到草稿。对上传版本运行干净安装和覆盖升级验收，检查已有设置、插件和场景是否保留。公开发行后再用真实资产信息更新 `updates.json`。 [1.0.0 发行资产](https://github.com/shengerq/HHub/releases/tag/v1.0.0) · [安装验收](https://github.com/shengerq/HHub/actions/runs/46864607492)

桌面打开时会检查更新。通过更新弹窗确认安装后，HHub 下载并校验大小和 SHA-256，再启动安装程序。如果安装程序无法启动，可从下载目录手动打开。当更新索引仅提供便携版时，HHub 会保存 ZIP。

主体默认提供[设备型插件库](https://github.com/shengerq/HHub-Device-Plugins)和[功能型插件库](https://github.com/shengerq/HHub-Function-Plugins)。两个库各自维护 `catalog.json`。已有库源照常保留，可在「设置 → 插件 → 库源」管理。

## 启动与后台验收

- 在「设置 → 常规」可预设启动延迟和启动后进入托盘。延迟提供立即、15 秒、30 秒或 60 秒，默认 30 秒。启用开机自启动后，两个设置在 Windows 登录时使用。手动打开会立即显示。
- 测试主窗口出现、主页和插件切换及系统辅助功能中的动画开关。页面过渡由 WinUI Composition 执行，遵循 Windows 的动画开关。 [WinUI Composition](https://learn.microsoft.com/en-us/windows/apps/develop/composition/xaml-comp-interop)
- 开启托盘效率模式后关闭主窗口到托盘，核对仍在运行的 `Hhub.Tray.exe`。使用 Windows 进程 API 校验 EcoQoS 位及低于正常的优先级。再手动打开主窗口，确认托盘恢复正常，桌面进程以正常优先级启动。 [Windows 进程电源节流策略](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-setprocessinformation)
