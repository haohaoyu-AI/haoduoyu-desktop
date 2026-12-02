# Windows 桌面工作台交互方案

**历史方案。** 3.2.0-preview 已执行主人的方向修正。以网站 main 为页面基准，保留窗口外和按需打开的 Windows 功能。当前设计依据见[架构总纲](design-principles.md)。


现在桌面嵌入与网站相同的 HTML、导航、卡片和浮层。DesktopWorkbench.css 只调整滚动条，换日、计次和记录仍需回主窗点菜单；窗口按钮和玻璃便签已有原生实现。以下以日期待办为首个纵向切片，后续再扩展页面。第一阶段仅提交方案。

|优先级与入口|落点、实施文件（新增处标明）|交互、风险与验收|
|---|---|---|
|P0 全局快速记录|C# App.xaml.cs、OriginalUiWindow.cs，新增 QuickCaptureWindow；local-ui 的 local/todos.mjs、notes.mjs|可更改的 Ctrl+Alt+Space 通过 RegisterHotKey 唤起，Tab 切待办/碎碎念，Enter 本地事务成功后关闭，Esc 保草稿。注册冲突给替换入口；中文输入法选字回车不得保存。重复热键只聚焦已有窗口。|
|P0 命令面板与桌面布局|local-ui 新增桌面专用命令面板，接 scripts/build.mjs 的桌面构建和 Host/DesktopWorkbench.css|Ctrl+K 搜模块、当前列表和创建命令，方向键选择，Esc 还焦；帮助列出当前快捷键。宽窗左导航、中列表、右详情，窄窗逐层返回并保留选中项。悬停操作同样可用键盘和右键触发。|
|P0 保存、同步和冲突反馈|local-ui desktop-sync/desktop-todo-sync.mjs、frontend/web/local/runtime.mjs；C# OriginalUiWindow.TodoSync.cs|先读缓存，再刷新；逐条显示本机已存、排队、已同步、冲突。改字未获保护时说明仍待传；冲突保留两份原文，由用户选择后按最新版本提交。失败保焦点与草稿，删除可撤销。验收断网、跨日、重开及应答丢失。|
|P1 托盘与可选后台|C# App.xaml.cs、OriginalUiWindow.TodoSync.cs，新增 TrayController|今日前五项和剩余数，点击勾选走同一版本化队列；托盘图标辅以文字状态。后台与开机启动分别默认关闭；启用后台后才允许关窗驻留，退出须取消定时器并释放图标。午夜按北京时间换日。|
|P1 系统材质与便签|C# OriginalUiWindow.Chrome.cs、OriginalUiWindow.NativeSticky.cs、Wpf/GlassTodoWindow.cs；DesktopWorkbench.css|Win11 支持时用 Mica，便签沿用玻璃；高对比、远程会话降级实色。保存位置、置顶与透明度，按显示器和 DPI 校正，兼容贴靠与键盘窗口控件。紧凑列表和迷你便签保留退出入口。|
|P1 Toast 提醒|C# 新增 ReminderNotifications，App.xaml.cs 处理激活；local-ui desktop-sync/work-reminders.mjs|用户启用后注册每用户通知身份，以稳定提醒 ID 去重；“完成”复读工作区与版本，“稍后”只改提醒时间。冷启动、旧通知、权限关闭及重复点击用合成数据验收。服务端写契约就绪前仅开放查看。|
|P2 高频编辑、动效、无障碍|local-ui 桌面列表、DesktopWorkbench.css；C# CaptionControlsTheme.xaml|拖动排序提供键盘替代，批量删除先可撤销；各页分别设计首次加载、无记录、加载失败与重试。200ms 内动效，减少动画归零，焦点可见、读屏播报，触控模式目标至少 48 DIP。验证高对比及 200% 缩放。|

## 设计变量

来源为网站 public/tokens.css。CSS 别名放在 DesktopWorkbench.css，WPF ResourceDictionary 用同名语义映射；暗色和高对比随系统切换。颜色用于背景、文字与焦点，状态另配文字或图标。

|网站变量|桌面 CSS 别名 / WPF 资源|用途|
|---|---|---|
|--color-background / --color-surface|--desktop-bg / WindowBackground；--desktop-surface / PaneBackground|窗口基底、列表和详情底色|
|--color-primary / --color-primary-hover|--desktop-accent / AccentBrush；--desktop-accent-hover / AccentHoverBrush|主按钮、键盘焦点与悬停|
|--color-text / --color-text-secondary|--desktop-text / TextBrush；--desktop-secondary / SecondaryTextBrush|标题与日期等次要文字|
|--color-success / --color-warning / --color-danger|--desktop-success、--desktop-warning、--desktop-danger / 对应状态 Brush|同步、待传和错误|
|--font-family-ui、--font-size-14、--font-size-20|--desktop-font / UiFont；BodySize、HeadingSize|Windows 优先 Segoe UI，中文回退微软雅黑；正文 14、标题 20 DIP|
|--radius-8 / --radius-12|--desktop-row-radius / RowRadius；--desktop-panel-radius / PanelRadius|选中行、浮层|
|--duration-180 / --duration-0|--desktop-motion / TransitionDuration|标准 180ms，减少动画为 0|

第二阶段验收先走一条真实键盘路径：其他应用中唤起 → 中文输入 → 断网保存 → 重启 → 恢复网络 → 收到回执。再验证焦点回到原应用、系统屏幕阅读器能读出状态、多显示器拔掉后窗口可找回。正式签名、发布和升级由主人决定。
