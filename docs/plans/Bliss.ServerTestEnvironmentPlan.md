# Server 业务测试环境构建计划

> **2026-12-27 范围更新**：Sprint 4 的 Windows/Ubuntu Server 平台验证改由 GitHub Actions workflow 执行：保留 `workflow_dispatch` 手动触发，并允许各平台票自己的 feature branch push 临时触发（#48：`test/48-windows-dedicated-root`；#98：`test/98-windows-server-e2e`；#181：`test/181-ubuntu-dedicated-root`；#99：`test/99-ubuntu-server-e2e`）；不接 pull_request、main/集成分支 push，不作为合并门禁。Unity 跨平台验证移出 #27（#182）。

## 状态与目标

本计划记录已确认的方案，尚未实施。目标是使用进程内业务集成测试和真实 Server 进程端到端测试覆盖业务流程，而不局限于单元测试。

- 进程内测试沿用 `Bliss.UnitTest/Bliss.GameplayIntegrationTest/`，验证多个 Root 与业务组件协作时的内部状态。
- 新增独立的服务端端到端测试（Server E2E）工程，启动真实 Server 并通过网络驱动业务流程。
- Unity 客户端 PlayMode 与 Server 的真实联调仍由[客户端测试计划](Bliss.UnityTestEnvironmentPlan.md)负责；本计划的端到端驱动端是 .NET 测试客户端，不替代 Unity 客户端测试。

## 现有基础与约束

- `Bliss.GameplayIntegrationTest` 已有进程内 Root 测试，例如 `RootSchedulingTests`。保留现有场景，并在需要时扩展，不另建重复的进程内测试工程。
- Server 的 `App` 持续运行；`CodeLoader` 从当前工作目录加载 `Logic.dll` 和 `Logic.pdb`。测试启动器必须使用正确的 Server 输出布局、工作目录和真实 `ServerRes` 资源，不能以跳过业务初始化或移除处理器来替代生产启动。
- 当前配置由 `Process 1` 承载所有 Root，网络使用固定 loopback UDP 端口。测试运行前检查所需端口；发现冲突时明确失败，不终止占用端口的其他进程，也不改写开发配置。
- 当前 Server 业务链路没有实际 MongoDB 连接。MongoDB 连接属于后续工作，不能把现有序列化或迁移能力当作数据库集成。

## 测试分层

### 进程内业务集成测试

- 使用现有 `Bliss.GameplayIntegrationTest` 工程，在 Server 进程内构造和协调 Root，以内部状态断言跨组件或跨 Root 的业务结果。
- 测试夹具围绕 Root 管理测试生命周期和状态读取；外层测试协调器编排一个或多个 Root，并汇总断言所需的数据。
- `RootManager` 的调度决策已确认但尚未实施，详见 [ADR 0002](../adr/0002-root-thread-scheduling.md)。此层须验证主线程和独立线程模式，并覆盖 Root 线程归属和慢 Root 隔离行为。

### RootManager 调度设计

