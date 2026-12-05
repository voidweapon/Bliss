# #50 Root owner 调度实施交接

## 当前状态

截至 2026-12-05，#50 未完成，相关实现代码未提交；设计与交接文档已在 `918fa55` 提交。当前工作区的创建流程与用户确认的方案有实质偏差，不能作为已实现方案或验收证据。先核对 Git 工作区、#50–#53 的当前状态和 [Root 调度 ADR](../docs/adr/0001-root-thread-scheduling.md)，保留已有未提交修改。

用户已批准调整 #50 的 owner 检查验收：全构建快速失败只覆盖明确列出的 Root 生命周期和 scheduler 调度入口；Root、Scene、Entity 的可变状态依然按 owner 线程约束使用，但静态和运行时诊断不保证检测所有访问。不要保留此前在 `Entity.cs` 添加的 owner 检查作为热路径保护，也不要声称反射、字段、派生类型或已泄漏的容器受到全面保护。

失败、取消和关停处理的三种候选设计及暂定建议见[方案比较文档](Bliss.RootOwnerSchedulingFailureCancellationShutdownAlternatives.md)；该文档用于讨论，不替代本交接中已确认的约束，也不表示候选方案已获实施批准。

## 已确认的修正方案

以 ADR 的 ETTask 单线程契约和顶层 Root context 为准。RootManager 持有每种模式一个 scheduler；Dedicated scheduler 为每个顶层 Dedicated Root 创建长期非后台 worker。子 Root 继承顶层 Root 的 owner 线程并共用其自定义 `SynchronizationContext`。scheduler 在执行该 Root 树的生命周期工作前设置 context，之后恢复原 context。

创建请求的发起方 owner 本地创建和持有 `ETTask<int>`，并以请求 ID 登记 pending。RootManager 协调 ID 预留和 worker 启动，通过目标 Root 的 context 投递初始化；若 Root 尚未构造，先准备与 worker 关联的执行 context，再在目标 owner 上创建并注册 Root、绑定 context。Init 及其 ETTask 只在目标 owner 上创建、等待和完成；成功后先在目标 owner 发布 Ready。线程安全的 `TaskCompletionSource` 携带初始化结果，其观察者只向发起方 mailbox 投递请求 ID 和结果数据，不持有发起方 ETTask；发起方在安全点移除 pending 并在本线程完成 ETTask。TCS 的续体线程不作为 owner 保证。启动、注册和初始化失败须有明确结果及清理；异常处理本身失败时也不能静默遗留请求或 worker。

### 创建流程伪代码

以下仅展示正常交接及初始化异常的结构，不是可直接编译的实现；`ObserveCompletion` 将成功或异常转换为结果数据。启动失败、取消、关停、投递失败和迟到结果由请求协调器处理，不能省略，也不要求使用 `async void`。

```csharp
// 发起方 owner
ETTask<int> CreateRoot(CreateRequest request)
{
    AssertCallerOwnerThread();
    ETTask<int> result = ETTask<int>.Create();
    RequestId id = callerPending.Register(result);
    TaskCompletionSource<InitResult> completion = CreateCompletionSource();

    // 观察者只持有请求 ID 和 mailbox，不捕获或完成 result。
    ObserveCompletion(completion.Task, outcome =>
        callerMailbox.Post(new CreateResult(id, outcome)));
    rootManager.SubmitCreate(id, request, completion);
    return result;
}

// RootManager 协调 ID 和 worker；context 在 Root 构造前已可投递。
void StartInitialization(RootExecution execution, CreateRequest request,
    TaskCompletionSource<InitResult> completion)
{
    execution.Context.Post(_ => StartOwnerInitialization(execution, request, completion), null);
}

// 目标 owner：scheduler 执行工作时设置并恢复顶层 Root context。
async Task InitializeOnOwner(RootExecution execution, CreateRequest request,
    TaskCompletionSource<InitResult> completion)
{
    try
    {
        Root root = rootManager.CreateAndRegisterOnOwner(execution, request);
        root.BeginInitialization();
        await EventSystem.Instance.Invoke<Invoke_RootInit, ETTask>(
            request.SceneType, new Invoke_RootInit { Root = root });
        root.CompleteInitialization(); // 先发布 Ready，再交付成功
        completion.TrySetResult(InitResult.Success(root.Id));
    }
    catch (Exception exception)
    {
        rootManager.HandleInitializationFailureOnOwner(execution, exception);
        completion.TrySetException(exception);
    }
}

// 发起方 owner 在安全点处理结果，先移除 pending 再完成 ETTask。
void OnCreateResult(CreateResult message)
{
    AssertCallerOwnerThread();
    ETTask<int> result = callerPending.Take(message.RequestId);
    CompleteResult(result, message.Outcome);
}
```

`StartOwnerInitialization` 须观察 `InitializeOnOwner` 的任务及其异常；包括失败处理自身抛错时，也要由协调器显式处理，不能遗留悬挂请求。`ETTask` 不捕获 context，Init 内其他异步操作须满足 owner 续体契约。

生命周期请求/结果的完整 claim、取消和迟到结果协议属于 #51；完整 fatal 路径和 stop/join 协议分别属于 #52、#53。不要将这些未完成协议误报为已交付。`useInitializationGate` 的无 gate 兼容路径及 Dedicated Server 必须 Ready 的关系，实施前需核对现有调用方并明确，不得让必需的 Ready gate 被绕过。

## 当前实现与已知缺口

