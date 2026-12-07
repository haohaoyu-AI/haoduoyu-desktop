# 给接手好多鱼 Windows 桌面端的开发者和 AI

这是 haoduoyu.xyz 工作台的 Windows x64 客户端。主人可以从桌面记待办和碎碎念、整理想法、看日报和内容复盘。日常记录先存在本机，再按网站提供的工作区和版本信息同步。用中文交接，先讲主人可以怎么用，再讲验证结果和待核事项。本文件是仓库协作规矩的唯一维护入口。

## 开工前

- 在 Orca 分配的 Git worktree 里工作。先看 `git status -sb`，取回远端更新，核对工作分支、PR 的 base 和正在做的改动。
- 用 rclone 读 `gdrive:Obsidian知识库/AI共享记忆/00-总入口.md`。写代码时，总入口之后只读 `软件开发/` 和 `AI入口与规则/共享规则/` 的相关内容，项目状态在 `软件开发/好多鱼/`。不读 `个人/`。
- 核对数据字段、身份权限或同步行为时，在只读参照库 `/var/lib/orca-mobile/projects/haoduoyu-web` 的 main 上执行 `git pull --ff-only`，对照实际的 `/api/v1` 路由。业务日期按北京时间。[架构总纲](docs/design-principles.md) · [模块对照表](docs/parity-gap-20261201.md)

## 从哪里读代码

| 位置 | 内容 |
| --- | --- |
| `desktop/original-web-workbench/src/Host/` | 当前 C# / WPF 主程序。WebView2 承载本地页面，宿主负责快捷键、托盘、Toast、系统材质及网站请求。 |
| `local-ui/frontend/web/local/`、`local-ui/desktop-sync/` | 桌面 JS 页面、本机 API、IndexedDB 和同步队列。导入桥接在 `local-ui/import-planning/`。 |
| `desktop/windows/`、`desktop/native-sticky-prototype/` | 共享 C# API、领域模型、测试及历史原生界面；原生便签单独维护。 |
| `desktop/original-web-workbench/packaging/` | PowerShell 与 WiX 构建 MSI。`Build-ReadOnlyInstaller.ps1 -Production -Preview` 生成并存体验版，其产品版本也写入打包清单。 |
| `local-ui/tests/`、`desktop/original-web-workbench/tests/`、`desktop/screenshots/` | JS 和网站合成契约、C# 传输和 WPF 验证、Playwright 界面检查与截图。 |

## 构建和验证

- **所有构建和测试都在 GitHub Actions 上运行。** 本机可读改源码、核对接口、检查差异、提交分支、用 `gh` 查看日志和下载成品。不在开发服务器上装 SDK、WiX 或浏览器测试环境，不在本机跑 .NET、npm 构建、单元测试、截图测试或打包。
- **Desktop CI**（`.github/workflows/desktop-ci.yml`）随 PR 运行。Windows 作业安装 `global.json` 固定的 .NET SDK，使用 Node 24 构建 local-ui，运行 `npm run test:shared` 和 C# 传输测试，构建 WPF 宿主并用 WiX 4.0.6 打包。它在临时机器上实际安装、升级、卸载 MSI 并检查数据目录。3.3 的 `windows-app-feel` 收录 Windows 安装版的 MP4、窗口截图与逐页检查记录。文件名中 `native` 为系统分辨率和系统 DPI，`window` 为真实系统 DPI 下按目标尺寸模拟的原生最大化窗口，`client` 为 WebView2 内容区模拟。Linux 作业以同一份合成数据并排对比网站 main 的固定版本和桌面页面，比较图在 `desktop-website-parity`。用 `gh pr checks` 看结果，用 `gh run view <run-id> --log-failed` 查失败步骤。
- **Desktop Release**（`.github/workflows/release.yml`）在 `v*` 标签上构建。**合并即发版**：主人批准、PR 合并进 main 后，`auto-release.yml` 读取 `Build-ReadOnlyInstaller.ps1` 的正式版本号；若该标签还不存在，且 CHANGELOG 已有 `[版本]` 和 `[版本-preview]` 段落，就自动在合并提交上打 `v版本` 标签并启动 Desktop Release。不升版本号的合并不会发版。所以「批准合并」就是批准发版，升版本号的 PR 要写明这一点。含 `-preview` 的标签创建预发布。安装包的固定下载入口在 GitHub Release，附件包括未签名 x64 MSI 和 `SHA256SUMS.txt`。[安装与回退](docs/install-preview.md)

## 分支、提交和数据

- 从最新工作分支拉 `codex/<主题>` 或 `claude/<主题>`，叠加式 PR 的 base 选上一层工作分支。3.3.0-preview 的外壳分支为 `codex/desktop-app-feel` → `codex/desktop-web-parity-v2`。不直接推 main。合并、打发布标签和发布只由主人决定。
- 提交信息格式为 `类型: 简述`，类型用 `feat`、`fix`、`docs`、`ci`、`refactor`、`test` 或 `chore`，例如 `ci: 校验体验版 MSI 的版本和摘要`。PR 使用仓库模板。
- 签名证书、私钥、口令和 token 绝不进仓库或 Actions 日志。体验版使用未签名的 MSI，标签工作流使用 GitHub 临时令牌。
- 客户端连接正式网站。用合成数据、模拟传输和隔离 Worker/D1 测试，不用生产数据测试，不写生产。同步变更须保留本机草稿、待传队列和冲突双方的文字。

## 每个阶段结束

在 `gdrive:Obsidian知识库/AI共享记忆/AI入口与规则/更新日志/` 新建阶段日志，保留已有日志。文件名沿用 `codex-阿雅派单-YYYYMMDD-主题.md`，其他执行者使用自己的署名。普通阶段记录日期、依据、改动、PR、CI 和待核事项。发布阶段的 Drive 日志只记版本号、Release 链接和 MSI 的 SHA-256。安装包只放 GitHub Release，不上传到共享记忆。
