# Server 构建与测试验证入口

## 前置条件与范围

先按 [会话启动流程](Bliss.AgentSessionStartup.md)切换到仓库根目录；下列路径均相对该目录。使用 .NET 8 SDK，保留已有工作区修改。构建 `Server/Server.sln`，而不是只构建 `App`：`App` 通过运行时加载 `Logic.dll`，不直接引用 Logic 工程。

Server 使用链接自 Unity 的共享源码及 Unity.Mathematics；本机包来源由工程中的 `UnityMathematicsPackagePath` 决定。缺少包或匹配版本缓存时明确报告，按 `Unity/Packages/packages-lock.json` 恢复正确版本；显式包路径可通过 `-p:UnityMathematicsPackagePath=...` 传给构建及依赖它的测试。干净 CI 如何准备包见 [现有 .NET CI](../../../.github/workflows/dotnet-ci.yml)，不以删减源码引用绕过缺失依赖。

## 隔离 worktree 缺少 Unity.Mathematics 包

在新建 worktree 中首次执行 `dotnet build Server/Server.sln --configuration Debug` 时，如果出现大量 `CS0246`（常见缺少 `Unity.Mathematics.float3` 等类型），并且 `Unity/Library/PackageCache/com.unity.mathematics@*` 不存在，说明当前 worktree 还没有完成 Unity 包导入。`dotnet restore` 不会生成这个缓存，不能通过改源码引用绕过。

`Unity/Library` 是 Unity 按项目生成的本地目录，不会随新 worktree 复制。处理方式是用当前 worktree 和项目版本匹配的 Editor 做一次批处理导入，让 Unity 按 `Unity/Packages/packages-lock.json` 生成当前 worktree 的 `PackageCache`：

```bash
mkdir -p LocalArtifacts/unity
unity run "$PWD/Unity" --timeout 600 \
  --log-file "$PWD/LocalArtifacts/unity/import-unity-mathematics.log" --no-tail --format json -- -nographics
```

该命令只需导入项目，不传 `-executeMethod`；`unity run` 自行管理 `-batchmode`、`-quit` 和 `-projectPath`，不要通过 `--` 重复传入。确认命令退出 0 后，检查：

- `Unity/Library/PackageCache` 中恰好有一个 `com.unity.mathematics@*` 目录；
- 该目录 `package.json` 的 `version` 与 `Unity/Packages/packages-lock.json` 顶层 `dependencies["com.unity.mathematics"].version` 相同（当前锁定为 `1.3.3`）。

确认后原样重跑 `dotnet build Server/Server.sln --configuration Debug`，通常即可成功，不需要修改项目文件或包版本。需要显式指定包路径时，用当前 worktree 的实际目录：

```bash
dotnet build Server/Server.sln --configuration Debug \
  -p:UnityMathematicsPackagePath="$PWD/Unity/Library/PackageCache/com.unity.mathematics@<hash>"
```

`SpintTest/real-server-login/Sprint-2/run.py` 会在缓存缺失时自动执行一次上述 Unity 导入，并在构建前校验只有一个包且版本匹配 `packages-lock.json`；`Tools/CodeReview/check-local.sh` 也会要求唯一且匹配的本地包。手动排查时使用同样规则。

注意：

- 不要手工修改 `packages-lock.json`、删除数学库引用或切换到其他 Editor 版本来“修复”缺失。
- 不要把主 worktree 或其他 worktree 的 `Unity/Library` / `PackageCache` 复制过来；那会掩盖当前项目的导入或版本问题。
- 如果 Unity 导入失败或超时，保留 `LocalArtifacts/unity/import-unity-mathematics.log` 并报告 Editor、许可证、包源或网络阻碍；不要自行安装依赖、修改配置或删除共享文件。
- 该缓存属于 Unity 包导入产物，不是构建测试的应用生成文件；不要提交或手工创建版本目录。

## 构建与定向测试

```bash
dotnet build Server/Server.sln --configuration Debug
```

构建成功仅证明编译及已接入分析器通过，不代表真实 Server 已启动。共享代码修改还需执行 [Unity Editor 编译](Bliss.UnityClientWorkflow.md)。

按变更选择测试工程；迭代时可追加 `--filter`，例如 `--filter "FullyQualifiedName~RootSchedulingTests"`：

