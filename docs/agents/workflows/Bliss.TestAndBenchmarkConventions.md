---
graph:
  id: REQ-TEST-HYGIENE
  kind: requirement
  title: 测试卫生规则
---

# 测试与基准约定

本文是测试工程（`Bliss.UnitTest`、`Bliss.UnitTest/Bliss.GameplayIntegrationTest`）、基准工程（`BlissBenchMark`、`BlissBenchMark.Test`）以及 Unity 测试目录（`Unity/Assets/Scripts/Tests`、`Unity/Assets/Scripts/PlayModeTests`、`Unity/Tests`、`Unity/Assets/Scripts/**/Tests`）的操作约定。规则正文见根 [编码规范](../../../CODING_STANDARDS.md) 的「测试与基准」一节；本文只说明入口、边界与判定标准。

Unity PlayMode 验收优先使用批处理入口；批处理结果与 Unity Editor Test Runner 手动运行等效，手动运行仅作为等效的手动入口。具体口径见 [Unity 客户端流程](Bliss.UnityClientWorkflow.md)。

## 目录与放置规则

| 路径 | 只放 | 不放 |
|---|---|---|
| `Bliss.UnitTest/Support/` | 单元测试共享 helper（如 `RootTestHelper`） | 测试类、夹具状态 |
| `Bliss.UnitTest/Bliss.UnitTest/Tests/` | `*Tests.cs` 单元测试类 | helper、探针 |
| `Bliss.UnitTest/Bliss.GameplayIntegrationTest/` | 按主题拆分的 `*Tests.cs` 集成测试类 | helper、共享夹具 |
| `Bliss.UnitTest/Bliss.GameplayIntegrationTest/Support/` | 夹具基类、helper、探针、观察器、handler | 测试类 |
| `Bliss.UnitTest/Bliss.ServerE2ETest/` | 服务端端到端测试（Server E2E）及显式 `run.py` 编排入口 | 通用夹具、运行结果 |
| `BlissBenchMark/Benchmarks/` | `[Benchmark]` 基准类 | 夹具、CLI |
| `BlissBenchMark/Support/` | 基准夹具 helper（如 `BenchmarkRootAccess`） | 基准类 |
| `BlissBenchMark/`（根） | harness 基础设施：`Program`、`BenchmarkCli`、manifest、环境采集、worktree 快照 | 夹具、基准类 |
| `BlissBenchMark.Test/` | harness 自身的测试 | 业务基准 |
| `Unity/Assets/Scripts/Tests/`（含 `Support/`） | Unity EditMode 测试与共享夹具 | 生产逻辑 |
| `Unity/Assets/Scripts/PlayModeTests/`（含 `Support/`） | Unity PlayMode 测试与共享夹具 | 生产逻辑 |
| `Unity/Assets/Scripts/PlayModeTests/Support/` | PlayMode 测试共享夹具和 Unity 帧等待 helper | 测试类、生产逻辑 |
| `Unity/Assets/Scripts/PlayModeTests/RealServerLoginProbe/` | 真实登录测试使用的独立 Editor-only 探针程序集 | 测试类、生产逻辑 |
| `Unity/Assets/Scripts/**/Tests/` | 测试专用组件、handler 与辅助 | 生产实现 |
| `Unity/Tests/` | EditMode/PlayMode 测试运行脚本（`.sh`/`.py`/`.bat`） | C# 测试类 |
| `SpintTest/real-server-login/Sprint-1/` | 真实 Server 登录联调编排及其测试 | 生产逻辑、运行日志 |
| `SpintTest/real-server-login/Sprint-2/` | 生产 Init 与真实 Server PlayMode 联调编排及其测试 | 生产逻辑、运行日志 |
| `SpintTest/root-scheduling/Sprint-3/` | Dedicated-only Process 9999 真实 Server、Unity/EditMode、fatal/stop 与 benchmark 编排及其 runner 自测 | 生产逻辑、运行日志；证据写新输出目录 |
| `SpintTest/server-platform/Sprint-4/` | Windows/Ubuntu Server 平台证据编排、TRX/配置基线/生命周期验证及其 runner 自测 | 生产逻辑、运行日志；证据写新输出目录 |

`RealServerInjectionTests` 和 `RealServerLoginTests` 依赖独立 Editor 进程与生产 Init，真实登录还需要 Server。需要让生产 `TypeManager` 发现探针程序集时，测试应在启动前订阅 `CodeLoader.AdditionalAssembliesProvider`，并在清理时退订；不要在 `BootProcesser` 中增加测试专用注入状态。Sprint-1 用自身入口运行其过滤器；Sprint-2 入口串行运行协议组与真实 Server 组，并与协议入口共享 `Unity/TestResults/ProtocolPlayMode/run.lock`。

