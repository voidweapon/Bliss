# 环境改进建议进度总表

> 自动生成，请勿手工编辑：`python3 Tools/Retro/retro_status.py --write`。
> 状态来源：各复盘条目下的 `**状态（日期）：**` 行；「次级观察」不在表中。
> 「需复核」= 没有状态行，或状态日期超过 14 天。

## 总览

- 候选 47 条：未实施 25、部分 13、已实施 9；需复核 20 条。

## 未完成（按优先级）

### 高

| ID | 候选 | 状态 | 状态日期 | 说明 |
|---|---|---|---|---|
| [ENV-2026-12-26-01](Bliss.AgentSessionRetrospective.2026-12-26.sprint3.md) | 高：让 review-bridge 的「等待授权」可见并在等待期间暂停超时，保留迟到结论 | 未实施 | 2026-12-26 | 未实施。 |
| [ENV-2026-12-26-02](Bliss.AgentSessionRetrospective.2026-12-26.sprint3.md) | 高：Gate 提交改成带自检的单一入口，链接/路径/状态不对立即失败 | 未实施 | 2026-12-26 | 未实施。 |
| [ENV-2026-12-25-01](Bliss.AgentSessionRetrospective.2026-12-25.issue50-51.md) | 高：把既有 ProjectChecks 接进 diff 门禁，并修正 public-doc… | 未实施 | 2026-12-25 | 未实施。 |
| [ENV-2026-12-25-02](Bliss.AgentSessionRetrospective.2026-12-25.issue50-51.md) | 高：把 Gate B PASS 设为提交/推送/合并前的机械前置条件 | 未实施 | 2026-12-25 | 未实施。 |
| [ENV-2026-12-24-01](Bliss.AgentSessionRetrospective.2026-12-24.issue87.md) | 高：按 worktree 给 agent 隔离运行环境，并把 cwd 固定在 worktr… | 未实施 | 2026-12-24 | 未实施。 |
| [ENV-2026-12-24-02](Bliss.AgentSessionRetrospective.2026-12-24.issue87.md) | 高：子代理的权限拒绝必须可见、可恢复，并给审查轮次收尾 | 未实施 | 2026-12-24 | 未实施。 |
| [ENV-2026-12-24-03](Bliss.AgentSessionRetrospective.2026-12-24.issue87.md) | 高：Gate B request 的 base 从已批准 plan state 自动填充，… | 未实施 | 2026-12-24 | 未实施。 |
| [ENV-2026-12-24-04](Bliss.AgentSessionRetrospective.2026-12-24.issue87.md) | 高：Gate B 审查会话需要独立可写的构建输出 | 未实施 | 2026-12-24 | 未实施。 |
| [ENV-2026-12-19-01](Bliss.AgentSessionRetrospective.2026-12-19.issue32.md) | 高：部分提交后续跑，不停在交付汇报 | 未实施 | 2026-12-19 | 未实施。 |
| [ENV-2026-12-19-02](Bliss.AgentSessionRetrospective.2026-12-19.issue32.md) | 高：先逐项验收，再判断是否可以关闭 | 未实施 | 2026-12-19 | 未实施。 |
| [ENV-2026-12-13-01](Bliss.AgentSessionRetrospective.2026-12-13.issue31.md) | 高：审查没有「边际收益」出口，轮次与成本失控 | 部分 | 2026-12-13 | 部分（#65）。review_log 已加 origin（探针）、按轮边际收益表与连续两轮 0 新增的「建议停止」；工作流已写停止出口；自动终止与 findi… |
| [ENV-2026-12-13-03](Bliss.AgentSessionRetrospective.2026-12-13.issue31.md) | 高：成本不可见，预算口径分裂并打断任务 | 部分 | 2026-12-13 | 部分（#66）。预算段已统一为模型请求数、基线/增量、超限先跑完当前验证步骤、spend-guard ≤5 次/会话；spend-guard 技能与自动计量未… |
| [ENV-2026-12-13-04](Bliss.AgentSessionRetrospective.2026-12-13.issue31.md) | 高：审批密度过高，同一路径重复授权 | 部分 | 2026-12-13 | 部分（#67）。口径修正：read-only 由 manual 模式自动批准，真实提示面（write+shell+other）为 810/754/808；同 … |
| [ENV-2026-11-27-01](Bliss.AgentSessionRetrospective.2026-11-27.md) | 高：验证启动窗口的消息和失败行为 | 部分 | 2026-12-13 | 部分。#38/#39/#40 已关闭；仓库仍无 Server E2E 工程，真实进程退出码与 watchdog 证据未实现。 |
| [ENV-2026-11-27-02](Bliss.AgentSessionRetrospective.2026-11-27.md) | 高：处理构建中的依赖安全公告 | 部分 | 2026-12-13 | 部分（已评估，跟踪 #68）。依赖路径：分析器 IncludeAssets="Build" 与 ProtoGenerator 开发工具，运行时不加载、不随发布… |

