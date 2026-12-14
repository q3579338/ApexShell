# FreeRDP 3 可选本地预览包

普通预览包使用系统已有客户端。带内置客户端的 Linux 包按系统版本及处理器选用。准备和校验脚本不启动 RDP、不安装软件、不上传，也不修改系统软件源。运行命令前进入仓库根目录。

## Ubuntu 和 Debian

| 选项 | 软件源和锁定版本 | 主要系统依赖 |
| --- | --- | --- |
| `ubuntu2404` | [noble-security](https://security.ubuntu.com/ubuntu/dists/noble-security/) 的 3.33.1+dfsg-0ubuntu0.24.04.1 | ICU 74、FUSE 3 ABI 3 |
| `ubuntu2604` | [resolute-security](https://security.ubuntu.com/ubuntu/dists/resolute-security/) 的 3.33.1+dfsg-0ubuntu0.26.04.1 | ICU 78、FUSE 3 ABI 4、glibc 2.42 |
| `debian13` | [trixie-backports](https://packages.debian.org/trixie-backports/freerdp-x11) 的 3.34.1+dfsg-2~bpo13+1 | ICU 76、FFmpeg 7.1.5 或更高的同 ABI 库、FUSE 3 ABI 4 |

每个版本同时提供 `linux-x64` 和 `linux-arm64` 输入。Ubuntu 的 arm64 包取自 [Ubuntu Ports](https://ports.ubuntu.com/ubuntu-ports/dists/)。需有 X11 或 XWayland 图形会话。系统库依赖逐项保留在包的 `Depends` 中，离线安装前须在目标系统备齐这些依赖。没有图形会话或缺少宿主库时，静态包检查仍可能通过。

使用 Python 3.11 及以上版本。Ubuntu 的 zstd 归档还用到 [Node.js 的 zstdDecompressSync](https://nodejs.org/api/zlib.html#zlibzstddecompresssyncbuffer-options)，已用 Node.js 24.22.1 检查。首次联网准备资料并保存到 `artifacts/portable-package/freerdp-research/`。可加 `--flavor ubuntu2404` 和 `--rid linux-x64` 限制范围。

```sh
python -B tools/PortablePackage/freerdp.py
python -B tools/PortablePackage/freerdp_mac.py --fetch-source
```

后续校验和打包离线完成。以下 Linux 打包示例使用 Ubuntu 24.04，其他版本将参数替换成表中的选项。主程序及 Electron、Xray 等输入的准备方法见 [打包说明](README.md)。

```sh
python -B tools/PortablePackage/freerdp.py --verify-only
python -B tools/PortablePackage/test_freerdp.py -v
python -B tools/PortablePackage/package.py --freerdp ubuntu2404
python -B tools/PortablePackage/package.py --freerdp ubuntu2404 --verify-only
```

脚本只从锁定的原版 deb 中提取指定普通文件，保留程序及库的原始字节。程序统一命名为 `resources/bridge/freerdp/xfreerdp3`，同目录库按 ELF 的 SONAME 命名。仅为该客户端子进程将 `LD_LIBRARY_PATH` 设为这一目录的绝对路径。禁止把它写成全局环境变量。检查包括 deb 摘要、包名、版本、架构、文件权限、ELF 架构、动态库名、直接依赖和搜索路径。脚本不运行安装钩子或下载到的程序。

### 来源与许可

- 本次固定摘要时使用独立目录中的公共归档密钥和 `gpgv` 校验了各软件源的 `InRelease`。按 [Debian 归档指纹](https://ftp-master.debian.org/keys.html) 和 [Ubuntu 官方指纹](https://wiki.ubuntu.com/SecurityTeam/FAQ) 核对签名，再依次核对索引及归档的 SHA-256。此次本地记录在 `artifacts/portable-package/freerdp-research/archive-proof/verified.json`。常规脚本离线核对固定摘要，无需本机密钥。上游清理旧包后，缺失缓存会报错。
- 更新时重新核实签名、索引、版本、上游修复、ELF 依赖、许可与两种架构。可参考 [Ubuntu 归档验证流程](https://documentation.ubuntu.com/security/software-integrity/archive-verification/)。固定版本不会从系统获得后续 FreeRDP 修复。缓存摘要错误时脚本停止，禁止未经核对直接更新摘要。
- `resources/licenses/freerdp/` 保留 [Apache 2.0 全文](https://www.apache.org/licenses/LICENSE-2.0)、发行版 copyright、NOTICE、源代码地址、二进制原始位置和校验值。仅使用 X11 客户端及其运行库。
- Debian 版本另含 [libsso-mib0](https://packages.debian.org/trixie-backports/libsso-mib0) 的可替换动态库。随包 `sso-mib/` 目录保留 [LGPL 2.1](https://opensource.org/license/lgpl-2-1) 全文、著作权、完整原始源码、Debian 构建补丁和源码描述文件。不附带该项目的命令行工具。

## macOS 本地准备

[FreeRDP 3.34.2 发布页](https://github.com/FreeRDP/FreeRDP/releases/tag/3.34.2) 提供源码和校验文件。[预编译说明](https://github.com/FreeRDP/FreeRDP/wiki/PreBuilds) 推荐 Homebrew 或 MacPorts。[Homebrew 配方](https://formulae.brew.sh/formula/freerdp) 的 SDL 客户端需要额外库，当前未列出 Intel Mac bottle。X11 客户端还需要运行中的 X Server。普通 Mac 预览可使用系统的 `sdl-freerdp`。

内置版需要在 Mac 上提供已编译、已签名且来源和许可已核对的 SDL3 客户端。准备入口负责归集和检查，未包含编译器、第三方依赖的下载或本机签名。可按 [上游编译文档](https://github.com/FreeRDP/FreeRDP/wiki/Compilation) 从已校验的源码构建。使用单架构目标 `arm64` 或 `x86_64`，CMake 启用 `WITH_CLIENT_SDL` 和 `WITH_CLIENT_SDL3`，关闭 `WITH_CLIENT_SDL2`，准备 SDL3、SDL3_ttf、OpenSSL 及实际启用的其他依赖。确认无需额外动态加载的编解码器、插件或数据文件后再准备内置版。

1. 先用 `python3 -B tools/PortablePackage/freerdp_mac.py --verify-source` 核验本地源码。缺失时可在联网准备阶段使用 `--fetch-source`。实际构建须与 [该归档](https://pub.freerdp.com/releases/freerdp-3.34.2.tar.gz) 一致，SHA-256 为 `190007b45a08cccc9a46cd1f792e7e67680a2c545398a3a9a3e99b142e64ba94`。
2. 每个架构准备一套单独的普通文件。客户端及所有私有 `lib*.dylib` 须为单架构 Mach-O，最低部署版本不高于 macOS 14.0。系统引用限 `/usr/lib/` 和 `/System/Library/Frameworks/`。私有引用使用 `@loader_path/文件名` 或 `@executable_path/文件名`。使用 `@rpath` 时，对应文件本身必须有指向同目录的 [LC_RPATH](https://developer.apple.com/library/archive/documentation/DeveloperTools/Conceptual/DynamicLibraries/100-Articles/RunpathDependentLibraries.html)。准备阶段不修改链接和签名。
3. `SOURCE.txt` 须为可随包提供的 UTF-8 来源记录。写明源码归档完整 URL、上述摘要、`sdl-freerdp`、各私有库完整文件名、版本和实际来源，以及静态链接的依赖。另备 `DEPENDENCIES.txt`，保留完整第三方许可和归属。若某项还要求随附源码等其他交付物，必须先补齐相应分发条件。不要把个人路径、凭据或本机配置写入文件。
4. 将下例中的路径替换为实际文件。如需两种架构，请分别运行 `osx-arm64` 和 `osx-x64` 两次，随后用同一个根目录打包。只为本机架构打包时，验证和打包命令也加上 `--rid osx-arm64` 或 `--rid osx-x64`，不要求准备另一架构。

```sh
python3 -B tools/PortablePackage/freerdp_mac.py \
  --prepare-client /path/to/sdl-freerdp --rid osx-arm64 \
  --libraries /path/to/signed-dylibs \
  --provenance /path/to/SOURCE.txt --dependency-licenses /path/to/DEPENDENCIES.txt
root=artifacts/portable-package/freerdp-research/mac-native
python3 -B tools/PortablePackage/freerdp_mac.py --freerdp-root "$root"
python3 -B tools/PortablePackage/package.py --freerdp-root "$root"
python3 -B tools/PortablePackage/package.py --freerdp-root "$root" --verify-only
```

准备命令从本地已核验源码读取 LICENSE 和 NOTICE，收集客户端实际引用的私有库，生成 `<root>/<rid>/{bin,licenses,SHA256SUMS}`。检查 Mach-O、版本标记、依赖闭合、摘要和 [codesign 签名完整性](https://developer.apple.com/library/archive/technotes/tn2206/_index.html)，全通过后才保留目录。已存在的目标目录不会被覆盖。签名完整性和版本标记无法证明开发者身份、源码对应关系、Apple 公证或运行兼容性。当前 Windows 上只做了源码核验和模拟 Mach-O、模拟签名测试，未在 macOS 上编译或运行客户端。
