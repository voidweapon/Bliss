# Unity 客户端工程处理与编译排错

新会话先按 [会话启动流程](Bliss.AgentSessionStartup.md)定位仓库；下列命令从仓库根目录执行。共享源码修改同时使用 [Server 验证入口](Bliss.ServerValidationWorkflow.md)。

## 工程与源码位置

- 客户端 Unity 工程位于仓库根目录的 `Unity/`；使用 `Unity/ProjectSettings/ProjectVersion.txt` 中指定的 Editor 版本。
- 客户端与服务端共用的 Model、Logic 源码分别放在 `Unity/Assets/Scripts/Model/Shard/` 和 `Unity/Assets/Scripts/Logic/Shard/`。服务端对应的 `.csproj` 直接链接这些文件；修改共用逻辑应修改这里的实际源码，并验证两端编译，不要只修改某一端生成的工程文件。
- 客户端专用视图逻辑位于 `Unity/Assets/Scripts/ViewLogic/`，服务端专用逻辑位于 `Server/` 对应程序集目录。处理源码时遵循程序集边界。
- 客户端 EditMode 与协议模拟 PlayMode 已有命令入口，见下文；实施状态、平台记录和真实 Server 联调的后续范围见 [客户端测试计划](../../plans/Bliss.UnityTestEnvironmentPlan.md)。

## 用 Unity CLI 获取编译错误

Unity 生成的 `Unity/*.csproj` 和 `Unity/*.sln` 被仓库忽略，源文件清单可能过期；单独运行 `dotnet build` 的缺失类型错误不一定代表 Unity Editor 的实际编译结果。优先使用项目指定版本的 Unity Editor 编译脚本，并根据实际错误修复源码，而不是提交或长期手改生成的项目文件。

从仓库根目录执行以下命令，先确认项目版本、已安装 Editor 和是否已有 Editor 打开该工程：

```bash
cat Unity/ProjectSettings/ProjectVersion.txt
unity editors --installed --format json
unity editors running --format json
unity status --project-path "$PWD/Unity" --format json
```

### 已有可连接的 Editor

工程已有可连接的 Editor 且安装了 Pipeline 包时，先读取控制台状态并保存返回的 cursor，再编译并检查结束状态：

```bash
unity command console status --project-path "$PWD/Unity" --caller plugin --skill unity-cli --format json
unity recompile --project-path "$PWD/Unity" --timeout 120 --format json
unity command console status --project-path "$PWD/Unity" --caller plugin --skill unity-cli --format json
```

有错误时，使用开始时返回的 cursor 替换下例 `<cursor>`，读取本次操作产生的错误；保留原控制台，不清空用户日志：

```bash
unity command console get --project-path "$PWD/Unity" --caller plugin --skill unity-cli --format json -- --since "<cursor>" --level error
```

`unity recompile` 依赖运行中的 Editor；Editor 在 Safe Mode、Pipeline 不可用或无法连接时，不能把连接失败视为编译成功。`unity status` 没有可连接实例也不代表没有 Editor 占用工程，应结合 `unity editors running` 判断。已有 Editor 但不可连接时，报告实际状态并保留现场；不要为了运行批处理关闭其他人的 Editor、重复启动同一工程或自动安装 Pipeline。

### 没有 Editor 占用工程

若工程未被其他 Editor 打开，可在仓库根目录用批处理启动项目指定版本的 Editor，日志写入当前 worktree 的 `LocalArtifacts/unity/`：

```bash
mkdir -p LocalArtifacts/unity
unity run "$PWD/Unity" --timeout 600 \
  --log-file "$PWD/LocalArtifacts/unity/compile.log" --no-tail --format json -- -nographics
```

该命令会启动 Editor 并导入项目、编译脚本；检查命令结果及 Editor 日志中的编译错误，逐批修复后重新运行。`unity run` 自行管理 `-batchmode`、`-quit` 和 `-projectPath`，不要通过 `--` 重复传入。若 Editor 未安装、许可不可用或命令超时，应报告实际阻碍；不要自动安装 Editor、修改许可或提交日志。批处理编译通过不等于已验证 Player 构建、场景切换或运行时行为。