- 共享 Core 提供 `MainThread` 与 `DedicatedThread` 调度模式；Server 按 Root 类型开放配置，现有配置和 Unity 默认保持主线程。创建后不切换模式；线程池模式留待后续设计。
- 调度边界是顶层 Root，子 Root 继承父 Root 的 owner 线程。`World` 驱动主线程 Root；DedicatedThread Root 各自在 owner 线程完成 `EarlyUpdate`、`Update`、`LateUpdate`，不设置跨 Root 阶段屏障。
- `World` 发布全局时间快照并向各 DedicatedThread Root 发出更新脉冲。每个 Root 在一个周期的所有阶段使用该脉冲的帧时间及偏移快照，实时查询仍返回实时值；不同 Root 可同时处理不同脉冲。每个 Root 最多保留一个待执行脉冲；过载时合并为最新快照并记录错过数。需要严格固定步长模拟的 Root 不启用此策略，另行设计。
- 慢 Root 隔离首期保证 DedicatedThread Root 之间相互独立；如果 `World` 主线程或其调度的 Root 阻塞，新的全局脉冲会停止，独立 Root 完成已有工作后也会停滞。
- `RootManager` 是 `RootId → Root` 的权威注册表与生命周期协调者；调度器持有 Root 的执行句柄。Root 从初始化到释放均由 owner 线程操作；跨线程创建和移除的结果先投递回发起方所属线程，再完成其 ETTask。
- Root 区分初始化中、就绪和失败：初始化期间继续处理必要的更新、初始化通信及其响应、Timer 和生命周期控制，对普通业务请求显式返回未就绪错误。初始化依赖须明确、有界等待并能诊断涉及的 Root 和阶段；具体分类、错误码及依赖机制在实施时确定。
- 创建等待初始化成功；失败时阻止新业务，owner 线程释放已创建资源并注销路由，`Create` 明确失败。清理须有界并记录错误；Server 启动因此失败并以非零状态退出。
- 移除经 owner 停止并释放，外部调用可等待完成。停止与并发投递须有明确接收边界：请求要么接受并最终处理或显式失败，要么在投递时拒绝；单向消息投递失败须通知发送方或明确记录，不能静默丢弃。
- 调度器关闭时先停止并有界等待所有 Root 线程退出，再释放共享服务。join 超时须记录未退出的 Root，标记关闭失败并使 Server 非零退出；线程仍可能访问的共享依赖不能并发释放。这是调度器生命周期的一部分，完整 Server 优雅关闭另行实施。
- 保持按目标 Root ID 分区的并发消息队列和现有网络路由。跨 Root 业务修改投递到目标 Root；ETTask 只在所属 Root 的 owner 线程内使用和完成。启用前审查跨线程回调，并以 Root 边界断言和负向测试验证线程归属。
- Root 线程启动前完成共享服务注册；运行期间注册表只读，其他共享可变服务逐项审查线程安全。启动或 Root 初始化失败、调度器故障及逃逸出 Root 生命周期或更新边界的未处理异常均须通知进程协调者、有界清理并使 Server 非零退出，不自动降级。已按协议处理的业务错误仍按原业务语义返回。
- 日志继续写入共享日志文件并附带 Root ID/类型上下文。正确性测试验证线程归属和 DedicatedThread Root 之间的慢 Root 隔离；性能基准用于判断哪些 Root 类型值得显式配置为 DedicatedThread，不设硬阈值或自动切换。

### Server E2E

- 新增 `Bliss.UnitTest/Bliss.ServerE2ETest/`，使用 .NET 8、NUnit 和 `dotnet test`。
- 由 .NET 测试客户端通过生产协议定义、序列化和网络帧格式连接真实 Server。测试客户端不使用 Unity，也不以 fake Server 代替被测 Server。
- 真实 Server 使用当前工作区构建产物、完整业务初始化及真实 `ServerRes` 资源。测试工程的 NUnit 生命周期夹具负责准备/构建 Server、启动子进程并等待就绪，避免使用过期的 Server 二进制。
- 首批以当前 `Process 1` 配置为边界。测试夹具按 Server 实例封装，便于未来扩展多实例拓扑；首批每个测试组启动一个 Server 实例，组内串行运行。
- `Server Init Success` 仅在当前进程配置的所有 Root 就绪且启动无致命错误时输出，作为初始化屏障而非完整业务健康证明。启动器从本次子进程实时输出识别信号并确认其仍存活；启动失败、提前退出、未就绪、测试超时或缺少有效报告均返回非零状态。运行结束只清理本次启动的子进程；优雅关闭协议后续实现。

## 首批业务流程与断言

1. **登录并进入有效地图**：使用合成账号，通过真实网络流程登录并请求进入配置中的有效地图。断言收到成功的 `G2C_EnterMap` 响应，以及对应的地图切换和自身单位推送。成功响应是 Map 迁移 RPC 完成后的屏障；推送本身不单独作为实体已经激活的证明。
2. **拒绝无效 MapId**：登录后请求一个不存在的 MapId，断言响应为 `ERR_NOT_FOUND_MAP`，且测试不会把该请求判定为成功进图。

当前登录流程不校验账号密码，测试使用每次运行生成的合成账号，不使用真实用户凭据。登录认证、账号注册或持久化流程改变后，需重新设计账号准备、清理及成功/拒绝场景。

## 运行、结果与诊断