- `RootManager.createDedicated` 把发起方 ETTask 传到 `initializeDedicated`，再以捕获该任务的回调投递结果；缺少请求 ID、owner 本地 pending 表和 TCS 结果桥接。Dedicated caller 还经 manager 创建中间 ETTask。重构为上述方案，不以正常路径上最终在发起方 `SetResult` 作为等价证明。
- Dedicated worker 在整个运行期设置 context，直接调用启动回调；尚未由 RootManager 经目标 context 投递初始化，生命周期 context 作用域也未逐项按方案落实。`Start` 当前等待 worker 就绪；应检验 owner 非阻塞要求。
- 已有 `ETTask` 开发/测试 owner 诊断和有限的 `BLISS_0004` 静态规则；合规 ETTask 的续体行为不变。规则不能证明全部线程归属。
- fatal/stop 与 worker 注册、Root/初始化注册仍可能竞态；注册前失败可能遗留 worker。结果发起方 context 已关闭时可能悬挂；fatal 清理逐 Root 等待也未证明共享绝对 deadline。不要把已有定向测试当作这些情况的证明。
- 公共可变引用、Entity 子类型字段和反射可绕过框架检查；仅按 #50 指定的 Root 生命周期与 scheduler 入口验证快速失败。`Entity.cs` 的新增检查及依赖它们的负向测试已撤除。

## 验收与验证交接

以下是计划和当前缺口，不是完成声明。历史测试结果发生在后续修改之前，不能作为当前补丁通过证据。所有状态需在下一次交付前按 [issue completion gate](../docs/agents/issue-tracker.md#completion-gate) 重新核对。

| #50 验收结果 | 计划与验证 | 当前状态及缺口 |
|---|---|---|
| RootManager 身份、注册、生命周期权威；每个 Dedicated Root 独立非后台 owner | GameplayIntegration 覆盖独立 worker、重复 ID、启动/注册失败与清理；Server 和 Unity 编译 | **implemented, unverified**：当前创建方案待重构，启动/注册与 fatal 竞态未覆盖 |
| owner 不变，子 Root 继承 | 定向负向测试，验证线程身份和子 Root context；Debug/Release | **implemented, unverified**：按修正方案复核及重新验证 |
| owner 初始化并发布 Ready 后创建完成，Initializing 可追踪 | 测试目标 owner 的异步 Init、Ready 次序、请求发起方完成及失败清理 | **implemented, unverified**：当前跨线程传递 ETTask 引用，不符合已确认设计；无 gate 路径需核对 |
| Ready 前路由和业务请求拒绝，内部单向消息遵守 allowlist | 测试 Ready 前后普通消息、RPC 和 allowlist；区分 S2 的完整消息工作 | **implemented, unverified**：需复核所有相关入口并对最终补丁重跑 |
| 指定 Root 生命周期和 scheduler 入口全构建拒绝非 owner；MainThread 兼容 | 明确入口清单；Debug/Release 负向测试及 MainThread 兼容测试 | **implemented, unverified**：清单与最终实现待核对；不覆盖全部 Entity 访问 |

验证入口见 [Server 验证流程](Bliss.ServerValidationWorkflow.md)和 [Unity 工作流](Bliss.UnityClientWorkflow.md)：运行相应 .NET 定向测试、Server Debug 构建、Release 负向测试及 Unity 指定版本 Editor 编译；按行为需要补充完整单元和 GameplayIntegration 套件。分析器修改须测试并按发布 target 核对 Unity 分析器 DLL。真实 Server 子进程、客户端运行时、Player、跨平台及 S2 的性能证据分别报告，不以进程内测试或脚本编译替代。

2026-12-05 在 macOS Apple Silicon、当前未完成补丁上执行的检查：

- `dotnet build Server/Server.sln --configuration Debug --no-restore --verbosity quiet`：通过，含既有 Scriban NuGet 漏洞警告；使用本机 `UnityMathematicsPackagePath`。
- `dotnet test Bliss.UnitTest/Bliss.GameplayIntegrationTest/Bliss.GameplayIntegrationTest.csproj --configuration Debug --no-restore --filter 'FullyQualifiedName~RootRejectsOwnerBoundOperationsFromAnotherThread|FullyQualifiedName~RootRejectsDisposalFromAnotherThread' --verbosity quiet`：4 例通过，仅覆盖选中的 Root 越界入口。
- `unity run <repo>/Unity --timeout 600 --log-file /tmp/bliss-issue50-handoff-unity-20261205.log --no-tail --format json -- -nographics`：Editor `6000.3.6f1` 批处理退出成功，日志未发现脚本编译错误；不证明运行时、Player 或分析器新 DLL 已发布。

本会话曾运行旧 Entity 检查方案的 `GetComponent` BenchmarkDotNet 对比；检查现已撤除，结果不证明修正方案性能。当前 session 创建了 HEAD `0d2eaa7` 的隔离基准 worktree，可用 `git worktree list` 定位；清理前先保存所需证据并确认目标，只处理本任务创建的工作树。

## 继续工作的门槛

1. 重新读取当前 #50 验收、依赖和工作区；将现有验收映射补全为包含命令、断言、平台和证据的交付清单。重新确认新会话的范围和预算，不沿用旧会话的计费基线。
2. 先修正创建流程，再补足失败及竞态验证；更新 ADR 与实际设计的一致性。预算到达批准上限时停止并等待用户决定。
3. 按工作区审查流程完成首次 Standards/Spec 双轴审查后暂停，报告发现、验收缺口与预算并等待用户决定；行为/规格审查通过后再进行约定的注释审查。
4. 展示变更及引用 #50 的拟提交 Summary/Description，获得明确批准前不提交、不关闭 issue。提交批准不等于 issue 验收或关闭批准。