### 中高

| ID | 候选 | 状态 | 状态日期 | 说明 |
|---|---|---|---|---|
| [ENV-2026-12-27-01](Bliss.AgentSessionRetrospective.2026-12-27.sprint4.md) | 中高：共享 Python 自测的 Windows 确认自动化，避免跨平台回归靠自审或人工补跑 | 未实施 | 2026-12-27 | 未实施。 |
| [ENV-2026-12-27-02](Bliss.AgentSessionRetrospective.2026-12-27.sprint4.md) | 中高：Python 自测的期望收集数/skip 单一来源，并在 workflow 中机械断言 | 未实施 | 2026-12-27 | 未实施。 |
| [ENV-2026-12-27-04](Bliss.AgentSessionRetrospective.2026-12-27.sprint4.md) | 中高：平台工作流 ticket 的开工清单与 YAML 触发矩阵校验 | 未实施 | 2026-12-27 | 未实施。 |
| [ENV-2026-12-26-03](Bliss.AgentSessionRetrospective.2026-12-26.sprint3.md) | 中高：用“预算批准时的一次性预授权”减少 stop gate 的逐轮人工等待 | 未实施 | 2026-12-26 | 未实施。 |
| [ENV-2026-12-26-04](Bliss.AgentSessionRetrospective.2026-12-26.sprint3.md) | 中高：给基准加最小 smoke 门禁，避免异步 API 改动让旧 benchmark 静默… | 未实施 | 2026-12-26 | 未实施。 |
| [ENV-2026-12-25-04](Bliss.AgentSessionRetrospective.2026-12-25.issue50-51.md) | 中高：测试文件 800 行约定要自动预警，行数预算要按测试规模预估 | 未实施 | 2026-12-25 | 未实施。 |
| [ENV-2026-12-24-05](Bliss.AgentSessionRetrospective.2026-12-24.issue87.md) | 中高：送 Gate B 前先建立“等价语法矩阵” | 未实施 | 2026-12-24 | 未实施。 |
| [ENV-2026-12-24-06](Bliss.AgentSessionRetrospective.2026-12-24.issue87.md) | 中高：进入 Gate B 前必须把 valid finding 全部裁定，verify 也… | 未实施 | 2026-12-24 | 未实施。 |
| [ENV-2026-12-27-03](Bliss.AgentSessionRetrospective.2026-12-27.sprint4.md) | 中高：给收口检查脚本补可执行自测并接入 check-local | 部分 | 2026-12-27 | 部分（83a8e2d 已加 Acceptance（Epic 级） 支持；自动测试未加）。 |
| [ENV-2026-12-13-05](Bliss.AgentSessionRetrospective.2026-12-13.issue31.md) | 中高：测试默认全量，夹具缺陷反复拖时间 | 部分 | 2026-12-13 | 部分（#59）。已在 Server 验证流程加入「测试节奏」五条（定向/全量/夹具/归因/证据）；analyzer 强制 owner 绑定与定向脚本未做。 |
| [ENV-2026-12-13-06](Bliss.AgentSessionRetrospective.2026-12-13.issue31.md) | 中高：大文件与审查快照整读 | 部分 | 2026-12-13 | 部分（#60）。快照 capture 已生成 summary.md（文件/状态/增删/hunk/声明）并纳入 verify；工作流已加「先摘要、后相关 hun… |
| [ENV-2026-12-13-07](Bliss.AgentSessionRetrospective.2026-12-13.issue31.md) | 中高：设计到实施缺判据文件 | 部分 | 2026-12-13 | 部分（#61）。已加设计决策模板（推荐方案/验收断言/不做项/未决问题）与 ticket Design 字段，交接模板要求引用设计文档；自动校验实施首轮引用未… |

