# 好多鱼桌面挂件

Windows 体验版在 Ctrl+K 和托盘菜单中提供「打开或关闭桌面挂件」。在标题上拖动，拖边框调节尺寸，图钉切换置顶。位置、尺寸和置顶保存在当前工作区的 widget-placement.json。Windows 设置里可以选择登录时显示挂件，或退出主窗口时保留挂件，两项默认关闭。

日期按北京时间计算。窗口请求 Windows 11 Desktop Acrylic，跟随应用深浅色；远程会话、高对比度或不支持材质的系统使用实色。系统的节能和透明度偏好也会影响实际效果。

挂件通过安装版主窗口的 stickyTodo 隔离桥调用 createLocalApi，和网页共用 IndexedDB。勾选只提交完成状态与版本；计次复用网站 todoCountChange 和 /todos/:id/note。同步器处理同一事务产生的收据、离线重试和版本冲突。碎碎念用 /note-entries/:id 创建，沿用主窗口的人工核对写回。网站只允许新建北京时间当天的碎碎念。隔天仍待核对的本机记录会在挂件提示，可从 Ctrl+K 的「确认挂件碎碎念」查看原文并确认留在本机。

Windows CI 用 Renderer 将原生控件置于合成渐变壁纸上，输出浅、深、模拟悬停、碎碎念和计次五种预览。这些图展示布局与色彩。安装版交互在 WindowEvidence 中使用隔离工作区和离线传输验证，录屏随 windows-app-feel 提供。