```bash
# 共享基础代码及现有单元测试
dotnet test Bliss.UnitTest/Bliss.UnitTest/Bliss.UnitTest.csproj --configuration Debug

# Root、World 和业务组件的进程内集成测试
dotnet test Bliss.UnitTest/Bliss.GameplayIntegrationTest/Bliss.GameplayIntegrationTest.csproj --configuration Debug

# 修改分析器时
dotnet test Bliss.ProjectRule/Bliss.ProjectRule.Test/Bliss.ProjectRule.Test.csproj --configuration Debug
```

仅在依赖已恢复且未改变时追加 `--no-restore`；不要使用 `--no-build` 验证可能过期的产物。确认测试实际被发现并执行，过滤后零测试不能作为行为通过的证据。需要保存报告时使用 `--logger "trx;LogFileName=..." --results-directory "$PWD/LocalArtifacts/test-results/<run>"`；不要写到仓库外。

### 新 worktree 的 NuGet assets 与 `--no-restore`

在新建 worktree 中首次对一个尚未恢复依赖的项目执行 `dotnet test ... --no-restore` 时，可能看到：

```text
error NETSDK1004: Assets file '<project>/obj/project.assets.json' not found.
Run a NuGet package restore to generate this file.
```

原因是 `obj/project.assets.json` 属于 NuGet restore 生成的本地文件，`obj/` 被 Git 忽略，新 worktree 不会带有它；而 `--no-restore` 明确跳过了生成该文件的 restore。这不是分析器、项目配置或包源损坏，也不是缺少某个代码依赖。

处理方式：在该 worktree 首次正常执行不带 `--no-restore` 的 `dotnet test` / `dotnet build`，让 SDK 自动还原依赖；也可以先执行 `dotnet restore <project>`，再重跑原命令。项目级、解决方案级以及 `Bliss.ProjectRule.Test` 等任何 .NET 工程都适用同一规则。成功 restore 后，且依赖输入未改变时，才可使用 `--no-restore` 缩短后续迭代。

正常的 NuGet restore（写入该 worktree 的 `obj/` 和工具链缓存的 NuGet 包）是构建/测试的前置步骤，不需要为此单独向用户申请批准。只有 restore 因网络、包源、凭据或版本冲突失败时，保留实际错误并报告 blocked；不要修改 `packages-lock.json`、降级/删除依赖，或自行切换环境来绕过。

`Bliss.GameplayIntegrationTest` 按主题拆分为 `MoverComponentTests`、`CharacterMovementTests`、`MoverPhysicsTests`、`MoverMigrationTests`、`RootLifecycleTests`、`RootSchedulingTests`、`GatewayMessagingTests` 七个 NUnit fixture；共享 SetUp/TearDown、探针与观察器在 `Support/MoverIntegrationTestBase.cs` 及其 `Types` partial 中。集成套件共用 `IntegrationRootTestHelper`：`createManualRoot` 创建未注册调度器、由当前线程拥有的 Unmanaged MainThread Root，调用者负责同线程更新和释放；`completeRootCreation` 通过完整 World EarlyUpdate/Update/LateUpdate 帧等待已有 `RootManager.Create` 任务，超时断言失败并原样传播任务异常。观察 Initializing 或失败过程的测试仍须自行驱动异步过程，不使用该方法强制等待就绪。

## 共享构建服务的取舍

默认可以保留 MSBuild / Roslyn 的共享构建服务：连续的 `dotnet build`、`dotnet test`、`dotnet run` 会明显更快。需要知道它的代价：

- **常驻内存**：多个 SDK / 构建服务可能留下常驻进程，空闲时也占内存。
- **陈旧状态**：极少见地（例如升级 SDK、更换分析器或源生成器后）可能拿到旧缓存；若出现“清理后正常”的症状，先运行 `dotnet build-server shutdown`，再构建。
- **诊断更难**：编译器、分析器与源生成器在独立进程中运行，部分堆栈、异常和诊断可能延迟或不在当前进程里。
- **CI 确定性**：CI 通常每次全新环境且只构建一次，共享服务的收益有限，也可能让“卡住/不退出”的判断更复杂；需要时可在该次命令显式关闭服务（`--disable-build-servers -p:UseSharedCompilation=false`；MSBuild 也可用 `/nr:false` 关闭节点复用），或构建后 `dotnet build-server shutdown`。
- **分析器 / 源生成器**：它们在编译器服务里运行；长期常驻进程如果持有状态，可能带来偶发问题。

不要一概默认关闭。若怀疑构建服务导致了无法用权限、占用解释的写入失败或陈旧缓存，先做只读排查；经用户明确批准后，可对**同一条构建命令**短暂追加：

