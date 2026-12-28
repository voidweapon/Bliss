# PRD: Unity 与 Server 分层自动化测试环境及 Root 调度

## Meta

- Epic: #27
- Owner: voidweapon+agent#27
- Status: done
- Draft review: 2026-12-17 用户确认 Sprint 2 规划：#32/#34 先完成 macOS 功能路径，Windows/Ubuntu 平台证据拆到 Sprint 4；不配置 CI。2026-12-24 用户确认 Sprint 3 规划：#31 的 macOS 闭环与 #33，S2 拆为 #167–#169。2026-12-27 用户确认 Sprint 4 规划：GitHub Actions 的 Windows/Ubuntu runner 只跑 Server 测试（仅 workflow_dispatch 手动触发），Unity 跨平台验证移出 #27（见 #182）；Demo 与收口按 Sprint 4 规划。
- Milestone: Sprint 4 — Server 平台验证与 #27 验收
- Related ADR: `docs/adr/0002-root-thread-scheduling.md`
- Created: 2026-12-13

## Problem Statement

开发者需要可重复地验证 Unity 客户端、Server 业务和两端真实网络交互。进程内测试不能证明真实 Server 启动，协议模拟不能代替真实客户端联调。现有工作还包含 Root 调度及其并发、故障和跨平台验证，需要先跑通最小主流程，再逐步加厚。

## Goals

- 一条命令启动当前工作区的真实 Server 和 Unity 生产启动链，验证真实登录的 Session、Player 和登录成功事件。
- 按垂直切片补齐 Server E2E、Unity 联调、Root 调度及平台证据；完整要求保留在下方原始规范和相关 issue 中。

## Non-goals

- Sprint 1 不承担完整 #32、#34 或 #31 验收，也不要求 DedicatedThread、跨平台和性能验证。
- 不在 Sprint 1 自动生成或下载客户端资源；不实现 UI 自动操作、进图、数据库或 CI。
- Sprint 2 不配置 GitHub Actions/CI。Sprint 4 只在 GitHub Actions 的 Windows/Ubuntu runner 上执行 Server 平台验证，且仅可 `workflow_dispatch` 手动触发，不接 pull_request/push，不作为合并门禁；Unity 客户端跨平台验证不属 #27（见 #182）。

## User Stories

- 作为开发者，我希望一条命令运行真实客户端和 Server 的登录窄路径，以便尽早发现跨端集成问题。
- 作为维护者，我希望分层测试、调度和平台要求在后续切片中补齐，以便不把单条成功路径误认为完整验收。
- 原有全部用户故事见下方原始规范。

## Solution

保留现有 Unity 和 Server 测试位置，以 Sprint 专用脚本编排；先在 macOS Apple Silicon、现有生产 MainThread 配置和开发者准备的资源上运行真实登录。后续按垂直切片扩展，不删除已有防御检查或原有验收要求。流程失败显式报错并只清理本次进程。

### PlayMode 验收口径（用户确认，2026-12-23）

批处理 PlayMode 的结果与 Editor Test Runner 手动运行的结果等效，二者均可作为验收证据。项目验收优先使用批处理 PlayMode 入口，而不是 Editor Test Runner 手动运行；批处理通过后不再要求手动重复运行。Editor Test Runner 手动运行只作为等效的手动入口，适用于调试或批处理入口不可用时的验收。

## Delivery Plan

### 切片策略

- 第一张 ticket #55（Sprint 1 tracer bullet）已完成并于 2026-12-16 关闭；Sprint 2 按依赖先完成 #32 Server E2E，再完成 #34 Unity 生产启动真实登录。
- Sprint 2 先在 macOS Apple Silicon 验证功能主路径；2026-12-27 范围调整：Windows/Ubuntu 的 Unity 验证移出 #27（见 #182），Sprint 4 的 #98（Windows）与 #99（Ubuntu）只保留 #32 Server E2E。
- Sprint 3 完成 #31 的 macOS 闭环与 #33 的双调度验证；#31 S2 剩余缺口拆为 #167–#169 并纳入 Sprint 3；Sprint 4 在 GitHub Actions 的 Windows/Ubuntu runner 上完成 #48/#98/#99 的 Server 平台证据与性能对比，并逐项验收 #27。直接阻塞主流程的问题优先处理。
- 单张 ticket 目标为一个 agent 上下文窗口，默认 diff 目标 ≤ 300 行，具体以 ticket 确认的上限为准；若首个完整窄路径无法满足，重新讨论切片，不截断端到端行为。
- 不按先完整实现单一底层组件的横向切法阻塞主流程。

### Sprint 计划

按成果划分，不预设时间长度；WIP = 1。

