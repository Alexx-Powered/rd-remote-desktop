# 构建与测试

[RD Remote Desktop](../README.md)　·　[CC BY 4.0](../LICENSE.md)

以下命令均从仓库根目录运行。编译和离线测试不依赖远程桌面服务。

## Windows x64

在安装了 .NET 10 SDK 和 WPF 构建支持的 Windows 上打开 PowerShell。

```powershell
dotnet publish src/Windows/RD.csproj -c Release -r win-x64 --self-contained true -o build/Windows
dotnet publish src/Admin/RD.Admin.csproj -c Release -r win-x64 --self-contained true -o build/Admin
```

| 程序 | 运行依赖 |
| --- | --- |
| `build/Windows/RD.exe` | GStreamer x64。客户端从程序目录下的 `media/bin` 加载动态库，从 `media/plugins` 加载插件，见 [Media.cs](../src/Windows/Media.cs) |
| `build/Admin/RD.Admin.exe` | 通过 Windows 个人证书库或 WSL 中的 `rdadmin` 证书进行身份验证。WSL 模式需要 `Ubuntu-24.04` 和 Python 3，见 [Actions.cs](../src/Admin/Actions.cs) |

## Linux x86-64

依赖 Python 3.11 或更高版本、Bash、C 编译器、`file` 和 `sha256sum`。

```bash
python3 -I -B src/tests/display_guard.py
python3 -I -B src/tests/adaptive_checks.py
python3 -I -B src/tests/access_policy.py
bash src/Server/build.sh
./bin/rd-server self-test
```

| 测试入口 | 覆盖范围 |
| --- | --- |
| [display_guard.py](../src/tests/display_guard.py) | 分辨率、并发准入、内存分档及模式切换 |
| [adaptive_checks.py](../src/tests/adaptive_checks.py) | 静止恢复、弱网反馈、HEVC 回退等 23 项策略测试 |
| [access_policy.py](../src/tests/access_policy.py) | 邀请竞争与过期、设备撤销、文件权限、账号停用 |
| [build.sh](../src/Server/build.sh) | 编译启动器，打包 Python 模块，执行归档自检 |

[Windows 探针](../src/Probe)和 [still_loop.py](../src/tests/still_loop.py) 用于媒体回环测试，需要额外配置媒体依赖。`self-test` 仅检查本地程序结构。

## 连接与服务配置

- 主网关默认使用 TCP 和 UDP 47830。旧协议单独使用 TCP 47831。两端须使用相同的端口设置。
- 服务管理命令依赖 RHEL 10、GNOME Wayland、systemd 和已配置的 RD 运行环境。两个基础账号为 `rdusera`、`rduserb`，扩展账号采用 `rdseat01` 至 `rdseat99`。构建脚本不会创建 Linux 账号或生成证书。
- 网关与管理端使用 X.509 证书。用证书的 DER 编码计算 SHA-256，写入不带冒号的 64 位十六进制指纹。默认值为占位符，未配置时连接校验会失败。

| 位置 | 网关证书 | 管理员证书 |
| --- | --- | --- |
| [Access.cs](../src/Windows/Access.cs) | `ServerPin`，大写 | `AdminPin`，大写 |
| [bridge.py](../src/Admin/bridge.py) | 将 64 个 0 替换为小写指纹 | 从 WSL 配置目录加载 |
| [服务端入口](../src/Server/__main__.py) | 将 64 个 0 替换为小写指纹 | 将 64 个 1 替换为小写指纹 |

## 服务文件完整性

[baseline.json](../src/Server/baseline.json) 列出了需要核对的 13 个运行文件。路径对应服务端的模块、共享服务和媒体库。各项的默认值为 `null`，只用于编译和离线测试。

在构建服务程序前，将该模板复制到同目录的 `baseline.local.json`。依据经过审核的模块与依赖文件填入每一项的小写 SHA-256 摘要，保持路径集合不变，再运行 `bash src/Server/build.sh`。构建脚本会校验并打包该本地清单。未配置完整基线时，服务管理命令会在修改系统前停止。

私钥、配对信息、权限数据库和本地基线应保存在受控环境中。
