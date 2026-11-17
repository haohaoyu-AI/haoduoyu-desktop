# 交接：local-ui 追平网站（Claude → Codex）

日期：2026-11-17（北京时间）　分支：`claude/local-ui-website-parity`

## Claude 已完成（本分支）
- 本地数据层支持网站 11-16 的未来待办新功能：`PATCH /unscheduled-todos/:id/period`（时间段、每周/每月重复、截止日），重复事项完成/移动时生成下一条（回应带 `next`）。
- `POST /todo-parse` 本地回退为“按原文添加”。
- `frontend/shared/todo-period.mjs` 与网站 `shared/todo-period.mjs` 逐字相同。
- 新增 `tests/future-period-local.test.mjs`（4 项）；`node scripts/test.mjs` 共 199 项全部通过（构建用 esbuild 0.28.2）。
- `API_CONTRACT.md` 已补两条路由说明。

## 请 Codex 接着做：把界面副本更新到网站当前版本
网站 `haoduoyu-web/web/`（截至 a6c257c 之后的 main）与本仓库 `local-ui/frontend/web/` 相比：44 个文件有改动、20 个新文件（约 4000 行差异）。

Claude 试过整体复制，结果：
1. 构建：只有 4 处 adapter 文本补丁的锚点失效，已写好对应新锚点，见同目录 `2026-11-17-transform-anchors.patch`（`draft-transforms.mjs` 3 处、`build.mjs` 删除 1 处已不存在的“需联网”文字补丁）。打上后构建通过。
2. 测试：41 项失败，集中在草稿恢复 / note-recovery（这些测试按字节固定了旧版 `daily-notes-controller.mjs` 等文件），以及“HTML/样式与原始网站逐字一致”的出处校验。这部分是 Codex 设计的恢复机制，Claude 没有改，已全部还原。
3. 需要决定：出处校验（verify-provenance）要改为对准哪一个网站版本，以及新页面里依赖服务器的功能（AI 诊断、周复盘、待拍板、打分、身体总结 `/body-summary`、`/daily-scores`）在本机版显示为“需联网”还是隐藏。

## 之后
- 安卓、Windows 打包与真机验收（Codex）。
- 进展写入 Google Drive「AI共享记忆/更新日志」。
