# Root 创建失败、取消与关停处理方案比较

## 文档状态与范围

本文整理 #50 Root owner 调度讨论中的三种创建协调设计，供查看和收敛方案使用。它们是待讨论的候选方案，不是已批准的实现规格；文末的推荐也不自动授权代码修改。

讨论边界以 [Root owner 调度交接](../docs/agents/sessions/handoffs/Bliss.RootOwnerSchedulingHandoff.md)、[Root 调度 ADR](../docs/adr/0001-root-thread-scheduling.md) 和 GitHub Issues #50–#53 为准：

- **#50**：Root owner、Dedicated worker、Ready gate，以及启动、注册和初始化失败时有明确结果并清理已取得的资源。
- **#51**：跨 owner 请求的完整 claim/cancel/late-result 协议。
- **#52**：完整 fatal 分类、首个错误、清理错误聚合和 Server 非零退出。
- **#53**：消息 admission 与 shutdown 的原子关闭、排空、依赖顺序清理和共享五秒 join deadline。

不得把后续 Issue 的协议写成 #50 已完成。DedicatedThread 创建必须启用初始化 gate；MainThread 的既有无 gate 兼容路径保留。

## 所有候选方案共同遵守的约束

### 所有权与结果交付

1. `RootManager` 是 Root identity、注册和生命周期的唯一权威；scheduler 只负责 owner 上的执行。
2. `ETTask<int>` 在发起方 owner 创建、等待和完成。跨 owner 只传 request ID、请求数据及不可变结果数据，不传发起方 `ETTask`。
3. Root、Init 及其 `ETTask` 在目标 owner 上创建、等待和完成。owner context 在 Root 构造前已可用于投递，Root 树内使用顶层 Root 的 owner/context。
4. 初始化成功后，目标 owner 先发布 `Ready`，再产生创建成功结果。Ready 前维持现有 admission gate 和内部单向消息 allowlist。
5. `TaskCompletionSource` 只作为线程安全结果桥。其 continuation 执行线程不是 owner 保证；observer 只投递 request ID 和结果，不捕获或完成发起方 `ETTask`。
6. 初始化异步工作必须被明确观察。不要用无观察的 `async void` 启动初始化，也不能假设 `ETTask` 会捕获 `SynchronizationContext`。

### 失败、取消与关停不是同一种终止

| 情况 | 谁发起、何时发生 | 本轮设计应说明什么 | 所属范围 |
|---|---|---|---|
| 创建失败 | worker 启动、Root 注册、Init 或 Ready 发布失败 | 明确失败结果；在资源所属 owner 清理 Root/worker/registration；不静默遗留请求 | #50 |
| 创建请求取消 | 发起方在 target claim 前或之后取消等待 | claim 与 cancel 的唯一裁决、已启动工作清理及迟到结果丢弃 | #51 |
| Init 协作取消 | RootManager 对已运行的 Init 请求取消，例如 fatal cleanup | cancellation callback 与 Init continuation 均在 target owner 执行；完整 fatal 语义另议 | #52 |
| Server 关停 | manager 停止新请求并协调在途 Root/worker | admission close、已开始/未开始工作的归宿、排空及共享 deadline | #53 |

当前 `RootManager.Create` 没有发起方 cancellation token；不能把 Init 使用的 `RootInitializationOperation.CancellationToken` 当成请求取消接口。关停时 caller owner 已关闭而结果仍到达的处理属于 #51/#53，不可通过跨线程完成 ETTask 来“兜底”。

## 方案 A：RootManager 前置的最小请求协调器

### Module 与 interface

新增一个由 RootManager 持有的创建协调 module，接口集中处理提交、owner 安全点收结果和拒绝新工作：

```csharp
interface IRootCreationCoordinator
{
    ETTask<int> Submit(CreateRootRequest request);
    void PumpResults();
    void Close(Exception reason);
}
```

发起方在 `Submit` 中创建本地 ETTask 和 pending 项；RootManager 协调 request ID、ID reservation 和 scheduler。target owner 初始化完成后，由 TCS observer 向发起方 mailbox 投递结果；`PumpResults` 在发起方 owner 安全点移除 pending 并完成 ETTask。

### 成功时序

```text
caller owner: 创建 ETTask、登记 pending
    -> RootManager: 预留 Root ID、创建 worker
    -> target owner context: 创建并注册 Root、BeginInitialization
    -> target owner: await Init、CompleteInitialization (Ready)
    -> TCS: 发布结果
    -> observer: 向 caller mailbox 投递 (request ID, result data)
    -> caller owner safe point: 移除 pending、完成本地 ETTask
```

### 失败、取消和关停