- 端到端测试保持独立、显式运行，不隐式加入快速单元或进程内测试组。Sprint 4 的 Windows/Ubuntu Server 平台验证由 GitHub Actions workflow 执行（保留 `workflow_dispatch` 与对应平台票 feature branch 的临时 push 触发；不接 pull_request、main/集成分支 push，不作为合并门禁）；其余入口不新增 CI。
- macOS、Windows 和 Ubuntu 是目标验证平台，须逐个平台验证 Server 启动、Native 依赖、完整资源加载和网络行为；未实际运行的平台不得标记为已支持。#32/#34 在 Sprint 2 先完成 macOS 功能路径，Windows 与 Ubuntu Server 证据分别由 #98、#99 在 Sprint 4 的 GitHub Actions runner 上执行并记录；Unity 跨平台验证已移出 #27（#182）。
- NUnit XML、测试运行器日志和 Server 日志统一写入 `Bliss.ServerE2ETest/TestResults/`。目录加入 Git 忽略规则；使用固定文件名，每次运行清除或覆盖旧结果。启动器持续读取本次 Server 子进程的 stdout/stderr 并写入 Server 日志，验证就绪信号和重要错误可被捕获；不修改 NLog 开发配置或清理共享日志。
- 测试失败、Server 启动/就绪失败、超时或报告缺失时返回非零，并保留本次运行的诊断日志。端口冲突须报告被占用的端口，不关闭其他进程。

## 验收标准

- `Bliss.GameplayIntegrationTest` 可继续运行现有进程内场景；Root 调度器落地后，该层分别验证主线程和独立线程调度。
- DedicatedThread Root 的创建、更新、消息处理、Timer 回调和释放均在 owner 线程；越界操作有明确诊断，且配置/线程启动/Root 初始化失败不会静默回退。
- 初始化中允许必要通信并拒绝普通业务；初始化依赖超时和中途失败时有明确诊断，失败路径清理资源、注销路由并使 Server 非零退出。主线程和独立线程模式都验证致命故障处理，已处理业务错误不导致退出。
- 跨线程创建和停止结果在发起方所属线程完成；并发停止与投递不静默丢弃请求，停止超时不会并发释放仍在使用的共享依赖。
- 时钟脉冲过载时不会无界积压；合并次数可观测，同一周期帧时间固定而实时查询保持实时。测试验证慢 DedicatedThread Root 不阻塞其他独立 Root，并验证 World 主线程阻塞会暂停新脉冲。性能基准记录吞吐和延迟数据，但启用模式由显式配置决定。
- 对端到端工程运行 `dotnet test` 能构建并启动当前工作区的真实 Server，以生产协议完成登录和进入有效地图；成功、无效 MapId 拒绝两条路径均有可观察断言。
- 测试加载真实 `ServerRes` 并执行完整业务初始化；有效地图路径同时验证进入地图响应和相关推送，不能仅以进程启动或端口可连接作为通过。
- macOS、Windows 和 Ubuntu 的实际验证结果逐平台记录；Native 依赖、配置、资源或端口等环境问题须明确失败，不能伪装成业务测试成功。
- XML 与两类日志生成在专属忽略目录；本次子进程的就绪信号和重要错误可从采集日志识别，旧结果不会冒充本次输出。测试失败、启动未就绪、超时和报告缺失均导致非零退出，且只清理本次启动的 Server 子进程。

## 后续阶段

- **Root 调度器**：实现并验证上述已确认设计；现有 Server 配置默认保持主线程，逐个 Root 类型审查和测量后再显式启用独立线程。线程池调度模型另行设计。
- **MongoDB**：待 Server 建立实际 MongoDB 连接后，按业务需要增加连接真实隔离数据库的端到端场景。
- **多进程拓扑**：首批只启动当前单个 Server 实例；待业务部署到多个 Server 实例后，再扩展测试编排和实例间业务流程。
- **优雅关闭**：RootScheduler 的停止与 join 随调度器实现；Server 受控关服协议、网络入口停止、会话和业务状态排空仍待后续实现。测试夹具仅清理本次启动的子进程。
- **CI 配置**：除 Sprint 4 的 Server 平台验证 workflow（`workflow_dispatch` 与对应平台票 feature branch push）外，#32、#34、#98、#99 均保持显式手动运行；该 workflow 不接 pull_request、main/集成分支 push，不作为合并门禁。若后续确需 PR 自动化，另行规划并确认 CI 的资源、Native 依赖和凭据边界。

