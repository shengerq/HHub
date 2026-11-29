# HHub

HHub 是面向 **Windows 11 x64** 的外设和桌面设置工具。在一个窗口里查看系统状态、识别已连接的外设，以及为游戏、音乐和日常使用切换设备配置。

当前版本为 **0.7.4**，使用 .NET 11 和 WinUI 3。主体与插件独立发布，设备的可调项目由对应型号的插件提供。

## 下载与安装

- [Windows x64 安装包](https://github.com/shengerq/HHub/releases/download/v0.7.4/HHub-0.7.4-Setup-x64.exe)
- [Windows x64 便携版](https://github.com/shengerq/HHub/releases/download/v0.7.4/HHub-Host-win-x64.zip)
- [版本记录与校验信息](https://github.com/shengerq/HHub/releases/tag/v0.7.4)

1. 运行安装包，或解压便携版后启动 `Hhub.exe`。
2. 在「插件 → 库」安装所需插件。也可在「插件 → 管理」导入已签名的 `.hhub` 包。
3. 安装「外设发现」和「系统监测」后，首页会显示设备清单和可用的系统读数。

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
| Windows 设置 | 在 HHub 内查看和调整支持的 Windows 输入、显示与电源设置。 |
| 雷柏 VT3S MAX | 调整 DPI、性能、按键映射和设备参数，读取支持的电量与板载配置。 |

## 插件与兼容范围

| 插件库 | 当前发布 |
| --- | --- |
| [设备型插件库](https://github.com/shengerq/HHub-Device-Plugins) | 按品牌整理。雷柏 VT3S MAX **1.0.14**。 |
| [功能型插件库](https://github.com/shengerq/HHub-Function-Plugins) | 系统监测 **0.1.6**、外设发现 **0.1.4**、Windows 设置 **1.0.6**。 |

Windows 能识别的设备可以出现在外设清单中。要修改设备专属参数，请安装对应型号的插件。截图中的键盘与扬声器用于展示识别结果。

插件成品位于各仓库的 Releases，源码位于 `source/`。开发者可以查看 [插件 SDK 文档](sdk/v1/README.md)。

## 反馈

反馈设备兼容或运行问题时，请附上 HHub 版本、插件版本、设备型号和复现步骤。可在 [GitHub Issues](https://github.com/shengerq/HHub/issues) 提交。