上例是 macOS / Linux 的日志路径；Windows 使用当前 worktree 的 `LocalArtifacts\unity\compile.log`。并行会话使用各 worktree 自己的 `LocalArtifacts/unity/` 并在同一 worktree 内选择不同文件名，不要写到 `Logs/` 或 worktree 外。批处理退出后没有实时控制台可查询，以本次 Editor 日志为依据，不把“未读取实时控制台”表述为 CLI 不具备该能力。

### 隔离 worktree 的预检

在 `git worktree` 建立的独立工作副本中，`Unity/` 是另一条绝对项目路径，主工作区已打开的 Editor 不会注册到这个路径下。`unity status --project-path "$PWD/Unity"` 返回 `STATUS_NO_INSTANCES` 时，先用 `unity editors running --format json` 确认；若确实没有 Editor 为这个 worktree 的工程运行，不要把该结果当作环境故障，也不要把 `--project-path` 指向主工作区的 `Unity/`。

- 默认按上一节「没有 Editor 占用工程」运行 `unity run "$PWD/Unity" ...`。首次会为该 worktree 导入 `Library`，用 600 秒超时，并把日志写到当前 worktree 的 `LocalArtifacts/unity/`。`unity run` 的返回和日志作为本次 Unity 编译证据；它不会留下可连接的 Editor，也不证明 PlayMode、Player 或运行时行为。
- 只有票面验收明确要求 `unity recompile` 时，才在这个 worktree 用项目匹配版本的 Editor 单独打开工程：`unity open "$PWD/Unity" --until-ready --timeout 600`；随后用 `unity status --project-path "$PWD/Unity" --format json` 确认实例出现，再执行 `unity recompile`。每个 worktree 各占一个 Editor 实例，不要重复启动同一个工程，也不要关闭或抢占他人的 Editor。
- Editor 未安装、许可不可用或 `unity run` 超时：按票面把对应验收记为 blocked/unverified 并写明实际原因；不要用 dotnet 构建替代 Unity 编译。
- 新建 worktree 没有 Git 忽略的 `Unity/Assets/Res/Code/`。在生产 Init/PlayMode 前按下一节「Worktree 首次运行缺少 Unity/Assets/Res/Code 的 DLL」用当前源码生成，不要从主工作区或其他 worktree 复制。

### Worktree 首次运行缺少 Unity/Assets/Res/Code 的 DLL

症状：在新建 worktree 首次执行生产 Init/PlayMode（例如 Sprint-2 真实联调）时，预检或加载报以下文件缺失：

```text
Unity/Assets/Res/Code/Bliss.Model.dll.bytes
Unity/Assets/Res/Code/Bliss.Logic.dll.bytes
Unity/Assets/Res/Code/Bliss.ViewModel.dll.bytes
Unity/Assets/Res/Code/Bliss.ViewLogic.dll.bytes
```

`Unity/Assets/Res/Code` 被根 `.gitignore` 整目录忽略，所以新建 worktree 不会带着这些文件。它们必须在**当前 worktree**中按当前源码和当前目标重新生成，不能从主工作区或其他 worktree 复制。

生成入口是 `Bliss.BuildTools.BuildEditor.BuildGameplayDLL`（Unity 菜单 `Tools/Bliss/Build/2.Build Gameplay DLL`）。它调用 `AssemblyTool.MenuItemOfCompile()`，实际编译当前工程的 Player 脚本，并清理、重新写入 `Assets/Res/Code` 下四个程序集的 `.dll.bytes` 和 `.pdb.bytes`（Unity 随后还会生成对应 `.meta`）。

修复步骤：

1. 退出当前 worktree 的 Play Mode，确认没有其他 Unity Editor 正在打开该 worktree 的 `Unity/` 工程。
2. 在当前 worktree 根目录运行（日志放 `LocalArtifacts/unity/`；`unity run` 自行管理 `-batchmode`、`-quit` 和 `-projectPath`，不要重复传入）：

   ```bash
   mkdir -p LocalArtifacts/unity
   unity run "$PWD/Unity" --timeout 900 \
     --log-file "$PWD/LocalArtifacts/unity/build-gameplay-dll.log" --no-tail --format json -- \
     -executeMethod Bliss.BuildTools.BuildEditor.BuildGameplayDLL -nographics
   ```

