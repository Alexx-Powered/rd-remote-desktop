# RD Remote Desktop

**v1.2.1**　·　© 2026 [Alexx-Powered](https://github.com/Alexx-Powered)　·　[CC BY 4.0](LICENSE.md)　·　[构建和测试](docs/BUILD.md)

RD 让多位用户在同一台 Linux 服务器上使用各自的 GNOME 桌面。每个人独立操作应用、文件和终端，在授权范围内共享文件。Windows 客户端负责显示和输入，管理员通过单独的控制台邀请用户、调整授权和撤销设备。

| 组件 | 主要功能 |
| --- | --- |
| [Windows 客户端](src/Windows) | 原生 WPF 界面，Ultra Screen 随屏分辨率，实时统计浮窗，快捷键 `Ctrl + Alt + Shift + Q` 切换全屏 |
| [Linux 服务端](src/Server) | 多用户桌面、文件快照与读写权限、重新鉴权，串流优先 UDP，支持 TCP 回退 |
| [管理员控制台](src/Admin) | 证书认证、一次性邀请、用户授权、设备撤销与共享权限调整 |
| [串流策略](src/Server/adaptive_v1.py) | H.264 与 HEVC，按网络反馈、服务端编码和客户端解码负载调节画质，支持手动设置 |

## 静止画面的分辨率恢复

桌面还在变化时，系统可以降低传输尺寸来控制带宽。采集端确认画面静止后，系统尝试恢复获准的桌面尺寸，并在必要时补发关键帧和细节帧。仅凭接收端只剩 1 FPS 无法判定桌面已经静止。

| 降档时传输 960 × 540 | 静止后恢复 1280 × 720 |
| --- | --- |
| [![降档画面](docs/images/h264-before.png)](docs/images/h264-before.png) | [![恢复画面](docs/images/h264-after.png)](docs/images/h264-after.png) |
| 亮度 PSNR 21.90 dB | 亮度 PSNR 35.45 dB |

两张解码图均按 1280 × 720 显示，可对照右侧的 12 px 中文和细线。[查看原始测试画面](docs/images/source.png)

这组 H.264 测试使用 600 kbps 目标码率。测试程序向策略输入 12% 丢包和 280 ms 往返延迟，并主动丢弃第一张恢复关键帧。成功补帧时亮度 PSNR 为 31.04 dB，再补两张细节帧得到右图。数据来自受控模拟，反映尺寸、压缩和补帧的共同效果。真实网络的表现会随链路和机器负载变化。

## 运行环境

Windows 端使用 .NET 10、WPF 和 GStreamer，服务端使用 Python、systemd 和 GNOME Wayland。离线测试不需要远程账号。连接前需要配置桌面服务、证书和文件完整性校验。详见[构建与测试](docs/BUILD.md)。

## 许可与署名

© 2026 Alexx-Powered. 源码、文档和原创图示采用 [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) 许可。第三方依赖沿用各自的许可证。

引用或改编时请署名 **RD Remote Desktop by Alexx-Powered**，保留[项目链接](https://github.com/Alexx-Powered/rd-remote-desktop)与[许可链接](https://creativecommons.org/licenses/by/4.0/)，并注明所作修改。
