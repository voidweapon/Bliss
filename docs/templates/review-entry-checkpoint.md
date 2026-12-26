# 自审启动前检查点提示

用于实现者认为代码已经完成、准备派发第一轮自主 Standards/Spec 双轴审查之前。这是阅读和计划检查点，不是用户审批；除非有预算、范围或设计决策未决，不需要等待用户回复。

## 发给 worker 的提示

```text
在启动自主 Standards/Spec 双轴审查之前，先停一下并读：
- docs/agents/workflows/Bliss.WorktreeCodeReviewWorkflow.md 的「自审启动前检查点」
- 同文件的「增量复审规则」「收敛检查点」「边际收益停止出口」

先回报本轮审查入口，再开始审查：
- 本轮 mode：full / incremental
- 本轮 snapshot：<实际路径>
- previous snapshot（incremental 时必填）：<实际路径>
- 若使用 full：触发 full 的风险条件（首轮写“首次完整审查”）
- 上一轮是否 completed；是否仍有 open 的有效实质发现
- 本轮改动范围

然后按规则执行：
- 首轮尚未有已审快照时用 full；已有已审快照时优先增量复审，只有风险条件成立才 full。
- 等两个轴的报告都收齐、逐条登记并 complete-round 后，再把本轮全部有效实质发现集中成批修复；不要修一个发现就重开一轮。
- 上一轮未 completed、或仍有 open 的有效实质发现时，不要启动下一轮。
- 不把全量审查当作每次修复的默认动作；不得自行用 --stop-gate-user-decision 放行停止门。
```
