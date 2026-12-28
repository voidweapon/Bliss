# Unity 客户端自动化测试环境构建计划

> **2026-12-27 范围更新**：用户确认 Unity 客户端跨平台验证移出 #27。原 #98 的 Windows PlayMode/真实登录与 #48 的 Unity Editor/EditMode 要求由 #182 跟踪；本文中“Windows 归 #98”等表述为原始记录，不再属于 #27 当前验收。Linux 不是 Unity 客户端目标系统。

## 状态与目标

本计划记录已确认的第一阶段方案。目标是在 `Unity/` 客户端建立可离线、无需启动服务器的自动化测试环境，先覆盖客户端独有的纯逻辑。

- 客户端与服务器共享的代码由 `Bliss.UnitTest/` 下的独立测试工程覆盖。
- 客户端独有功能使用 Unity Test Framework 的 EditMode 和 PlayMode 测试；第一阶段只建设 EditMode，PlayMode 留待后续阶段。
- 第一阶段不配置 CI，也不处理客户端与服务器联调。

## 现有基础

- Unity 工程版本以 `Unity/ProjectSettings/ProjectVersion.txt` 为准；`Unity/Packages/manifest.json` 已声明 Unity Test Framework。
- `Unity/Assets/Scripts/Tests/Bliss.UnityTests.asmdef` 是仅在 Editor 平台使用的现有测试程序集，并已引用客户端的 `Bliss.Unity` 程序集。
- `Unity/Assets/Scripts/Tests/MemoryPack_Tests.cs` 包含已有测试。第一阶段保留它们，不迁移或删除；默认运行全部 EditMode 测试时也应执行这些测试。
- `ReferenceCollectorDataComparer` 位于 `Unity/Assets/Scripts/Unity/ReferenceCollector.cs`，按 `StringComparison.Ordinal` 比较数据的 `key`，适合作为首个客户端独有纯逻辑测试对象。

现有配置和测试的实际运行状态尚未验证，实施时应先确认测试能被 Unity 发现和执行，不能将已有程序集或依赖声明视为运行成功的证明。

## 第一阶段实施步骤

1. 沿用现有 `Bliss.UnityTests` 测试程序集，在其测试目录内新增 `ReferenceCollectorDataComparer` 的 EditMode 测试。验证小于、大于、相等及大小写敏感的序数比较，并覆盖空字符串等边界；断言比较结果的符号而非假设具体非零值。测试不依赖场景、服务器或网络。
2. 提供 macOS 和 Windows 命令行脚本，调用者显式传入与项目版本匹配的 Unity Editor 可执行文件路径。脚本默认对 `Unity/` 工程运行全部 EditMode 测试，不自动安装 Editor 或修改许可证；同时保留通过 Unity Editor 的 Test Runner 运行测试的方式。
3. 将 NUnit XML 结果与 Editor 日志写入 `Unity/` 下的 Git 忽略专用目录，使用固定文件名，每次运行覆盖上一次结果。实施时确定目录和脚本文件名，并配置 `.gitignore`；不提交测试结果或日志。
4. 脚本正确处理包含空格的路径，检查必要输入和输出目录，返回非零状态以报告测试失败、Editor 启动失败或没有有效结果等异常。避免把上一次运行残留的 XML 当成本次成功的结果；项目已被其他 Editor 打开、许可证不可用或编译失败时，保留诊断信息并明确报告，不关闭其他人的 Editor。
5. 补充使用说明，说明 Editor Test Runner 操作、两平台脚本的调用方式、Editor 路径要求、结果位置和常见失败处理。脚本及配置的具体路径在实施时确定，避免把尚不存在的命令当成现有功能。

## 验收标准

- 在 Unity Editor 的 Test Runner 中能发现并运行新增的比较器测试；测试覆盖上述比较行为，且无需服务器或网络。
- macOS 和 Windows 的脚本均能使用显式提供的 Editor 路径运行全部 EditMode 测试，包括新增测试与保留的历史测试；两平台分别验证，未验证的平台须明确标记。
- 成功运行产生可解析的 NUnit XML 和 Editor 日志，XML 中实际包含新增测试及历史测试的执行结果；测试失败时脚本返回非零状态，启动失败或结果缺失也不能报告成功。
- 连续运行覆盖固定位置的结果与日志；结果目录中的 XML 和日志被 Git 忽略，且不会被提交。
- 使用项目指定的 Unity Editor 版本完成验证；若现有测试、编译、许可证或平台环境阻碍验收，记录具体阻碍，不将编译通过等同于测试通过。

## 后续阶段：客户端 PlayMode 与 Server 联调

