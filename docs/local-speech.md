# 桌面端语音输入：Windows 听写（边说边出字）和网站云端识别

适用于每日待办和碎碎念输入框旁的“语音”按钮。

## 主人怎么用

1. 点“语音”开始说话。说话时文字**一边说一边出现**在光标处，输入框带虚线框，按钮旁显示“识别中…”。
2. 再点一次按钮结束；停顿约 5 秒没说话也会自动结束。
3. 结束后按钮旁会出现“用云端重新识别”（保留 60 秒）。觉得识别不准时点它：同一段录音发到好多鱼网站，由 Google 识别，结果替换刚才那段文字（发送前会弹窗确认）。
4. Windows 设置（Ctrl+K →“Windows 设置”）里可以选“语音识别方式：本地（默认）/ 云端”。选“云端”就和以前完全一样：录完再上传网站识别。

## 每种情况走哪条路、录音发到哪里

| 情况 | 识别方式 | 录音/音频去向 | 用户看到什么 |
| --- | --- | --- | --- |
| 默认，本地可用 | Windows 听写（WinRT `SpeechRecognizer`，zh-CN 听写语法） | Windows 发往**微软在线语音服务**；**不经过好多鱼网站** | 边说边出字；结束后可选“用云端重新识别” |
| 点“用云端重新识别” | 网站 `/api/v1/speech/transcribe` → Google Speech-to-Text | 同一段录音发到 **haoduoyu.xyz → Google**（先弹窗确认） | 云端结果替换本地那段文字 |
| 没装中文（简体，中国）语音包 | 回退网站云端识别 | haoduoyu.xyz → Google（弹窗确认） | 提示 + “打开语音设置”（`ms-settings:speech`） |
| “联机语音识别”隐私开关关闭 | 回退网站云端识别 | 同上 | 提示 + “打开语音隐私设置”（`ms-settings:privacy-speech`） |
| 麦克风被系统隐私设置禁止 | 无法录音 | 不发送 | 提示 + “打开麦克风权限”（`ms-settings:privacy-microphone`） |
| 没有麦克风 | 无法录音 | 不发送 | 提示 + “打开声音设置”（`ms-settings:sound`） |
| 连不上微软语音服务（还没识别出任何字） | 回退网站云端识别 | haoduoyu.xyz → Google；完全离线时两边都失败，提示检查网络 | 提示“Windows 听写需要联网” |
| 设置选了“云端” | 网站云端识别（原流程） | haoduoyu.xyz → Google（弹窗确认） | 和旧版本一样 |

说明：Windows 的自由听写依赖微软的在线语音服务，所以“本地”指**识别内置在软件里、由 Windows 完成、不经过我们的网站**，不是完全离线。真正离线的普通话听写（System.Speech/SAPI 或 whisper.cpp）列为后续评估：SAPI 中文引擎属于 Windows 语音识别（WSR），Windows 11 22H2 起已弃用，多数机器没有中文引擎；而且它是 NuGet 包，当前 `NuGet.Config` 只允许 `Microsoft.*`。

## 链路

```
local-ui（网页侧）                                C# 宿主（WPF + WebView2）
core/voice-input.mjs  ──点语音──▶ getUserMedia + MediaRecorder（录音照旧，留给云端）
        │  构建期补丁（scripts/voice-transforms.mjs）
        ▼
local/local-speech.mjs ── ['haoduoyu:speech-start', id] ─▶ OriginalUiWindow.LocalSpeech.cs
                                                          └▶ LocalSpeechCoordinator（单会话、过期事件丢弃）
                                                              └▶ WindowsSpeechEngine（WinRT ContinuousRecognitionSession）
        ◀── {type:'haoduoyu:speech', id, event:'ready'|'hypothesis'|'result'|'end'|'unavailable', text, reason}
  hypothesis → 实时写入输入框（虚线框 + “识别中…”）
  result     → 定稿，触发 input 事件（保存草稿）
  end        → 结束（stopped / silence / network / microphone / error）
  unavailable→ 中文提示 + 设置按钮，停止后走云端
停止 → 本地已处理：显示“用云端重新识别”；本地失败：原来的云端流程
  云端：local/voice-bridge.mjs ['haoduoyu:voice-send'] → 宿主弹窗确认 → DesktopVoiceTranscription → 网站
```

不覆盖已有文字的做法：会话只改写自己写入的那一段（区域）。每次写入前先确认区域里还是上次写的文字；用户在前面打了字就重新定位；用户改了识别出的文字，就把那段交给用户，新的话从用户光标处接着写。区域外的文字和选区保持原样，开始说话前选中的文字不会被替换（新文字接在选区之后）。

## 预计延迟

- 从开始说话到第一个字：Windows 听写通常 0.3–0.8 秒出第一条中间结果（取决于网络到微软服务的延迟）。
- 停止到定稿：`StopAsync` 等最后一句返回，通常 < 1 秒；网页侧最多等 2.5 秒，超时就保留已定稿的句子。
- 云端（旧流程/重新识别）：整段上传后 2–6 秒。

## 在真机（Windows 11）上验证

1. 安装 CI 产出的体验版 MSI。
2. 设置 → 时间和语言 → 语音：确认“语音语言”是中文（简体，中国），或已安装中文语音包；设置 → 隐私和安全性 → 语音：打开“联机语音识别”；隐私和安全性 → 麦克风：允许桌面应用访问麦克风。
3. 每日待办输入框先打“买”，点语音说“牛奶和鸡蛋”：应边说边出字，结尾句号会去掉；先打的“买”不变。
4. 碎碎念里先打一段话、把光标放中间再说话：文字插在光标处，前后文字不变；说话时在前面再打几个字，识别结果不会覆盖。
5. 说完停 5 秒：自动结束。点“用云端重新识别”：弹确认框，确认后结果替换刚才那段。
6. 关闭“联机语音识别”再点语音：出现提示和“打开语音隐私设置”按钮，点按钮能打开对应设置页；停止后走云端（弹确认框）。
7. Ctrl+K →“Windows 设置”→ 语音识别方式选“云端”：点语音变回旧流程。
8. 记录一下第一个字出现和定稿的大致时间，反馈给阿雅。

## 测试

CI 没有麦克风，用模拟事件测试：

- `local-ui/tests/local-speech.test.mjs`：中间结果流、定稿、停止后云端重新识别（同一段录音）、打字和选区不被覆盖、取消、语言包缺失回退并能打开设置、网络失败回退、静音自动结束、“云端”设置。
- `desktop/original-web-workbench/tests/DesktopTodoTransport/LocalSpeechCoordinatorTests.cs`：宿主单会话、过期事件丢弃、停止/取消/静音、各种不可用原因的分类、只能打开固定的设置页。