macOS Apple Silicon 的完整入口为 `python3 SpintTest/real-server-login/Sprint-2/run.py --editor <Editor可执行文件> --confirm-resource-compatibility`；`--group protocol`、`--group real-server` 可分别运行，默认 `all`。协议结果写入 Git 忽略的 `Unity/TestResults/ProtocolPlayMode/`；每次真实组运行在 `Unity/TestResults/RealServerLogin/<UTC timestamp>-<nonce>/` 新建目录，保存 `results.xml`、`editor.log`、`server-build.log`、`server.log`、`runner.log` 和 `environment.json`。资源兼容性未验证时必须显式确认，记录 SHA-256 清单和确认来源。

`RealServerLoginTestHelper.assertCleanWorld` 在 `Support/` 中受控反射读取 `World.instance`，因为 `World.Instance` 会创建实例；字段缺失时报明检查入口需更新，不销毁已有 World。

新增文件按以下顺序判定：

1. 是测试类 → 放同组测试目录，文件名与类名一致；只有单类过大（超过约 800 行）才按主题拆 partial，文件名 `<类名>.<主题>.cs`。
2. 是 helper / 探针 / 观察器 / handler → 被 2 个及以上测试类使用放 `Support/`；只被 1 个使用放该测试类的私有成员。
3. 需要 Root、World、注册表等共享实例状态 → 放对应 `Support/` 的夹具基类，不复制 `SetUp`。
4. 是基准准备逻辑 → 放 `BlissBenchMark/Support/`，不得写进 `[Benchmark]` 方法。
5. 需要新目录 → 先更新本文与 `AGENTS.md` 导航，否则不要新建。

禁止：在 `obj/`、`bin/`、`TestResults/` 下放源码；在测试或基准工程根目录新增辅助类（上表 harness 文件除外）；绕过本表新建 `Helpers/`、`Common/` 等并行目录；把已有 helper 复制到新文件。

Unity 测试目录同样适用以上规则：共享夹具放对应测试目录的 `Support/`（如 `Unity/Assets/Scripts/Tests/Support/`）；`[UnityTest]` 与 `[Test]`、`[TestCase]` 同等对待。现有 `Unity/Assets/Scripts/Tests/PhysicalSceneClientTests.cs` 的手工反射 Root 构造是遗留项（已记录在 `test_hygiene_allowlist.txt`），触及该文件时应抽取共享 helper 并移除例外。

命名：测试类 `XxxTests`，helper `XxxHelper`，探针 `XxxProbe`，观察器 `XxxObserver`；方法与字段沿用「非公有 lowerCamelCase」。

## 夹具唯一入口

| 需求 | 入口 |
|---|---|
| 测试用 Root（手工、不注册调度器） | `RootTestHelper.createManualRoot` 或 `IntegrationRootTestHelper.createManualRoot` |
| Unity EditMode 测试用 Root（手工、不注册调度器） | `UnityRootTestHelper.createManualRoot`（`Unity/Assets/Scripts/Tests/Support/`） |
| 通过 World 帧完成 Root 创建 | `IntegrationRootTestHelper.completeRootCreation` |
| 泵整帧直到条件成立 | `IntegrationRootTestHelper.pumpUntil` |
| 等待 Unity PlayMode 帧直到条件成立 | `RealServerLoginTestHelper.pumpUntil` |
| 基准用 Root | `BenchmarkRootAccess.createRoot` |
| 基准 Root 阶段调用 | `BenchmarkRootAccess.earlyUpdate` / `BenchmarkRootAccess.update` |
| 可用 UDP 端口 | `BenchmarkRootAccess.getAvailableUdpPorts` |
| Server 目录定位 | `BenchmarkRootAccess.changeToServerDirectory` |

禁止在测试或基准方法内直接 `new Root(...)`，或用 `GetConstructor` / `GetMethod("AssignScheduling")` 绕过入口；`Support/` 目录与上表 helper 是唯一例外。

