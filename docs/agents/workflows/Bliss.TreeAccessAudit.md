# 树访问约束审计

从仓库根运行（需要 .NET 8 SDK；Server 项目应已按本地开发流程还原依赖）：

```bash
dotnet run --project Tools/TreeAccessAudit/TreeAccessAudit.csproj -- --root . --format json
dotnet run --project Tools/TreeAccessAudit/TreeAccessAudit.csproj -- --root . --format text
dotnet test Tools/TreeAccessAudit/TreeAccessAudit.Tests/TreeAccessAudit.Tests.csproj --configuration Debug
```

默认报告退出 `0`。显式加 `--fail-on-uncovered` 时，有开放、不可判定或拒绝的调用点才退出 `1`；参数无效或必需扫描失败退出 `2`，错误写入 stderr。不接入强制 CI 或调度。

需将 stdout 直接交给 JSON 解析器时，先构建工具，再给 `dotnet run` 加 `--no-build`，避免 SDK 将构建警告混入报告。

## 报告字段（`schemaVersion: 1`）

- `targetTypes`：有可判定树访问的目标类型，也是类型分母；只有声明、没有访问的类型及仅有不可判定的目标不计入。
- `declaredConstraints`：源码直接应用的属性；条目为 `target`、`attribute`、`access`（位掩码 `1` 读、`2` 写、`3` 两者）、`callers`（调用方类型名，可为空）。#87 判定调用时仍按其继承规则合并有效声明。
- `coveredAccesses`：已有约束并获允许；`openAccesses`：该关系未声明约束；`deniedAccesses`：有约束但判定拒绝；`unresolvedAccesses`：目标或路径无法判定，不算已覆盖。
- 调用点条目为 `path`（根相对）、`line`、`column`（从 1 起）、`target`、`attribute`（完整属性名，表示关系）、`operation`（`Read` 或 `Mutate`）、`reason`（可判定时为 `null`）。共享源码同一位置和操作不重复统计；编译上下文发生冲突时记 `context_conflict`，不猜目标。
- `summary`：目标、声明和四类调用点的数量；`scanWarnings`：`{ code, message }` 数组，记录扫描缺口或空报告原因。

以项目编译项为准，测试、第三方、生成文件和工具不参与统计。只有属性定义而没有实际应用时，覆盖数组为空。**空报告不代表没有开放访问**；当前仓库的测试标注不改变生产报告。空目录也输出同样的 schema。

以 `Server/Server.sln` 或 `Unity/Assets/Scripts` 识别 Bliss checkout；必须能加载 Server 生产项目。没有 `Unity/Unity.sln` 时不扫描 Unity 专属上下文，继续分析 Server 可绑定的共享源码，并发出 `unity_project_context_missing`，默认仍退出 `0`。项目或编译诊断会作为警告显示，结果只包含成功绑定的调用，不能作为完整仓库覆盖证据；无法打开必需解决方案或未加载任何生产上下文则退出 `2`。

通过基类、抽象类、接口或受约束泛型参数的访问保守记为 `non_concrete_target`，即使 #87 对接口静态类型本身仍执行诊断。运行时 `Type` 重载记为 `runtime_type`。`reflection` 只识别能从 `typeof` 与常量成员名绑定到树 API 的反射查找，不追踪任意反射或运行时数据流。审计不改变编译器诊断，也不是运行时权限检查。

## 默认封闭就绪清单

- 生产树访问均有显式约束或书面例外。
- 未知访问、扫描缺口和拒绝项均已调查处理，生产代码无剩余未覆盖访问。
- 分析器和审计回归测试通过，用户另行明确批准切换。

工具不写源码或属性，不设置调度，也不按百分比自动切换默认封闭。
