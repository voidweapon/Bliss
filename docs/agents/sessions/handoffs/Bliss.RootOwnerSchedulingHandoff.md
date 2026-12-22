# #50 Root owner 调度实施交接

## 当前状态

截至 2026-12-05，#50 未完成，相关实现代码未提交；设计与交接文档已在 `918fa55` 提交。当前工作区已使用请求 ID 和 RootManager owner 本地 pending 表交接初始化结果，但不代表完整生命周期与关停协议已验收。先核对 Git 工作区、#50–#53 的当前状态和 [Root 调度 ADR](../../../adr/0002-root-thread-scheduling.md)，保留已有未提交修改。

用户已批准调整 #50 的 owner 检查验收：全构建快速失败只覆盖明确列出的 Root 生命周期和 scheduler 调度入口；Root、Scene、Entity 的可变状态依然按 owner 线程约束使用，但静态和运行时诊断不保证检测所有访问。不要保留此前在 `Entity.cs` 添加的 owner 检查作为热路径保护，也不要声称反射、字段、派生类型或已泄漏的容器受到全面保护。

失败、取消和关停处理的三种候选设计及暂定建议见[方案比较文档](../../../../Doc/Bliss.RootOwnerSchedulingFailureCancellationShutdownAlternatives.md)；该文档用于讨论，不替代本交接中已确认的约束，也不表示候选方案已获实施批准。

## 已确认的修正方案

以 ADR 的 ETTask 单线程契约和顶层 Root context 为准。RootManager 持有每种模式一个 scheduler；Dedicated scheduler 为每个顶层 Dedicated Root 创建长期非后台 worker。子 Root 继承顶层 Root 的 owner 线程并共用其自定义 `SynchronizationContext`。scheduler 在执行该 Root 树的生命周期工作前设置 context，之后恢复原 context。

顶层 Root 由 Root 逻辑之外的上层调度逻辑创建；Root 只直接创建自己的子 Root，不直接创建其他顶层 Root。这是项目设计约定，不新增用于识别调用身份的运行时限制；将来出现 Root 发起顶层创建的需求时，再设计其 owner、准入、完成和关停语义。此约定不豁免其他跨 owner 生命周期和 ETTask 要求。

顶层创建必须由 RootManager owner 线程发起，两个 `Create` 入口均检查线程。RootManager owner 本地登记请求 ID 和待完成 `ETTask`；目标 Root owner 执行 Init，并在成功后发布 Ready，然后将请求 ID 和结果投递到 RootManager 队列。RootManager 在安全点先移除 pending 条目，再在自身 owner 线程完成任务；无需 `TaskCompletionSource` 桥接。启动、注册和初始化失败须有明确结果及清理；异常处理本身失败时也不能静默遗留请求或 worker。

### 创建流程伪代码

以下仅展示正常交接及初始化异常的结构，不是可直接编译的实现。启动失败、取消、关停和投递失败仍需分别处理和验证，不由此伪代码保证。

```csharp
// RootManager owner
ETTask CreateRoot(CreateRequest request)
{
    AssertOwnerThread();
    ETTask result = ETTask.Create();
    RequestId id = pending.Register(result);
    scheduler.Start(request, () => InitializeOnOwner(id, request));
    return result;
}

// 目标 Root owner
async ETTask InitializeOnOwner(RequestId id, CreateRequest request)
{
    Exception failure = null;
    try
    {
        root.BeginInitialization();
        await EventSystem.Instance.Invoke<Invoke_RootInit, ETTask>(
            request.SceneType, new Invoke_RootInit { Root = root });
        root.CompleteInitialization();
    }
    catch (Exception exception)
    {
        failure = HandleInitializationFailureOnOwner(root, exception);
    }
    managerQueue.Post(new CreateResult(id, failure));
}

// RootManager owner
void OnCreateResult(CreateResult message)
{
    AssertOwnerThread();
    ETTask result = pending.Take(message.RequestId);
    CompleteResult(result, message.Outcome);
}
```

`ETTask` 不捕获 context，Init 内其他异步操作须满足 owner 续体契约。正常销毁时仍有 pending 创建、投递失败和初始化注册前失败的行为尚未完成验证；不得据此宣称完整关停协议已实现。

生命周期请求/结果的完整 claim、取消和迟到结果协议属于 #51；完整 fatal 路径和 stop/join 协议分别属于 #52、#53。不要将这些未完成协议误报为已交付。`useInitializationGate` 的无 gate 兼容路径及 Dedicated Server 必须 Ready 的关系，实施前需核对现有调用方并明确，不得让必需的 Ready gate 被绕过。