## S2 共享可变服务与跨 Root 路径归属分类（#168，2026-12-26，base 9616fee）

- 范围：DedicatedThread Root 可达的共享可变服务与跨 Root 消息/网络路径；**ETTask owner 契约依 ADR 0002，不在本票重审**。方法为源码搜索 + 调用者阅读的**采样审查**，不穷尽全部字段、handler 子类、反射路径或第三方缓存。分类：**a** 启动前初始化后只读/owner 前置，**b** 已有并发机制，**c** 真实 gap（本轮修复或标注写域外），**d** 未证明/边界/延后。
- 统计：a 10、b 7、c 4、d 5。所有结论以 base `9616fee7f1ef7539ed4eabc0262ba0f121f53110` 的代码为准；测试证据见 #168 issue。

| # | 服务或路径 | 分类 | 证据 / 本轮结论 |
|---:|---|---|---|
| 1 | `IdGenerator.Instance` 首次访问 | c（已修） | 原 `Base/Id/IdGenerator.cs:103-113` check-then-assign 可发布两个实例，各自计数重复 ID；现 `IdGenerator.cs:112-139` 用 `Volatile` + lock 发布单一实例，首个并发访问测试覆盖。 |
| 2 | `IdGenerator.Process` 配置 | c（已修） | 原 `IdGenerator.cs:115` public mutable field、Server 无写入、无冻结；现 `IdGenerator.cs:142-178` 只读 `Process` + 一次性 `ConfigureProcess`（二次/使用后拒绝），`Server/App/Program.cs:33` 在 options 解析后、Root/worker 前以 `Options.Process` 配置；`GenerateId` 的 `Time` 30-bit mask（`IdGenerator.cs:201-214`）避免高位溢出污染 Process。 |
| 3 | `IdGenerator` 的 `value`/`instanceIdValue` 计数 | b | `GenerateId` 的 `lock(this)` 与 `GenerateInstanceId` 的 `Interlocked.Add`（`IdGenerator.cs:201-229`）保持串行/原子；并发唯一测试覆盖。 |
| 4 | ID 容量与重启边界 | d | `IdGenerator.cs:181-183,185,187,197-230`：Value 20-bit 同秒 wrap、Time 秒级截断，重启可碰撞；测试只在容量内验证，不承诺跨 wrap/restart 唯一。 |
| 5 | Root cycle 内的 ID frame time | b | #167 `TimeInfo.cs:71-112` ThreadStatic snapshot 在 `DedicatedThreadScheduler.cs:371-381` 覆盖 cycle；`RootPulseTimeTests.DedicatedCycleKeepsSnapshot...` 在真实 Dedicated cycle 生成并解码 `Time` 验证（`RootPulseTimeTests.cs:248,288`）。 |
| 6 | Root cycle 外的 ID frame time（初始化/owner mailbox） | c（已修） | 原 `TimeInfo.cs:45-66` plain global 与 Main 写并发；现 `TimeInfo.cs:45-70,127-134,164-169` 对 scope 外 frame/real/offset 逐字段 `Volatile` 读写（**不宣称跨字段组合快照**）；`IdGeneratorOutsideCycleUsesPublishedFrameTime` 覆盖新发布值。 |
| 7 | `TimeInfo.Instance` lazy init | a | `TimeInfo.cs:12-21` 的 lazy getter；`Server/App/Program.cs:34` 在 RootManager 前 `Init()`，Unity 启动同样先初始化；依赖启动顺序，非强制。 |
| 8 | `TimeInfo.TimeZone` / `ServerMinusClientTime` | d | `TimeInfo.cs:27-70` 仍是公共可变配置；production Ping 写者 `PingComponentSystems.cs:81-84` 不在 Dedicated handler（`IsUpdateServerTime` 默认 false）。若未来新增运行时写者需重审；本票仅使 scope 外读路径逐字段原子。 |
| 9 | `Log` 静态配置与 sink | a | `Base/Log/Log.cs:13-25` Logger/LogLevel 启动时写；`Server/App/NLogger.cs:8-48` NLogger/NLog sink 具备并发写入；UnityLogger 随客户端路径另论。 |
| 10 | `World.Instance` / `Singleton<T>` registry | a | `Core/World/World.cs:12-22,61-65`；`Core/Singleton/Singleton.cs:21-38`；`Server/App/Program.cs:25-38` 与 `Model/Shard/Entry.cs:22-36` 在 Main 启动时 AddSingleton/注册；worker 只读，依赖启动顺序无强制防线。 |
| 11 | `ObjectPool.Instance` lazy init | a | `Base/ObjectPool/ObjectPool.cs:11-20` 未同步 lazy；`Core/Types/TypeManager.cs:72`（`ListComponent.cs:16-18`）在 Root 创建前预热。与 row 1 同类形状，若启动顺序改变会重现；`Base/ObjectPool` 不在本票写域，未重构。 |
| 12 | `ObjectPool` 内部池 | b | `ObjectPool.cs:23,88-147`：ConcurrentDictionary/ConcurrentQueue/Interlocked；`Dispose`/`Clear` 非并发安全，必须等全部 owners 退出（见 row 26）。 |
| 13 | `EventSystem` 静态 event/invoker 注册表 | a | `Core/EventSystem/EventSystemManager.cs:12-17,19-63,66-74` 由 Init 在 Root 前填充，之后只读查询。 |
| 14 | 共享 `IEvent` / `IInvokeHandler` / `IMessageHandler` / `ISystem` 实例 | d | `EventSystemManager.cs:23,44`、`Core/Message/MessageDispatcher.cs:25-52,72`、`Model/Shard/Networking/MessageDispatcher/SessionMessageDispatcher.cs:16-40` 按 type 只建一个实例跨 Roots；依赖 handler stateless 约定，未证明全部 subclass，采样不穷尽。 |
| 15 | `TypeManager` 类型/分类 map | a | `Core/Types/TypeManager.cs:13-37` Init 前填充后只查；`GetTypes`/`GetAllTypes`（`:44-61`）仍返回可变内部集合，测试启动前改过；API 未强制冻结。 |
| 16 | `EntitySystemManager` 系统 map | a | `Core/Entity/EntitySystems/EntitySystemManager.cs:14-27,121-160` Init 在 Root 前建表；运行时查询，返回的 `SortedList` 可变只是约定约束。 |
| 17 | `MessageOpcodeManager` opcode/response map | a | `Core/Message/MessageOpcodeManager.cs:17-61` Init 在 Root 前填充；公开 Add（`:63-85`）未在启动后调用，序列化只读（`MessageSerializer.cs:78-111,150-168`）。 |
| 18 | `MessageDispatcher` / `SessionMessageDispatcher` map | a | `MessageDispatcher.cs:13-21,56-72`、`SessionMessageDispatcher.cs:11-16,58-76` Init 后无 post-startup 写者，dispatch 只遍历。 |
| 19 | `ConfigManager` / generated tables | a | `Model/Client/Config/ConfigManager.cs:10-20` Init 在 auto-singleton 首次加载时填充，表只读；无 post-init writer。 |
| 20 | `RandomGenerator` | b | `Base/Helpers/RandomGenerator.cs:7-18` `[ThreadStatic] Random`，各 Root 独立；不是共享 mutable，随机质量不属本票。 |
| 21 | `ProcessMessageManager` 队列/注册表 | b | `Core/Message/ProcessMessageManager.cs:64-69,159-201,373-393,423` ConcurrentDictionary/ConcurrentQueue + lock；准入 `_enqueueAdmissionLock`、root snapshot volatile（`Core/World/Root.cs:83-92`）；#52/#53 已测。 |
| 22 | 跨 owner 的 `MessageObject` 引用转移 | d | `Core/Message/ProcessInnerMessageProxySystems.cs:143-149,278-303` 入队传递引用；入队后发送方不得再改/回收，无 ownership-transfer 测试/强制。未证明 use-after-recycle；采样非穷尽。 |
| 23 | `MessageSerializer` / MemoryPack wrapper | b | `Base/Serialize/Serializer.cs:7-16` helper 无状态、`Model/Shard/Entry.cs:22` 注册在 Root 前；MemoryPack 内部 cache 未独立审计（d）。 |
| 24 | `NetworkProfiler` process-global 实例 | c（写域外，未修） | `Base/Network/NetworkProfiler/NetworkProfiler.cs:12-24` 全局实例被覆盖；`Model/Shard/Networking/NetworkComponentSystems.cs:19,47,70` 总是 Create/Dispose，`NetDriver.cs:267`/`NetConnection.cs:168` 也采样；`EnableNetworkProfiler` 默认 false 且无开启它的写入者/读取队列。若启用，多 Root 生命周期覆盖/清空共享实例；写域外，记 triage。 |
| 25 | 跨 Root 远程/网络消息路径 | b | `Server/Logic/Server/Message/MessageSenderSystems.cs:32-43,74-87` 远程经 Main internal envelope/queue，本地走 row 21；每个 Root 自己的 NetworkComponent，`Model/Shard/Networking/NetworkComponent.cs:17-18`、`NetworkComponentSystems.cs:324-365` 网络线程只入并发队列；未见跨 Root 共享 connection/driver。 |
| 26 | `World.Dispose` / `ObjectPool.Dispose` | d | `Core/World/World.cs:24-36`、`Base/ObjectPool/ObjectPool.cs:27-30` 无 owner/lifecycle 检查；Server 无此调用。未来清理须作为 shared dependency release，等所有 owners 退出；`Core/World/RootManager.cs:267-298,510-539` 是当前共用释放边界，不声称此路径已验证。 |

