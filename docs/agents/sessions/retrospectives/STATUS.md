# 环境改进建议进度总表

> 自动生成，请勿手工编辑：`python3 Tools/Retro/retro_status.py --write`。
> 状态来源：各复盘条目下的 `**状态（日期）：**` 行；「次级观察」不在表中。
> 「需复核」= 没有状态行，或状态日期超过 14 天。

## 总览

- 候选 21 条：未实施 13、部分 1、未标注 5、已实施 2；需复核 11 条。

## 明细

| ID | 候选 | 优先级 | 状态 | 状态日期 | 复核 | 说明 |
|---|---|---|---|---|---|---|
| [ENV-2026-12-13-01](Bliss.AgentSessionRetrospective.2026-12-13.issue31.md) | 高：审查没有「边际收益」出口，轮次与成本失控 | 高 | 未实施 | 2026-12-13 |  | 未实施。 |
| [ENV-2026-12-13-02](Bliss.AgentSessionRetrospective.2026-12-13.issue31.md) | 高：机械规范仍在靠人工双轴审查兜底 | 高 | 未实施 | 2026-12-13 |  | 未实施。 |
| [ENV-2026-12-13-03](Bliss.AgentSessionRetrospective.2026-12-13.issue31.md) | 高：成本不可见，预算口径分裂并打断任务 | 高 | 未实施 | 2026-12-13 |  | 未实施。 |
| [ENV-2026-12-13-04](Bliss.AgentSessionRetrospective.2026-12-13.issue31.md) | 高：审批密度过高，同一路径重复授权 | 高 | 未实施 | 2026-12-13 |  | 未实施。 |
| [ENV-2026-11-20-02](Bliss.AgentSessionRetrospective.2026-11-20.md) | 高：已有检查缺少自动执行入口 | 高 | 未实施 | 2026-11-20 | 需复核 | 已达成首阶段 CI 设计共识，采用公开仓库和必需的 .NET 状态检查；范围与取舍见 ADR-0001。仓库可见性和 CI 工作流尚未更改。 |
| [ENV-2026-12-13-05](Bliss.AgentSessionRetrospective.2026-12-13.issue31.md) | 中高：测试默认全量，夹具缺陷反复拖时间 | 中高 | 未实施 | 2026-12-13 |  | 未实施。 |
| [ENV-2026-12-13-06](Bliss.AgentSessionRetrospective.2026-12-13.issue31.md) | 中高：大文件与审查快照整读 | 中高 | 未实施 | 2026-12-13 |  | 未实施。 |
| [ENV-2026-12-13-07](Bliss.AgentSessionRetrospective.2026-12-13.issue31.md) | 中高：设计到实施缺判据文件 | 中高 | 未实施 | 2026-12-13 |  | 未实施（#50 交接文档的四段结构已是可用雏形，turn 815 实证有效）。 |
| [ENV-2026-12-13-08](Bliss.AgentSessionRetrospective.2026-12-13.issue31.md) | 中：提问密度过高，判断权形式上移 | 中 | 未实施 | 2026-12-13 |  | 未实施。 |
| [ENV-2026-12-13-10](Bliss.AgentSessionRetrospective.2026-12-13.issue31.md) | 中：技能与工具索引不一致 | 中 | 未实施 | 2026-12-13 |  | 未实施（排错流程已有，工具未改）。 |
| [ENV-2026-11-20-03](Bliss.AgentSessionRetrospective.2026-11-20.md) | 中：性能实验记录仍依赖人工 | 中 | 未实施 | 2026-11-20 | 需复核 | 已达成设计共识，尚未实施。正式比较将通过 BlissBenchMark 统一 CLI 进行，探索性运行仍可直接使用 BenchmarkDotNet；正式和快速… |
| [ENV-2026-11-20-05](Bliss.AgentSessionRetrospective.2026-11-20.md) | 中：技能加载失败被过早解释为未安装 | 中 | 未实施 | 2026-11-20 | 需复核 | 已达成文档级补足共识，尚未实施。排错结果将明确区分工具未识别、定义不存在和依赖不可用；保留先实际加载、再按目录查找定义/索引和依赖、依赖失败则停止的流程。不修… |
| [ENV-2026-11-27-05](Bliss.AgentSessionRetrospective.2026-11-27.md) | 待评估：提取测试与性能工程的重复逻辑 | 待评估 | 未实施 | 2026-11-27 | 需复核 | 未实施 |
| [ENV-2026-12-13-09](Bliss.AgentSessionRetrospective.2026-12-13.issue31.md) | 中：启动/恢复重读，AGENTS.md 承载过多流程 | 中 | 部分 | 2026-12-13 |  | 部分（12-13 已拆分大任务工作流；「仅恢复必需项」清单未做）。 |
| [ENV-2026-11-27-01](Bliss.AgentSessionRetrospective.2026-11-27.md) | 高：验证启动窗口的消息和失败行为 | 高 | 未标注 | - | 需复核 |  |
| [ENV-2026-11-27-02](Bliss.AgentSessionRetrospective.2026-11-27.md) | 高：处理构建中的依赖安全公告 | 高 | 未标注 | - | 需复核 |  |
| [ENV-2026-11-27-03](Bliss.AgentSessionRetrospective.2026-11-27.md) | 中：保护不可热更新程序集的二进制接口 | 中 | 未标注 | - | 需复核 |  |
| [ENV-2026-11-27-04](Bliss.AgentSessionRetrospective.2026-11-27.md) | 中：降低工作区审查和边界验证的重复成本 | 中 | 未标注 | - | 需复核 |  |
| [ENV-2026-11-20-06](Bliss.AgentSessionRetrospective.2026-11-20.md) | 中：规范重复，已有指南缺少明确入口 | 中 | 未标注 | - | 需复核 |  |
| [ENV-2026-11-20-01](Bliss.AgentSessionRetrospective.2026-11-20.md) | 高：审查流程与提交审批不匹配 | 高 | 已实施 | 2026-11-20 | 需复核 | 已将工作区审查流程写入项目文档 docs/agents/workflows/Bliss.WorktreeCodeReviewWorkflow.md，并在根 A… |
| [ENV-2026-11-20-04](Bliss.AgentSessionRetrospective.2026-11-20.md) | 中：普通 Release 构建会修改被跟踪的分析器 DLL | 中 | 已实施 | 2026-11-20 | 需复核 | 已通过 #16 将 DLL 发布改为显式目标；#21 在 .github/workflows/dotnet-ci.yml 增加分析器源码及其链接输入的变更检测… |

## 维护

1. 在对应复盘条目下更新 `**状态（YYYY-MM-DD）：**`，写清是未实施、部分、已实施（附证据）还是已放弃。
2. 重新运行 `python3 Tools/Retro/retro_status.py --write` 刷新本表。
3. `python3 Tools/Retro/retro_status.py --check` 可校验本表是否与复盘一致（供 CI 使用）。
4. 进入实施时，在状态行里写关联 issue/commit（如 `#52`、`f92f826`），表格会随说明显示。
