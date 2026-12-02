# HHub

HHub 是面向 **Windows 11 x64** 的外设和桌面设置工具。在一个窗口里查看系统状态、识别已连接的外设，以及为游戏、音乐和日常使用切换设备配置。

当前版本为 **1.0.0**，使用 .NET 11 和 WinUI 3。系统监测、外设发现和手机远控由独立签名的官方插件提供。

## 下载与安装

- [Windows x64 安装包](https://github.com/shengerq/HHub/releases/download/v1.0.0/HHub-1.0.0-Setup-x64.exe)
- [Windows x64 便携版](https://github.com/shengerq/HHub/releases/download/v1.0.0/HHub-Host-win-x64.zip)
- [版本记录与校验信息](https://github.com/shengerq/HHub/releases/tag/v1.0.0)

1. 运行安装包。默认可离线安装系统监测、外设发现和手机远控，也可在安装选项中选择组件。
2. 使用便携版时，解压并启动 `Hhub.exe`，然后在「插件 → 库」安装所需插件，或在「插件 → 管理」导入已签名的 `.hhub` 包。
3. 手机和电脑接入同一局域网。在 HHub 的「手机远控」启用服务。如页面显示「手机信任证书」，先在手机导入并信任该证书，然后扫码并在电脑端批准。

## 界面截图

### 首页

![HHub 首页显示系统读数和已连接的鼠标、键盘与扬声器](docs/screenshots/home.png)

### 场景

![HHub 场景页显示日常、游戏和音乐场景](docs/screenshots/scenes.png)

## 功能介绍

| 功能 | 可以做什么 |
| --- | --- |
| 系统监测 | 查看 CPU、GPU、内存、网络和磁盘读数。可用指标取决于硬件和系统权限。 |
| 外设发现 | 识别 USB、蓝牙外设及物理音频输出，包括系统扬声器和显示器音频。FX Sound 虚拟音频节点会被过滤。 |
| 场景 | 为日常、游戏和音乐关联设备配置。可以手动应用场景，也可以按前台应用切换。 |
| 手机远控 | 通过局域网查看监测、外设和电量，切换场景并调节支持的设备设置。服务默认关闭。 |
| Windows 设置 | 在 HHub 内查看和调整支持的 Windows 输入、显示与电源设置。 |
| 雷柏 VT3S MAX | 调整 DPI、性能、按键映射和设备参数，读取支持的电量与板载配置。 |

## 插件与兼容范围

| 插件库 | 当前发布 |
| --- | --- |
| [设备型插件库](https://github.com/shengerq/HHub-Device-Plugins) | 按品牌整理。雷柏 VT3S MAX **1.0.14**。 |
| [功能型插件库](https://github.com/shengerq/HHub-Function-Plugins) | 系统监测 **0.1.8**、外设发现 **0.1.5**、手机远控 **1.0.8**、Windows 设置 **1.0.6**。 |

Windows 能识别的设备可以出现在外设清单中。要修改设备专属参数，请安装对应型号的插件。截图中的键盘与扬声器用于展示识别结果。

插件成品位于各仓库的 Releases，源码位于 `source/`。开发者可以查看 [HHub 软件开发流程](docs/HHub软件开发流程.md) 和 [插件 SDK 文档](sdk/v1/README.md)。

## 反馈

反馈设备兼容或运行问题时，请附上 HHub 版本、插件版本、设备型号和复现步骤。可在 [GitHub Issues](https://github.com/shengerq/HHub/issues) 提交。
