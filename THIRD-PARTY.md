# 第三方组件

项目根目录的 MIT 许可证适用于 ApexShell 自有代码。以下组件保留上游的版权和许可。

| 组件 | 用途 | 来源和许可 |
| --- | --- | --- |
| DejaVu Sans Mono | 终端字体 | [随附字体许可](src/App/Terminal/LICENSE_DEJAVU) |
| AvalonEdit | 远程文本编辑 | [随附 MIT 许可](src/App/LICENSE.AvalonEdit.txt) |
| xterm.js、addon-fit | 终端显示与尺寸调整 | [xterm.js](https://github.com/xtermjs/xterm.js)，MIT。构建时从 npm 包中嵌入许可 |
| SSH.NET | SSH、SFTP | [SSH.NET](https://github.com/sshnet/SSH.NET)，MIT |
| Microsoft Edge WebView2 | 在 WPF 中显示终端 | [Microsoft.Web.WebView2](https://www.nuget.org/packages/Microsoft.Web.WebView2/)，适用微软的 SDK 和运行时许可 |
| Xray-core | VLESS 代理 | [MPL 2.0](vendor/Xray/LICENSE.Xray.txt) · [版本、源代码和校验值](vendor/Xray/SOURCE.Xray.txt)。构建脚本只提取上游未修改的 Windows x64 程序 |
| .NET Windows Desktop | 桌面运行时 | [.NET](https://github.com/dotnet/runtime) · [WPF](https://github.com/dotnet/wpf) |

完整的依赖版本见 [npm 锁文件](package-lock.json)、[桌面项目锁文件](src/App/packages.lock.json) 和 [核心库锁文件](src/Core/packages.lock.json)。间接依赖包括 BouncyCastle.Cryptography 和 Microsoft.Extensions。重新分发编译产物时，请一并检查对应版本软件包中的许可证和第三方声明。
