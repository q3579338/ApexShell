# ApexShell 跨平台预览版打包

在仓库根目录运行。准备应用需要 Python 3.11 以上、Pillow、Node.js、npm 和 .NET 10 SDK。生成及复核 PKG 另需 Go 1.27.1 以上、锁定版本的 Go 模块和 rcodesign 0.29.0。已在 Windows x64 用 Go 1.27.5 测试。安装 ApexShell 的用户不需要这些构建工具。

```powershell
python -B tools/build-portable.py
python -B tools/PortablePackage/electron.py
python -B tools/PortablePackage/xray.py
python -B tools/PortablePackage/mac_sign.py --fetch-signer
go -C tools/PortablePackage/macpkg mod download
python -B tools/PortablePackage/test_package.py -v
python -B tools/PortablePackage/test_mac_sign.py -v
python -B tools/PortablePackage/package.py
python -B tools/PortablePackage/package.py --verify-only
```

`electron.py` 从 [Electron 45.7.0 官方发行页](https://github.com/electron/electron/releases/tag/v45.7.0) 获取四个预构建包及校验清单。脚本固定了清单的 SHA-256，按清单核验每个缓存文件。缓存位于 `artifacts/portable-package/cache/45.7.0/`，后续打包与校验离线运行。校验失败时先核对出错的文件，脚本不会用新下载覆盖已有的错误缓存。

`xray.py` 从 [Xray-core v26.11.9 官方发行页](https://github.com/XTLS/Xray-core/releases/tag/v26.11.9) 获取 macOS、Linux 的 x64 和 arm64 归档，缓存位于 `artifacts/portable-package/cache/xray-26.11.9/`。脚本固定每个归档与原版 `xray` 的 SHA-256。下载、打包与离线复核都会检查摘要、目标架构和 0755 可执行权限。缓存缺失时单独运行 `xray.py`，发现已有文件损坏时请先核对并移出该文件。

应用资源目录的 `bridge/xray` 与 `ApexShell.Bridge` 同级。只引入原版程序和上游 MPL 2.0 许可，不打包归档中的地域数据。随包的 `licenses/LICENSE.Xray.txt` 与 `licenses/SOURCE.Xray.txt` 提供许可全文、[对应版本的源代码](https://github.com/XTLS/Xray-core/tree/v26.11.9)、下载地址及两项校验值。

## 输入与输出

先准备干净的发布目录。

- `artifacts/portable-publish/app/` 包含 `package.json`、主进程、预加载脚本、界面、`icon.png`、`vendor/` 和 `licenses/`。依赖许可随桌面文件保留。
- `artifacts/portable-publish/<rid>/` 包含 .NET 自包含发布的 `ApexShell.Bridge`、运行时与程序集。四个 RID 为 `osx-arm64`、`osx-x64`、`linux-arm64`、`linux-x64`。
- 打包只读取指定发布目录、已核验的 Electron 与 Xray 缓存、`LICENSE`、`src/App/Assets/workbench.ico` 和打包工具自带文件。禁止使用运行过的工作区作为发布目录。遇到链接、测试文件、未知文件或架构不符时停止。
- 四包及 `SHA256SUMS` 放入 `artifacts/portable-package/dist/`。每版另存 `SHA256SUMS-<版本>`。再次构建会替换该目录内同名输出。固定归档时间、排序、权限和压缩参数，重建时保持输入字节、Python、Pillow、liblzma、Go 和签名工具版本相同。
- 构建与 `--verify-only` 都逐项核验归档路径、字节和 Unix 模式。验证会在临时目录重建签名和安装清单，不运行桌面应用、安装程序或远程桌面客户端。默认串行，内存充足时可加 `--jobs 2` 或 `--jobs 4`。仅生成一个架构可加 `--rid osx-arm64` 等选项，输出在独立的同名子目录。复核时加上相同的架构和变体参数。

## macOS

使用 [Electron 手动打包规范](https://www.electronjs.org/docs/latest/tutorial/application-distribution) 组装应用，保留框架链接、可执行模式和中英文语言资源。输出 `darwin-arm64.pkg`、`darwin-x64.pkg`。安装器按芯片区分，目标为 `/Applications/ApexShell.app`，不带安装脚本。短版本为 1.0.0，preview.7 的数字构建号为 100.0.7，便于覆盖早期短版本同为 1.0.0 的预览版。

Electron 45.7.0 的应用清单声明最低 macOS 13.0。建议在 [微软支持 .NET 10 的 macOS 版本](https://learn.microsoft.com/en-us/dotnet/core/install/macos) 上运行，当前为 macOS 14 及以上。声明的系统版本不代表已通过对应系统的真机验证。

准备阶段从 [rcodesign 官方发布页](https://github.com/indygreg/apple-platform-rs/releases/tag/apple-codesign%2F0.29.0) 获取构建机对应文件，检查归档和可执行文件的 SHA-256。打包时在临时目录从内到外为应用作 ad hoc 签名，验证 Mach-O 代码页、资源和嵌套签名。在 Mac 构建时另用系统 codesign 复核。PKG 本身未经 Developer ID Installer 签名，应用及安装包也未经 Apple 公证，系统可能拦截。面向公众分发前还应在 Mac 完成[正式签名和公证](https://developer.apple.com/documentation/xcode/packaging-mac-software-for-distribution)并实测安装、覆盖升级和启动。

安装器使用 [go-macos-pkg](https://github.com/deploymenttheory/go-macos-pkg) 生成 BOM 和 XAR。安装内容是分块 XZ 压缩的 cpio，打包及复核逐块对照原始内容，检查架构、目标目录、校验值、链接和权限。可在 Mac 另用 `pkgutil --payload-files 包路径`、`pkgutil --expand-full 包路径 新目录` 检查。之前的 `sign-local.sh` 只适用于旧 ZIP 的本地副本。

标准 PKG 支持已安装的 FreeRDP 3 客户端。Mac 内置版本另需原生 SDL 构建及许可。参见 [FreeRDP 准备步骤](FREERDP.md)。

## Ubuntu 与 Debian

通用包和内置版均使用 `data.tar.xz`。另有按发行版区分的 [FreeRDP 构建和验证步骤](FREERDP.md)。内置版在 `dist/ubuntu2404/`、`dist/ubuntu2604/`、`dist/debian13/` 单独存放。主包不会自动下载远程桌面组件。

Linux 包内的架构为 `amd64` 或 `arm64`，入口位于 `/opt/apexshell/apexshell`，另提供桌面菜单和 `/usr/bin/apexshell` 链接。用 `dpkg-deb --info <包路径>`、`dpkg-deb --contents <包路径>` 可在目标系统检查包结构。依赖包括桌面运行库和 .NET 所需的 [Ubuntu](https://learn.microsoft.com/en-us/dotnet/core/install/linux-ubuntu-install) 或 [Debian](https://learn.microsoft.com/en-us/dotnet/core/install/linux-debian) 原生库。

`chrome-sandbox` 保持 0755。启用 Ubuntu 用户命名空间限制且解析器支持时，安装脚本按 [electron-builder 模板](https://github.com/electron-userland/electron-builder/blob/master/packages/app-builder-lib/templates/linux/apparmor-profile.tpl) 为固定主程序路径配置 AppArmor。保留本地已有配置，卸载时仅清理本包创建且内容未变的配置。若系统策略禁止用户命名空间且不支持该配置，Chromium 沙盒可能无法启动。打包过程不安装软件、不更改主机策略。

## 工作区和会话测试

在仓库根目录运行，需要 .NET 10、Python 3.11 以上、AsyncSSH 和 psutil。测试程序只使用临时目录、生成的凭据和本机回环服务。使用独立环境安装测试依赖。

```sh
dotnet build src/Bridge/ApexShell.Bridge.csproj -c Release
dotnet run --project tests/PortableWorkspace -c Release
python -B tests/PortableSessions/loopback.py dotnet src/Bridge/bin/Release/net10.0/ApexShell.Bridge.dll
python -B tests/PortableSessions/routes.py dotnet src/Bridge/bin/Release/net10.0/ApexShell.Bridge.dll
python -B tests/PortableSessions/filetools.py dotnet src/Bridge/bin/Release/net10.0/ApexShell.Bridge.dll
python -B tests/PortableSessions/resume.py dotnet src/Bridge/bin/Release/net10.0/ApexShell.Bridge.dll
python -B tests/PortableSessions/zmodem.py dotnet src/Bridge/bin/Release/net10.0/ApexShell.Bridge.dll
python -B tests/PortableSessions/ping.py dotnet src/Bridge/bin/Release/net10.0/ApexShell.Bridge.dll
python -B tests/PortableWorkspace/legacy_roundtrip.py dotnet src/Bridge/bin/Release/net10.0/ApexShell.Bridge.dll
```

`routes.py` 在临时目录中测试跳板机、HTTP CONNECT、SOCKS4/5、TCP 中继、本地和远程转发。若后端同级目录有已校验的 `xray`（Windows 为 `xray.exe`），还会运行真实 Xray 进程，经本机模拟节点测试 SSH、SFTP、监控和双向隧道，并用回显服务检查两个 RDP 转发端口。缺少组件时仅验证 VLESS 连接被拒绝，不进行真实转发。测试没有登录实际远程桌面。

`filetools.py` 覆盖文件管理和编辑、目录递归、进度、暂停与取消。`zmodem.py` 使用合成协议帧验证上传、保存和拒绝非预期传输，无需安装 lrzsz。`ping.py` 的本机 ICMP 目标是回环地址，SSH 测点由本机测试服务模拟。

最后一项需要仓库包含 `v0.8.0` 对应的原始提交。脚本单独编译旧版核心，生成 40 条 SSH 和 17 条 RDP 连接，经新客户端导入、编辑和导出，再用旧版核心校验两层分组、密码、分辨率、窗口设置、新增命令、加密节点、跳板机关联和两个方向的隧道。它不会读取现有工作区。

### 检查桌面界面

安装 Chromium Headless Shell 和 Pillow，构建本机 Bridge 后，在仓库根目录运行以下检查。参数替换为本机可执行文件路径。检查使用临时配置和内存测试数据，不访问真实工作区。

```sh
python -B tests/PortableSessions/language.py /path/to/chrome-headless-shell
python -B tests/PortableSessions/memory7.py /path/to/chrome-headless-shell
python -B tests/PortableSessions/directory6.py /path/to/chrome-headless-shell
python -B tests/PortableSessions/commands6.py /path/to/chrome-headless-shell
python -B tests/PortableSessions/file6.py /path/to/chrome-headless-shell
python -B tests/PortableSessions/insights6.py /path/to/chrome-headless-shell
python -B tests/PortableSessions/metrics.py /path/to/chrome-headless-shell
python -B tests/PortableSessions/editor.py /path/to/chrome-headless-shell
python -B tests/PortableSessions/appearance.py /path/to/chrome-headless-shell /path/to/ApexShell.Bridge
node tests/PortableDesktop/controllers.cjs
node tests/PortableDesktop/input5.cjs
node tests/PortableDesktop/native5.cjs
```

无头测试覆盖连接和回收站、命令参数与回显、文件编辑与多选、监控与 Ping。`memory7.py` 额外检查两种窗口尺寸下的终端休眠、字符宽度、搜索、滚动环覆盖及回滚上限。后台压缩适配锁定的 xterm 6.0.0，识别不到预期结构时保留原始行。隔离桌面测试还会检查真实窗口之间的连接剪贴板、语言切换、延迟回显刷新和重连 SFTP 前后的 SSH 会话标识。

`resume.py` 使用回环 SFTP 检查重启续传、文件变化及连接身份不匹配。输入测试覆盖历史草稿和补全。`native5.cjs` 用模拟的系统接口检查本机设置、CSV 和外部编辑器交接。独立窗口、拆出合回及跨窗上传由下方 Electron 检查覆盖。此处的模拟测试不能代替 macOS 和 Linux 桌面实测。

### 验证目标平台的后端

在目标平台运行同一回环测试，改用对应的可执行文件。Mac 示例使用已安装的程序，Linux 示例使用已安装的程序。运行该测试不会打开图形窗口。

```sh
# macOS
python3 -B tests/PortableSessions/loopback.py /Applications/ApexShell.app/Contents/Resources/bridge/ApexShell.Bridge
python3 -B tests/PortableSessions/routes.py /Applications/ApexShell.app/Contents/Resources/bridge/ApexShell.Bridge
# Ubuntu / Debian
python3 -B tests/PortableSessions/loopback.py /opt/apexshell/resources/bridge/ApexShell.Bridge
python3 -B tests/PortableSessions/routes.py /opt/apexshell/resources/bridge/ApexShell.Bridge
```

### 在 Windows 隔离桌面检查界面

先按前文准备前端目录并编译无 RID 的 Release 后端。将官方 `electron-v45.7.0-win32-x64.zip` 对照官方校验清单检查后，解压到 `artifacts/portable-ui-runtime/`。确认 `electron.exe` 直接位于该目录。让 `python` 可导入 AsyncSSH，运行 `./tools/Prepare-Xray.ps1` 准备 Windows 测试组件，然后在 PowerShell 7 中运行 `./tests/PortableDesktop/Run.ps1`。启动器使用独立桌面，测试副本的工作区、截图和日志只写入本次新建的 `artifacts/portable-ui-run-*/`。文件选择器与 RDP 外部打开由临时文件模拟，SSH 和 SFTP 使用真实的本机回环连接。测试入口不会被打包。
