# 第三方组件

项目根目录的 MIT 许可证适用于 ApexShell 自有代码。以下组件保留上游的版权和许可。

| 组件 | 用途 | 来源和许可 |
| --- | --- | --- |
| DejaVu Sans Mono | 终端字体 | [随附字体许可](src/App/Terminal/LICENSE_DEJAVU) |
| AvalonEdit | 远程文本编辑 | [随附 MIT 许可](src/App/LICENSE.AvalonEdit.txt) |
| xterm.js、addon-fit、addon-search、addon-serialize | 终端显示、尺寸调整、搜索和跨窗口移交 | [xterm.js](https://github.com/xtermjs/xterm.js)，MIT。构建时从 npm 包中嵌入许可 |
| SSH.NET | SSH、SFTP | [SSH.NET](https://github.com/sshnet/SSH.NET)，MIT |
| Microsoft Edge WebView2 | 在 WPF 中显示终端 | [Microsoft.Web.WebView2](https://www.nuget.org/packages/Microsoft.Web.WebView2/)，适用微软的 SDK 和运行时许可 |
| Xray-core | VLESS 代理 | [MPL 2.0](vendor/Xray/LICENSE.Xray.txt) · [版本、源代码和校验值](vendor/Xray/SOURCE.Xray.txt)。Windows x64、macOS 和 Linux 均使用上游程序。[Mac 与 Linux 各架构及校验值](tools/PortablePackage/xray.py) |
| .NET Windows Desktop | 桌面运行时 | [.NET](https://github.com/dotnet/runtime) · [WPF](https://github.com/dotnet/wpf) |

完整的依赖版本见 [npm 锁文件](package-lock.json)、[桌面项目锁文件](src/App/packages.lock.json) 和 [核心库锁文件](src/Core/packages.lock.json)。间接依赖包括 BouncyCastle.Cryptography 和 Microsoft.Extensions。重新分发编译产物时，请一并检查对应版本软件包中的许可证和第三方声明。

## macOS 与 Linux 桌面预览版

- [Electron](https://github.com/electron/electron) 的 MIT 许可及 Chromium 第三方声明随应用保留。构建使用官方 45.7.0 发行文件。
- [electron-builder](https://github.com/electron-userland/electron-builder) 的 AppArmor 模板用于 Ubuntu 桌面包。[随附 MIT 许可](tools/PortablePackage/electron-builder.LICENSE)
- [Microsoft .NET](https://github.com/dotnet/runtime) 运行时、依赖库、Bouncy Castle、SSH.NET、xterm.js 和 DejaVu 字体的许可位于应用资源目录的 `app/licenses/`。
- 可选 Linux 包内置 [FreeRDP](https://github.com/FreeRDP/FreeRDP) 及 WinPR。许可、公告、上游归属和摘要位于 `resources/licenses/freerdp/`。Debian 13 内置版另带可替换的 libsso-mib 共享库及其 LGPL-2.1 许可、对应完整源码与构建文件。详见 [各版本和来源](tools/PortablePackage/FREERDP.md)。
- Mac 安装包的构建工具包括 [go-macos-pkg](https://github.com/deploymenttheory/go-macos-pkg) 和 [rcodesign](https://github.com/indygreg/apple-platform-rs)。这两款构建工具不随应用分发。