- **启动失败**：协调器移除未启动 worker 和 Root ID reservation，向 caller 投递明确失败。
- **注册/Init 失败**：target owner 负责 fail-closed 和 Root cleanup；RootManager 更新 registration/worker 表；失败结果回 caller owner。
- **cleanup 再失败**：保留原始创建失败，并显式报告 cleanup 失败；不能吞错或让 pending 永远悬挂。完整 primary/secondary fatal 策略属于 #52。
- **取消**：`Close` 不是 claim/cancel 协议。若由 #51 实现，必须另有 atomic claim 与 owner-local caller pending 语义；不能用“移除 pending”假装 target 未开始。
- **关停**：`Close` 会很快演变为 #53 admission close seam；不宜在 #50 先定义完整 drain/join 行为。

### 用法和测试面

```csharp
ETTask<int> create = coordinator.Submit(request);
// 在发起方 owner 的既有安全点：
coordinator.PumpResults();
```

测试通过协调器接口验证成功顺序、worker start 失败、重复 ID、Init 失败后无遗留 pending/worker，以及 caller owner 线程完成 ETTask。取消前后 claim、closed mailbox 的 late result、stop 与 admission 并发应列为后续 Issue 测试。

### Trade-offs

- **Depth / locality**：较高；创建、结果、清理集中于一个 module。
- **Seam**：清晰，但当前只有一个 production implementation；若测试也只是替换一个不存在的 adapter，就可能是无实际收益的接口层。
- **代价**：需要证明主线程和每个 Dedicated owner 都有正确的 mailbox pump；`Close` 过早耦合 #53。
- **适合**：当协调逻辑已在多种调用场景重复，且确实需要多个 adapter 时。

## 方案 B：显式 RootOperation 生命周期状态机

### Module 与 interface

每次创建用一个共享的、仅含普通数据的 `RootOperation` 表示；caller 的 ETTask 仍留在 owner-local pending 中。RootManager 持有操作注册表并作生命周期裁定，scheduler/worker 只执行指定 owner 工作。

```csharp
interface IRootLifecycleCoordinator
{
    ETTask<int> Create(CreateRootRequest request);
    void PumpCallerMailbox();
    void BeginStop(StopReason reason);
}

interface IRootOperation
{
    RequestId Id { get; }
    RootOperationState State { get; }
    bool TryCancel(CancelReason reason);
}
```

可考虑的完整状态包括：

```text
Created -> Reserved -> WorkerStarting -> WorkerReady
        -> AwaitingClaim -> Claimed -> Constructing -> Initializing
        -> Ready -> Succeeded

失败终态：StartFailed / RegistrationFailed / InitializationFailed /
          DispatchFailed / CleanupFailed

取消终态：CancelledBeforeClaim / CancelledAfterClaim / LateResultDiscarded

关停态：StopRequested -> Draining -> Joined | JoinTimedOut
```

状态转移必须有唯一仲裁者和原子性约束；终态只可到达一次。`Root.InitializationState` 继续表达 Root admission 生命周期；`RootOperationState` 不能成为第二份可独立写入的 Root 状态事实。

### 失败责任与资源归属

| 失败阶段 | 负责执行/回收的一方 | 预期终态 |
|---|---|---|
| ID reservation 冲突 | RootManager | `RegistrationFailed`，不启动 worker |
| worker 创建或 `Thread.Start` 失败 | scheduler + RootManager | `StartFailed`，撤销 scheduler entry/reservation |
| owner context 投递失败 | scheduler/RootManager | `DispatchFailed`；若线程已启动，必须停止并回收 |
| Root 构造或注册失败 | target owner + RootManager | `RegistrationFailed`，无半注册 Root |
| Init 或 Ready 发布失败 | target owner | `InitializationFailed`，Root 保持 closed 并 owner-affine cleanup |
| cleanup 失败 | RootManager fatal 路径 | 保留 primary 与 cleanup 失败；完整规则留 #52 |
| join deadline 超时 | RootManager shutdown 路径 | `JoinTimedOut` 并保留 live worker 仍需使用的资源；属于 #53 |

### 取消和关停裁决

- #51 的 claim/cancel 必须由一个原子状态转移裁决：`AwaitingClaim -> CancelledBeforeClaim` 表示绝不启动；若先到 `Claimed`，取消只能请求 target owner 清理已开始工作。
- caller mailbox 收到迟到结果时不得触碰 caller ETTask；owner-local pending 已被移除时记录/丢弃结果。
- #53 的 stop/admission 必须有单一 close point；之后拒绝新 operation，未开始工作显式失败，已开始工作按 owner cleanup，所有 worker 使用同一个绝对 deadline。
- #52 决定 fatal 分类、首因与次生错误；operation 不能自行决定进程退出政策。

### 用法和测试面