```bash
dotnet build ... --disable-build-servers -p:UseSharedCompilation=false
```

仍失败就停止并报告，不改权限、不删除文件、不自动终止其它构建进程。若只是清理陈旧构建服务状态，可在确认没有其他构建在运行时再执行 `dotnet build-server shutdown`。

## Sprint 4 Server 平台验证（#48/#98/#181/#99）

`.github/workflows/sprint-4-server-platform.yml` 是 Server-only 的平台验收入口。触发允许 `workflow_dispatch` 与各平台票自己的 feature branch 临时 push（#48：`test/48-windows-dedicated-root`；#98：`test/98-windows-server-e2e`；#181：`test/181-ubuntu-dedicated-root`；#99：`test/99-ubuntu-server-e2e`）；不接 pull_request，也不接 main/集成分支 push。默认分支 `main` 不在本票修改。`workflow_dispatch` 按 `platform` 输入只运行对应 job（windows → #98 的 `windows-server-e2e`；ubuntu → #99 的 `ubuntu-server-e2e`）；#48 的 `windows-server` 与 #181 的 `ubuntu-server` job 只在各自 feature branch 的 push 时运行；所有 job 的 ref 子句都限定为 `push`。

手动触发（workflow 已位于默认分支时）或对应 feature branch push 后：

```text
# #48：Process 9999 / Dedicated 平台证据
python SpintTest/server-platform/Sprint-4/run.py --platform windows --configuration Debug
# #98：默认 Process 1 的 #32 Server E2E 平台证据
python SpintTest/server-platform/Sprint-4/server_e2e.py --configuration Debug
# #181：Ubuntu 上 Process 9999 / Dedicated 平台证据
python SpintTest/server-platform/Sprint-4/run.py --platform ubuntu --configuration Debug
# #99：Ubuntu 默认 Process 1 的 #32 Server E2E 平台证据
python SpintTest/server-platform/Sprint-4/server_e2e.py --platform ubuntu --configuration Debug
```

#98 的 `windows-server-e2e` job 在运行证据入口前先执行 `SpintTest/server-platform/Sprint-4` 与 `Bliss.UnitTest/Bliss.ServerE2ETest` 的 Python 自测（`python -m unittest discover -s ... -p "test_*.py"`），并把两套自测日志保存到 artifact 的 `self-tests/` 下；Windows 上期望分别为 35 tests OK 与 21 tests OK（skipped=2，两个 POSIX-only signal 用例被 skip）。#48 的 `windows-server` job 保留既有自测步骤（输出在 job 控制台）。#48 runner 在 GitHub-hosted Windows Server x64 上依次做：Luban 配置再生成（只接受已评审的换行基线并 restore）、Server 构建、analyzer/unit/GameplayIntegration 定向测试（TRX）、Process 9999 的真实 Server E2E（3 个真实进程用例与 2 个 in-process readiness helper 分开计数）、stop（先见 `Server Init Success`，再发 Windows `CTRL_BREAK_EVENT`，外部 signal→exit 须 ≤5000ms、exit 0）、fatal（先断言独占 UDP 绑定，再验证 `SocketException (10048)`、无 Ready、exit≠0）和 MainThread/Dedicated benchmark。结果写到 `LocalArtifacts/server-platform-sprint4/<UTC>-<nonce>/summary.json`、`summary.md`、NUnit/TRX 与日志，并由 workflow 上传 artifact。Windows 结果不能由 macOS/Ubuntu 结果替代。

#98 的 `server_e2e.py` 不传 process/zone/valid-map 参数，直接运行现有 `Bliss.UnitTest/Bliss.ServerE2ETest/run.py` 的默认 Process 1 / zone 1 / valid map 5 契约；wrapper 校验 NUnit 5/5（3 real + 2 in-process readiness）、`environment.json`（`server_process_id=1`、`run_status=passed`、`capture_status=complete`、`build_configuration` 一致）、生命周期（唯一 `server_started` + `readiness_succeeded`）、`server.log` 的就绪行与 `Process:1`，输出写到 `LocalArtifacts/server-platform-sprint4/<UTC>-server-e2e-<nonce>/`。workflow 上传 artifact `sprint4-windows-e2e-<run_id>-<run_attempt>`（含 evidence、两套自测日志与 summary）。#98 workflow 不在默认分支，`workflow_dispatch` 仅做静态触发核对，证据运行来自 feature branch push；Windows 结果不能由 macOS/Ubuntu 结果替代。

