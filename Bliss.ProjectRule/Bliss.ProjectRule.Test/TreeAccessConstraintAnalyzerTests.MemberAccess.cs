using Verify = Microsoft.CodeAnalysis.CSharp.Testing.CSharpAnalyzerTest<Bliss.ProjectRule.Analyzer.TreeAccessConstraintAnalyzer, Microsoft.CodeAnalysis.Testing.DefaultVerifier>;

namespace TestProject1;

/// <summary>实体树访问约束与拥有约束分析器测试。</summary>
public partial class TreeAccessConstraintAnalyzerTests
{
    /// <summary>验证 Parent、Components 和 SceneContext 成员及旧集合 getter 的访问映射。</summary>
    [Test]
    public async Task MemberMappingsCoverMutateAndSceneContext()
    {
        const string source = @"
using System;

namespace Bliss.Core
{
    [Flags]
    public enum ETreeAccess { Read = 1, Mutate = 2 }
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    public class ParentAccessAttribute : Attribute
    {
        public ParentAccessAttribute(ETreeAccess access, params Type[] callers) { }
    }
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    public class ChildrenAccessAttribute : Attribute
    {
        public ChildrenAccessAttribute(ETreeAccess access, params Type[] callers) { }
    }
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    public class ComponentAccessAttribute : Attribute
    {
        public ComponentAccessAttribute(ETreeAccess access, params Type[] callers) { }
    }
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    public class SceneContextAccessAttribute : Attribute
    {
        public SceneContextAccessAttribute(ETreeAccess access, params Type[] callers) { }
    }
}

namespace Bliss
{
    [Bliss.Core.ParentAccess(Bliss.Core.ETreeAccess.Read)]
    [Bliss.Core.ParentAccess(Bliss.Core.ETreeAccess.Read, typeof(ReadOnlyCaller))]
    [Bliss.Core.ParentAccess(Bliss.Core.ETreeAccess.Mutate, typeof(MutateOnlyCaller))]
    [Bliss.Core.ChildrenAccess(Bliss.Core.ETreeAccess.Mutate)]
    [Bliss.Core.ChildrenAccess(Bliss.Core.ETreeAccess.Read, typeof(ReadOnlyCaller))]
    [Bliss.Core.ChildrenAccess(Bliss.Core.ETreeAccess.Mutate, typeof(MutateOnlyCaller))]
    [Bliss.Core.ComponentAccess(Bliss.Core.ETreeAccess.Read)]
    [Bliss.Core.ComponentAccess(Bliss.Core.ETreeAccess.Read, typeof(ReadOnlyCaller))]
    [Bliss.Core.ComponentAccess(Bliss.Core.ETreeAccess.Mutate, typeof(MutateOnlyCaller))]
    [Bliss.Core.SceneContextAccess(Bliss.Core.ETreeAccess.Mutate)]
    [Bliss.Core.SceneContextAccess(Bliss.Core.ETreeAccess.Read, typeof(ReadOnlyCaller))]
    [Bliss.Core.SceneContextAccess(Bliss.Core.ETreeAccess.Mutate, typeof(MutateOnlyCaller))]
    public class Entity
    {
        public Entity Parent { get { return null; } set { } }
        public System.Collections.Generic.SortedDictionary<long, Entity> Children { get { return null; } }
        public System.Collections.Generic.SortedDictionary<long, Entity> Components { get { return null; } }
        public object ReadOnlyChildren { get { return null; } }
        public object ReadOnlyComponents { get { return null; } }
        public int ChildCount { get { return 0; } }
        public int ComponentCount { get { return 0; } }
        public Entity GetChild(long id) { return null; }
        public void AddChild(Entity child) { }
        public T AddChild<T>() where T : Entity { return null; }
        public void RemoveChild(long id) { }
        public void AddComponent(Entity component) { }
        public T AddComponent<T>() where T : Entity { return null; }
        public object LogicScene { get { return null; } set { } }
        public object Root { get { return null; } set { } }
        public int SceneType { get { return 0; } set { } }
        public object GameplayWorld { get { return null; } set { } }
        public object CurrentScene { get { return null; } set { } }
        public object Scene() { return null; }
        public object RootScene() { return null; }
        public object GetLevelGameplayWorld() { return null; }
        public void SetParent(Entity parent) { }
        public Entity GetComponent(System.Type type) { return null; }
        public void RemoveComponent(Entity component) { }
    }

    public class ReadOnlyCaller
    {
        public void Use(Entity entity)
        {
            Entity parent = entity.Parent;
            {|#0:entity.SetParent|}(new Entity());
            var children = {|#1:entity.Children|};
            var component = entity.GetComponent(typeof(Entity));
            {|#2:entity.RemoveComponent|}(new Entity());
            {|#3:entity.LogicScene|} = new object();
            var readOnlyChildren = entity.ReadOnlyChildren;
            var readOnlyComponents = entity.ReadOnlyComponents;
            int childCount = entity.ChildCount;
            Entity child = entity.GetChild(1);
            {|#4:entity.AddChild|}(new Entity());
            {|#5:entity.AddChild<Entity>|}();
            {|#6:entity.RemoveChild|}(1);
            int componentCount = entity.ComponentCount;
            {|#7:entity.AddComponent|}(new Entity());
            {|#8:entity.AddComponent<Entity>|}();
            {|#9:entity.Root|} = new object();
            {|#10:entity.SceneType|} = 1;
            {|#11:entity.GameplayWorld|} = new object();
            {|#12:entity.CurrentScene|} = new object();
            var scene = entity.Scene();
            var rootScene = entity.RootScene();
            var root = entity.Root;
            var gameplay = entity.GetLevelGameplayWorld();
            var components = {|#13:entity.Components|};
        }
    }

    public class MutateOnlyCaller
    {
        public void Use(Entity entity)
        {
            Entity parent = {|#14:entity.Parent|};
            entity.SetParent(new Entity());
            var children = entity.Children;
            var components = entity.Components;
            var component = {|#15:entity.GetComponent|}(typeof(Entity));
            entity.RemoveComponent(new Entity());
            entity.LogicScene = new object();
            var readOnlyChildren = {|#16:entity.ReadOnlyChildren|};
            var readOnlyComponents = {|#17:entity.ReadOnlyComponents|};
            int childCount = {|#18:entity.ChildCount|};
            Entity child = {|#19:entity.GetChild|}(1);
            entity.AddChild(new Entity());
            entity.AddChild<Entity>();
            entity.RemoveChild(1);
            int componentCount = {|#20:entity.ComponentCount|};
            entity.AddComponent(new Entity());
            entity.AddComponent<Entity>();
            entity.Root = new object();
            entity.SceneType = 1;
            entity.GameplayWorld = new object();
            entity.CurrentScene = new object();
            var scene = {|#21:entity.Scene|}();
            var rootScene = {|#22:entity.RootScene|}();
            var root = {|#23:entity.Root|};
            var gameplay = {|#24:entity.GetLevelGameplayWorld|}();
        }
    }
}";

        Verify test = new Verify { TestCode = source };
        int[] mutateAccessDeniedLocations = { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13 };
        int[] readAccessDeniedLocations = { 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24 };
        foreach (int location in mutateAccessDeniedLocations)
        {
            test.ExpectedDiagnostics.Add(new Microsoft.CodeAnalysis.Testing.DiagnosticResult(
                Bliss.ProjectRule.Analyzer.DiagnosticIds.TREE_ACCESS_CONSTRAINT_RULE_ID,
                Microsoft.CodeAnalysis.DiagnosticSeverity.Error).WithLocation(location));
        }
        foreach (int location in readAccessDeniedLocations)
        {
            test.ExpectedDiagnostics.Add(new Microsoft.CodeAnalysis.Testing.DiagnosticResult(
                Bliss.ProjectRule.Analyzer.DiagnosticIds.TREE_ACCESS_CONSTRAINT_RULE_ID,
                Microsoft.CodeAnalysis.DiagnosticSeverity.Error).WithLocation(location));
        }
        await test.RunAsync();
    }

    /// <summary>验证 ComponentOf 支持接口父类型且不在未知组件类型上误报。</summary>
    [Test]
    public async Task ComponentOfAllowsInterfaceParentAndSkipsUnknownType()
    {
        const string source = @"
using System;

namespace Bliss.Core
{
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    public class ComponentOfAttribute : Attribute
    {
        public ComponentOfAttribute(Type parent, params Type[] others) { }
    }
}

namespace Bliss
{
    public class Entity
    {
        public Entity AddComponent(Entity component) { return component; }
        public Entity AddComponent(Type componentType) { return new Entity(); }
    }

    public interface IAllowedParent { }

    [Bliss.Core.ComponentOf(typeof(IAllowedParent))]
    public class Component : Entity { }

    public class AllowedParent : Entity, IAllowedParent { }
    public class WrongParent : Entity { }

    public class Caller
    {
        public void Use(Component component, AllowedParent allowed, WrongParent wrong, Entity baseEntity)
        {
            allowed.AddComponent(component);
            {|#0:wrong.AddComponent|}(component);
            baseEntity.AddComponent(typeof(Component));
        }
    }
}";

        Verify test = new Verify { TestCode = source };
        test.ExpectedDiagnostics.Add(new Microsoft.CodeAnalysis.Testing.DiagnosticResult(
            Bliss.ProjectRule.Analyzer.DiagnosticIds.OWNERSHIP_CONSTRAINT_RULE_ID,
            Microsoft.CodeAnalysis.DiagnosticSeverity.Error).WithLocation(0));
        await test.RunAsync();
    }

    /// <summary>验证继承声明的自身访问、接口自身拥有匹配和任意基类未知类型跳过。</summary>
    [Test]
    public async Task BaseDeclarationSelfAndUnknownBaseTypeBoundaries()
    {
        const string source = @"
using System;

namespace Bliss.Core
{
    [Flags]
    public enum ETreeAccess { Read = 1, Mutate = 2 }
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Interface, AllowMultiple = true)]
    public class ChildrenAccessAttribute : Attribute
    {
        public ChildrenAccessAttribute(ETreeAccess access, params Type[] callers) { }
    }
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    public class ChildOfAttribute : Attribute
    {
        public ChildOfAttribute(Type parent, params Type[] others) { }
    }
}

namespace Bliss
{
    [Bliss.Core.ChildrenAccess(Bliss.Core.ETreeAccess.Read)]
    [Bliss.Core.ChildrenAccess(Bliss.Core.ETreeAccess.Mutate, typeof(Caller))]
    public abstract class BaseEntity
    {
        public int ChildCount { get { return 0; } }
        public void AddChild(BaseEntity child) { }
    }

    public class DerivedEntity : BaseEntity
    {
        public void UseSelf()
        {
            int value = {|#0:this.ChildCount|};
        }
    }

    [Bliss.Core.ChildOf(typeof(IBaseParent))]
    public class Child : BaseEntity { }

    public interface IBaseParent { }
    public class BaseParent : BaseEntity, IBaseParent { }

    public class Caller
    {
        public void Use(DerivedEntity derived, BaseParent parent, BaseEntity baseEntity)
        {
            parent.AddChild(derived);
            baseEntity.AddChild(derived);
        }
    }
}";

        Verify test = new Verify { TestCode = source };
        await test.RunAsync();
    }

    /// <summary>验证空条件访问与成员访问等价、仅报告一次并排除 nameof。</summary>
    [Test]
    public async Task ConditionalAccessReportsEquivalentConstraintOnceAndExcludesNameOf()
    {
        const string source = @"
using System;

namespace Bliss.Core
{
    [Flags]
    public enum ETreeAccess { Read = 1, Mutate = 2 }
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Interface, AllowMultiple = true)]
    public class ParentAccessAttribute : Attribute
    {
        public ParentAccessAttribute(ETreeAccess access, params Type[] callers) { }
    }
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Interface, AllowMultiple = true)]
    public class ChildrenAccessAttribute : Attribute
    {
        public ChildrenAccessAttribute(ETreeAccess access, params Type[] callers) { }
    }
}

namespace Bliss
{
    [Bliss.Core.ParentAccess(Bliss.Core.ETreeAccess.Read)]
    [Bliss.Core.ChildrenAccess(Bliss.Core.ETreeAccess.Read)]
    public class Entity
    {
        public Entity Parent { get { return null; } }
        public int ChildCount { get { return 0; } }
        public Refs Children { get { return null; } }
        public void AddChild(Entity child) { }
    }

    public class Refs
    {
        public int ChildCount { get { return 0; } }
        public void Add(Entity child) { }
    }

    [Bliss.Core.ParentAccess(Bliss.Core.ETreeAccess.Read, typeof(ApprovedCaller))]
    public class Trusted
    {
        public Trusted Parent { get { return null; } }
    }

    [Bliss.Core.ChildrenAccess(Bliss.Core.ETreeAccess.Read)]
    public interface IChildOwner { int ChildCount { get; } }

    public class ChildOwner : IChildOwner
    {
        public int ChildCount { get { return 0; } }
    }

    public class ApprovedCaller
    {
        public void Use(Trusted trusted) { Trusted parent = trusted?.Parent; }
    }

    public class Caller
    {
        public void Use(Entity entity, ChildOwner owner, IChildOwner childOwner)
        {
            string name = nameof(Entity.Parent);
            Entity parent = entity?{|#0:.Parent|};
            int? count = entity?{|#1:.ChildCount|};
            entity?{|#2:.AddChild|}(new Entity());
            Entity grandParent = entity?{|#3:.Parent|}?{|#4:.Parent|};
            Refs children = entity?{|#5:.Children|};
            int? nestedCount = entity?{|#6:.Children|}.ChildCount;
            int? ownerCount = owner?.ChildCount;
            int? constrainedCount = childOwner?{|#7:.ChildCount|};
        }
    }
}";

        Verify test = new Verify { TestCode = source };
        for (int i = 0; i < 8; i++)
        {
            test.ExpectedDiagnostics.Add(new Microsoft.CodeAnalysis.Testing.DiagnosticResult(
                Bliss.ProjectRule.Analyzer.DiagnosticIds.TREE_ACCESS_CONSTRAINT_RULE_ID,
                Microsoft.CodeAnalysis.DiagnosticSeverity.Error).WithLocation(i));
        }
        await test.RunAsync();
    }

    /// <summary>验证字段赋值不会因缺少属性符号而让分析器抛空引用。</summary>
    [Test]
    public async Task FieldAssignmentsAreIgnoredWithoutAnalyzerException()
    {
        const string source = @"
using System;

namespace Bliss.Core
{
    [Flags]
    public enum ETreeAccess { Read = 1, Mutate = 2 }
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    public class SceneContextAccessAttribute : Attribute
    {
        public SceneContextAccessAttribute(ETreeAccess access, params Type[] callers) { }
    }
}

namespace Bliss
{
    [Bliss.Core.SceneContextAccess(Bliss.Core.ETreeAccess.Mutate)]
    public class Entity
    {
        public int field;
        public object Root { get { return null; } set { } }
        public int SceneType { get { return 0; } set { } }
    }

    public class Caller : Entity
    {
        private int field;

        public void Use(Entity entity)
        {
            this.field = 1;
            field = 2;
            entity.field = 3;
            var created = new Entity { field = 4 };
            {|#0:entity.Root|} = new object();
            Root = new object();
            {|#1:entity.SceneType|} += 1;
            {|#2:entity.SceneType|}++;
        }
    }
}";

        Verify test = new Verify { TestCode = source };
        test.ExpectedDiagnostics.Add(new Microsoft.CodeAnalysis.Testing.DiagnosticResult(
            Bliss.ProjectRule.Analyzer.DiagnosticIds.TREE_ACCESS_CONSTRAINT_RULE_ID,
            Microsoft.CodeAnalysis.DiagnosticSeverity.Error).WithLocation(0));
        test.ExpectedDiagnostics.Add(new Microsoft.CodeAnalysis.Testing.DiagnosticResult(
            Bliss.ProjectRule.Analyzer.DiagnosticIds.TREE_ACCESS_CONSTRAINT_RULE_ID,
            Microsoft.CodeAnalysis.DiagnosticSeverity.Error).WithLocation(1));
        test.ExpectedDiagnostics.Add(new Microsoft.CodeAnalysis.Testing.DiagnosticResult(
            Bliss.ProjectRule.Analyzer.DiagnosticIds.TREE_ACCESS_CONSTRAINT_RULE_ID,
            Microsoft.CodeAnalysis.DiagnosticSeverity.Error).WithLocation(1));
        test.ExpectedDiagnostics.Add(new Microsoft.CodeAnalysis.Testing.DiagnosticResult(
            Bliss.ProjectRule.Analyzer.DiagnosticIds.TREE_ACCESS_CONSTRAINT_RULE_ID,
            Microsoft.CodeAnalysis.DiagnosticSeverity.Error).WithLocation(2));
        test.ExpectedDiagnostics.Add(new Microsoft.CodeAnalysis.Testing.DiagnosticResult(
            Bliss.ProjectRule.Analyzer.DiagnosticIds.TREE_ACCESS_CONSTRAINT_RULE_ID,
            Microsoft.CodeAnalysis.DiagnosticSeverity.Error).WithLocation(2));
        await test.RunAsync();
    }

    /// <summary>验证空条件访问后的普通成员访问不会因祖先跳过而漏报。</summary>
    [Test]
    public async Task MemberAccessAfterConditionalChainIsStillAnalyzed()
    {
        const string source = @"
using System;

namespace Bliss.Core
{
    [Flags]
    public enum ETreeAccess { Read = 1, Mutate = 2 }
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    public class ChildrenAccessAttribute : Attribute
    {
        public ChildrenAccessAttribute(ETreeAccess access, params Type[] callers) { }
    }
}

namespace Bliss
{
    [Bliss.Core.ChildrenAccess(Bliss.Core.ETreeAccess.Read)]
    public class Refs
    {
        public int ChildCount { get { return 0; } }
    }

    public class Entity
    {
        public Refs Children { get { return null; } }
    }

    public class Caller
    {
        public void Use(Entity entity)
        {
            int? count = entity?{|#0:.Children.ChildCount|};
        }
    }
}";

        Verify test = new Verify { TestCode = source };
        await test.RunAsync();
    }

    /// <summary>验证静态 helper 和抽象组件未知类型按约束边界处理。</summary>
    [Test]
    public async Task StaticHelperAndAbstractComponentBoundaries()
    {
        const string source = @"
using System;

namespace Bliss.Core
{
    [Flags]
    public enum ETreeAccess { Read = 1, Mutate = 2 }
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    public class SceneContextAccessAttribute : Attribute
    {
        public SceneContextAccessAttribute(ETreeAccess access, params Type[] callers) { }
    }
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    public class ComponentOfAttribute : Attribute
    {
        public ComponentOfAttribute(Type parent, params Type[] others) { }
    }
}

namespace Bliss
{
    [Bliss.Core.SceneContextAccess(Bliss.Core.ETreeAccess.Read)]
    public class Entity
    {
        public Entity AddComponent(Type componentType) { return null; }
    }

    public static class EntityHelper
    {
        public static object Scene(this Entity entity) { return null; }
        public static object RootScene(this Entity entity) { return null; }
    }

    public abstract class BaseComponent : Entity { }

    public class Caller
    {
        public void Use(Entity entity)
        {
            {|#0:EntityHelper.Scene|}(entity);
            {|#1:entity.Scene|}();
            {|#2:entity.RootScene|}();
            entity.AddComponent(typeof(BaseComponent));
        }
    }
}";

        Verify test = new Verify { TestCode = source };
        test.ExpectedDiagnostics.Add(new Microsoft.CodeAnalysis.Testing.DiagnosticResult(
            Bliss.ProjectRule.Analyzer.DiagnosticIds.TREE_ACCESS_CONSTRAINT_RULE_ID,
            Microsoft.CodeAnalysis.DiagnosticSeverity.Error).WithLocation(0));
        test.ExpectedDiagnostics.Add(new Microsoft.CodeAnalysis.Testing.DiagnosticResult(
            Bliss.ProjectRule.Analyzer.DiagnosticIds.TREE_ACCESS_CONSTRAINT_RULE_ID,
            Microsoft.CodeAnalysis.DiagnosticSeverity.Error).WithLocation(1));
        test.ExpectedDiagnostics.Add(new Microsoft.CodeAnalysis.Testing.DiagnosticResult(
            Bliss.ProjectRule.Analyzer.DiagnosticIds.TREE_ACCESS_CONSTRAINT_RULE_ID,
            Microsoft.CodeAnalysis.DiagnosticSeverity.Error).WithLocation(2));
        await test.RunAsync();
    }

    /// <summary>验证未标注类型作为静态场景锚点时仍保持开放。</summary>
    [Test]
    public async Task UnannotatedStaticSceneAnchorRemainsOpen()
    {
        const string source = @"
namespace Bliss
{
    public class GameplayWorld { }

    public static class LevelSceneFactory
    {
        public static void Enable(GameplayWorld world) { }
    }

    public class Caller
    {
        public void Use(GameplayWorld world)
        {
            LevelSceneFactory.Enable(world);
        }
    }
}";

        await new Verify { TestCode = source }.RunAsync();
    }
}