```csharp
ETTask<int> create = rootManager.Create(request); // 调用表面仍可简单
// 内部 RootOperation 在 RootManager registry 中被推进。
```

除 integration tests 外，还需要验证非法迁移、重复结果、所有终态唯一、CAS 竞争、owner 关闭、迟到 envelope、stop 与 submit 并发和 deadline 共享。若测试必须直接设置内部状态才能驱动，说明 seam 或状态机可能太浅/太暴露。

### Trade-offs

- **Depth / locality**：理论上最高；未来取消、fatal 和关停规则可集中。
- **风险**：Root、worker、operation 三套状态容易漂移；复杂枚举容易让 #50 误承担 #51–#53。
- **代价**：状态迁移和并发矩阵带来更多测试及审查负担；当前没有可见的 retry/pause 等第二适配器需求。
- **适合**：团队已决定一次性共同交付 #50–#53，且能把 RootManager 维持为唯一状态权威时；不适合只修正 #50 创建结果桥接时全量实现。

## 方案 C：现有 Create 调用接口后的 owner-local 创建票据

### Module 与 interface

业务调用仍使用现有 `RootManager.Create(...) -> ETTask<int>`；不新增公开 coordinator 接口。内部每个调用创建一个 `CreateTicket`，但 ticket 不持有或跨线程传递发起方 ETTask：

```text
CallerOwnerMailbox:
  pending[RequestId] -> caller-local ETTask<int>

RootManager:
  CreateRequest(RequestId, immutable request data, completion bridge)

Target RootExecution:
  owner context + worker + Root registration + owner-local Init
```

只有 owner-local pending 表可触及 ETTask。RootManager 的队列/message 使用类型化请求数据，而不是捕获 ETTask 的 `Action` 闭包。TCS observer 仅持有 request ID、结果数据和 mailbox 引用。

### 成功时序

1. caller owner 创建 ETTask，登记 request ID 到自身 pending；不等待 worker 或 Init。
2. RootManager 在其权威路径预留 ID 并准备 Dedicated worker/执行 context。
3. manager 将初始化工作投递到目标 context；target owner 创建/注册 Root、绑定 owner/context、启用 gate。
4. target owner 执行并观察 Init；成功时先发布 Ready，再完成 TCS outcome。
5. observer 投递 `(requestId, outcome)`；caller owner 的既有安全点处理 mailbox，先移除 pending，再在本地完成 ETTask。

worker ready 握手是独立于 Root 初始化的执行能力。当前 `DedicatedRootWorker.Start` 等待 `_ownerReady`；是否将这一短等待改为异步 ready outcome，应作为明确设计决定，不得把它误当成等待初始化。无论哪种，caller 都不等待 Init。

### 失败、取消和关停

- **创建失败**：ticket 在每一步记录所需的 request ID 和不可变结果；worker start 失败撤销未启动 scheduler entry/reservation；Root 构造/注册/Init 失败由 target owner 清理，再回传失败 outcome。
- **清理再失败**：结果至少能呈现 primary failure 和 cleanup failure；由当前 RootManager fatal 处理路径报告。#52 再统一 fatal 类型、secondary errors 和进程结果。
- **异步异常**：target owner 的 Init 执行必须可观察；catch 中 owner-affine cleanup 完成后将失败作为 outcome 返回。禁止通过未观察的 `async void` 或无人读取的 faulted task 传播。
- **取消**：#50 不增加 caller cancellation 接口。#51 在 ticket 之外定义 atomic claim/cancel，并处理 caller pending 已关闭后的 late result。
- **关停**：`IsStopping` 后 Create 显式拒绝；但 admission 与 shutdown 的竞态、已开始与未开始工作的统一裁决和 shared deadline 均未由此解决，留给 #53。

### 用法和测试面

```csharp
ETTask<int> create = RootManager.Instance.Create(
    id, zone, sceneType, name,
    ERootSchedulingMode.DedicatedThread,
    useInitializationGate: true);

int createdId = await create; // 创建结果在调用方 owner 完成
```

测试通过已有 Create 接口观察结果：

- 成功：Init/Ready 在目标 owner；Ready 先于 Create 成功；ETTask 在 caller owner 完成。
- 启动、注册、Init 失败：有明确异常，Root/worker/ID reservation/pending 按其 owner 清理。
- 重复 ID 不影响已有 Root。
- 多个 Dedicated Root 使用独立 owner；失败一个不能意外处置另一个。
- MainThread 默认与无 gate 兼容；DedicatedThread 无 gate 被拒绝。
- 取消前后 claim、owner 关闭后的迟到结果、stop 与创建并发，作为 #51/#53 独立验收。

### Trade-offs