### 中

| ID | 候选 | 状态 | 状态日期 | 说明 |
|---|---|---|---|---|
| [ENV-2026-12-27-05](Bliss.AgentSessionRetrospective.2026-12-27.sprint4.md) | 中：把自主双轴 review log 持久化到 worktree 外，保证合并后可审计 | 未实施 | 2026-12-27 | 未实施。 |
| [ENV-2026-12-26-05](Bliss.AgentSessionRetrospective.2026-12-26.sprint3.md) | 中：验后修改后用“证据新鲜度/stamp”检查提醒，而不等 reviewer 反复指出 | 未实施 | 2026-12-26 | 未实施。 |
| [ENV-2026-12-26-06](Bliss.AgentSessionRetrospective.2026-12-26.sprint3.md) | 中：GitHub 网络超时要有一次性的已知降级路径，不耗在 DNS/curl 排障 | 未实施 | 2026-12-26 | 未实施。 |
| [ENV-2026-12-24-07](Bliss.AgentSessionRetrospective.2026-12-24.issue87.md) | 中：行数上限不应迫使测试压成不可读长行 | 未实施 | 2026-12-24 | 未实施。 |
| [ENV-2026-12-19-03](Bliss.AgentSessionRetrospective.2026-12-19.issue32.md) | 中：用当前交付证据复核继承的缺口 | 未实施 | 2026-12-19 | 未实施。 |
| [ENV-2026-12-13-10](Bliss.AgentSessionRetrospective.2026-12-13.issue31.md) | 中：技能与工具索引不一致 | 未实施 | 2026-12-13 | 未实施（排错流程已有，工具未改）。 |
| [ENV-2026-11-27-03](Bliss.AgentSessionRetrospective.2026-11-27.md) | 中：保护不可热更新程序集的二进制接口 | 未实施 | 2026-12-13 | 未实施。2026-12-13 复核：未发现 ApiCompat 或公共接口基线的自动化兼容性检查；#37 期间的签名测试未形成通用机制。 |
| [ENV-2026-12-13-08](Bliss.AgentSessionRetrospective.2026-12-13.issue31.md) | 中：提问密度过高，判断权形式上移 | 部分 | 2026-12-13 | 部分（#63）。已在「大任务工作流」加入设计讨论规则：frontier 分批、四条过滤、单轮软上限 8、问题格式；行为验证待下一轮设计会话。 |
| [ENV-2026-12-13-09](Bliss.AgentSessionRetrospective.2026-12-13.issue31.md) | 中：启动/恢复重读，AGENTS.md 承载过多流程 | 部分 | 2026-12-13 | 部分（#57 已实施，待恢复场景验证）。启动文档已加「恢复会话的最小读取集」，根 AGENTS.md 已加导航；首轮读取 ≤3 文件的行为待下次真实 resu… |
| [ENV-2026-11-27-04](Bliss.AgentSessionRetrospective.2026-11-27.md) | 中：降低工作区审查和边界验证的重复成本 | 部分 | 2026-12-13 | 部分。Tools/CodeReview/ 已有 review_snapshot.py、review_log.py、check-local.sh；按审查流程的三… |
| [ENV-2026-11-20-06](Bliss.AgentSessionRetrospective.2026-11-20.md) | 中：规范重复，已有指南缺少明确入口 | 部分 | 2027-01-01 | 部分（周期性任务 #56）。第二轮月度审计：三份 AGENTS.md 无重复规则段落（已知例外：各保留一句指向 CODING_STANDARDS.md 的唯一… |

## 已实施 / 已放弃