#181 的 `ubuntu-server` job 只在 push 到 `test/181-ubuntu-dedicated-root` 时运行（`workflow_dispatch platform=ubuntu` 归 #99），使用 `ubuntu-latest`、Python 3.11、`setup-dotnet` 安装 8.0.x（`dotnet --version` 实际解析值记录在 summary）；若 runner 未带 `lsof` 则条件安装（#32 端口预检依赖）。运行上面 `--platform ubuntu` 入口前先跑两套 Python 自测（Ubuntu 上期望 Sprint-4 `Ran 35 tests` + `OK`、Server E2E `Ran 21 tests` + `OK`，Linux 上 0 skip），日志存入 artifact 的 `self-tests/`。入口执行 Luban 配置再生成、构建、analyzer/unit/GameplayIntegration 定向测试、Process 9999 真实 E2E（3 real + 2 in-process readiness）、`SIGTERM` 有界 stop（Ready 后发到 owned 进程组，exit 0、≤5000ms，禁止 shutdown 超时/迟到 fatal 文本）、fatal（有序 `SocketException (98): Address already in use`、无 Ready、exit≠0）与 MainThread/Dedicated benchmark（Linux CPU 描述取 `/proc/cpuinfo` 的 `model name`/`Hardware`，与 manifest 同口径后才 measured）。summary 保留 `issue: 48` 兼容 schema，记录 `platform: ubuntu`、`source_issue: 48`、`acceptance_issue: 181`；artifact 为 `sprint4-ubuntu-<run_id>-<run_attempt>`。`workflow_dispatch` 因 workflow 不在默认分支仅静态核对，Ubuntu 证据运行来自 feature branch push；Windows/macOS 结果不能替代 Ubuntu 证据。

#99 的 `ubuntu-server-e2e` job 使用 `ubuntu-latest`、Python 3.11、`setup-dotnet` 安装 8.0.x，必要时条件安装 `lsof`。运行上面 `--platform ubuntu` 的 `server_e2e.py` 入口前先跑两套 Python 自测（Ubuntu 上期望 Sprint-4 `Ran 35 tests` + `OK`、Server E2E `Ran 21 tests` + `OK`，Linux 上 0 skip），日志存入 artifact 的 `self-tests/`。wrapper 不传 process/zone/valid-map，运行 #32 的默认 Process 1 / zone 1 / valid map 5 契约；校验 NUnit 5/5（3 real + 2 in-process readiness）、`environment.json`（`server_process_id=1`、`run_status=passed`、`capture_status=complete`、`build_configuration` 一致、`os` 以 Linux 开头）、runner 的 `RUNNER_OS` 与平台一致（若存在）、生命周期、`server.log` 就绪与 `Process:1`。summary 记录 `platform: ubuntu`、`issue: 98` 兼容 schema、`source_issue: 98`、`acceptance_issue: 99`、commit、run URL、runner/OS/架构/.NET/Unity.Mathematics、`lsof` 路径/版本、命令/退出码/计数；artifact 为 `sprint4-ubuntu-e2e-<run_id>-<run_attempt>`。`workflow_dispatch platform=ubuntu` 归本 job；#181 `ubuntu-server` 仅保留 push 入口。`workflow_dispatch` 因 workflow 不在默认分支仅静态核对；Windows/macOS 结果不能替代 Ubuntu 证据。

## 测试节奏

红绿阶段只跑受影响的测试，收尾再跑全量：

1. **定向**：按 fixture 过滤，例如 `--filter "FullyQualifiedName~RootSchedulingTests"`；每次修复后重跑同一过滤，不跑整套。
2. **全量**：提交或交接前跑一次完整套件（或 `bash Tools/CodeReview/check-local.sh`）；定向结果不能替代全量结论。
3. **夹具**：新测试构造 Root 必须走 `IntegrationRootTestHelper.createManualRoot` 或 `RootTestHelper.createManualRoot`；直接构造未绑定 owner 的 Root 视为夹具缺陷，先修夹具。
4. **归因**：大量测试出现同一失败时，先按根因归并夹具、环境与产品问题，再决定改哪里；不要先改产品代码迁就夹具。
5. **证据**：过滤后 0 个测试不算通过；报告写明实际过滤条件、执行的用例数和失败根因。

## 现有组合检查