- **Depth / locality**：中高；caller 和 target 的 owner 局部性清楚，创建协调隐藏在现有 Create 接口后。
- **Seam**：Create 与 envelope 是自然的行为 seam；以进程内集成测试通过 Create 验证。不为尚未存在的第二 adapter 创建公开接口。
- **复杂度**：需要 typed ticket、per-owner pending/mailbox、TCS observer 和清理路径；不暴露完整状态机给调用方。
- **风险**：必须明确每个 caller owner 的 mailbox 如何在不依赖 `SynchronizationContext` 的条件下被安全点 pump；结果 delivery 失败时不可跨线程补完成 ETTask。
- **适合**：当前 #50 主要目标，即修正跨 owner ETTask 传递并满足 Ready/failure 清理，同时保留现有调用方体验。

## 三方案对照

| 维度 | A：独立最小协调器 | B：完整生命周期状态机 | C：Create 后的 owner-local ticket |
|---|---|---|---|
| 外部调用变化 | 新增/接触 coordinator 接口 | 可不变，但操作接口较丰富 | 不变 |
| ETTask owner locality | 可满足，取决于 mailbox 实现 | 可满足，需分离 operation 与 caller pending | 直接作为核心不变量 |
| #50 失败清理 | 集中于 coordinator | 由 state transition 驱动 | 按 ticket 创建阶段局部清理 |
| #51 取消扩展 | `Close`/取消容易混淆 | 状态机原生表达 | 后续可向内部协议加 claim/cancel |
| #52 fatal 扩展 | coordinator 与 RootManager authority 易重叠 | 需明确 RootManager 唯一裁定 | ticket 只承载结果，fatal 仍归 RootManager |
| #53 关停扩展 | `Close` 容易过早承诺全协议 | 状态多但表达力最好 | 保持为后续独立模块/Issue |
| 主要风险 | 单 adapter 的抽象层和 pump 复杂度 | 重复状态事实、过度设计 | mailbox 生命周期与投递失败必须严谨 |

## 暂定建议与待收敛问题

**暂定建议：以方案 C 为主，吸收方案 B 的少量内部状态，不引入方案 A 的公开/可替换 coordinator 接口。** #50 的内部状态只表达创建本身，例如 `Reserved -> Starting -> Initializing -> Succeeded/Failed`；不在当前状态机中预置 claim/cancel、fatal、drain/join 等后续状态。成功路径保留现有 `RootManager.Create` 使用体验，失败清理与结果桥集中在 RootManager 的内部创建协调中。

此建议仍待用户确认。实施前至少要明确：

1. caller mailbox 如何由 MainThread owner 与 Dedicated owner 各自在安全点 pump，而不把 ETTask 存入共享 operation。
2. Dedicated worker 的 ready handshake 是否允许短暂同步等待；如果不允许，如何以受观察的结果报告线程启动失败。
3. Init 与 cleanup 都失败时，#50 返回/记录的最小结果结构，以及现有 `ReportFatal` 接入点；不要提前声称完成 #52 的统一错误政策。
4. caller owner 已关闭时的投递失败/迟到结果如何留给 #51 处理；#50 不得静默完成错线程。
5. stopping 状态下新请求的拒绝与已启动创建的清理边界；不把 #53 的原子 admission/统一 deadline 包含进 #50。

## 代码依据

- `Unity/Assets/Scripts/Core/World/RootManager.cs`：`createRoot`、`completeCreationForOwner`、`createRootOnManager`、`createReservedRoot`、`createDedicated`、`initializeDedicated`、`postTaskResult`、`Remove`、`Destroy`。
- `Unity/Assets/Scripts/Core/World/DedicatedThreadScheduler.cs`：worker 注册、`Start` ready wait、owner context queue、worker loop、初始化和 Dispose 异常处理。
- `Unity/Assets/Scripts/Core/World/RootScheduler.cs` 与 `MainThreadRootScheduler.cs`：scheduler/worker 接口与 MainThread 生命周期 dispatch。
- `Unity/Assets/Scripts/Core/World/Root.cs`：owner/context 绑定、`BeginInitialization`、`CompleteInitialization`、`FailInitialization`、子 Root owner 继承。
- `Server/Logic/Server/RootInit_Server_Main_Invoke.cs`：配置 Root 以 per-row scheduling mode 和 initialization gate 创建。
- `Unity/Assets/Scripts/Model/Shard/Entry.cs`：客户端 MainThread 默认创建路径。
- `docs/adr/0001-root-thread-scheduling.md`：ETTask owner contract、owner mailbox、Ready gate 与 staged delivery。
- `docs/agents/sessions/handoffs/Bliss.RootOwnerSchedulingHandoff.md`：已确认方案、当前缺口及 #50 验收验证交接。