**实施回填**：row 1/2/6 的 c 项修复与测试随 #168 交付；row 24 为 c 但写域外未修（triage）；row 3/5 为 b 回归；d 项未在本票声称解决。分类是采样结论，不是所有字段/反射/第三方状态的穷尽证明。

## S3 Dedicated Root 真实 Server、Unity 与基准验收（#169，2026-12-26，base 0e4bf2f）

### 实现

- `SpintTest/root-scheduling/Sprint-3/run.py` 是 macOS 统一入口（`--editor <Editor 可执行文件或 .app>`，`--configuration` 默认 Debug）：校验 Process 9999 的 5 个测试 Root 全为 DedicatedThread、Process 1 默认行仍为 MainThread（不写配置），运行当前工作区构建的 Server，顺序执行真实 E2E、SIGTERM stop、owned-port fatal、Unity Editor 编译、完整 EditMode 与正式 benchmark；每个 server stage 及结束前重新核对配置哈希。`--output` 只接受 `LocalArtifacts/root-scheduling-sprint3/` 内的新目录；`--benchmark-na-reason` 仅用于完整尝试后确认不可用的 benchmark，记录 N/A；缺/坏/缺模式/上下文不符的 manifest 仍是无效报告并非零。每次 run 写 `evidence.json`、`environment.json`、`summary.json`、`summary.md`（命令、环境/CPU、配置哈希、stage 结果、证据路径、限制）；失败也写 failed_stage/failure。
- `Bliss.ServerE2ETest/ServerE2ETests.cs`：Process/Zone/Map 在 OneTimeSetUp 从环境读取（默认仍 1/1/5），真实 Process 9999 走同一 Login→Gate→Map 断言；新增 `RealmLoginTimerClosesRealmSessionAfterReady`（保留 Realm session，收到成功 `R2C_Login` 后等待 1s Timer 关闭并断言固定 500–3000ms 窗口，同时记录实测 elapsed 事件）。`Bliss.ServerE2ETest/run.py` 增加 `--process-id/--zone/--valid-map-id/--output-directory`、第 5 条 expected test 及允许根目录约束，并为后台网络线程安装测试日志器。
- `BlissBenchMark/Benchmarks/RootSchedulingModeBenchmark.cs`：RootCount=1/10/100 × SchedulingMode=MainThread/DedicatedThread，均经 `RootManager.Create(..., useInitializationGate:true)`、一个 child、两个 active GameplayWorld；`CompleteFrame` 执行 World 三阶段并等待全部 participant 完成本帧。`RootSchedulingInit.CustomInitialization` 仅在 owner 上准备 child/world。manifest 校验要求 commit、worktree diff hash、worktreeClean、dotnet/arch/CPU/processorCount 与本次运行一致；同 manifest 两模式比较，仅描述性均值，无阈值、无自动切换。
- `Unity/Tests/run_editmode_tests.py` 增加 `--results-dir`（默认仍 `Unity/TestResults/EditMode`），本次 run 用 run-private 目录并校验新鲜 mtime；`docs/agents/workflows/Bliss.ServerValidationWorkflow.md` / `Bliss.TestAndBenchmarkConventions.md` 登记入口与目录。

