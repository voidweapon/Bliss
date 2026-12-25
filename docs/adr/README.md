# Architecture Decision Records

| 编号 | 标题 | 状态 | 日期 | 关联 |
|---|---|---|---|---|
| [0001](0001-public-repository-for-required-dotnet-ci.md) | Make the repository public for required .NET CI checks | accepted | 2026-11-20 | none |
| [0002](0002-root-thread-scheduling.md) | Root Thread Scheduling and Ownership | accepted | 2026-11-22 | #31, #50 |
| [0003](0003-tree-access-constraints.md) | 实体树与场景树的访问约束 | accepted | 2026-12-16 | #6, #85–#89 |
| [0004](0004-multi-agent-pilot.md) | 受控多 agent 并行试点 | accepted | 2026-12-19 | none |
| [0005](0005-shared-document-graph-core.md) | 共享文档图核心：只读派生与显式声明 | accepted | 2026-12-22 | #150, #64 |
| [0006](0006-evidence-derived-workflow-admission.md) | 证据派生的阶段门禁与流程游标 | accepted | 2026-12-25 | #170 |

## 状态词表

- `proposed`：已提出，未裁决。
- `accepted`：已裁决，按此执行；实现证据可以另行待补。
- `superseded`：被更新的 ADR 取代，注明替代编号。
- `deprecated`：不再推荐，但尚未被取代。

## 命名与新增

- 文件名 `NNNN-slug.md`，编号四位、目录内唯一，不复用。
- 新增时从 `docs/templates/adr.md` 复制，补全 `status`、`date`、`related`。
- 本索引与目录文件必须保持一致；改动 ADR 编号时同步更新引用。