| ID | 候选 | 状态 | 状态日期 | 说明 |
|---|---|---|---|---|
| [ENV-2026-12-25-03](Bliss.AgentSessionRetrospective.2026-12-25.issue50-51.md) | 高：并发身份协议先写「登记身份 × 时序」矩阵，再开始实现与审查 | 已实施 | 2026-12-25 | 已实施（#171）。issue-tracker.md 要求并发／生命周期切片在 acceptance map 中先写身份不变量和「事件时序矩阵」（模板），覆盖… |
| [ENV-2026-12-13-02](Bliss.AgentSessionRetrospective.2026-12-13.issue31.md) | 高：机械规范仍在靠人工双轴审查兜底 | 已实施 | 2026-12-13 | 已实施（#58 A+B、#69、#70、#71）。机制：whitespace/.meta/XML/公共 API 检查（diff 启发式）+ R24.1 回归测… |
| [ENV-2026-11-20-01](Bliss.AgentSessionRetrospective.2026-11-20.md) | 高：审查流程与提交审批不匹配 | 已实施 | 2026-12-13 | 已实施。2026-12-13 复核：工作区审查流程仍在 docs/agents/workflows/Bliss.WorktreeCodeReviewWorkf… |
| [ENV-2026-11-20-02](Bliss.AgentSessionRetrospective.2026-11-20.md) | 高：已有检查缺少自动执行入口 | 已实施 | 2026-12-13 | 已实施。2026-12-13 复核：仓库已 PUBLIC；ruleset Main Branch Merge Rule（id 27744209）作用于默认分支… |
| [ENV-2026-12-25-05](Bliss.AgentSessionRetrospective.2026-12-25.issue50-51.md) | 中高：完成门禁必须回写原 issue 的 Acceptance criteria 复选框 | 已实施 | 2026-12-25 | 已实施。新增 scripts/check-acceptance-checkboxes.sh（解析原验收清单并返回明确退出码），并在 #51 补勾 5 条已由 … |
| [ENV-2026-11-20-03](Bliss.AgentSessionRetrospective.2026-11-20.md) | 中：性能实验记录仍依赖人工 | 已实施 | 2026-12-13 | 已实施。2026-12-13 复核：BlissBenchMark 提供 explore/run 两个 CLI 入口，正式运行强制固定配置并写 manifest… |
| [ENV-2026-11-20-04](Bliss.AgentSessionRetrospective.2026-11-20.md) | 中：普通 Release 构建会修改被跟踪的分析器 DLL | 已实施 | 2026-12-13 | 已实施。2026-12-13 复核：PublishUnityAnalyzer 为显式目标且要求 Release；CI 比对发布 DLL 的版本一致性。 |
| [ENV-2026-11-20-05](Bliss.AgentSessionRetrospective.2026-11-20.md) | 中：技能加载失败被过早解释为未安装 | 已实施 | 2026-12-13 | 已实施。2026-12-13 复核：docs/agents/workflows/Bliss.AgentSkillTroubleshooting.md 已区分工… |
| [ENV-2026-11-27-05](Bliss.AgentSessionRetrospective.2026-11-27.md) | 待评估：提取测试与性能工程的重复逻辑 | 已实施 | 2026-12-14 | 已实施（#72）。片 A 用 IntegrationRootTestHelper.pumpUntil 收敛 27 处泵帧循环，8 处自定义循环保留；片 B 用… |

## 需复核