### 交付证据口径

最终命令为 `python3 SpintTest/root-scheduling/Sprint-3/run.py --editor "/Applications/Unity/Unity-6000.3.6f1/Unity.app/Contents/MacOS/Unity"`；最终运行生成的 run id、OS/CPU/.NET/Unity、commit/工作树指纹、E2E/Timer、stop、fatal、编译、EditMode 和两模式 benchmark 实测值、精确证据路径，按实际结果记录在 #169 的最终 completion-gate 评论（`LocalArtifacts/root-scheduling-sprint3/<run>/summary.json` 与 `BlissBenchMark/artifacts/<run-id>/manifest.json` 为原始证据）。本文件不写可能过期的手工数值。已知边界：fatal 只覆盖 **Dedicated Root 初始化阶段**（运行期 NRE cleanup 也如实记录）；stop 5000ms 是 SIGTERM→进程退出的墙钟上界，不是内部 join 直接计时；benchmark means 不构成性能提升/回归结论。

**复验**：`SpintTest/root-scheduling/Sprint-3/test_run.py`（runner 自测）、`Bliss.UnitTest/Bliss.ServerE2ETest/test_run.py`、`Unity/Tests/test_editmode_runner.py`；`check-local.sh`（29/144/266/53）与最终快照 project checks；旧 Process 1 入口也保留默认行为。