3. 命令必须成功退出，且本次日志中应出现 `Compile Finish!`。然后确认当前 worktree 的 `Unity/Assets/Res/Code/` 中四个 `.dll.bytes` 及对应 `.pdb.bytes` 已生成，再重跑原来的预检或 PlayMode 入口。
4. 如果该 worktree 的 Editor 已经打开，也可在 Editor 中执行菜单 `Tools/Bliss/Build/2.Build Gameplay DLL`（同一实现），等待编译和资源导入完成后再重跑测试。

注意：

- 这些文件是当前编译产物，已被 Git 忽略；不要 `git add`、提交，也不要删除 `.gitignore` 规则。
- 不要用主 worktree 的 `Res/Code` 内容覆盖当前 worktree，也不要假设旧 DLL 可用。源码、宏定义、激活的 Build Target 或构建配置不同都会导致二进制不一致。
- `BuildGameplayDLL` 只处理四个 gameplay 程序集；`Assets/Res/AotCode` 属于 HybridCLR AOT 产物，由单独的 `BuildHybridCLR_AOT_DLL` 入口生成。若 AOT 缺失或 HybridCLR 未初始化，按该入口的门禁另行处理并报告，不要为绕过错误自动执行 Installer。
- 执行后检查 `git status`：`Unity/Assets/Res/Code` 应继续被忽略；若出现额外未跟踪文件，先确认是否属于当前任务的受控范围。
- 如果 Server 构建报 `CS0246` 且提示缺少 `Unity.Mathematics` 类型，这是另一个新 worktree 首次导入问题，按 [Server 验证流程的 Unity.Mathematics 排错](Bliss.ServerValidationWorkflow.md#隔离-worktree-缺少-unitymathematics-包) 处理。

## 客户端测试入口

使用 Python 3.8 及以上版本，显式传入与项目版本匹配的 Editor **可执行文件**，不是 `.app` 目录。以下为 macOS 示例，替换为本机安装位置；Windows 调用方式见 [客户端测试计划](../../plans/Bliss.UnityTestEnvironmentPlan.md)。

```bash
# 客户端独有纯逻辑：完整 EditMode
python3 Unity/Tests/run_editmode_tests.py --editor "/Applications/Unity/Unity-6000.3.6f1/Unity.app/Contents/MacOS/Unity"

# 客户端登录协议：fake Realm/Gate 的 PlayMode
python3 Unity/Tests/run_protocol_playmode_tests.py --editor "/Applications/Unity/Unity-6000.3.6f1/Unity.app/Contents/MacOS/Unity"

# 生产 Init + 真实 Server（macOS Apple Silicon）
python3 SpintTest/real-server-login/Sprint-2/run.py --editor "/Applications/Unity/Unity-6000.3.6f1/Unity.app/Contents/MacOS/Unity" --confirm-resource-compatibility
```

两个命令分别运行，按任务选择；需要两组时串行执行。运行前确认没有其他 Editor 打开同一工程；协议组还要求 Realm UDP `127.0.0.1:30300` 空闲。共享逻辑仍由 `Bliss.UnitTest/` 测试覆盖。

独立协议 PlayMode 入口默认等待 600 秒，可用 `--timeout` 覆盖。

**PlayMode 验收口径（用户确认，2026-12-23）：** 批处理 PlayMode 的结果与在 Unity Editor Test Runner 中手动运行的结果等效，二者均可作为验收证据。项目验收优先使用批处理 PlayMode，而不是 Editor Test Runner 手动运行；批处理通过后无需再手动运行一次。Editor Test Runner 手动运行只作为等效的手动入口，适用于调试或批处理入口不可用时的验收。

两个入口分别覆盖 `Unity/TestResults/EditMode/` 和 `Unity/TestResults/ProtocolPlayMode/` 中的 `results.xml`、`editor.log`。它们校验退出码、报告中的实际执行结果和必需测试；缺失、失败、跳过或超时均非零退出。命令带有禁用 Burst 编译参数，因此不验证 Burst 编译行为。Editor Test Runner 保留为等效的手动入口，可用于手动调试或批处理不可用时的验收，但不能与命令入口同时占用同一工程。

使用 Editor Test Runner 手动运行作为验收证据时，必须执行同一测试程序集、同一组必需用例和同一目标平台，并记录实际范围、Unity 版本、结果与 Editor 日志；不能与批处理入口同时占用同一工程。

协议模拟不加载生产 `Init`，也不启动真实 Server；需要真实联调时使用 Sprint-2 入口。历史测试数量和其他平台通过记录不作为本次执行结果。
Sprint-2 默认依次运行协议组与真实 Server 组；`--group protocol`、`--group real-server` 可单独运行。该入口只覆盖 macOS Apple Silicon，不配置 CI；资源版本兼容性未验证，需使用交互确认或 `--confirm-resource-compatibility`。协议结果保存在 `Unity/TestResults/ProtocolPlayMode/`；每次真实组运行在 `Unity/TestResults/RealServerLogin/<UTC timestamp>-<nonce>/` 新建目录，保存 NUnit XML、Editor/Server/runner 日志及 `environment.json`。

## Player 构建入口

用户要求 Player 构建时，先确定目标平台、已有 Build Profile 或生产构建方法及输出位置；不要以 `dotnet build Unity/Unity.sln` 或脚本编译代替。通过 `unity build "$PWD/Unity" --list-profiles --format json` 查看已有 profile，使用当前 CLI 的 `unity build --help` 核对选项。

确认目标后可按 CLI 的 profile 入口执行，以下占位符须替换；输出与日志选择当前 worktree 的 `LocalArtifacts/unity/player/` 下本次专用、不会覆盖现有产物的位置：

```bash
mkdir -p LocalArtifacts/unity/player
unity build "$PWD/Unity" --profile "<已确认的 profile 名称或路径>" \
  --output "$PWD/LocalArtifacts/unity/player/<target>" \
  --log-file "$PWD/LocalArtifacts/unity/player/build-<target>.log" \
  --timeout 900 --no-tail --format json
```

没有适用 profile 时，根据已确认目标选择 CLI 的 `--target` 或现有 `--execute-method`；不要为获得绿色结果擅自创建 profile 或改变场景、资源、平台设置。检查 CLI 构建判定、Editor 日志及本次产物；Player 构建成功仍不代表启动、场景切换或运行时行为通过。已有 Editor 时同样保留起始控制台 cursor 并检查结束状态，超时或断连后先确认构建状态再决定是否重试。

## 本次问题的处理

Issue #8 的客户端编译先后暴露了以下问题，已在 `60d94ea` 中修复：

- `ResourcesLoaderComponentSystems.cs` 中 Unity 和 YooAsset 都定义了 `SceneHandle`，使用类型别名明确指定 `YooAsset.SceneHandle`。
- LevelScene 光照快照使用的 `SphericalHarmonicsL2` 位于 `UnityEngine.Rendering`，需要导入该命名空间。
- LevelScene 客户端事件处理器调用资源加载扩展方法，需要导入其所在的 `Bliss.ViewLogic` 命名空间。

两处初始错误修复后重新编译，才暴露扩展方法的后续错误，因此应持续编译直至没有脚本错误。此次 Unity CLI 批处理编译成功；日志仍提示许可访问令牌更新失败，未验证客户端运行时。

## 生成文件与提交

- Unity 资源的 `.meta` 文件需要与对应资源一起提交，以保持资源 GUID 稳定；仓库并未全局忽略 `*.meta`，但 `.gitignore` 仍针对部分生成文件及目录设置了例外。Unity 生成的项目文件、UnitTest `TestResults` 和 BenchmarkDotNet 结果目录不应提交；检查 `git status` 和暂存内容，确认提交范围。
- Unity 编译、导入可能生成或修改本地文件；运行前后检查工作区，保留他人已有变更，不要随意删除或覆盖。
- `Unity/Assets/CodeAnalyzer/Bliss.ProjectRule.dll` 是仓库中的分析器 DLL，不应与测试或基准结果混淆；如需随源码提交其更新，先检查变更并在提交范围中明确列出。
- 修改完成后展示变更和拟提交的 Summary、Description，取得用户明确批准后才创建 commit；若任务关联 issue，提交信息应引用对应编号。
