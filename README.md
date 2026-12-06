# 好多鱼 Windows 桌面客户端

在 Windows 上记录待办和碎碎念、整理想法、查看日报与内容复盘。桌面端使用 C#、WPF 和 WebView2 加载好多鱼网站，保留本机挂件、听写和录音。

**Windows 3.9.0 正式版可直接覆盖 3.8 体验版。** 从发布页的 Assets 下载 x64 MSI 和校验文件。[下载正式版](https://github.com/haohaoyu-AI/haoduoyu-desktop/releases/tag/v3.9.0) · [安装与回退](docs/install-preview.md) · [更新日志](CHANGELOG.md)

## 项目入口

| 位置 | 内容 |
| --- | --- |
| [AGENTS.md](AGENTS.md) | 接手项目、分支协作、CI、发布和阶段交接 |
| [架构与设计总纲](docs/design-principles.md) | 跨端数据规则和 Windows 交互方向 |
| [桌面宿主](desktop/original-web-workbench/) | 当前 WPF 主程序与 WiX 安装器 |
| [local-ui](local-ui/) | 本地工作台、离线数据与同步契约 |
| [共享 C# 代码](desktop/windows/) 和[桌面便签](desktop/native-sticky-prototype/) | 共享 API、领域模型及原生便签 |

本仓库于 2026-11-17 从家庭电脑工程建立源码快照，来源见 [SOURCE-SNAPSHOT.json](SOURCE-SNAPSHOT.json)。
