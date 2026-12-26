# Gate B 送审简报

用于 worker 完成自主 Standards/Spec 双轴审查、写好 `implementation/request.json` 后发给用户的简明通知。它是**送审通知**，不是 Gate B 结论；在 `.review-git` 的 `state.json` 为 `closed` 且 `verdict` 为 `PASS` 之前，不得表述为 Gate B 通过。

## 固定格式

```text
已完成自主双轴审查并送 Gate B：
- 请求：.review-git/issues/#<issue>/implementation/request.json
- base：<完整 SHA>
- planHash：<完整 planHash>
- R<round>：Standards / Spec <各轴结论；无 significant issues 时明确写出>
- 最终快照已核验通过
- <验收测试/检查 1>：<通过数/总数>
- <验收测试/检查 2>：<通过数/总数>
- ticket 检查：<合规 / 不合规及原因>
- 当前预算：<已用>/<上限> 次模型请求
- 未覆盖 / 阻塞：<无，或列出实际缺口>
```

字段要求：

- **请求**：写当前 worktree 内的 `.review-git/issues/#<issue>/implementation/request.json` 路径；经 worktree 符号链接接入主仓库评审台账。
- **base**：必须是 Gate A 批准的 `headAtApproval` 完整 SHA，不是随手填当前 `HEAD`。
- **planHash**：必须是 Gate A `closed + PASS` 的完整 `planHash`，不得截短或使用旧值。
- **R<round>**：填写已完成的自主双轴审查轮次和两轴结论。声明“无 significant issues”必须有对应审查记录；仍有 blocking 或未决项时如实列出，不得用这条格式淡化。
- **最终快照**：必须是当前最终代码生成的快照，并实际运行过 `verify` 且通过；不能用旧快照或未核验的快照冒充。
- **验收测试/检查**：列本轮决定性的测试与检查及实际通过数/总数（例如分析器测试、构建、必要的 Unity/Server 检查）。不要只写“测试通过”或只引用历史结果。
- **ticket 检查**：写实际执行结果；失败时写原因，不能省略。
- **当前预算**：使用权威计数单位 model requests，格式为已用/已批准上限；credits 不能充当该数字。无法计量时写“不可计量/未实测”，不得填估算值。
- **未覆盖 / 阻塞**：没有就写“无”；存在验收缺口、环境限制、等待项或未运行检查时逐条写出，不能用“已送审”掩盖。

发送这份简报不代表获得了 commit、push 或关闭 issue 的授权；后续仍按 `docs/templates/review-followup.md` 和 `docs/templates/checkpoint.md` 处理。