本阶段方案已通过讨论确认。#34 的实现范围为 macOS Apple Silicon 的生产启动与真实 Server 联调；Windows Unity 验证已于 2026-12-27 移出 #27（#182），当前不配置 CI。客户端协议模拟组和真实联调组可分别运行，也可由统一入口按顺序组合；这不改变共享代码由 `Bliss.UnitTest/` 覆盖的边界。

Server 进程内业务集成测试和 .NET 驱动的服务端端到端测试（Server E2E）另见 [Server 测试环境计划](Bliss.ServerTestEnvironmentPlan.md)；两类测试与 Unity 客户端联调互为补充，不相互替代。

### 测试组织与范围

- 保留 Editor-only 的 `Bliss.UnityTests` 供 EditMode 测试使用；新增一个独立 PlayMode 测试程序集，通过分类或过滤提供两组各自的运行入口及按顺序运行两组的完整入口。
- PlayMode 测试分为两组：
  - **客户端协议模拟测试**：使用轻量测试专用 bootstrap 初始化真实客户端登录所需组件和 Root，由测试驱动器推进 World；夹具管理本机 fake Realm/Gate，通过客户端现有网络路径测试完整登录握手。覆盖成功和至少一条可控的拒绝/失败路径，并验证失败时不建立登录成功状态。当前不增加可注入的 transport/session 抽象。
  - **客户端与 Server 真实联调测试**：加载生产 `Init` 场景，经过生产资源加载和客户端框架初始化后，由生产 `Init` 驱动 World；连接本机实际 Server，调用 `LoginHelper.Login`，检查登录后的 `ClientSessionComponent`、`Player` 和 `Event_LoginSuccess`。不自动操作登录 UI，首批不包含地图进入和场景切换。
- 两组各自独占客户端 World 生命周期，确保只有对应驱动器更新 World；结束时释放各自的 Session、网络线程和测试创建的对象。遇到已有不兼容的活动 World 时明确失败，不接管或销毁它。
- 当前客户端 Realm 地址与 Server 配置使用固定 loopback 端口。测试运行前检查所需端口；冲突时明确失败且不终止占用端口的其他进程。fake 与真实 Server 使用相同 Realm 端口，因此测试组必须串行执行，暂不支持同机并行运行。
- 当前 Server 登录流程不校验账号密码，Gate 按账号在进程内存中创建玩家。真实 Server 测试使用每次运行生成的合成账号，不使用真实用户凭据。正式认证、账号注册或持久化登录流程实现后，重新设计测试账号准备、清理及成功/拒绝场景。

### 客户端协议模拟组运行方式

使用 Python 3.8 及以上版本，并显式指定与 `Unity/ProjectSettings/ProjectVersion.txt` 一致的 Unity Editor **可执行文件**。不自动安装 Editor 或激活许可证：

```bash
# macOS
python3 Unity/Tests/run_protocol_playmode_tests.py --editor "/Applications/Unity/Hub/Editor/6000.3.6f1/Unity.app/Contents/MacOS/Unity"
```

```powershell
# Windows
py -3 Unity/Tests/run_protocol_playmode_tests.py --editor "C:\Program Files\Unity\Hub\Editor\6000.3.6f1\Editor\Unity.exe"
```

路径仅为示例，应替换为本机安装位置；`--timeout` 可指定测试超时秒数，默认 300 秒。入口先校验 Editor 版本、独占运行锁和 Realm UDP `127.0.0.1:30300`，再以 PlayMode 运行 `ProtocolLoginTests`。端口预检后仍可能发生占用竞争，fake 的实际绑定也会报告失败。不要同时运行真实 Server、另一组协议测试或打开同一工程的其他 Editor；脚本不会关闭它们。

每次运行先清除本组旧结果，输出 `Unity/TestResults/ProtocolPlayMode/results.xml` 和 `editor.log`，该目录不纳入 Git。命令要求 Editor 退出成功，且报告包含所有必需测试、全部通过，缺少结果、跳过、失败、启动失败或超时均返回非零。并发入口无法获得锁时直接失败，不覆盖正在运行的结果。Editor Test Runner 中可在 PlayMode 选择 `Bliss.ProtocolPlayModeTests` 或 `ProtocolLoginTests` 调试；手动运行同样要求端口空闲、没有活动的生产 World。

本组通过 `UdpNetDriver` fake Realm/Gate 和真实客户端 `LoginHelper`、Session、UDP/KCP 网络路径执行登录成功与 Gate 拒绝，不启动生产 `Init` 或真实 Server；另验证已有 World 和端口占用保护，以及登录后 Session 和网络线程释放。测试固定串行，独占测试 World，由测试协程推进。为避开本机 Unity 6000.3.6f1 的 Burst 编译器原生崩溃，命令入口使用 `--burst-disable-compilation`；本组不验证 Burst 编译行为。