## S3 双调度业务验证与性能基线（#33，2026-12-26，base c4eef58）

- `Bliss.UnitTest/Bliss.GameplayIntegrationTest/DualSchedulingBusinessTests.cs`：`CrossRootGateLoginTokenCompletesOnOwner` 以 `[TestCase(MainThread)] [TestCase(DedicatedThread)]`，用真实 `RootManager.Create(..., useInitializationGate:true)` 创建 sender（仅 `None` 初始化，测试装配最小消息组件）和 Gate target（真实 `RootInit_Server_Gate_Invoke`）。在内存 `TbServerScene` 临时登记该 Gate 测试 ID 与 fresh loopback UDP port，finally 移除，不改配置文件或生产实现。sender 的 owner context 调用 `MessageSender.Call(R2G_LoginTokenRequest)`，走生产 `MessageHandler_R2G_LoginTokenRequest`，断言成功 token 响应、RpcId、`GateSessionKeyComponent.SessionTokens[token]==account` 且恰好 1 条；由测试专用 Gate `PingMessage` handler 证明目标 handler 在 target `OwnerThreadId` 上执行（Dedicated 时非测试线程）。sender 的发送与 target 的状态读取都在各自 owner context，测试线程只泵 World 帧与有界等待。无 None-scene 消息分发假设，无生产接口改动。
- 基准：`BlissBenchMark/Benchmarks/RootSchedulingBenchmark.cs` 的旧异步 `RootManager.Create(...).GetAwaiter().GetResult()` 改为复用 `RootSchedulingModeBenchmark.waitForCreation` 的有界 World 帧等待（同文件的 `RootInitializationGateBenchmark` 也修同一路径）；`RootSchedulingModeBenchmark`（#169）的同 workload MainThread/DedicatedThread 比较不改。验收命令为 `dotnet run --configuration Release --project BlissBenchMark -- explore --filter '*RootScheduling*' -p:UnityMathematicsPackagePath="$PWD/Unity/Library/PackageCache/com.unity.mathematics@19a9377c4ffa"`；修复后 9 个 case exit0（旧 3 + 双模式 6）。正式 manifest、环境、commit、均值与派生 throughput 记在 #33 最终评论；不设阈值、不自动切换，Dedicated 均值包含等待帧完成。
- 已知边界：不覆盖 Windows/Ubuntu、真实数据库、多进程拓扑、线程池、CI；本票未重审或更改 lifecycle/owner 设计（#31/#167–#169）。最终完整 GameplayIntegration 268/268（266 + 2 参数化）与 check-local 结果见 #33 完成评论。

