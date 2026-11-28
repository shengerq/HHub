# HHub

HHub 是面向 Windows 11 x64 的外设和桌面设置工具。它在一个窗口里管理支持的设备、系统监测和应用场景。

[下载 HHub 0.7.4](https://github.com/shengerq/HHub/releases/tag/v0.7.4)

安装后从「插件 → 库」选择所需插件，也可以从文件导入已签名的 `.hhub` 安装包。

| 插件库 | 内容 |
| --- | --- |
| [设备型插件](https://github.com/shengerq/HHub-Device-Plugins) | 按品牌整理。当前提供雷柏 VT3S MAX。 |
| [功能型插件](https://github.com/shengerq/HHub-Function-Plugins) | 系统监测、外设发现和 Windows 设置。 |

主体 0.7.4 使用 .NET 11 和 WinUI 3。插件源码位于各自仓库的 `source/`，成品通过 GitHub Releases 下载。开发插件可参考 [SDK 文档](sdk/v1/README.md)。