双调度跨 Root 业务流以 `Bliss.GameplayIntegrationTest.DualSchedulingBusinessTests` 为入口：Sender 的 `MessageSender.Call`/`Send` 经 `getRootOwnerContext(sender).Post(...)`，target 状态也在 owner context 读取；Gate target 必须走真实 `RootInit_Server_Gate_Invoke`/生产 `MessageHandler_R2G_LoginTokenRequest`，可临时在内存 `TbServerScene` 登记测试 Root ID 与 fresh loopback UDP port，但 finally 必须移除且不写配置文件。测试专用 Gate `PingMessage` handler 只作 owner 线程证据，不替代生产业务流。基准中等待 `RootManager.Create` 用 `RootSchedulingModeBenchmark.waitForCreation` 的 World 帧有界等待，不在未完成的 ETTask 上调用 `GetResult()`。


## 等待、超时与确定性

- 有界等待使用 `pumpUntil` / `completeRootCreation`；不在 `[Test]` / `[UnityTest]` 方法内 `Thread.Sleep` 或裸 `SpinWait.SpinUntil`。
- 超时使用命名常量（如 `MESSAGE_TEST_TIMEOUT_SECONDS`），不写 `TimeSpan.FromSeconds(3)` 这类字面量。
- 网络端口使用 `getAvailableUdpPorts`；不硬编码端口。
- Server E2E 按生产配置预检实际绑定的 UDP endpoint；不 bind-and-release，也不终止占用者。
- 不依赖未播种的随机源与 `DateTime.Now`；需要时间语义时使用 `TimeInfo`。
- 失败断言写明等待条件或超时原因，使失败能定位到夹具、环境或产品。

## 基准边界

- Root、World、网络驱动与配置的准备只在 `[GlobalSetup]`、`[IterationSetup]` 及对应清理方法中完成。
- `[Benchmark]` 方法只执行被测工作，不构造或释放 Root、World、网络对象。
- 准备阶段的行为变更（例如绑定 owner、安装日志器）不进入计时，但必须在 `BlissBenchMark/README.md` 记录。
- 正式对比按 [性能敏感组件开发流程](Bliss.PerformanceSensitiveWorkflow.md) 执行；不可比时明确写「未验证」，不生成性能结论。
- 平台验收 benchmark 的主机上下文须与 manifest 一致（SDK、架构、处理器数量、CPU 描述）；Linux 的 CPU 描述由 `BenchmarkEnvironmentCapture` 取 `/proc/cpuinfo` 首个 `model name`/`Hardware` 值。宿主字段不匹配且 manifest 结构合法时只记 `N/A`，不比较不可比数值。

## 测试节奏

定向过滤 → 修复后重跑同一过滤 → 收尾跑一次全量；过滤后 0 个测试不算通过，报告需给出过滤条件与用例数。细则见 [Server 验证流程](Bliss.ServerValidationWorkflow.md) 的「测试节奏」。

## 清理与隔离

- 清理按创建的反序执行；Root、World、端口、临时目录在 `finally` 或 `Dispose` 中释放。
- 测试之间不共享可变状态；静态状态（`Log.Logger`、`Log.LogLevel`、`TimeInfo` 等）在 `finally` 中恢复。

## 反例

- 13 个基准各自反射构造 Root，全部未绑定 owner，导致基准长期无法运行（#73）。
- 27 处泵帧循环各写一遍，超时与诊断各不相同（#72）。
- 手写反射定位私有成员：成员改名后失败点远离原因，应先补 helper 再复用。

## 机器检查

上述新增违规由 `Tools/ProjectChecks/check_test_hygiene.py` 拦截（`--staged` 或 `--base`），只作用于新增行；存量代码不由该检查批量改写。范围：`Bliss.UnitTest/`、`BlissBenchMark/`、`Unity/Assets/Scripts/Tests/`、`Unity/Assets/Scripts/PlayModeTests/`、`Unity/Tests/` 以及 `Unity/Assets/Scripts/**/Tests/`。规则：R1 直接构造 Root、R2 `[Test]`/`[UnityTest]` 内 `Thread.Sleep` 或裸 `SpinUntil`、R3 `[Benchmark]` 内 Root/World/驱动准备、R4 字面量超时。例外记录在 `Tools/ProjectChecks/test_hygiene_allowlist.txt`（路径|规则|原因），对应代码清理后应删除例外。

去重扫描使用固定版本 jscpd：`python3 Tools/ProjectChecks/check_duplication.py`（`--max-percentage` 可选收紧）。CI 目前只报告、不阻断。基线（2027-01-01，月度复审提取后）：`Bliss.UnitTest` + `BlissBenchMark` 共 220 个重复块、9.85% 重复行（本轮提取前 227 / 10.25%；初始 164 / 10.69%，2026-12-14 第一轮 126 / 8.18%）；阈值待观察若干 PR 后再决定。
