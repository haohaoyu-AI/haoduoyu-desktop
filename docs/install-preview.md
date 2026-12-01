# Windows 3.4.0-preview 体验版安装与回退

**已装 3.0.5 的电脑可以并存试用。** Windows 安装程序显示数字版本 3.4.0，开始菜单和桌面的新图标叫「好多鱼工作台 体验版」。已装 3.3.0-preview 的电脑会升级原体验版，继续使用同一份体验版数据。请认准新文件名中的 DesktopPreview 和 3.4.0-preview。

1. 登录有仓库权限的 GitHub 账号，发布后打开[体验版发布页](https://github.com/haohaoyu-AI/haoduoyu-desktop/releases/tag/v3.4.0-preview)，在 Assets 中下载 `Haoduoyu.DesktopPreview-3.4.0-preview-win-x64.msi` 和 `SHA256SUMS.txt`。在下载目录打开 PowerShell，运行 `Get-FileHash .\Haoduoyu.DesktopPreview-3.4.0-preview-win-x64.msi -Algorithm SHA256`，结果与校验文件中的摘要一致后，双击 MSI。适用于 x64 Windows、当前登录用户；采用未签名的试用包。电脑需要 Edge WebView2 Runtime。
2. 打开「好多鱼工作台 体验版」。3.0.5 的本机队列、草稿和浏览器资料仍在原目录，首次安装体验版从单独的空工作区开始；已装 3.3.0-preview 会保留原体验版资料，联网后会读取同一个网站。只存于旧版的待传记录仍需从旧版继续上传。试用期间在一端提交到网站的修改，另一端也可能同步到。
3. 回退时，先确认体验版里需要保留的记录已同步或已另存，退出体验版，在 Windows「设置 → 应用 → 安装的应用」卸载名字里带「体验版」的那一项，再打开原来的「好多鱼工作台」。无需重装或降级 3.0.5。卸载体验版保留其本机资料，重新安装同一体验系列可以继续读取。

| 项目 | 3.0.5 正式版 | 3.4.0-preview 体验版 |
|---|---|---|
| 本机数据根目录 | %LOCALAPPDATA%\HaoduoyuDesktop\v1 | %LOCALAPPDATA%\HaoduoyuDesktopPreview\v1 |
| 程序在 %LOCALAPPDATA%\Programs\Haoduoyu 下的子目录 | Desktop | DesktopPreview |

体验版有独立的 MSI 升级标识、快捷方式和单实例锁。安装和卸载只管理程序文件，安装过程不搬运 WebView2 数据。3.0.5 原生玻璃便签的窗口位置没有落盘保存逻辑，体验版无法继承当时屏幕上的位置。若两版同时打开，同一个全局热键只能由其中一版注册，可在体验版设置里更换。

后续同为 3.4.0-preview 的构建会更新这一体验版。更新前先关闭体验版；如果已开启后台驻留，请在托盘菜单选择退出。退回正式版后，在网站上已确认的写入仍然有效。

按 Ctrl+K 输入「Windows 设置」。其中的后台驻留、开机启动和系统提醒初始都关闭。启用后台驻留后，关主窗口会留下托盘图标；要完全退出，请用托盘右键菜单。提醒按北京时间计算，工作台运行且已到 09:00 时才显示。待办通知可以完成或推迟 15 分钟；工作提醒可以查看或推迟。Windows 的「请勿打扰」和通知权限会影响横幅显示。

挂件可从 Ctrl+K 或托盘菜单打开。右上角「⋯」切换外观，图钉切换置顶。Windows 设置中可单独开启登录时显示挂件，或退出主窗口时保留挂件。若要完全退出，先关闭挂件，再退出工作台。
