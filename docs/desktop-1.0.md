# ApexShell 1.0 桌面预览版

**1.0.0-preview.1** 面向 macOS、Ubuntu 和 Debian 的桌面用户。Windows 继续使用 [0.8.0](https://github.com/q3579338/ApexShell/releases/tag/v0.8.0)。三端共用加密的 `.apexbak` 工作区备份，适合自己在电脑之间手动迁移。无需注册账号，也不需要在 VPS 上安装代理程序。

## 选择安装包

| 电脑 | 文件名结尾 |
| --- | --- |
| Mac，Apple 芯片 | `darwin-arm64.app.zip` |
| Mac，Intel 处理器 | `darwin-x64.app.zip` |
| Ubuntu / Debian，Intel 或 AMD 64 位 | `linux-x64.deb` |
| Ubuntu / Debian，ARM 64 位 | `linux-arm64.deb` |

安装包内置 Electron 和 .NET 10。构建后可在 `artifacts/portable-package/dist/` 找到对应文件和 `SHA256SUMS`。预览版在 Windows 上交叉构建，已检查文件内容及权限，尚未在 Mac、Ubuntu 或 Debian 上安装和启动。

**macOS** 建议用 macOS 14 或更新版本。用系统的归档实用工具完整解压，保留应用包里的链接及权限。预览版未经 Apple Developer ID 签名和公证，系统可能拦截。自行构建时的本地签名步骤见[打包说明](../tools/PortablePackage/README.md#macos)。

**Ubuntu / Debian** 需要图形桌面。在下载目录运行 `dpkg --print-architecture`。输出 `amd64` 时安装 x64 包，输出 `arm64` 时安装 ARM64 包。以下命令安装 x64 包。

```sh
sudo apt install ./ApexShell-1.0.0-preview.1-linux-x64.deb
```

安装后在应用菜单打开 ApexShell。客户端以普通用户身份运行。Linux 安装脚本按需处理该应用的 AppArmor 配置，详情见[打包说明](../tools/PortablePackage/README.md#ubuntu-与-debian)。

## 在三台电脑之间迁移

1. 在原电脑导出。Windows 选 **主菜单 → 工作区 → 导出配置**。Mac 或 Linux 点左下角 **导出**。设置至少 8 个字符的备份密码，保存为新文件。
2. 把 `.apexbak` 复制到另一台电脑。在新客户端首页点 **导入加密备份**。已有工作区时，先关闭 SSH 标签并等传输结束，再点左下角 **导入**。
3. 输入备份密码，核对备份时间、连接、分组、命令和密钥数量。原工作区有主密码时，还需要原主密码。填写新的工作区名称，点 **导入并打开**。
4. 需要回到 Windows 时，在 Mac 或 Linux 再导出一次。Windows 首次启动可点 **从备份导入**，或选 **工作区 → 导入中心 → ApexShell 备份**。

每次导入都创建一个独立工作区，原工作区会保留。点左上角的工作区名称可切换。两边都修改过时，导入不会合并修改或自动同步，建议先分别备份。

![核对备份并恢复到新工作区](images/desktop-restore.png)

| 内容 | 迁移后如何使用 |
| --- | --- |
| SSH、RDP 连接与分组 | 名称、备注、账号、端口、层级和 RDP 分辨率随备份保留。 |
| 已保存在工作区的密码 | SSH 可以用已保存密码连接。RDP 由关联的外部客户端询问登录凭据，ApexShell 不将密码写入交接文件。 |
| 托管私钥、主机指纹 | 托管密钥可在 SSH 连接中选用。仅记录外部文件路径的私钥需在新设备上用左下角的钥匙按钮导入并重新选择。 |
| 快捷命令、设置、最近记录 | 快捷命令可以编辑和发送。Windows 专属设置随备份保留，部分选项只在 Windows 客户端生效。 |
| 代理与端口转发 | 配置保留。本预览版仅支持直连。需要 VLESS、其他代理、跳板或隧道的连接会停止并提示，仍可用 Windows 版。 |

备份不包含外部文件、远端文件或正在执行的任务。备份和工作区都可能含有登录凭据。请妥善保管，勿随源代码或安装包分发。工作区主密码可选，留空时，能读到完整工作区的人也能使用其中保存的凭据。

- macOS 工作区默认在 `~/Library/Application Support/ApexShell/Workspaces/`。
- Linux 工作区默认在 `~/.config/ApexShell/Workspaces/`。设置过 `XDG_CONFIG_HOME` 时使用该配置目录下的 `ApexShell/Workspaces/`。
- Windows 便携版仍使用原有目录。换平台时请使用备份文件。

## 上传一个文件到多台 VPS

**Mac 或 Linux** 先打开各台 VPS 的 SSH 标签，确保可以访问 SFTP。点击右上角 **多机上传**，选择一次本地文件，填写各台机器都已存在的远端绝对目录，例如 `/tmp`。勾选会话或点 **全选**，再点 **核对目标**。检查文件名、主机、端口和覆盖选项后点 **确认上传**。

![选中两个本地演示会话，默认跳过同名文件](images/desktop-batch.png)

最多同时传到 3 个会话，其余排队。默认跳过同名文件。底栏显示进度，完成后逐台列出成功、跳过、取消或失败。取消会停止余下传输，已完成的文件保留。一次上传结束后不会继续监视本地文件。

**Windows 0.8** 在 **主菜单 → 会话工具 → 多机文件同步** 中使用同类功能，详见[文件管理](guide.md)。

## 终端操作

- 左侧搜索连接和分组。单击树中的连接或双击右侧的连接行打开会话。右键标签可以复制、断开、重连或关闭。
- 拖动侧栏和文件面板的分隔线调整空间。在文件面板双击目录进入，双击文件下载。点击快捷命令会直接发送到当前会话。
- `Ctrl+C` 发送终端中断字符。复制和粘贴用 `Ctrl+Shift+C / V`，macOS 也可用 `⌘C / ⌘V`。终端里用 `Ctrl+Shift+K` 或 `⌘K` 搜索连接。
- 监控依赖服务器允许 SSH Exec 通道。已关闭该通道时仍可使用交互终端。

上图均来自隔离的 Windows Electron 测试环境，使用临时演示数据。源码构建和验证步骤见[打包与测试](../tools/PortablePackage/README.md)。