## Sprint 4 Windows Server 平台验证入口（#48）

Windows Server-only 验收由 `.github/workflows/sprint-4-server-platform.yml` 的 GitHub-hosted Windows Server x64 job 驱动，入口为 `python SpintTest/server-platform/Sprint-4/run.py --platform windows --configuration Debug`（详见 `docs/agents/workflows/Bliss.ServerValidationWorkflow.md`）。只在 `workflow_dispatch` 与 feature branch `test/48-windows-dedicated-root` 的临时 push 触发；不接 pull_request，也不接 main/集成分支 push。Unity 跨平台验证不在 #27。

## Sprint 4 Windows Server E2E 平台验证入口（#98）

#98 在同一 workflow 的独立 `windows-server-e2e` job 中运行 `python SpintTest/server-platform/Sprint-4/server_e2e.py --configuration Debug`（详见 `docs/agents/workflows/Bliss.ServerValidationWorkflow.md`）。它不传 process/zone/valid-map，运行 #32 的默认 Process 1 / zone 1 / valid map 5 契约，校验 NUnit 5/5、`environment.json`、生命周期与就绪日志，并将 evidence 与两套自测日志上传为 `sprint4-windows-e2e-<run_id>-<run_attempt>`。触发为 `workflow_dispatch` 或 feature branch `test/98-windows-server-e2e` 的临时 push；#48 的 job 只保留为 #48 feature branch push 的入口，不会被 #98 的手动入口或 push 触发。`workflow_dispatch` 因 workflow 不在默认分支仅做静态核对，不作为已实跑证据。

## Sprint 4 Ubuntu Server Dedicated Root 验证入口（#181）

#181 在同一 workflow 的独立 `ubuntu-server` job（`ubuntu-latest`）中运行 `python SpintTest/server-platform/Sprint-4/run.py --platform ubuntu --configuration Debug`（详见 `docs/agents/workflows/Bliss.ServerValidationWorkflow.md`）。它复用 #48 的 Dedicated Root 平台验收契约：Luban 配置再生成、构建、analyzer/unit/GameplayIntegration 定向测试、Process 9999 真实 Server E2E、`SIGTERM` 有界 stop、Linux `SocketException (98)` fatal 与 MainThread/Dedicated benchmark；summary 记录 `platform: ubuntu`、`source_issue: 48`、`acceptance_issue: 181`。触发为 feature branch `test/181-ubuntu-dedicated-root` 的临时 push（`workflow_dispatch platform=ubuntu` 归 #99）；artifact 为 `sprint4-ubuntu-<run_id>-<run_attempt>`。`workflow_dispatch` 因 workflow 不在默认分支仅静态核对，不作为已实跑证据。

## Sprint 4 Ubuntu Server E2E 平台验证入口（#99）

#99 在同一 workflow 的独立 `ubuntu-server-e2e` job（`ubuntu-latest`）中运行 `python SpintTest/server-platform/Sprint-4/server_e2e.py --platform ubuntu --configuration Debug`（详见 `docs/agents/workflows/Bliss.ServerValidationWorkflow.md`）。它不传 process/zone/valid-map，运行 #32 的默认 Process 1 / zone 1 / valid map 5 契约，校验 NUnit 5/5、`environment.json`、runner 平台归属、生命周期与就绪日志，并记录 lsof/OS/glibc/.NET 等环境；summary 记录 `platform: ubuntu`、`issue: 98` 兼容 schema、`source_issue: 98`、`acceptance_issue: 99`。触发为 `workflow_dispatch`（platform=ubuntu）或 feature branch `test/99-ubuntu-server-e2e` 的临时 push；artifact 为 `sprint4-ubuntu-e2e-<run_id>-<run_attempt>`。`workflow_dispatch` 因 workflow 不在默认分支仅静态核对，不作为已实跑证据。