单元与集成测试工程均链接 `Bliss.UnitTest/RootTestHelper.cs`。`RootTestHelper.createManualRoot` 共用手工 Root 构造、当前线程 owner 绑定及构造失败清理；不注册 RootManager/scheduler，不运行 Init，也不改变 Ready gate。单元测试直接调用该方法，集成测试经 `IntegrationRootTestHelper.createManualRoot` 转发；更新和释放仍由调用者在同一线程执行。

macOS / Linux 或具备相应工具的 Bash 环境已有组合入口；从仓库根目录执行：

```bash
bash Tools/CodeReview/check-local.sh
```

从其他目录调用时使用脚本绝对路径；脚本启动后会自行定位根目录。脚本要求 Python 3、.NET SDK，以及与 `packages-lock.json` 版本匹配且唯一的本地 Unity.Mathematics 缓存。它依次运行 Environment、Workflow、CodeReview 和 ProjectChecks Python 工具测试、Server Debug 构建、分析器测试、单元测试、GameplayIntegration 测试、基准构建和基准测试；任一步失败即非零退出。它不运行 Unity Editor、真实 Server 子进程或客户端联调。Windows 可逐条运行上述 `dotnet` 命令；不要将 Bash 入口的本机结果当作 Windows 验收。

组合检查已覆盖的命令无需在代码未变化时重复执行。CI 另包含 Release 构建和分析器 DLL 校验，以工作流文件为准。

## 真实进程与端到端边界

独立 `Bliss.ServerE2ETest` 通过 `python3 Bliss.UnitTest/Bliss.ServerE2ETest/run.py --configuration Debug` 显式运行：入口先构建 `Server/Server.sln`，再以本次构建的 Process 1 Server 执行 NUnit 组并校验报告和证据。结果写入新的 `Bliss.UnitTest/Bliss.ServerE2ETest/TestResults/` 子目录；Server E2E 的已验收平台为 macOS Apple Silicon；Windows Server x64 由 #98 验收（见上节）。GameplayIntegration 是进程内测试，不能替代真实进程启动、网络业务或进程退出码验证。

Process 9999 / Dedicated-only 的 Sprint-3 入口为：
`python3 SpintTest/root-scheduling/Sprint-3/run.py --editor "$UNITY_EDITOR"`（默认 Debug 构建）。它验证现有 Process 9999 的 5 个测试 Root 全为 `DedicatedThread` 且 Process 1 默认行仍为 `MainThread`（不改配置），调用 `Bliss.ServerE2ETest/run.py` 的真实子进程组（`--process-id 9999 --zone 9999 --valid-map-id 10` 仅是测试参数；默认仍是 Process 1），并另做 owned-port Dedicated Root 初始化 fatal、SIGTERM 有界 stop、Unity Editor 编译、完整 EditMode 及同 workload 的 MainThread/DedicatedThread 基准。输出在新建的 `LocalArtifacts/root-scheduling-sprint3/<UTC-nonce>/`，benchmark manifest 在 `BlissBenchMark/artifacts/<run-id>/`；任一阶段失败、超时、报告缺失/过期或 manifest 不完整均非零退出。该入口不改变生产默认行、不启用自动配置切换、不覆盖 Windows/Ubuntu 或 CI。

每次运行还保存 `server-lifecycle.jsonl` 与 `client-protocol-events.jsonl`。客户端事件记录请求、两条迁移推送和 RPC 完成的序号、UTC 时间戳及进程内单调耗时，供排查客户端观察到的先后顺序；时间戳是诊断证据，不单独证明跨进程因果顺序。Runner 校验客户端事件日志格式及关键事件完整性。

有效进图用例以本次 `server.log` 中同一单位、同一地图的记录验证 Map 迁移完成先于 Gate 处理完成；Gate 处理器返回后才发送成功 `G2C_EnterMap`。客户端必须收到该成功响应和对应的 `M2C_ChangeMap`、`M2C_CreateMyUnit`，但不要求响应与推送的相对接收顺序。

Runner 拒绝已有的报告路径、符号链接，以及文件时间或 NUnit `start-time` 早于本次测试的报告；不会删除旧结果。

任务确需真实启动时，先确认当前 Server 输出布局、`Bin/` 工作目录、`ServerRes/` 资源和配置端口，再确定启动参数与观察期限。使用本次构建产物；只管理本次启动的子进程，端口冲突明确失败，不关闭其他实例或改写开发配置。以本次实时日志中的就绪信号及对应业务断言为依据，启动失败、提前退出、超时分别记录，不能把“进程存活”当作业务就绪。

完成后核对工作区，报告实际验证层级、平台和未覆盖项；不要提交测试产物或共享日志。