## 当前实现与已知缺口

- 顶层创建的正常结果路径已改为请求 ID 和 RootManager owner 本地 pending 表；启动/注册失败、取消和关停尚需按对应 Issue 验证，不能将正常路径结果视为完整协议。
- Dedicated worker 在整个运行期设置 context，`Start` 经 Root context 投递初始化，仍等待 worker 就绪；应检验 owner 非阻塞要求。
- 已有 `ETTask` 开发/测试 owner 诊断和有限的 `BLISS_0004` 静态规则；合规 ETTask 的续体行为不变。规则不能证明全部线程归属。
- fatal/stop 与 worker 注册、Root/初始化注册仍可能竞态；注册前失败可能遗留 worker。结果发起方 context 已关闭时可能悬挂；fatal 清理逐 Root 等待也未证明共享绝对 deadline。不要把已有定向测试当作这些情况的证明。
- 公共可变引用、Entity 子类型字段和反射可绕过框架检查；仅按 #50 指定的 Root 生命周期与 scheduler 入口验证快速失败。`Entity.cs` 的新增检查及依赖它们的负向测试已撤除。

### 停止期间的初始化取消与完成

本轮只修正已注册、启用 initialization gate 的 Root 在 fatal 停止期间的取消与创建结果交接，不实施 #51–#53 的完整关停协议：

- 同 owner 取消在目标 Root context 中直接执行，随后恢复调用方 context；RootManager 发出取消请求后消费结果队列，再检查是否仍有活动初始化。
- Dedicated 初始化取消经独立控制队列投递，由该 worker 在自己的 Root context 中执行，不依赖新帧或残留帧脉冲，也不为取消主动 Drain 普通 Root 队列或恢复业务帧调度。
- 创建结果仍先从 RootManager pending 表移除，再完成任务；活动初始化完成后才释放 Root。首个 fatal 原因不被取消或后续 fatal 覆盖。
- F-018：取消回调按条目独立捕获异常，沿用 `ETTask.ExceptionHandler`（生产为 `Log.Error`）报告并继续剩余回调，避免一个失败回调阻断初始化完成。本轮不修改异常处理器，也不扩展其自身失败的保护协议。
- 忽略取消的初始化超过 grace 后仍保留资源；正常 Dispose、初始化注册前失败、关闭队列后的投递、完整 stop/join deadline 与业务准入竞态仍属未完成范围。

回归矩阵由 `MoverIntegrationTests.RootLifecycle.cs` 和 `.RootScheduling.cs` 覆盖：MainThread/Dedicated 的取消线程与 context、一次取消、调用方 context 恢复、首个 fatal 保留、创建在 manager owner 完成且先于 Root 释放、Dedicated 无残留帧取消，以及忽略取消的 grace 和初始化超时。Dedicated 启动必须推进完整 World 帧；不能用阻塞等待替代调度启动。

## 验收与验证交接

### 配置与 owner 基础切片

2026-12-13 用户确认本切片**验收通过**，并同意将以下尚未完成的验证留待客户端和服务器测试环境主体完整后补测；这是对切片的验收决定，不代表下列证据缺口已验证，也不代表 #31 或 #50 整体完成。

- 已有证据：Luban 源表、生成代码及 JSON 的模式一致，5 条生产行均为 MainThread；GameplayIntegration 配置与 owner 定向回归在 macOS Apple Silicon 上 Debug、Release 各通过 26 例；Server Debug 构建和 Unity 6000.3.6f1 Editor 脚本编译通过。测试日志为本会话的 `config-owner-debug.log`、`config-owner-release.log`、`config-owner-build.log`、`config-owner-unity.log`。
- 待补测：以真实 Server 启动注入缺字段和非法枚举，验证在创建 Root 前拒绝；验证真实 Server 启动按配置选择 Root 调度模式；验证 Unity 客户端运行时默认 MainThread；直接验证 Root 的 owner 与调度模式不可重复赋值。
- 后续补测时分别记录运行环境、命令、断言和结果；Server 进程内回归与 Unity 脚本编译不能替代真实进程或客户端运行时证据。

### #50 完整验收

