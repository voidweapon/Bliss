# DocumentGraph — 共享文档图核心

`document_graph.py` 是 #160 交付的只读文档图核心。它从显式声明发现节点与类型化关系，校验全图，并为给定节点或文件路径计算影响面。它不解析正文、不编译、不代替测试或语义评审，不访问网络，也不依赖或修改 Git；除读取工作树外不写任何文件。

## 使用

从仓库根运行。日常按改动范围查影响面时，优先调用 `impact`：它内部仍会校验整图，但只返回与种子相关的节点、诊断和 `why` 路径，避免把整张图倾倒进上下文。

```text
python3 Tools/DocumentGraph/document_graph.py impact --root . --node REQ-X --json
python3 Tools/DocumentGraph/document_graph.py impact --root . --path Tools/Foo.py
python3 Tools/DocumentGraph/document_graph.py impact --help
```

只有改动 `graph` 声明或 `docs/graph/nodes/` sidecar、修改 DocumentGraph 核心，或需要整图门禁时，才运行全量 `validate`。全量输出可能随节点数增长：先写入 `LocalArtifacts/`（由 Git 忽略），agent 只读取 `summary`、`errors`、`warnings`，不要把全部节点输出贴进上下文。

```text
python3 Tools/DocumentGraph/document_graph.py validate --root . --json > LocalArtifacts/document-graph-validate.json
python3 Tools/DocumentGraph/document_graph.py --help
python3 Tools/DocumentGraph/document_graph.py validate --help
```

两个子命令都接受 `--root PATH`（默认当前目录）和 `--json`。`validate` 没有位置参数；`impact` 接受可重复的 `--node ID` 与 `--path PATH`，两者至少一个（否则是调用错误）。`--root` 只读取该目录的工作树。

退出码：`0` = 无错误（允许 warning），`1` = 存在校验错误，`2` = 仓库不可读或调用错误。

## 发现来源

- 仓库内 `.md` 文件起始 YAML front matter 顶层的 `graph` 块；排除 `.git/`、`.review-git/` 与 `docs/templates/`。
- 直接位于 `docs/graph/nodes/` 的 `*.yaml` sidecar（不递归，`.yml` 不识别），文件名主干必须等于 `id`。
- 没有其他清单，不从正文、普通 Markdown 链接或文件名推断节点；未登记文档与模板不进入图。

文档节点的 `sources` 是文档自身路径。`graph` 块只允许 `id`、`kind`、`title`、`relations`，其中前三个必填；front matter 的其他顶层内容不受本核心的受限 YAML 规则约束。sidecar 顶层只允许 `id`、`kind`、`title`、`sources`、`relations`，前四个必填；`sources` 是非空规范仓库相对 POSIX 路径字符串列表，拒绝尾斜杠、空段和 `.`/`..` 点段，解析后必须指向仓库内现有普通文件（允许仓库内符号链接，越界符号链接与缺失路径报 `source_path_invalid`）。

`id` 匹配 `^(REQ|DEC|DES|IMPL|PGEN|EVID)-[A-Z][A-Z0-9]*(?:-[A-Z0-9]+)*$`；`kind` 只能是 `requirement`、`decision`、`design`、`implementation`、`prompt_or_generator`、`evidence`。前缀必须匹配 kind（否则 `id_prefix_kind_mismatch`），kind 未知或 ID 语法非法是 `schema_invalid`。

## 受限 YAML 与关系

只解析块映射、块序列、标量内联序列（如 `[REQ-A, REQ-B]`）、单/双引号或普通标量、注释。flow mapping、块标量（`|`/`>`）、多行标量、锚点/别名/标签、重复 key 与语法错误都是 `schema_invalid`。字符串字段不做隐式类型转换：`title: 123` 非法，`title: "123"` 合法。

允许的源 kind → 目标 kind：

| 关系 | 允许 |
|---|---|
| `implements` | `design` → `requirement`；`implementation` / `prompt_or_generator` → `requirement` 或 `design` |
| `derives_from` | 任意非 `evidence` → `requirement` / `decision` / `design` |
| `depends_on`、`blocked_by` | 任意 → 任意 |
| `supersedes` | 同 kind → 同 kind |
| `validated_by` | 任意非 `evidence` → `evidence` |

