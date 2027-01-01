---
status: accepted
date: 2026-12-16
related: "#6, #85, #86, #87, #88, #89"
---

# 实体树与 LevelScene 树的访问约束

## Context

实体树、组件归属、LevelScene 树和场景上下文引用被 Core、Model、Logic 与 Server 广泛访问。现有 `MemberVisibleToAttribute` 只覆盖字段和属性，不能约束 `AddChild`、`AddComponent`、`GetComponent` 等方法调用，也不能表达树关系的读取与变更边界；`ChildOf`/`ComponentOf` 只表达允许挂载的父类型，不表达谁可以访问。树访问入口大多是 public，开发者和 Agent 难以从类型声明直接判断谁可以修改父子、组件或场景关系。

需要在编译期提供一套声明式的访问约束，使越界访问产生可诊断错误，同时让读者只查看类型声明就能理解树访问边界。默认封闭或运行时权限检查会显著增加迁移成本和复杂度，本设计不采用。

## Decision

在 `Bliss.Core` 中定义四个主体侧访问属性：`ParentAccessAttribute`、`ChildrenAccessAttribute`、`ComponentAccessAttribute`、`SceneContextAccessAttribute`，共用 `[Flags] ETreeAccess { Read, Mutate }`。`Read` 与 `Mutate` 相互独立，`Mutate` 不蕴含 `Read`；两者都要时必须写 `Read | Mutate`。四个属性可标注类或接口，允许叠加多个实例，并按基类/接口继承链取并集合并；接口上的声明只在接收者静态类型为该接口（含其派生接口）时生效，不向实现该接口的类传播。声明类型自身始终允许访问自己的树关系，空白名单也不例外。

访问约束采用 opt-in：未声明属性的关系保持开放；某类型为某关系声明属性后，该关系进入白名单，未列出的调用方或未授予的访问被拒绝，空白名单表示拒绝除声明类型自身外的所有调用方。调用方身份取调用点最内层的命名类型，接收者按静态类型判定。分析器在编译期以 Error 报告违规；白名单支持 `SubClassOf<T>` 作为严格子类通配符，复用 `Bliss.Base.SubClassOf<T>`，仅用于访问属性的调用方白名单。

四个关系分别约束：

- Parent：`Parent` getter 为 Read；原 public setter 收窄为 `internal set`，新增 public `SetParent(Entity)` 为 Mutate。`SetParent` 执行原 setter 的全部校验和更新，`SetParent(null)` 仍然拒绝；解除父子仍走 `RemoveChild`。
- Children：`ChildCount`、`GetChild` 和新的只读视图为 Read；`AddChild*`、`RemoveChild` 以及过渡期的旧 `Children` getter 为 Mutate。
- Components：`ComponentCount`、`GetComponent` 和新的只读视图为 Read；`AddComponent*`、`RemoveComponent` 以及过渡期的旧 `Components` getter 为 Mutate。
- SceneContext：`LogicScene`、`Root`、`GameplayWorld` 等场景上下文引用的读取和写入，以及静态 LevelScene 树操作按其锚点参数检查；静态 API 的锚点映射由分析器内置并由测试固定。

`Children`/`Components` 旧 getter 在过渡期按 Mutate 处理；新增 `ReadOnlyChildren`/`ReadOnlyComponents` 提供 Read 访问，只读视图按字典生命周期缓存包装，避免每次获取都创建新对象。

`ChildOf`/`ComponentOf` 是拥有关系约束，与访问约束属于不同维度，在同一分析器批次检查。拥有约束默认开放：未标注的类型不受约束。`ChildOfAttribute` 的构造接受一个或多个父类型，`ChildOf(Type firstParentType, params Type[] otherParentTypes)`；允许多个 `[ChildOf(...)]` 声明叠加，所有父类型列表取并集；不提供无参 `[ChildOf]` 形式。拥有约束在 `AddChild*`、`AddComponent*` 与 `SetParent` 调用处检查，`AddChild*` 内部委托 `SetParent`。运行时 `Type` 重载以及静态类型为基类或接口而无法确定具体子类型的调用，无法静态判定拥有约束，跳过拥有约束检查并记录为已知边界；访问约束检查仍然执行。

提供按需或由 CI 触发的访问审计命令，报告目标类型、已声明约束、仍开放的访问和不可判定访问，不按百分比自动切换默认封闭；切换默认封闭需要满足明确的就绪清单并另行确认。

## Consequences

- 类型声明成为可读的访问契约，Agent 和开发者无需逐个追踪调用点即可理解树访问边界；越界访问在编译期被发现。
- 默认 opt-in，现有代码可以逐步迁移；未声明属性的类型不受影响，也不会产生大量迁移噪音。
- 仅分析静态类型，不提供运行时隔离；通过基类、接口、运行时 `Type` 或反射的访问不能被完整约束。旧 `Children`/`Components` getter 在过渡期会要求变更权限，纯遍历也需要额外授权或改用只读视图。
- 分析器需要维护静态场景 API 的锚点映射，并覆盖访问约束、拥有约束和 `SubClassOf<T>` 匹配；新增公开树访问 API 时需要同步更新映射与测试。
- 只读视图的缓存包装在字典生命周期内增加一个对象，但不增加每次获取视图的分配；如需零分配遍历，后续可以在不改变权限语义的前提下替换实现。

## Alternatives considered

- 引入运行时权限检查：能覆盖动态访问，但需要在热路径上增加状态与检查，与当前仅面向开发和 Agent 理解的目标不符。
- 全局默认封闭：约束更强，但需要一次性标注全部现有实体、组件和场景类型，迁移成本和误报风险过高。
- 使用一个属性的关系枚举而非四个属性：属性数量更少，但属性名可读性和分析器规则边界较弱。
- 每次获取只读视图时新建包装对象：实现简单，但会在频繁遍历时产生不必要的分配。
- 按覆盖率百分比自动切换默认封闭：类型覆盖率不能代表调用点覆盖，仍可能留下基类、接口或可变集合等绕过入口。
- 保留 public `Parent` setter：外部调用可直接换父而不经过拥有约束检查；改为 `internal set` 加 public `SetParent` 守住唯一公开写入口。
- 保留无参 `[ChildOf]`：在默认开放的前提下，它要么等价于不约束，要么暗含「拒绝所有父类型」，没有明确用例，删除。
