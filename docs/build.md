# Windows 构建与测试

[返回首页](../README.md) · [使用指南](guide.md)

## 生成便携版

在 Windows 10 / 11 x64 上安装以下工具。以下命令在仓库根目录的 PowerShell 7.3 或更高版本中运行。

| 工具 | 用途 |
| --- | --- |
| [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) | 编译 C# 和 WPF 项目 |
| [Node.js 和 npm](https://nodejs.org/) | 按锁文件安装 xterm.js 和 addon-fit |
| [PowerShell 7](https://github.com/PowerShell/PowerShell/releases) | 运行构建和测试脚本 |
| [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) | 启动应用和运行终端测试 |

```powershell
git clone https://github.com/q3579338/ApexShell.git
cd ApexShell
./build.ps1
```

也可以下载源码 ZIP，解压后在包含 `build.ps1` 的目录中运行最后一条命令。脚本会输出新生成的 `ApexShell.exe` 路径。每次构建都写入新的目录，旧版和原有工作区不受影响。

```text
artifacts/build-<时间>/
├── ApexShell.exe
├── app/              应用和 .NET 运行时
├── LICENSE
├── THIRD-PARTY.md
└── Data/             首次创建工作区后生成，仅供本人使用
```

**发布程序时，请使用没有运行过的构建目录。** `Data` 含有个人连接和登录数据。分发前还需保留各依赖要求的许可文件，见 [第三方组件](../THIRD-PARTY.md)。

### 构建脚本做了什么

1. 从 Xray-core 上游下载指定版本的 Windows x64 包，核对压缩包和 `xray.exe` 的 SHA-256。它只用于 VLESS 代理。来源和校验值见 [SOURCE.Xray.txt](../vendor/Xray/SOURCE.Xray.txt)。
2. 用 `npm ci` 安装锁定的终端依赖，关闭安装脚本。用 NuGet 的锁定模式还原 .NET 依赖。
3. 编译并发布 Windows x64 自包含目录。运行便携版无需另外安装 .NET SDK 或 Node.js。

如果构建机器不能直接访问 GitHub Releases，可以自己从上述来源取得原版 ZIP，然后传入本地路径。

```powershell
./build.ps1 -XrayArchive 'C:\Downloads\Xray-windows-64.zip'
```

已有的 `vendor/Xray/xray.exe` 会先通过校验再复用。校验失败时脚本停止，请核对所下载的版本和文件内容。此参数仅替代 Xray 下载，npm 和 NuGet 仍需能访问依赖或已具有相应缓存。

## 运行测试

先运行一次 `./build.ps1` 准备依赖。回环测试需要 Python 和 AsyncSSH。图形测试使用独立桌面和临时工作区，无法创建隔离桌面时会退出。请在同一个 PowerShell 会话中依次运行以下命令。

### SSH 与 SFTP

```powershell
python -m venv .venv
./.venv/Scripts/Activate.ps1
python -m pip install asyncssh
dotnet restore tests/Smoke/Smoke.csproj --configfile NuGet.Config --locked-mode
dotnet build tests/Smoke/Smoke.csproj -c Release --no-restore
python tests/Smoke/loopback.py tests/Smoke/bin/Release/net10.0-windows/win-x64/Smoke.exe
```

回环测试会启动临时 SSH 服务，检查连接、目录传输、断点续传、中文文件名和远程编辑冲突。无需提供真实主机和密码。

### 界面和终端

```powershell
dotnet restore tests/UiCheck/UiCheck.csproj --configfile NuGet.Config --locked-mode
dotnet build tests/UiCheck/UiCheck.csproj -c Release --no-restore
$env:WORKBENCH_CHECK_SSH = '1'
$env:APEXSHELL_TEST_XRAY = (Resolve-Path ./vendor/Xray/xray.exe).Path
./tests/UiCheck/Start-IsolatedUiCheck.ps1 -Executable (Join-Path $PWD 'tests/UiCheck/bin/Release/net10.0-windows/win-x64/UiCheck.exe') -OutputDirectory (Join-Path $PWD 'artifacts/ui-check')
```

如需检查交互程序收到 Ctrl+C 后的行为，在执行界面测试前设置 `$env:APEXSHELL_TEST_PTY = '1'`。该用例依赖 Git for Windows 的 Perl，可通过 `APEXSHELL_TEST_PERL` 指定 `perl.exe` 的路径。

### 多窗口压力测试

以下用例会在本机同时打开 57 个 SSH 终端，运行时须预留足够内存。每个用例会输出独立的日志目录。

```powershell
# 3 个窗口，每个窗口 19 个标签，连续群发并切换标签
./tests/UiCheck/Run-Pressure.ps1 -NoBuild -Cases pressure

# 持续 30 分钟，检查接收顺序、终端回显和关闭后的回收情况
./tests/UiCheck/Run-Pressure.ps1 -NoBuild -Cases soak -SoakSeconds 1800

# 加大回显量，使终端越过默认 6,000 行回滚上限
./tests/UiCheck/Run-Pressure.ps1 -NoBuild -Cases soak -SoakSeconds 300 -SoakRows 128
```

日志中的 `privateMiB` 是测试进程与 WebView2 的私有提交量。`workingMiB` 相加了多个进程的工作集，共享页可能重复计算。比较不同版本时请使用相同设备、WebView2 版本、窗口数量和输出量。长测先记录自然回收情况，再单独触发垃圾回收检查关闭的面板是否还被引用。

## Windows 安装版

安装版包含同版本便携 ZIP 和微软签名的 [WebView2 Evergreen Bootstrapper](https://developer.microsoft.com/microsoft-edge/webview2/)。在 PowerShell 7 中运行以下命令，当前目录需有这两个文件。

```powershell
./tools/WindowsSetup/Build-Setup.ps1 -Zip ./ApexShell-0.7.1-r33-win-x64.zip -Bootstrapper ./MicrosoftEdgeWebview2Setup.exe -Output ./artifacts/ApexShell-0.7.1-r33-Setup-x64.exe
./tools/WindowsSetup/Test-Setup.ps1 -Setup ./artifacts/ApexShell-0.7.1-r33-Setup-x64.exe -TestFolder ./artifacts/check-setup-r33
```

构建脚本核对发布 ZIP 的 SHA-256 和微软签名。自行构建的 ZIP 可能哈希不同，发布新包时请核对内容后同步更新脚本中的哈希、顶层目录名及安装程序版本。测试需要一个尚不存在的测试目录。测试会模拟运行时检测、安装与失败分支，校验内嵌安装程序并在隔离桌面启动解压后的应用。
