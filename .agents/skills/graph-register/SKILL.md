---
name: graph-register
description: 用户明确要求把指定或已变更的工件登记到共享文档图，或更新已有登记时，引导用户做语义决定，并用 graph_register.py 的 candidates、suggest、preview、apply 机械完成。不用于自动触发、CI 或语义推断。
---
# 共享文档图登记（graph-register）
当用户明确要求“登记这些变更到文档图”“更新某节点的来源/关系”时使用。不要主动登记。
**人决定语义**：纳入哪些工件、每个工件的 `kind`、验收所需关系及目标由用户选。
不要从代码、正文、普通链接或文件名猜测这些决定，也不要把工具输出当实现正确性的证明。
## 工具
唯一 helper：`python3 Tools/DocumentGraph/graph_register.py`。四个子命令有 `--help`，都接受 `--root PATH`（默认当前目录）和 `--json`；退出码 0 成功、1 plan/校验/冲突/stale、2 调用或仓库不可读。
`candidates` 无 `--path` 时要求 root 为有已提交 `HEAD` 的 Git worktree 顶层；显式 `--path` 文件在无 Git 目录也可用（`changed=false`，带 `git_unavailable` warning），非 Git 根的显式目录被拒绝。`suggest`、`preview`、`apply` 不要求 Git。
## 固定流程
1. **列候选（只读）**：用户给了文件或目录时重复加 `--path PATH` 运行 `candidates --json`；没给时不加 `--path`，它列相对 `HEAD` 的已暂存、未暂存和未跟踪未忽略文件。展示 path、已登记节点，但不得替用户纳入。若 candidates 报 graph errors，先停下处理，不要 preview。
2. **问纳入与 kind**：请用户明确选候选（未选不进 plan）及各工件的语义 `kind`。kind 只有 `requirement`、`decision`、`design`、`implementation`、`prompt_or_generator`、`evidence`。
3. **建议 ID 与标题（只读）**：对每个纳入工件调 `suggest --kind KIND --path PATH --json`，展示建议并请用户接受或修改。`idAvailable: false` 时不要自动加 `-2` 或改旧节点；请用户给另一个 ID，或显式用 `supersedes` 新建替代节点。
4. **问验收所需关系**：请用户给每个节点所需的关系类型和目标 ID，或明确说没有关系。只有 `implements`、`derives_from`、`depends_on`、`blocked_by`、`supersedes`、`validated_by`；不要生成 `related_to` 或从文本/链接推断。可从 `document_graph.py validate --json` 列出现有目标以供选择，但不要替人选。
5. **写 plan 并 preview（不写仓库）**：把已确认的**目标状态**写成临时 JSON（如 `LocalArtifacts/document-graph/registration-plan.json`）：`{"version":1,"nodes":[...]}`。每个节点必须有 `id`、`kind`、`title`、`relations`，且恰好有 `document`（单个 `.md`，写 `graph` front matter）或 `sources`（非空路径列表，写 `docs/graph/nodes/<ID>.yaml`）之一。没有关系写空对象；对已有节点给完整目标状态，允许改 title/sources/relations，不能改 ID、kind 或载体。运行 `preview --plan PLAN --json`：它不写文件，返回 `previewDigest`、差异、errors/warnings、反链与影响面。只要有 error，停下逐条请用户决定；warning 可继续但必须展示。
6. **明确确认后才 apply**：preview 无 error 时，向用户展示将创建/更新的文件、移除的字段或关系、warnings 和 `previewDigest`，并明确提问是否按此预览写入。只有得到用户对这张 preview 的明确确认，才运行 `apply --plan PLAN --preview-digest DIGEST --json`。`stale_preview` 时重新 preview 并再次确认；不要绕过 digest，也不要写未确认的 plan。重复 apply 已满足的同一 plan 应为 no-op，不得制造重复节点。
7. **汇报**：成功时回显 `changedPaths`、全图校验摘要、warnings、各节点反链与影响面；失败时如实报诊断。不要 commit、push、批量迁移或改 `document_graph.py`。
## 硬边界
- 不直接手改声明绕过 helper；preview 后必须取得明确 apply 确认。
- 不搬动未被确认的来源；不自动删除节点或纳入文件；不凭文本/代码生成语义关系。
- 不把 candidate/suggest/preview 的结果称为已写入；只有成功 `apply` 才改变文件。