任何自指报 `self_reference`，任何关系形成的环报 `cycle`。存在其他节点以 `supersedes` 指向的节点视为已被取代；未被取代节点经 `supersedes` 之外的关系指向它时报 `stale_reference`。`design`、`implementation`、`prompt_or_generator` 没有经 `implements` / `derives_from` 到 `requirement` 的有向路径时报 `orphan_delivery`。`evidence` 没有入站 `validated_by` 只产生 `unreferenced_evidence` warning。

同一 ID 出现在多个可索引声明时，每个声明各报一条 `duplicate_id`（带各自 `source`），该 ID 整组移出索引；其他节点指向它的引用报 `unresolved_target`。

## JSON 报告

`validate` 顶层字段：`schemaVersion`（当前 `1`）、`command`、`summary`、`nodes`、`errors`、`warnings`。`summary` 含 `nodes`、`relationships`、`errors`、`warnings` 计数；`relationships` 统计 `nodes[].relations` 的全部目标条目（含未解析与类型不匹配，已移除的重复组不计）。节点含 `id`、`kind`、`title`、`sources`、`relations`、`backlinks`；后两者都始终包含六个关系名，值列表按 ID 排序。`backlinks` 由入边派生，并包含能解析目标的类型不匹配边。`sources` 始终是路径数组。

`impact` 顶层字段：`schemaVersion`、`command`、`seeds`、`affected`、`errors`、`warnings`。`affected` 每项含 `id`、`kind`、`title`、`why`；`why` 是从种子到该节点的最短步骤序列，每步含 `from`、`relation`、`to`、`direction`（`forward` / `reverse`）并首尾相接。种子按 ID 排序去重、单列且不出现在 `affected` 中；并列最短路径按步骤 `(from, relation, to, direction)` 的字典序取稳定 tie-break。节点、种子、受影响节点与所有值列表均按 ID 排序；错误与 warning 按 `code、nodeId、targetId、relation、source、message` 排序。

每个诊断至少有 `code` 与 `message`，适用时带 `nodeId`、`relation`、`targetId`、`source`。`source_path_invalid` 与 `unregistered_path` 的 `source` 是相关路径；其余结构诊断的 `source` 是声明文件路径。校验失败时 `validate --json` 仍向 stdout 输出完整合法 JSON。

## impact 语义

`impact` 固定顺序：校验整图 → 解析全部种子 → 仅在没有错误时计算闭包。`implements`、`derives_from`、`depends_on`、`blocked_by` 沿箭头反向传播；`validated_by` 双向；`supersedes` 不传播。`--path` 按整文件粒度与节点的文档路径、sidecar 声明路径及 sidecar `sources` 字符串**精确相等**匹配（不做路径归一化）；一个路径可命中多个节点，全部成为种子。没有命中的 `--path` 只产生 `unregistered_path` warning；不存在的 `--node` 是 `unknown_seed_node` error（退出 `1`，不是用法错误）。只要存在任意图校验错误或 `unknown_seed_node`，`affected` 为空且不计算闭包；可成功解析的种子仍列在 `seeds` 中。

## 限制与验证

首版不含 #150 追溯视图、#64 决策图、V0 编排器、真实试点节点、CI 接入或跨仓库引用，也不提供通用 `status`、`related_to`、符号/行号级定位或自动修复。

验收测试只通过公开 CLI 子进程断言退出码、stdout/stderr 与 fixture 文件系统状态：

```text
python3 -m unittest discover -s Tools/DocumentGraph/tests -p 'test_*.py' -v
```

## 登记辅助（#161，`graph_register.py`）

[graph_register.py](graph_register.py) 是 [graph-register skill](../../.agents/skills/graph-register/SKILL.md)
使用的确定性 helper：skill 负责向人提问并取得确认，helper 负责候选、建议、plan 校验、
逐字段差异、受控写入和写入后的核心校验。辅助工具不会从正文/代码/普通链接推断语义。

```text
python3 Tools/DocumentGraph/graph_register.py candidates [--path PATH ...] --json
python3 Tools/DocumentGraph/graph_register.py suggest --kind KIND --path PATH [--title TEXT] --json
python3 Tools/DocumentGraph/graph_register.py preview --plan PLAN --json
python3 Tools/DocumentGraph/graph_register.py apply --plan PLAN --preview-digest DIGEST --json
```