| Sprint | 目标 | 包含 ticket | Demo 命令 |
|---|---|---|---|
| Sprint 1 | 真实 Server 与 Unity 生产启动链登录（2026-12-16 验收通过） | #55（closed） | `python3 SpintTest/real-server-login/Sprint-1/run.py --editor "$UNITY_EDITOR"` → #55 收尾记录五份 XML 均 1/1 Passed、runner exit 0，Server 就绪及真实登录屏障日志齐全 |
| Sprint 2 | 在 macOS Apple Silicon 完成 Server E2E 登录/进图与 Unity 生产登录（2026-12-23 验收通过） | #32 → #34 | `export UNITY_EDITOR="<项目匹配的 Editor 可执行文件>"; dotnet test Bliss.UnitTest/Bliss.ServerE2ETest/Bliss.ServerE2ETest.csproj --configuration Debug && python3 Unity/Tests/run_protocol_playmode_tests.py --editor "$UNITY_EDITOR" && python3 SpintTest/real-server-login/Sprint-2/run.py --editor "$UNITY_EDITOR"` → Server 正常/无效地图路径、协议模拟及真实登录均通过；本次验收证据见下方记录；显式手动运行，不配置 CI |
| Sprint 3 | 完成 DedicatedThread Root 调度 macOS 闭环与双调度验证 | #50 → #51 → #52 → #53 → #167 → #168 → #169 → #33 | `export UNITY_EDITOR="<项目匹配的 Editor 可执行文件>"; dotnet test Bliss.UnitTest/Bliss.GameplayIntegrationTest/Bliss.GameplayIntegrationTest.csproj --configuration Debug --filter "FullyQualifiedName~Root" && dotnet run --configuration Release --project BlissBenchMark -- explore --filter '*RootScheduling*' && python3 SpintTest/root-scheduling/Sprint-3/run.py --editor "$UNITY_EDITOR"` → Root 定向回归、RootScheduling 基准与真实 Dedicated Server 子进程证据齐全；显式手动运行，不配置 CI |
| Sprint 4 | 在 GitHub Actions 的 Windows/Ubuntu runner 上补齐 Server 平台证据与性能对比，并逐项验收 #27（Unity 跨平台验证移出 #27，见 #182） | #48（Windows Dedicated Root）→ #98（Windows Server E2E）→ #181（Ubuntu Dedicated Root）→ #99（Ubuntu Server E2E） | `gh workflow run sprint-4-server-platform.yml --ref <branch>` → Windows job（#48/#98）与 Ubuntu job（#181/#99）均 exit 0；每个 platform artifact 含 `summary.json`（commit、runner image/OS/arch、.NET 版本、每条命令及 exit code）、NUnit XML、本次 Server/runner 日志与 benchmark manifest；无 Unity job。详见下方「Sprint 4 规划」 |

Sprint 3 的目标、ticket、依赖与 Demo 已于 2026-12-24 确认（见下方「Sprint 3 规划」）；Sprint 4 的 ticket、依赖、Demo 与收口已于 2026-12-27 确认（见下方「Sprint 4 规划」）。Sprint 2 平台切分与 Demo 已于 2026-12-17 确认。Sprint 结束前不开始下一 Sprint 实现，未完成项手动移入下一 Sprint。

### Sprint 验收记录

- **Sprint 1 — 2026-12-16 验收通过**：#55 的 macOS Apple Silicon tracer bullet 记录五份 NUnit XML 均 1/1 Passed、runner exit 0，并有 Server 就绪及真实登录屏障日志；证据目录：`Logs/Sprint1RealLogin/20261216-144338-flvn1fsz/`。
- **Sprint 2 — 2026-12-23 验收通过（macOS 26.6.2 arm64，Unity 6000.3.6f1）**：
  - #32 Server E2E：4/4 Passed，覆盖有效登录/进图、无效 MapId、Server 早退和就绪超时；新鲜报告与日志：`Bliss.UnitTest/Bliss.ServerE2ETest/TestResults/20261223T061923Z-d2276489/`。
  - #34 协议 PlayMode：43/43 Passed；生产 Init + 真实 Server 登录：2/2 Passed，Server 就绪和六份真实联调产物齐全，证据分别位于 `Unity/TestResults/ProtocolPlayMode/` 与 `Unity/TestResults/RealServerLogin/20261223T063628Z-73b4ffee/`。独立协议入口首次以 300 秒默认值超时无报告；随后使用 Sprint 2 编排器的 600 秒协议组入口通过。
  - Runner 回归：#32 为 15/15，#34 Sprint 2 为 29/29。
  - 资源兼容性仍为 `unverified`；`--confirm-resource-compatibility` 只记录人工确认继续，不代表资源兼容。Windows/Ubuntu 平台验证仍留给 #98/#99；本记录不代表 #27 Epic 完成。

- **Sprint 3 — 2026-12-26 验收通过（macOS 26.6.2 arm64，Unity 6000.3.6f1）**：
  - #31 macOS 闭环 10/10 verified（#50–#53、#167–#169 交付）；#169 最终 run `20261225T185021Z-f7018eb7` exit 0：Dedicated 真实 Server E2E 5/5、EditMode 19/19、check-local 29/144/266/53、benchmark 六组合。
  - #33 双调度业务验证：GameplayIntegration 268/268、check-local 29/144/268/53、explore `*RootScheduling*` 9 case exit 0；Formal benchmark manifest `issue33-root-modes-20261225T194832Z-74fb`（6 case）。
  - Windows/Ubuntu 平台证据仍未验证，留 Sprint 4；本记录只验收 Sprint 3 已批准范围，不代表 #27 Epic 完成。