### #34 生产启动与真实 Server 入口

macOS Apple Silicon 使用项目指定 Unity Editor 可执行文件运行：

```bash
python3 SpintTest/real-server-login/Sprint-2/run.py \
  --editor "/Applications/Unity/Unity-6000.3.6f1/Unity.app/Contents/MacOS/Unity" \
  --confirm-resource-compatibility
```

默认 `--group all` 先运行协议组，再构建并启动 Server Process 1，等待本次子进程输出 `Server Init Success` 后运行真实登录组。`--group protocol` 和 `--group real-server` 可单独执行；三种模式共享 `Unity/TestResults/ProtocolPlayMode/run.lock`。真实组断言生产 Client scene 已就绪后调用 `LoginHelper.Login`，检查活动 Session、Player 和同一 Client scene 上恰好一次的 `Event_LoginSuccess`；测试自身不驱动 World。

资源版本兼容性当前不可验证。运行前检查所需 prefab、Init scene、BootSetting、Server 配置与场景文件；`environment.json` 记录每项相对路径的 SHA-256、Unity 版本、Server revision、平台及兼容性状态 `unverified`。TTY 输入 `confirm-unverified-resource-compatibility` 或传 `--confirm-resource-compatibility` 才会继续，确认来源也写入记录。

本组通过独立 Unity Editor 进程生成新鲜 NUnit XML 和 Editor 日志；协议结果保存在 Git 忽略的 `Unity/TestResults/ProtocolPlayMode/`。每次真实组运行在 `Unity/TestResults/RealServerLogin/<UTC timestamp>-<nonce>/` 新建目录，保存 `results.xml`、`editor.log`、`server-build.log`、`server.log`、`runner.log` 和 `environment.json`。报告须包含全部必需用例且通过；启动失败且 Unity 尚未生成报告时，写入标明失败阶段的 `NotRun` NUnit 结果。Server 只启动并清理本次 runner 建立的进程组。

**实际验证（2026-11-23）**：macOS arm64 使用 Unity 6000.3.6f1 和当前机器已有许可证，协议组及完整 PlayMode 均为 6 项通过，完整 EditMode 15 项通过；首次尝试未正确禁用 Burst 时 Editor 发生 SIGSEGV，日志定位到 Burst 编译线程，使用正确的双连字符参数后运行通过。Python 运行器测试 7 项通过。当前执行环境为 macOS，无法实际运行 Windows 命令；Windows Editor、许可证和运行结果均尚待在 Windows 机器上验证，不能将 macOS 结果视作 Windows 验收。

### 离线 EditMode 本地运行方式

使用 Python 3.8 或更高版本，并显式指定与 `Unity/ProjectSettings/ProjectVersion.txt` 一致的 Unity Editor 可执行文件：

```bash
# macOS
python3 Unity/Tests/run_editmode_tests.py --editor "/Applications/Unity/Unity-6000.3.6f1/Unity.app/Contents/MacOS/Unity"
./Unity/Tests/run_editmode_tests.sh --editor "/Applications/Unity/Unity-6000.3.6f1/Unity.app/Contents/MacOS/Unity"
```

```powershell
# Windows
py -3 Unity/Tests/run_editmode_tests.py --editor "C:\Program Files\Unity\Hub\Editor\6000.3.6f1\Editor\Unity.exe"
Unity\Tests\run_editmode_tests.bat --editor "C:\Program Files\Unity\Hub\Editor\6000.3.6f1\Editor\Unity.exe"
```

入口默认运行整个 EditMode 平台，不过滤历史测试或新增比较器测试。每次运行先覆盖 `Unity/TestResults/EditMode/results.xml` 和 `editor.log`；该目录已由 Git 忽略。入口校验 Editor 版本、独占运行锁、NUnit XML、必需的新增与历史测试、退出码和日志，不自动安装 Editor、修改许可证或关闭已有 Editor。启动失败、编译失败、超时、缺失报告、失败测试或跳过测试均返回非零状态。

也可以在 Unity Editor 的 Test Runner 中选择 EditMode 和 `Bliss.UnityTests` 手动运行测试。

**实际验证（2026-12-02）**：macOS arm64 使用 Unity 6000.3.6f1 的已安装 CLI，完整 EditMode 套件实际运行并报告 19 项通过；新增 4 项序数比较测试和保留的历史测试均出现在 XML 中。Python 入口测试 5 项通过。Windows 入口尚未在 Windows Editor 和许可证环境中实际运行，因此不能将 macOS 验证视作 Windows 验收。