以下是计划和当前缺口，不是完成声明。2026-12-05 的历史测试结果发生在后续修改之前，不能作为当前补丁通过证据。所有状态需在下一次交付前按 [issue completion gate](../../issue-tracker.md#completion-gate) 重新核对。

| #50 验收结果 | 计划与验证 | 当前状态及缺口 |
|---|---|---|
| RootManager 身份、注册、生命周期权威；每个 Dedicated Root 独立非后台 owner | GameplayIntegration 覆盖独立 worker、重复 ID、启动/注册失败与清理；Server 和 Unity 编译 | **implemented, unverified**：独立非后台 owner 属于已验收切片；启动/注册与 fatal 竞态仍需验证 |
| owner 不变，子 Root 继承 | 定向负向测试，验证线程身份和子 Root context；Debug/Release | **implemented, unverified**：子 Root 继承已有定向回归；重复赋值仍待补测 |
| owner 初始化并发布 Ready 后创建完成，Initializing 可追踪 | 测试目标 owner 的异步 Init、Ready 次序、请求发起方完成及失败清理 | **implemented, unverified**：已改为请求 ID 交接；无 gate、投递失败及完整关停路径仍需核对 |
| Ready 前路由和业务请求拒绝，内部单向消息遵守 allowlist | 测试 Ready 前后普通消息、RPC 和 allowlist；区分 S2 的完整消息工作 | **implemented, unverified**：需复核所有相关入口并对最终补丁重跑 |
| 指定 Root 生命周期和 scheduler 入口全构建拒绝非 owner；MainThread 兼容 | 明确入口清单；Debug/Release 负向测试及 MainThread 兼容测试 | **implemented, unverified**：清单与最终实现待核对；不覆盖全部 Entity 访问 |

验证入口见 [Server 验证流程](../../workflows/Bliss.ServerValidationWorkflow.md)和 [Unity 工作流](../../workflows/Bliss.UnityClientWorkflow.md)：运行相应 .NET 定向测试、Server Debug 构建、Release 负向测试及 Unity 指定版本 Editor 编译；按行为需要补充完整单元和 GameplayIntegration 套件。分析器修改须测试并按发布 target 核对 Unity 分析器 DLL。真实 Server 子进程、客户端运行时、Player、跨平台及 S2 的性能证据分别报告，不以进程内测试或脚本编译替代。

2026-12-05 在 macOS Apple Silicon、当前未完成补丁上执行的检查：

- `dotnet build Server/Server.sln --configuration Debug --no-restore --verbosity quiet`：通过，含既有 Scriban NuGet 漏洞警告；使用本机 `UnityMathematicsPackagePath`。
- `dotnet test Bliss.UnitTest/Bliss.GameplayIntegrationTest/Bliss.GameplayIntegrationTest.csproj --configuration Debug --no-restore --filter 'FullyQualifiedName~RootRejectsOwnerBoundOperationsFromAnotherThread|FullyQualifiedName~RootRejectsDisposalFromAnotherThread' --verbosity quiet`：4 例通过，仅覆盖选中的 Root 越界入口。
- `unity run <repo>/Unity --timeout 600 --log-file /tmp/bliss-issue50-handoff-unity-20261205.log --no-tail --format json -- -nographics`：Editor `6000.3.6f1` 批处理退出成功，日志未发现脚本编译错误；不证明运行时、Player 或分析器新 DLL 已发布。

注：上面的 `/tmp` 是 2026-12-05 的历史执行记录；现行流程统一使用当前 worktree 的 `LocalArtifacts/unity/`。

本会话曾运行旧 Entity 检查方案的 `GetComponent` BenchmarkDotNet 对比；检查现已撤除，结果不证明修正方案性能。当前 session 创建了 HEAD `0d2eaa7` 的隔离基准 worktree，可用 `git worktree list` 定位；清理前先保存所需证据并确认目标，只处理本任务创建的工作树。

## 继续工作的门槛

1. 重新读取当前 #50 验收、依赖和工作区；将现有验收映射补全为包含命令、断言、平台和证据的交付清单。重新确认新会话的范围和预算，不沿用旧会话的计费基线。
2. 先修正创建流程，再补足失败及竞态验证；更新 ADR 与实际设计的一致性。预算到达批准上限时停止并等待用户决定。
3. 按工作区审查流程完成首次 Standards/Spec 双轴审查后暂停，报告发现、验收缺口与预算并等待用户决定；行为/规格审查通过后再进行约定的注释审查。
4. 展示变更及引用 #50 的拟提交 Summary/Description，获得明确批准前不提交、不关闭 issue。提交批准不等于 issue 验收或关闭批准。