- **Sprint 4 — 2026-12-27 验收通过（Windows Server x64 / Ubuntu Server x64 runner）**：
  - #48 Windows Dedicated Root：`f4fd62e`（merge `dede372b`），run [52074828849](https://github.com/voidweapon/Bliss/actions/runs/52074828849)，artifact `sprint4-windows-52074828849-1`；runner `win25-vs2026` / ImageVersion `20261213.340.1` / X64，`Windows-10-10.0.26100-SP0` / AMD64，SDK 11.0.101；analyzer 29/29、unit 144/144、GameplayIntegration 151/151、真实 E2E 5/5（3 real + 2 readiness）、stop 94ms、fatal exit 1（10048）、benchmark Formal 6 case measured（run `issue48-root-modes-20261227T072811Z-7ea2`）；Gate B PASS 87。
  - #98 Windows Server E2E：`ce2d568`（merge `a753760`），run [52083127364](https://github.com/voidweapon/Bliss/actions/runs/52083127364)，artifact `sprint4-windows-e2e-52083127364-1`；同一 Windows runner；Process 1 / zone 1 / valid map 5，NUnit 5/5（3 real + 2 readiness），`summary.status=passed`；Gate B PASS 87。
  - #181 Ubuntu Dedicated Root：`3868e50`（merge `1a5ed00`），run [52097492959](https://github.com/voidweapon/Bliss/actions/runs/52097492959)，artifact `sprint4-ubuntu-52097492959-1`；runner `ubuntu26` / `20261214.36.1` / X64，`Linux-7.0.0-1021-aws-x86_64-with-glibc2.43` / x86_64，SDK 11.0.101 / runtime 8.0.34；analyzer 29/29、unit 144/144、GameplayIntegration 151/151、E2E 5/5、stop SIGTERM 31.456ms、fatal exit 1（98）、benchmark Formal 6 case measured（run `issue48-root-modes-20261227T105311Z-3230`）；Gate B PASS 88。
  - #99 Ubuntu Server E2E：`980dae7`（merge `a2c91df`），run [52107746670](https://github.com/voidweapon/Bliss/actions/runs/52107746670)，artifact `sprint4-ubuntu-e2e-52107746670-1`；同一 Ubuntu runner；Process 1 / zone 1 / valid map 5，NUnit 5/5（3 real + 2 readiness），Sprint-4/ServerE2E 自测 35 OK / 21 OK（0 skip），lsof 4.99.4；`summary.status=passed`；Gate B PASS 89。
  - 合并前补充 Windows 回归确认：run [52104497720](https://github.com/voidweapon/Bliss/actions/runs/52104497720)（#181 head `3868e50`；Sprint-4 32 OK / ServerE2E 21 OK (skipped=2) / Windows E2E 5/5）与 run [52108279965](https://github.com/voidweapon/Bliss/actions/runs/52108279965)（#99 head `980dae7`；Sprint-4 35 OK / ServerE2E 21 OK (skipped=2) / Windows E2E 5/5）；仅作 Windows 回归，不替代 Ubuntu 证据。
  - **触发例外（用户逐票批准）**：Sprint 4 四票分别批准对应 feature branch push 临时触发；`workflow_dispatch` 入口保留，但 workflow 不在默认分支，未实跑（仅静态核对）；不接 pull_request、main/集成分支 push，不作为合并门禁。历史规划中「仅 workflow_dispatch / 不接 push」的表述保留为当时计划，当前执行口径以本记录及底部 Sprint 4 scope update 为准。
  - **Sprint 4 gate**：四票均 verified（5/5 AC）、无未决 P0；Epic Acceptance 4 项与 Open Questions 的 #32/#34 及 Sprint 4 pre-work 2 项已核对勾选；已知非阻塞 follow-up：#162、#177、#183–#186；#182（Windows Unity）移出 #27，Ubuntu Unity 不验证。最终功能集成 commit `a2c91df`；收口文档 commit `5f90472`；#27 关闭已获用户批准，最终关闭记录见 #27（Sprint 4 完成门禁评论及其关闭记录）。

### Sprint 3 规划（2026-12-24 用户确认）

- 目标：在 macOS Apple Silicon 完成 #31 的闭环验收，随后完成 #33 的双调度业务验证与性能基线；#48/#98/#99 的 Windows/Ubuntu 平台证据仍留 Sprint 4。
- 顺序（WIP = 1）：#50 → #51 → #52 → #53 → #167 → #168 → #169 → #33。
- #167 补脉冲/帧时间/Timer；#168 补共享可变服务与跨 Root 路径线程归属及 IdGenerator 审查；#169 补 Dedicated-only 真实 Server 子进程、Unity Editor 编译/受影响 EditMode 证据与可比基准。
- 实施前每票仍须按 issue tracker 产出 acceptance map、预算和检查点并取得对应确认。

### Sprint 4 规划（2026-12-27 用户确认）

- 目标：在 GitHub Actions 的 Windows/Ubuntu runner 上完成 #48/#98/#99 的 Server 平台证据与性能对比，并逐项验收 #27；Unity 跨平台验证移出 #27，另见 #182。
- 范围：Windows/Ubuntu 只跑 Server 相关验证；使用仅 `workflow_dispatch` 的 GitHub Actions workflow，不接 pull_request/push，不作为合并门禁。macOS Unity 验证已在 Sprint 2 完成；不宣称 Windows/Ubuntu Unity 已验证或受支持，Ubuntu Unity 不验证（Linux 不是 Unity 客户端目标系统）。
- 顺序（WIP = 1）：#48（Windows Dedicated Root）→ #98（Windows Server E2E）→ #181（Ubuntu Dedicated Root）→ #99（Ubuntu Server E2E）→ #27 逐项验收（见下方收口）。
- 原 #48 拆为 #48（Windows）与 #181（Ubuntu）；原 #98 的 Windows Unity 部分和原 #48 的 Unity Editor/EditMode 部分由 #182 承接，不计入 #27。
- 性能口径：只做 #48 要求的 Windows/Ubuntu MainThread↔Dedicated 可比 benchmark；不可比时记录 `N/A`，不设阈值、不新增性能优化目标。
- 每票实施前仍须按 issue tracker 产出 acceptance map、预算并在环境预检通过后取得确认。

#### Sprint 4 Demo

- 入口：仅 `workflow_dispatch` 的 `.github/workflows/sprint-4-server-platform.yml`。`gh workflow run sprint-4-server-platform.yml --ref <branch>` → Windows job（#48、#98）与 Ubuntu job（#181、#99）均 exit 0。
- 每个 platform artifact 含 `summary.json`（commit、runner image/OS/arch、.NET 版本、每条命令及 exit code）、NUnit XML、本次 Server/runner 日志与 benchmark manifest；`summary.json` 的 commit 必须等于最终验收 commit，run URL 回帖到 #27；不跑 Unity job。
- 成功判据：两个 platform artifact 的 summary 均为 passed，且覆盖各票验收标准；不是只看 workflow 绿色。

#### Sprint 4 收口

1. 启动前：补记下方 Sprint 3 验收记录；#48/#181 的 Meta 与 #98/#99 的收窄范围已写入各自 issue，并登记 #182。
2. 逐票：按 completion gate 给每条验收写实现位置、GHA run URL、命令、结果、平台；`check-acceptance-checkboxes.sh <n>` 通过后才关闭。
3. Sprint gate：所有 Sprint 4 票 verified、无未决 P0；在 #27 发「Sprint 4 完成门禁」评论，列最终 commit、GHA run URL（Windows/Ubuntu 两个 job）、runner image/OS、实际数值（不能只写通过）、#27 四条 Epic 验收 → 证据表；同步本 PRD 的 Sprint 验收记录并勾选 Epic Acceptance，`check-acceptance-checkboxes.sh 27` 通过。
4. 范围例外：Windows Unity、Ubuntu Unity 的原要求标「移出 #27，另票跟踪」，不能写 verified；#27 的接受范围只有 macOS Unity + 三平台 Server。
5. 关闭：#27 最终关闭需用户单独确认；任一验收未验证或有 blocker 则保持 open。

### 依赖

- #55 不以完成 #32 为前置；依赖本机匹配的 Unity Editor、可用许可证、开发者准备的客户端资源、Server 资源和可用端口。
- #34 仍被 #32 阻塞；#55 不改变该依赖，也不代表 #32 或 #34 完成。
- #32 在 macOS 功能验收完成后，#34 才开始；#98 等待 #32（Windows Server E2E），#99 等待 #32（Ubuntu Server E2E）。#28/#29 为 #34 的既有前置且已关闭。
- Sprint 4 的 Windows/Ubuntu Server 平台证据只在仅 `workflow_dispatch` 手动触发的 GitHub Actions workflow 执行，不接 pull_request/push，不作为合并门禁；Unity 客户端跨平台验证不属 #27（见 #182）。
- #27 完整验收仍需 #48、#181、#98、#99 及所有当前适用要求（见 2026-12-27 范围更新）；主流程直接阻塞项在发现时优先解决。
- Sprint 3 顺序：#51←#50；#52←#50、#51；#53←#51、#52；#167、#168←#53；#169←#53、#167、#168；#33←#31。
- Sprint 4 顺序：#48 → #98 → #181 → #99 → #27 逐项验收（WIP = 1）。
- #31 S2 的脉冲/帧时间/Timer、共享服务与真实 Server 证据由 #167–#169 覆盖；Windows/Ubuntu 的 Server 平台验证归 #48/#181/#98/#99（Sprint 4）；Unity 跨平台验证见 #182。

### 完成门禁

- **DoR**：ticket 的验收命令、写域、非目标和依赖明确；实施前通过单票检查并确认验收映射和预算。
- **DoD**：相关测试通过、可演示、变更受控，延期项有记录；越界先修改 ticket。
- **Sprint gate**：目标达成、无未决 P0、证据齐全。
- **Completion gate**：按 `docs/agents/issue-tracker.md` 逐项核对；部分交付保留缺口。

## Acceptance（Epic 级）

- [x] 真实 Unity 生产启动链连接真实 Server，按 #34 验证登录状态、事件和资源/进程契约。
- [x] Server E2E 按 #32 验证登录、进图和失败路径；保留进程内和协议模拟覆盖。
- [x] #31、#33、#48 及相关子票的调度、失败、关停、性能与平台要求均按各自验收验证。
- [x] 下方原始规范中的全部适用要求及其依赖得到验证；Sprint 1 通过不等于 Epic 完成。

按 2026-12-27 范围变更，以下验收按「macOS Unity + 三平台 Server」解释；Windows/Ubuntu Unity 原要求见 #182，不属于 #27。

## Out of Scope

完整范围以原始规范的 Out of Scope 为准；某项推迟到后续 Sprint 不意味着从 Epic 范围删除。

2026-12-27 用户确认：Windows/Ubuntu 的 Unity 客户端验证（原 #98/#48 的 Unity 部分）移出 #27，由 #182 跟踪；Ubuntu Unity 不验证。Sprint 4 的 GitHub Actions 仅作为仅 `workflow_dispatch` 手动触发的 Server 平台验证环境，不接 PR/push，也不作为合并门禁。

## Risks

| 风险 | 影响 | 缓解 |
|---|---|---|
| 客户端资源或许可未准备 | 无法运行真实联调 | 提前确认环境，阻塞时保留诊断，不报告成功 |
| GitHub Actions 的 Windows/Ubuntu runner 无法构建或启动真实 Server，或 Native 依赖/资源未准备 | Sprint 4 Server 平台票无法取得所需证据 | 首票先做最小 smoke（build → 启动 → 就绪 → 一条 E2E → 上传 XML/日志）；逐票记录 runner image/OS/架构、依赖、资源标识和阻塞；不以其他平台证据替代 |
| GitHub runner 是 Windows Server x64 而非桌面 Windows | 证据范围被误读 | 记录准确 runner image/OS；只写「Windows Server x64 runner 上验证通过」，不泛化为所有 Windows 环境 |
| 真实启动链有未知阻塞 | 单票可能超出写域或默认 diff 目标 | 优先定位直接阻塞项；变更写域、切片或行数目标前重新确认 |
| 误把窄路径当完整验收 | 遗漏失败、并发或平台要求 | 原始规范保留，后续 Sprint 逐项补证据 |

## Open Questions

- [x] Sprint 3 的具体 ticket、依赖和 Demo 命令已于 2026-12-24 确认（见 Sprint 计划与 Sprint 3 规划）。
- [x] Sprint 4 的 ticket、依赖、Demo 和收口步骤已于 2026-12-27 确认（见 Sprint 4 规划）。
- [x] #32/#34 实施前仍须按 issue tracker 准备各票 acceptance map、预算、检查点与运行环境，并取得实施切片和预算上限确认。
- [x] Sprint 4 各票实施前须按 issue tracker 准备 acceptance map、预算、检查点与运行环境，并取得实施切片和预算上限确认。

## Links

- Tickets: #55、#28–#34、#48、#50–#53、#98、#99、#167–#169、#181（Ubuntu Dedicated Root）、#182（Windows Unity follow-up，不属于 #27）
- ADR: `docs/adr/0002-root-thread-scheduling.md`
- 项目工作流：`docs/agents/large-task-workflow.md`

## 原始规范（完整保留）

## Problem Statement

作为 Bliss 开发者，我需要在日常开发中可靠地验证 Unity 客户端独有逻辑、服务端跨 Root 业务流程以及真实客户端与 Server 的网络交互。现有进程内测试不能证明完整 Server 启动或真实网络行为；客户端测试也缺少统一的可重复运行、诊断和结果收集方式。未来 Root 并行调度还需明确线程归属、失败与时间语义，避免测试通过但生产行为不安全。

## Solution

建立分层、分阶段的自动化测试环境：先提供离线 Unity EditMode 测试；继续沿用进程内业务集成测试；再分别建设 .NET 驱动的服务端端到端测试和 Unity PlayMode 的客户端协议模拟测试、客户端与 Server 真实联调测试。另按已确认的 Root 调度设计实现并验证主线程和独立线程模式。各阶段使用明确的启动、就绪、资源归属、错误和结果契约；方案中标为后续的工作不视为首期已完成。

## User Stories

1. 作为客户端开发者，我希望离线运行客户端独有逻辑测试，以便日常开发不依赖 Server。
2. 作为开发者，我希望共享代码继续由既有 .NET 测试工程覆盖，以便避免重复维护两套测试。
3. 作为开发者，我希望在 Unity Test Runner 发现新增及保留的 EditMode 测试，以便在 Editor 中调试。
4. 作为开发者，我希望验证客户端比较器的小于、大于、相等、大小写和空字符串行为，以便确认序数比较正确。
5. 作为开发者，我希望在 macOS 和 Windows 指定匹配项目版本的 Editor 并运行全部 EditMode 测试，以便获得一致的本地入口。
6. 作为开发者，我希望看到可解析的 NUnit XML 和 Editor 日志，以便定位测试或启动失败。
7. 作为开发者，我希望测试失败、Editor 启动失败、编译失败或缺少有效报告时得到非零结果，以便不误判成功。
8. 作为开发者，我希望结果文件每次覆盖且被 Git 忽略，以便旧结果不污染本次运行或版本库。
9. 作为开发者，我希望支持包含空格的路径且不关闭他人的 Editor，以便安全地运行本地测试。
10. 作为服务端开发者，我希望复用已有进程内业务集成测试并检查 Root 内部状态，以便验证跨组件和跨 Root 的协作。
11. 作为服务端开发者，我希望保留现有 Mover 测试，以便已有覆盖不因新环境丢失。
12. 作为服务端开发者，我希望通过 .NET 客户端使用生产网络协议连接真实 Server，以便验证实际服务端业务链路。
13. 作为服务端开发者，我希望测试有效登录与进入地图，以便确认正常业务闭环。
14. 作为服务端开发者，我希望同时断言地图和自身单位推送及成功进图响应，以便避免只凭提前发出的推送判断迁移完成。
15. 作为服务端开发者，我希望验证无效 MapId 被拒绝且不会误报进入地图，以便覆盖失败路径。
16. 作为开发者，我希望测试启动完整业务初始化及真实 Server 资源，以便不把裁剪后的测试环境当成生产启动。
17. 作为开发者，我希望从当前工作区构建 Server，等待真实初始化屏障，以便避免测到旧产物或未就绪实例。
18. 作为开发者，我希望测试组独立启动并清理自己拥有的 Server，以便不影响他人的进程。
19. 作为开发者，我希望固定端口冲突明确失败且不终止占用进程，以便避免破坏本地开发环境。
20. 作为开发者，我希望使用合成账号，以便测试不依赖真实用户凭据。
21. 作为开发者，我希望独立运行 Server E2E 而不隐式启动它作为快速测试的一部分，以便控制日常运行成本。
22. 作为客户端开发者，我希望用可控的 fake Realm/Gate 测试真实客户端网络路径，以便快速验证协议成功和拒绝场景。
23. 作为客户端开发者，我希望协议失败时确认没有建立登录成功状态，以便避免失败被误判为成功。
24. 作为客户端开发者，我希望从生产客户端启动链连接真实 Server，以便验证资源加载、初始化和真实登录交互。
25. 作为客户端开发者，我希望验证登录后的 Session、Player 和登录成功事件，以便确认客户端状态与协议结果一致。
26. 作为开发者，我希望分别运行两组 PlayMode 测试或顺序运行完整组合，以便按需要选择速度与覆盖范围。
27. 作为开发者，我希望测试使用唯一的 World 驱动并清理自己创建的网络资源，以便避免重复更新或破坏已有会话。
28. 作为开发者，我希望真实联调预检人工准备的资源并记录标识，以便识别缺失、不兼容或无法验证版本的情况。
29. 作为开发者，我希望客户端等待可靠的初始化就绪条件而不是固定延时，以便减少偶发超时和虚假成功。
30. 作为开发者，我希望启动器持续采集本次 Server 的标准输出和错误输出，以便就绪与故障证据不混入历史日志。
31. 作为开发者，我希望在启动失败、进程提前退出、就绪超时或报告缺失时获得失败结果，以便诊断环境问题。
32. 作为服务端开发者，我希望在每个 ServerScene 行配置主线程或专属线程，以便逐个 Root 利用多核并隔离慢 Root。
33. 作为开发者，我希望默认配置和 Unity 保持主线程行为，以便逐步引入并发而不意外改变现有运行方式。
34. 作为服务端开发者，我希望顶层 Root 的子 Root 继承其线程归属，以便保留 Root 树的生命周期一致性。
35. 作为服务端开发者，我希望独立线程 Root 各自推进完整阶段且不等待其他独立 Root，以便慢 Root 不阻塞其他独立 Root。
36. 作为开发者，我希望明确 World 主线程阻塞会暂停脉冲，以便不会误以为该设计隔离了所有阻塞。
37. 作为开发者，我希望慢 Root 的待处理脉冲有界并可观测，以便过载不会导致无界积压。
38. 作为开发者，我希望一个 Root 周期使用一致的帧时间快照，同时实时查询仍然实时，以便避免周期内时间混乱。
39. 作为开发者，我希望初始化中的 Root 处理初始化必需工作但拒绝普通业务，以便不暴露未就绪状态。
40. 作为开发者，我希望初始化依赖超时和失败可诊断，以便及时发现循环等待和部分初始化。
41. 作为开发者，我希望 Root 初始化失败时清理资源、注销路由并使 Server 非零退出，以便不会继续运行残缺服务。
42. 作为开发者，我希望 Root 生命周期及归属 ETTask 在 owner 线程完成，以便避免跨线程修改业务状态。
43. 作为开发者，我希望跨线程生命周期结果回到发起方所属线程，以便保留 ETTask 的单线程语义。
44. 作为开发者，我希望 Root 停止与并发消息投递有明确接收边界，以便请求不会静默丢失。
45. 作为开发者，我希望线程关闭超时时不释放仍在使用的共享依赖，以便避免访问已释放资源。
46. 作为开发者，我希望致命框架故障与正常业务拒绝区别处理，以便错误既可见又不会让普通拒绝终止服务。
47. 作为开发者，我希望日志可关联 Root 身份，并获得线程越界诊断，以便定位并发问题。
48. 作为开发者，我希望正确性和隔离行为有可重复测试，性能数据仅辅助显式配置，以便不依赖未经验证的性能假设。
49. 作为维护者，我希望分别记录 macOS、Windows 和 Ubuntu 的实际验证结果，以便未验证的平台不被误称为支持。

## Implementation Decisions

- **分阶段**：Unity 首期只实施离线 EditMode；PlayMode 客户端协议模拟与真实联调为后续阶段。进程内业务集成测试、Server E2E 和 Root 调度分别按方案实施；未来 CI、数据库和多进程拓扑不阻塞首期 EditMode。
- **Unity EditMode**：沿用 Editor-only 测试程序集及已有测试；新增客户端比较器测试，比较结果仅断言符号。macOS/Windows 命令入口要求显式提供项目匹配的 Editor，默认运行全部 EditMode 测试；保留 Test Runner 操作和使用说明。
- **PlayMode**：另建一个测试程序集，以分类或过滤提供协议模拟、真实联调及完整顺序入口。模拟组使用轻量测试 bootstrap、真实客户端网络路径和 fake Realm/Gate；真实组加载生产 Init 场景及资源，待可靠就绪后直接调用登录逻辑，不操作登录 UI。两组分别独占 World、使用唯一驱动器并清理各自资源；已有不兼容 World 时失败，不接管。验收优先使用批处理 PlayMode 入口；Editor Test Runner 手动运行是等效的手动入口。
- **资源**：真实客户端启动资源由开发者预先准备；预检存在性、记录版本或标识，在可验证时检查兼容性，不能验证时提示开发者确认而不声称匹配。客户端启动失败或超时明确失败。
- **Server E2E**：独立 .NET 8/NUnit 测试工程和显式 `dotnet test` 入口。按 Server 实例封装生命周期；首批使用当前单个 Process 1 配置、完整初始化、真实资源、生产协议/序列化/帧格式及合成账号。每测试组一个实例、组内串行。
- **业务契约**：成功登录后进入有效地图，验证 `G2C_EnterMap` 成功、对应地图切换和自身单位推送；成功响应是迁移完成屏障，推送本身不是。无效 MapId 返回 `ERR_NOT_FOUND_MAP` 且不误报成功。
- **进程及结果**：启动器构建当前工作区 Server、使用正确的输出与资源布局，预检固定端口，不改写开发配置或终止其他进程。持续采集本次子进程 stdout/stderr；仅从其实时输出识别 `Server Init Success`，同时确认进程存活。该信号仅表示当前配置 Root 全部就绪且启动无致命错误；后续业务仍须实际验证。提前退出、就绪超时、测试失败或缺少有效报告均非零退出。只停止本次子进程，必要时有界等待后强制停止。
- **产物**：NUnit XML、运行器/Editor 日志及相应 Server 日志写入各测试专属 Git 忽略目录；固定名称、每次清除或覆盖旧结果。保留本次失败诊断，不修改 NLog 开发配置或清理共享日志。验证控制台能捕获就绪信号和重要错误。
- **Root 调度**：共享 Core 提供主线程与每个顶层 Root 一个长期专属线程两种模式；Server 按 ServerScene 行配置，现有行和 Unity 默认主线程，Root 创建后 owner 不可变、子 Root 继承父 owner。RootManager 是唯一生命周期权威，调度器只负责 owner 上执行。线程池模式和运行时迁移另行设计。
- **脉冲与时间**：World 以全局快照发出更新脉冲，独立 Root 自行完成 EarlyUpdate、Update、LateUpdate，不设跨 Root 阶段屏障。每周期固定帧时间及偏移快照，实时 API 保持实时；每 Root 最多一个待执行脉冲，过载合并为最新快照并记录错过数。World 主线程阻塞会暂停新脉冲；需要严格固定步长的 Root 须另行设计。
- **Root 就绪和失败**：初始化中允许必要更新、Timer 和生命周期控制；仅允许通过现有消息类型与 ingress 白名单登记的必要内部单向消息，普通业务请求及 RPC 在 Ready 前拒绝。依赖及等待有界并可诊断。初始化失败在 owner 线程有界清理并注销路由，创建操作失败，启动非零退出。
- **所有权和停止**：Root 创建到释放由 owner 串行执行；跨 Root 业务修改走目标 Root 消息边界，保留现有按目标 Root 分区队列和网络路由。ETTask 只在所属线程使用和完成；跨线程创建、移除的结果回到发起方线程后完成其任务。停止与并发投递须保证请求被接受并最终处理或显式失败，或者投递时被拒绝；单向消息失败通知发送方或明确记录。
- **进程故障与共享服务**：启动前完成共享服务注册，运行期注册表只读，逐项审查共享可变服务。启动/初始化失败、调度器故障和逃逸出 Root 生命周期或更新边界的未处理异常通知进程协调者、有界清理并非零退出；已处理业务错误按协议返回。停止时先停止并有界 join Root 线程，再释放共享依赖；join 超时时记录 Root、失败退出且不并发释放仍在使用的依赖。
- **诊断**：共享日志附 Root ID/类型上下文；开发/测试构建在 Root 调度、生命周期、消息及任务完成等边界检查线程归属，不要求在每个业务组件访问处插入检查。按 Root 类型审查线程安全后再显式启用；测量性能用于判断，不设自动切换或硬性提升阈值。

## Testing Decisions

- 好的测试在尽可能高的边界验证可观察行为、错误、生命周期及资源结果，而非依赖内部实现细节；线程归属、时间和消息交接属于明确的并发契约，可在 Root 调度边界断言。
- 既有 Unity Test Runner/Editor-only 测试程序集是 EditMode 先例；保留既有测试并验证 XML 实际包含新增及历史测试。分别验证 macOS、Windows；许可证、编译或环境阻碍须记录。
- 客户端协议模拟测试在真实客户端网络路径的 Realm/Gate 边界控制响应；真实联调通过生产启动链与真实 Server 验证登录状态和事件。两组分别可运行且串行组合；验证资源缺失/不兼容、启动失败、超时、World 冲突与资源清理。
- 沿用现有进程内业务集成测试和 Mover 场景；以 RootManager 生命周期、消息、状态及外部可观察结果检验主线程/独立线程模式，跨线程读取也遵守 owner 约束。
- 验证初始化必要通信、未就绪拒绝、有界超时、初始化中途失败及资源回滚；主线程和独立线程都验证致命故障导致非零退出，已处理业务错误不导致退出。
- 验证 Root owner 线程归属及越界负向诊断、跨线程完成通知、停止与并发投递竞态、join 超时；验证慢独立 Root 不阻塞其他独立 Root，World 主线程阻塞暂停新脉冲。
- 验证脉冲最多一个待执行、合并计数与最新快照、同周期帧时间稳定及实时查询语义；沿用现有 Root 调度基准并增加必要吞吐/延迟测量，性能结果不作为自动切换依据。
- Server E2E 使用真实进程、完整初始化和资源，通过生产网络协议验证有效登录/进图及无效地图拒绝。验证就绪信号、失败退出、端口冲突、日志与 XML 归属、旧结果清理和子进程清理；分别记录 macOS、Windows、Ubuntu 的实际运行结果。

## Out of Scope

- 首期 Unity EditMode 不实施 PlayMode、真实 Server 联调或 CI；后续阶段按本规范独立开展。
- 自动安装 Unity Editor、修改许可证、自动操作登录 UI、首批 Unity 联调进图或场景切换。
- 线程池调度、Root 生命周期内动态迁移、严格固定步长追帧、World 阻塞时独立 Root 继续推进。
- 多 Server 实例拓扑、同机并行动态端口、完整 Server 优雅关服协议、MongoDB 接入及数据库 E2E、正式认证/注册与持久化账号。
- GitHub Actions 工作流配置、Unity 许可证/席位管理和自动化资源包构建；这些可在后续阶段单独规划。

## Root scheduling scope update (2026-12-04)

Issue #31 now scopes scheduling selection per top-level ServerScene row, using a required typed configuration value; the same SceneType may use different modes in different rows. Existing production rows remain MainThread, Unity defaults remain unchanged, and child Roots inherit their parent's immutable owner. Windows and Ubuntu Dedicated Root compatibility and platform evidence are assigned to child issue #48. Issue #31 retains macOS implementation/runtime validation; this parent issue remains open until #48 and every other applicable acceptance criterion are verified.

## Further Notes

- 本规范整合已确认的 Unity 客户端测试计划、Server 业务测试计划和 Root 调度 ADR；现状中的测试环境、调度器和后续 CI 均不能仅凭本文视为已实施。
- 建议后续按阶段拆分可独立验收的工作，并显式记录依赖；Server E2E 不替代客户端真实联调，协议模拟测试也不替代真实 Server。

## Sprint 4 scope update (2026-12-27)

用户确认 Sprint 4 的范围：

- Windows/Ubuntu 的平台验证只覆盖 Server，在 GitHub Actions 的 Windows/Ubuntu runner 上通过平台验证工作流执行：`workflow_dispatch` 保留，并逐票经用户批准允许对应 feature branch 的临时 push 触发（#48/#98/#181/#99）；不接 pull_request、main/集成分支 push，不作为合并门禁（详见 Sprint 4 验收记录与各票批准）。记录 runner image、OS、架构、.NET 版本、commit、命令、结果与日志 artifact。
- Unity 客户端跨平台验证移出 #27，另由 #182 跟踪：Windows 的 PlayMode 协议模拟/真实登录、Windows 的 Unity Editor CLI 编译和受影响 EditMode 测试，以及原 User Story 5 / Testing Decisions 的 Windows EditMode 要求。Linux 不是 Unity 客户端目标系统，不验证 Ubuntu Unity。
- #27 当前验收范围为 macOS 上的 Unity 客户端验证，加上 macOS/Windows/Ubuntu 的 Server 验证。原始规范里要求 Windows Unity 的文本保留为原始记录，不再构成 #27 当前验收；Windows Unity 不声明已验证或受支持。
- 原 #48 拆分为 #48（Windows）与 #181（Ubuntu）；#98 收窄为 Windows Server E2E，#99 保持 Ubuntu Server E2E；#182 不计入 #27。
