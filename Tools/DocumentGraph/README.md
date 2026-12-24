# DocumentGraph — 共享文档图核心

`document_graph.py` 是 #160 交付的只读文档图核心。它从显式声明发现节点与类型化关系，校验全图，并为给定节点或文件路径计算影响面。它不解析正文、不编译、不代替测试或语义评审，不访问网络，也不依赖或修改 Git；除读取工作树外不写任何文件。

## 使用

从仓库根运行：

```text
python3 Tools/DocumentGraph/document_graph.py validate --root . --json
python3 Tools/DocumentGraph/document_graph.py impact --root . --node REQ-X --json
python3 Tools/DocumentGraph/document_graph.py impact --root . --path Tools/Foo.py
python3 Tools/DocumentGraph/document_graph.py --help
python3 Tools/DocumentGraph/document_graph.py validate --help
python3 Tools/DocumentGraph/document_graph.py impact --help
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