### 本地运行与进程生命周期

- #34 提供 macOS Apple Silicon 本地入口，使用显式指定的 Unity Editor 路径和项目指定版本；支持单独运行任一组，也支持按顺序运行完整测试。真实联调入口自动构建当前工作区的 .NET 8 Server；Windows Unity 验证已于 2026-12-27 移出 #27（#182）。
- 生产客户端启动所需资源包由开发者预先准备；运行前检查所需资源存在并记录版本或标识，能验证兼容性时进行校验，不能验证时明确提示由开发者确认，不声称已验证资源与当前代码一致。
- 完整入口先在没有实际 Server 监听时运行 fake 协议端点测试；再启动配置中的 Server process 1，等待 `Server Init Success` 初始化信号，并运行真实联调测试。Server 就绪语义见 [Server 测试计划](Bliss.ServerTestEnvironmentPlan.md)。
- 真实联调等待客户端框架、登录所需 Root 和网络组件的可靠就绪条件后才调用登录；若现有启动链缺少可靠信号，实施时增加或暴露该信号。初始化失败或有界等待超时须明确失败并保留 Editor 日志，不以固定延时代替就绪检查。
- 启动器持续读取本次 Server 子进程的 stdout/stderr，将其写入 Unity 测试结果目录；仅从该子进程实时输出识别就绪信号并确认进程存活。运行前清除旧结果，提前退出或信号超时即失败；不修改 NLog 开发配置或清理共享日志。
- Server 尚无专用优雅关闭协议。运行器只跟踪并停止本次启动的 Server 子进程；退出或超时后有界等待，必要时强制停止该子进程，不按进程名清理其他实例。
- Unity Editor Test Runner 可独立手动运行 fake 与真实联调测试：fake 端点测试自行管理端点；手动运行真实联调测试前，开发者需自行启动兼容的本机 Server。批处理入口不可用时手动验收的范围与记录要求见下方“PlayMode 验收入口口径”。完整自动构建、启动、清理流程以本地命令入口为准。
- 协议组输出到 Git 忽略的 `Unity/TestResults/ProtocolPlayMode/`，每次真实组运行则使用 `Unity/TestResults/RealServerLogin/<UTC timestamp>-<nonce>/` 独立目录，避免覆盖先前证据。命令入口运行完两组测试后汇总结果；任何一组失败、启动未就绪、超时或缺少有效报告都返回非零状态，并保留诊断日志。测试结果和日志不提交版本库。

### PlayMode 验收入口口径（用户确认，2026-12-23）

- 批处理 PlayMode 的结果与 Unity Editor Test Runner 手动运行的结果等效，二者均可作为验收证据。
- 项目验收优先使用批处理 PlayMode 入口，而不是 Editor Test Runner 手动运行；批处理通过后，不得再以“未在 Test Runner 手动运行”为由要求重复验收。
- Editor Test Runner 手动运行只作为等效的手动入口，用于调试或批处理入口不可用时的验收；用于验收时须执行同一测试程序集、同一组必需用例和同一目标平台，记录实际范围、Unity 版本、结果及 Editor 日志，且不得与批处理同时占用同一工程。

### 后续阶段验收

- 单独运行协议模拟组可验证成功和拒绝路径；单独运行真实联调组须实际经过生产 `Init` 与资源加载、等待客户端和 Server 就绪并验证登录状态。完整入口按顺序运行两组。
- 资源缺失、可检测到的不兼容、客户端初始化失败或就绪超时须明确失败；无法验证资源版本时保留标识及提示。已有不兼容 World 时不接管或销毁它。
- 每组结束后不残留测试拥有的客户端 Session、网络线程或 fake 端点；本次 Server 日志包含可识别的就绪信号和重要错误，旧结果不能冒充本次输出。

### 后续演进

- **GitHub Actions**：本 Epic 的 #34 macOS 功能验收保持显式手动运行，不新增 CI；Windows Unity 验证已于 2026-12-27 移出 #27（#182），Windows runner 可用不代表 Unity 许可证、席位、测试资源和结果归档已准备。若后续确需自动化，另行规划这些边界后再接入工作流。
- **可并行运行**：为客户端 Realm 地址和 Server 端口增加可配置能力后，再设计动态端口、并发隔离和并行测试。
- **优雅关闭**：为 Server 增加受控关闭方式后，评估替换运行器对子进程的强制清理兜底。
- **认证及更多业务流程**：正式登录认证实现后更新测试账号和失败场景；再按需要扩展至进入地图、场景切换及 UI 自动化。
