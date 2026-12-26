# Issue DoR 与实施计划评审清单

供外部或内部评审者对本仓库 issue（尤其是 ticket）的 DoR 或实施前方案做只读评审。依据以 [issue-tracker.md](../issue-tracker.md) 的 Pre-work acceptance map、Task budget and checkpoints、Completion gate 为准；本文只是把这些要求整理成逐项核对清单，不新增验收标准、不替代原文档。

## 依据文档

- [issue-tracker.md](../issue-tracker.md)
- [ticket 模板](../../templates/ticket.md)
- [提交与审批协议](Bliss.CommitProtocol.md)
- [编码规范](../../../CODING_STANDARDS.md)
- 目标 issue 的正文、评论与相关 issue

## 核对项

1. **切片与范围**：`Slice`、`Write scope`、`Part of`、`Blocked by`、非目标是否明确；改动能否在单 agent 上下文内完成（这只是切片容量评估；实现 agent 的自主双轴审查子代理不受此限制），若 issue 或父 epic 约定了行数/范围上限（模板默认目标 ≤ 300 行不是固定门槛，具体以 ticket 确认的上限为准），是否满足或已说明需要重新切片。
2. **验收映射**：每条验收是否拆成可独立验证的结果；是否给出 `Planned coverage`（含范围边界与剩余工作）、`Verification plan`（命令或测试、断言、环境与平台，区分编译、单测、进程内、真实进程/网络、Unity Editor、Player、运行时）与 `Expected evidence`；环境不可用是否在开工前标明为约束或阻塞。涉及并发、生命周期或身份归属的切片，是否按 [issue-tracker.md](../issue-tracker.md#pre-work-acceptance-map) 在 acceptance map 中写了 [事件时序矩阵](../../templates/event-timing-matrix.md)：身份不变量、状态 × 事件、竞态／迟到／重复到达、时间与取消、未覆盖与假设，且每个适用项有验证或“不适用”理由；缺失这些内容应列为 blocking。
3. **预算与检查点**：预算是否以模型请求计（每次模型调用 1），并给出区间、上限、成本驱动与不确定性；是否列出检查点（start gate、高成本操作、首次完整评审、预算上限）；spend-guard 仅作辅助读数。若执行环境提供 spend-guard，需记录开工基线、检查点查询和结束结算安排，并在交付时提供结果或不可用/不可计量原因，不得与模型请求混算。若当前环境无法读取实际模型请求数，应记录“不可计量/未实测”，不以估算冒充，也不因该项单独阻塞；其他审查与验证要求不豁免。
4. **流程字段与标签**：`ready-for-agent` 等 label、Sprint / Part of / Design 字段是否齐全；是否写明开工前需确认切片与预算。
5. **环境前提**：Editor 版本、许可证、客户端与 Server 资源、端口、已知阻塞 issue 是否写明；缺失项是否标为阻塞或待确认，而不是默认可用。
6. **范围变更**：是否改动验收标准或范围；若有，issue 中是否有用户确认记录。
7. **命令与断言可判定性**：验收命令可复制执行，断言具体（退出码、状态、事件、资源清理），不使用「尝试」「尽量」「正常」这类不可验证表述。

## 发现规则

- **blocking** 必须写明：缺口、依据（issue/文档行号或条款）、若继续开工会造成什么后果、判定条件；不能只写「请补充」。
- **non-blocking**：改进建议。
- 不得要求作者添加没有触发路径的防御性检查或假设；只有存在真实失败路径时才要求补验证。
- 评审者只读：不修改 issue、仓库或方案，不替作者重写。
- 输出格式遵循外部评审模板（verdict / score / blocking / non-blocking / 未评审）。
