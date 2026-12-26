# Ticket: <动词 + 对象>

<!--
复制到 GitHub issue 正文。Meta 段是机器可读的，键名不要改。
校验：bash scripts/check-ticket.sh <issue-number>
-->

## Meta

- Sprint: <2026-W51 | backlog>
- Part of: #<epic>
- Blocked by: <#n | none>
- Design: <docs/epics/<编号>-<slug>/designs/DES-<TOPIC>.md | none>
- Slice: tracer-bullet | thicken | fix
- Write scope: <src/Health/**>
- Acceptance: `<一条可执行命令>` → <期望结果>
- Not now: <本票明确不做的事>

## 目标

<一句话：用户或调用方可观察到的行为。>

## 验收标准

- [ ] `<command>` → <expected>
- [ ] <负向/边界用例>

## 实现提示

- 相关文件：<路径>
- 契约：<接口签名 / 错误码 / DTO 字段>
- 设计对照：实施首轮对照 `Design` 记录与已确认方案的偏差；未决问题先取状态（decided / deferred / 待环境）。
- 参考：<ADR / PRD 链接>

## 测试计划

- 单测：<...>
- 集成 / E2E：<...>
- 手工验证：<...>

## 完成定义（DoD）

- [ ] 验收命令通过
- [ ] 若执行环境提供 spend-guard，已记录任务基线与结束结算结果（或不可用/不可计量原因）；credits 仅作辅助读数
- [ ] 变更不超过本票确认的行数上限（模板默认目标 ≤ 300 行；如本票另行确认更高上限，以票面记录为准，超出前先重新确认）
- [ ] 无静默 TODO（延期项写 `TODO(slice-N): ...`）
- [ ] `bash scripts/check-ticket.sh <n>` 通过
- [ ] 按 `docs/agents/issue-tracker.md` 的 completion gate 核对证据
- [ ] 完成时已按 completion gate 回写原 issue 的 `Acceptance criteria` 复选框（仅 verified 项打勾）