所有子命令接受 `--root PATH`（默认当前目录）；退出码 `0` 成功（允许 warning）、`1` plan／冲突／校验／stale、`2` 调用或仓库／Git 不可读。任何命令发现当前图已有 error 时都会原样列为 `errors` 并以 `1` 退出，不继续。`candidates` 没有 `--path` 时要求 root 是 Git worktree 顶层且有已提交 `HEAD`（否则 `2`）。显式 `--path` 文件在无 Git／无 `HEAD` 时仍可列出，`changed: false` 并带 `git_unavailable` warning；目录在无 `HEAD` 的 Git worktree 中仍用 `git ls-files` 按 ignore 过滤，非 Git 根目录拒绝并报 `candidate_invalid`。`suggest`、`preview`、`apply` 不要求 Git。

`candidates --json` 返回按 path 排序的 `candidates`（`path`、`exists`、`changed`、`registered` 节点列表）、`errors`、`warnings`。显式 `--path` **替代**默认的工作区变更集合；文件直接成为候选，目录枚举其下所有未被忽略现有文件，重复路径取并集。未给 `--path` 时，列相对 `HEAD` 的已暂存、未暂存和未跟踪未忽略文件。只读不写。

`suggest --json` 返回 `suggestion: {id, title, idAvailable}`。ID 使用 kind 固定前缀和从文件名 ASCII 规范化得到的 slug（文件名无 ASCII 时回退已确认标题）；标题取 `--title`、Markdown 首个 H1 或文件 stem。冲突只报告 `idAvailable: false`，不加数字后缀；无法派生合法 ID 时返回 `suggestion_unavailable`；路径越出 root 时报 `candidate_invalid`。

### plan 与 preview／apply

plan 是 `{"version": 1, "nodes": [...]}` JSON；每个节点必须有 `id`、`kind`、`title`、`relations`，并恰好有 `document`（一个 `docs` 可达的 `.md` 路径，写 `graph` front matter）或 `sources`（非空路径列表，写 `docs/graph/nodes/<ID>.yaml`）之一。`relations` 必填；其中某个关系名可省略或值为空列表，等同无该关系目标。plan 是完整目标状态：未列出的节点不变，已有节点可改 title、sources、relations，不可改 `id`、`kind` 或声明载体；已有文档节点的 `document` 路径也不可改；`document` 的中间目录必须逐级字面匹配（拒绝目录 symlink 或大小写别名），最终 `.md` 文件本身可以是 symlink。已有节点目标相同是 no-op；路径归属按真实文件身份比较（同 inode 的不同路径别名也冲突）；任意 document/source 路径已被其他节点拥有、同 plan 多个节点使用同一路径、ID/kind/载体冲突或字段不会被静默覆盖时返回 `plan_conflict`。sidecar 声明路径若经符号链接越出 root 也拒绝。首版不支持经 plan 删除节点。

`preview` 只读，返回 `previewDigest`、`changes`（每项含 `nodeId`、`path`、`action`、`fields` before/after、`diff`）、`nodes`（仅 plan 节点的目标态、反链）、`impacts`（每个 plan 节点的受影响闭包）、`summary`、`errors`、`warnings`。它使用核心校验器验证“应用后的假想图”；存在任一 error 时不产生 digest 且 apply 不会写。warning 展示但允许继续。`previewDigest` 绑定规范化后的目标状态、preview 前全图快照、目标态全图快照（含 plan 外节点、回链和诊断）以及相关声明／来源文件字节；仅重排 plan 节点或关系列表不会改变 digest。preview 后声明正文、front matter、图或 plan 再改动都会使旧 digest 失效（`stale_preview`）。

`apply` 必带 preview 给出的 `--preview-digest`，重算后只在状态完全一致、无 error 时写。写入先完成全部暂存与预检，再替换目标；任何写入失败会恢复本次已改文件（含原权限）并返回 `write_failed`，成功后会重新运行核心校验并返回 `applied`、`changedPaths`、plan 中所有节点（含 noop）的反链与影响面。对已满足的同一目标再次 apply 返回成功 no-op（`applied: false`、`alreadySatisfied: true`），不会产生重复声明。helper 不 commit、不 push，也不修改核心 schema 或节点语义。