| ID | 候选 | 优先级 | 状态 | 状态日期 | 原因 |
|---|---|---|---|---|---|
| [ENV-2026-12-13-10](Bliss.AgentSessionRetrospective.2026-12-13.issue31.md) | 中：技能与工具索引不一致 | 中 | 未实施 | 2026-12-13 | 状态已 19 天未更新 |
| [ENV-2026-11-27-03](Bliss.AgentSessionRetrospective.2026-11-27.md) | 中：保护不可热更新程序集的二进制接口 | 中 | 未实施 | 2026-12-13 | 状态已 19 天未更新 |
| [ENV-2026-12-13-01](Bliss.AgentSessionRetrospective.2026-12-13.issue31.md) | 高：审查没有「边际收益」出口，轮次与成本失控 | 高 | 部分 | 2026-12-13 | 状态已 19 天未更新 |
| [ENV-2026-12-13-03](Bliss.AgentSessionRetrospective.2026-12-13.issue31.md) | 高：成本不可见，预算口径分裂并打断任务 | 高 | 部分 | 2026-12-13 | 状态已 19 天未更新 |
| [ENV-2026-12-13-04](Bliss.AgentSessionRetrospective.2026-12-13.issue31.md) | 高：审批密度过高，同一路径重复授权 | 高 | 部分 | 2026-12-13 | 状态已 19 天未更新 |
| [ENV-2026-11-27-01](Bliss.AgentSessionRetrospective.2026-11-27.md) | 高：验证启动窗口的消息和失败行为 | 高 | 部分 | 2026-12-13 | 状态已 19 天未更新 |
| [ENV-2026-11-27-02](Bliss.AgentSessionRetrospective.2026-11-27.md) | 高：处理构建中的依赖安全公告 | 高 | 部分 | 2026-12-13 | 状态已 19 天未更新 |
| [ENV-2026-12-13-05](Bliss.AgentSessionRetrospective.2026-12-13.issue31.md) | 中高：测试默认全量，夹具缺陷反复拖时间 | 中高 | 部分 | 2026-12-13 | 状态已 19 天未更新 |
| [ENV-2026-12-13-06](Bliss.AgentSessionRetrospective.2026-12-13.issue31.md) | 中高：大文件与审查快照整读 | 中高 | 部分 | 2026-12-13 | 状态已 19 天未更新 |
| [ENV-2026-12-13-07](Bliss.AgentSessionRetrospective.2026-12-13.issue31.md) | 中高：设计到实施缺判据文件 | 中高 | 部分 | 2026-12-13 | 状态已 19 天未更新 |
| [ENV-2026-12-13-08](Bliss.AgentSessionRetrospective.2026-12-13.issue31.md) | 中：提问密度过高，判断权形式上移 | 中 | 部分 | 2026-12-13 | 状态已 19 天未更新 |
| [ENV-2026-12-13-09](Bliss.AgentSessionRetrospective.2026-12-13.issue31.md) | 中：启动/恢复重读，AGENTS.md 承载过多流程 | 中 | 部分 | 2026-12-13 | 状态已 19 天未更新 |
| [ENV-2026-11-27-04](Bliss.AgentSessionRetrospective.2026-11-27.md) | 中：降低工作区审查和边界验证的重复成本 | 中 | 部分 | 2026-12-13 | 状态已 19 天未更新 |
| [ENV-2026-12-13-02](Bliss.AgentSessionRetrospective.2026-12-13.issue31.md) | 高：机械规范仍在靠人工双轴审查兜底 | 高 | 已实施 | 2026-12-13 | 状态已 19 天未更新 |
| [ENV-2026-11-20-01](Bliss.AgentSessionRetrospective.2026-11-20.md) | 高：审查流程与提交审批不匹配 | 高 | 已实施 | 2026-12-13 | 状态已 19 天未更新 |
| [ENV-2026-11-20-02](Bliss.AgentSessionRetrospective.2026-11-20.md) | 高：已有检查缺少自动执行入口 | 高 | 已实施 | 2026-12-13 | 状态已 19 天未更新 |
| [ENV-2026-11-20-03](Bliss.AgentSessionRetrospective.2026-11-20.md) | 中：性能实验记录仍依赖人工 | 中 | 已实施 | 2026-12-13 | 状态已 19 天未更新 |
| [ENV-2026-11-20-04](Bliss.AgentSessionRetrospective.2026-11-20.md) | 中：普通 Release 构建会修改被跟踪的分析器 DLL | 中 | 已实施 | 2026-12-13 | 状态已 19 天未更新 |
| [ENV-2026-11-20-05](Bliss.AgentSessionRetrospective.2026-11-20.md) | 中：技能加载失败被过早解释为未安装 | 中 | 已实施 | 2026-12-13 | 状态已 19 天未更新 |
| [ENV-2026-11-27-05](Bliss.AgentSessionRetrospective.2026-11-27.md) | 待评估：提取测试与性能工程的重复逻辑 | 待评估 | 已实施 | 2026-12-14 | 状态已 18 天未更新 |

## 视图与维护

```bash
python3 Tools/Retro/retro_status.py            # 完整视图（本文件）
python3 Tools/Retro/retro_status.py --open     # 只看未完成
python3 Tools/Retro/retro_status.py --priority 中,低   # 只看指定优先级
python3 Tools/Retro/retro_status.py --review   # 只看需复核
python3 Tools/Retro/retro_status.py --write    # 更新本文件
python3 Tools/Retro/retro_status.py --check    # 校验本文件是否最新（供 CI）
```

状态更新写在对应复盘条目下（`**状态（YYYY-MM-DD）：**`），提交前重跑 `--write`；进入实施时在状态行写关联 issue/commit（如 `#52`、`f92f826`）。
