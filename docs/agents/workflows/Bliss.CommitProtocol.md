# Issue 与提交协议（跨代理）

本协议适用于在本仓库工作的所有代理（GitHub Copilot、DSH 等）和人工。审批步骤仍以 [AGENTS.md](../../../AGENTS.md) 和 [issue-tracker.md](../issue-tracker.md) 为准；本文固定 issue 标题、issue 正文、commit message 与提交批准请求的格式。

## Issue 标题

格式：`<type>(<scope>): <摘要>（<跟踪 ID>）`

- `type`：`feat`、`fix`、`docs`、`chore`、`refactor`、`test` 之一；
- `scope`：小写英文主题，可省略；常见 `tests`、`bench`、`quality`、`deps`、`review`、`retro`、`process`；
- 摘要：中文动宾短语，说明要做什么或达到什么结果，不写句号；
- 跟踪 ID：复盘候选用 `ENV-YYYY-MM-DD-NN`，关联 issue 用 `#NN`；没有可省略。括号使用全角。

示例（与最近一批 issue 一致）：

- `chore(tests): 收敛测试泵帧循环与基准 Root setup（ENV-2026-11-27-05）`
- `fix(bench): 恢复 Root 基准运行`
- `chore(deps): 升级 Scriban 到 7.6.0 并验证代码生成`

## Issue 正文

```markdown
## 背景

<为什么做、证据、相关 issue 或复盘>

## 切片

<本次交付的切片与范围边界>

## 不在范围

<明确不做的内容>

## 验收

<可执行命令或检查 + 期望结果；区分已验证与待验证>

## 预算

<模型请求范围与上限>

## 关联

<复盘 ID、issue、文档>
```

大任务 ticket 仍使用 [ticket 模板](../../templates/ticket.md)。

## Commit message

```
<type>(<scope>): <摘要>（#<issue>）

- <变更点>
- <验证结果>
```

- 引用 issue 用 `#<issue>`；禁止 `Fixes`、`Closes`、`Resolves` 等关闭关键词；
- 一个切片一个 commit，不混入其他切片或无关改动；
- partial commit 必须在批准请求中标明剩余验收项；提交批准不等于 issue 验收或关闭。
- 每次部分交付 commit 创建后，按 [Issue tracker 的部分提交留痕流程](../issue-tracker.md#completion-gate)在对应 issue 评论记录完整 commit SHA、交付范围、验证结果及剩余验收项；确认评论创建成功后再报告交付。

## 提交批准请求（Summary / Description）

提交前固定给出四段，然后等待明确批准：

- **Summary**：`<type>(<scope>): <摘要>（#<issue>）`
- **改动**：文件与要点，可附 diff 统计；
- **验证**：执行的命令与结果；未执行的写「未运行」；
- **未覆盖 / 下一步**：未验证项、剩余验收项、阻塞。

未获明确批准时保持工作区修改未提交。默认地，批准只授权创建该提交，不授权结束任务或关闭 issue。

如果后续提示要一并授权 push、issue 评论或关闭，必须使用 [review-followup 模板](../../templates/review-followup.md) 的「本次授权」逐项列出，并取得用户对该范围的明确确认；未列出的动作不授权。不要把“仅 commit”这个更窄的选项标成“推荐”，除非它确实是你推荐的下一步并写明理由；旧方案里的范围排除也不能覆盖后续明确的授权消息。

## 部分提交与切片

- 部分提交允许，但需显式批准；批准请求必须写明本切片覆盖的验收项与剩余项；
- 部分提交创建后必须交接下一步：回复中说明「提交完成，接下来继续处理剩余项」并列出下一项，然后继续；需要用户决定时询问下一条指令。不得只报告已提交就结束轮次；只有用户明确要求暂停或结束、或该切片剩余验收已全部完成时例外；
- 提交后 issue 保持打开；只有后续提示的「本次授权」明确列出 close 并获用户确认时才可关闭，未列出的关闭不授权；
- 切片之间不合并成同一个 commit；需要同批交付时仍分别提交并各自引用 issue。
