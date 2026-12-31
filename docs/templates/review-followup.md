# 评审后的 Worker 后续提示

> 用于 Gate A/B、自主双轴审查或评审回合结束后，给 Copilot worker 的下一条提示。方括号是占位符。不要让 worker 从“批准/继续/等待”里猜授权范围。

## 填写规则

- **「本次授权」是唯一许可范围**：逐项写明修改代码、送 Gate、创建 commit、push、issue 评论、close 等动作；没列出的动作不授权。
- 不要同时写“默认完整流程”又把“仅 commit”标成“推荐”。推荐必须就是「本次授权」里的那组动作；如果确实推荐更窄的一组，要写理由。
- 用户只说“批准提交”时，只授权创建 commit。要一并授权 push / issue 评论 / 关闭，必须把它们列在「本次授权」并取得用户对该范围的明确确认。
- 如果只批准到某一步，写「到此暂停」，并把后续动作逐项写为未批准。
- Gate B PASS 后的 non-blocking 按 [issue-tracker](../agents/issue-tracker.md) 的规则：同一次评审汇总成**一条**后续 triage issue，不要逐条拆票；当前 issue 带 `follow-up` 标签时不再新建后续 issue，新建议只留在 `review.md`。
- 授权「关闭 #<issue>」也包含 completion gate 要求的原 issue `Acceptance criteria` 复选框回写（只对 verified 项打勾）和最终评论；worker 在 `gh issue close` 前运行 `bash scripts/check-acceptance-checkboxes.sh <issue>`，未过不得关闭完整票。
- Worker 执行后按 `docs/templates/checkpoint.md` 报告；有新决定时用「需要你决定」结尾。
- `Worker` 是**可选**字段，只填本次评审 `request.json` 里 `worker` 字段的原值（提交评审时传入的 worker 标识；可为 W1、W2 或其它标识）。它不是 `plan.md` / 评审正文里的字段；不要从 issue 评论正文、assignee 或 comment 里猜，未传就省略这一行。

## 模板正文

```text
#<issue> — <评审/回合>结果：<✅ PASS / CONDITIONAL / 需修改 / 其他>
Worker（可选）：<本次评审 request.json 的 worker 原值（例如 W1、W2 或其它）；未传就删掉本行>

## 决定
<接受评审并继续 / 先修正后重送 / 暂停等>

## 本次授权（只限以下动作；未列出即不授权）
- 修改代码：<范围 / 无>
- 送 Gate <A/B>：<是 / 否>
- 创建 commit：<是 / 否；message 引用 #<issue>，不使用 Fixes/Closes/Resolves>
- push：<是 / 否；origin/<branch>>
- 在 #<issue> 评论：<是 / 否；完整 commit SHA、验证结果、剩余项>
- 关闭 #<issue>：<是 / 否>
- 其他：<...>

未批准：<没有就写“无”>

## 下一步与停止点
1. <下一步>
2. <下一步>
到 <动作> 后暂停并报告 <...>，等待下一次明确授权。

## 约束 / 预算
- 写域 / 行数 / model requests：

## 请回报
- <完整 SHA、改动范围、实际验证命令与结果、未覆盖项、预算>
```

## 例：Gate B PASS 后的完整交付

```text
#115 — Gate B ✅ PASS

## 决定
接受评审并完成交付。

## 本次授权（只限以下动作；未列出即不授权）
- 修改代码：无（只需落 commit）
- 创建 commit：是
- push：是，origin/followup/w1
- 在 #115 评论：是，完整 commit SHA、验证结果、剩余项
- 关闭 #115：是

未批准：除此之外的任何改动。
```

如果只批到提交，应写「创建 commit：是；push：否；评论：否；关闭：否。到此暂停并回报 commit SHA」——不要把它标为“推荐”。
