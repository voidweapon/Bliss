using Verify = Microsoft.CodeAnalysis.CSharp.Testing.CSharpAnalyzerTest<Bliss.ProjectRule.Analyzer.TreeAccessConstraintAnalyzer, Microsoft.CodeAnalysis.Testing.DefaultVerifier>;

namespace TestProject1;

/// <summary>实体树访问约束与拥有约束分析器测试。</summary>
public partial class TreeAccessConstraintAnalyzerTests
{
    /// <summary>验证静态和扩展形式的 gameplay world helper 都按 Entity 锚点检查。</summary>
    [Test]
    public async Task StaticAndReducedGameplayWorldHelpersUseEntityAnchor()
    {
        const string source = @"
using System;

namespace Bliss.Core
{
    [Flags]
    public enum ETreeAccess { Read = 1, Mutate = 2 }
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Interface, AllowMultiple = true)]
    public class SceneContextAccessAttribute : Attribute
    {
        public SceneContextAccessAttribute(ETreeAccess access, params Type[] callers) { }
    }
}

namespace Bliss
{
    [Bliss.Core.SceneContextAccess(Bliss.Core.ETreeAccess.Read)]
    public class Entity { }

    public static class LevelGameWorldComponentHelper
    {
        public static object GetLevelGameplayWorld(this Entity entity) { return null; }
    }

    public class Caller
    {
        public void Use(Entity entity)
        {
            object staticResult = {|#0:LevelGameWorldComponentHelper.GetLevelGameplayWorld|}(entity);
            object extensionResult = {|#1:entity.GetLevelGameplayWorld|}();
        }
    }
}";
        Verify test = new Verify { TestCode = source };
        test.ExpectedDiagnostics.Add(new Microsoft.CodeAnalysis.Testing.DiagnosticResult(
            Bliss.ProjectRule.Analyzer.DiagnosticIds.TREE_ACCESS_CONSTRAINT_RULE_ID,
            Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .WithLocation(0)
            .WithArguments("Caller 'Bliss.Caller' cannot access SceneContext.Read on 'Bliss.Entity'."));
        test.ExpectedDiagnostics.Add(new Microsoft.CodeAnalysis.Testing.DiagnosticResult(
            Bliss.ProjectRule.Analyzer.DiagnosticIds.TREE_ACCESS_CONSTRAINT_RULE_ID,
            Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .WithLocation(1)
            .WithArguments("Caller 'Bliss.Caller' cannot access SceneContext.Read on 'Bliss.Entity'."));
        await test.RunAsync();
    }

    /// <summary>验证 Entity 基类约束下的类型参数仍检查树访问权限。</summary>
    [Test]
    public async Task EntityConstrainedTypeParameterChecksAccess()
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
}

namespace Bliss
{
    [Bliss.Core.ChildrenAccess(Bliss.Core.ETreeAccess.Read)]
    public class Entity
    {
        public int ChildCount { get { return 0; } }
    }

    public class Caller
    {
        public void Use<T>(T entity) where T : Entity
        {
            int count = {|#0:entity.ChildCount|};
        }

        public void UseThroughConstraint<T, U>(T entity) where T : U where U : Entity
        {
            int count = {|#1:entity.ChildCount|};
        }
    }
}";

        Verify test = new Verify { TestCode = source };
        for (int location = 0; location < 2; location++)
        {
            test.ExpectedDiagnostics.Add(new Microsoft.CodeAnalysis.Testing.DiagnosticResult(
                Bliss.ProjectRule.Analyzer.DiagnosticIds.TREE_ACCESS_CONSTRAINT_RULE_ID,
                Microsoft.CodeAnalysis.DiagnosticSeverity.Error).WithLocation(location));
        }
        await test.RunAsync();
    }

    /// <summary>验证括号赋值、解构赋值和属性模式覆盖 Mutate 与 Read 语法入口。</summary>
    [Test]
    public async Task ParenthesizedAndDeconstructionAssignmentsAndPropertyPatternsAreAnalyzed()
    {
        const string source = @"
using System;

namespace Bliss.Core
{
    [Flags]
    public enum ETreeAccess { Read = 1, Mutate = 2 }
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Interface, AllowMultiple = true)]
    public class SceneContextAccessAttribute : Attribute
    {
        public SceneContextAccessAttribute(ETreeAccess access, params Type[] callers) { }
    }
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
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Interface, AllowMultiple = true)]
    public class ComponentAccessAttribute : Attribute
    {
        public ComponentAccessAttribute(ETreeAccess access, params Type[] callers) { }
    }
}

namespace Bliss
{
    [Bliss.Core.SceneContextAccess(Bliss.Core.ETreeAccess.Read, typeof(Caller))]
    [Bliss.Core.ParentAccess(Bliss.Core.ETreeAccess.Read)]
    [Bliss.Core.ChildrenAccess(Bliss.Core.ETreeAccess.Read, typeof(ReadCaller))]
    [Bliss.Core.ChildrenAccess(Bliss.Core.ETreeAccess.Mutate, typeof(MutateCaller))]
    [Bliss.Core.ComponentAccess(Bliss.Core.ETreeAccess.Read, typeof(ReadCaller))]
    [Bliss.Core.ComponentAccess(Bliss.Core.ETreeAccess.Mutate, typeof(MutateCaller))]
    public class Entity
    {
        public int Root { get { return 0; } set { } }
        public object LogicScene { get { return null; } set { } }
        public Entity Parent { get { return null; } }
        public RestrictedEntity Child { get { return null; } }
        public object Children { get { return null; } }
        public object Components { get { return null; } }
    }

    public class RestrictedEntity : Entity { public new Entity Parent { get { return null; } } }

    public class Caller
    {
        public void Use(Entity entity)
        {
            ({|#0:entity.Root|}) = 1;
            ({|#1:entity.Root|}, {|#2:entity.LogicScene|}) = (1, new object());
            bool matches = entity is { {|#3:Parent|}: null };
            bool nested = entity is { Child: { {|#4:Parent|}: null } };
            bool narrowed = entity is RestrictedEntity { {|#5:Parent|}: null };
            bool switched = entity switch { { {|#6:Parent|}: null } => true, _ => false };
            ({|#7:entity.Root|})++;
        }
    }

    public class ReadCaller
    {
        public bool Use(Entity entity) => entity is { {|#8:Children|}: null, {|#9:Components|}: null };
    }

    public class MutateCaller
    {
        public bool Use(Entity entity) => entity is { Children: null, Components: null };
    }
}";

        Verify test = new Verify { TestCode = source };
        for (int location = 0; location < 10; location++)
        {
            test.ExpectedDiagnostics.Add(new Microsoft.CodeAnalysis.Testing.DiagnosticResult(
                Bliss.ProjectRule.Analyzer.DiagnosticIds.TREE_ACCESS_CONSTRAINT_RULE_ID,
                Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .WithLocation(location)
                .WithArguments(location == 3 || location == 6
                    ? "Caller 'Bliss.Caller' cannot access Parent.Read on 'Bliss.Entity'."
                    : location == 4 || location == 5
                        ? "Caller 'Bliss.Caller' cannot access Parent.Read on 'Bliss.RestrictedEntity'."
                        : location == 8
                            ? "Caller 'Bliss.ReadCaller' cannot access Children.Mutate on 'Bliss.Entity'."
                            : location == 9
                                ? "Caller 'Bliss.ReadCaller' cannot access Components.Mutate on 'Bliss.Entity'."
                                : "Caller 'Bliss.Caller' cannot access SceneContext.Mutate on 'Bliss.Entity'."));
        }
        await test.RunAsync();
    }

    /// <summary>验证 switch 语句、位置模式、接口约束和递增边界的回归。</summary>
    [Test]
    public async Task PatternReceiverInferenceAndIncrementBoundaries()
    {
        const string source = @"
using System; namespace Bliss.Core {
    [Flags] public enum ETreeAccess { Read = 1, Mutate = 2 }
    public class ChildrenAccessAttribute : Attribute { public ChildrenAccessAttribute(ETreeAccess access, params Type[] callers) { } }
    public class ParentAccessAttribute : Attribute { public ParentAccessAttribute(ETreeAccess access, params Type[] callers) { } }
} namespace Bliss {
    [Bliss.Core.ChildrenAccess(Bliss.Core.ETreeAccess.Read | Bliss.Core.ETreeAccess.Mutate)] [Bliss.Core.ParentAccess(Bliss.Core.ETreeAccess.Read)] public class Entity { public Entity Parent { get { return null; } } public int ChildCount { get { return 0; } set { } } public void AddChild(Entity child) { } }
    [Bliss.Core.ChildrenAccess(Bliss.Core.ETreeAccess.Read)] public interface IEntity { int ChildCount { get; } void AddChild(Entity child); }
    public interface IDerived : IEntity { }
    public interface IFoo
    {
        void Use<T>(T entity) where T : IFoo, IEntity
        { int count = {|#9:entity.ChildCount|}; }
        void UseReversed<T>(T entity) where T : IEntity, IFoo
        { int count = {|#10:entity.ChildCount|}; }
    }
    public class Caller {
        public void Use(Entity entity, int[] counts) { switch (entity) { case { {|#0:Parent|}: null }: break; } bool positional = (entity, 0) is ({ {|#1:Parent|}: null }, _); counts[entity?{|#2:.ChildCount|} ?? 0]++; ({|#6:entity.ChildCount|})++; }
        public void UseInterface<T>(T entity) where T : IEntity { int count = {|#3:entity.ChildCount|}; {|#4:entity.AddChild|}(null); }
        public void UseInterfaceChain<T, U>(T entity) where T : U where U : IDerived { int count = {|#5:entity.ChildCount|}; }
        public void UseInterfaceOrder<T>(T entity) where T : IFoo, IEntity { int count = {|#7:entity.ChildCount|}; }
        public void UseInterfaceOrderReversed<T>(T entity) where T : IEntity, IFoo { int count = {|#8:entity.ChildCount|}; }
    }
}";

        Verify test = new Verify { TestCode = source };
        for (int i = 0; i < 12; i++)
            test.ExpectedDiagnostics.Add(new Microsoft.CodeAnalysis.Testing.DiagnosticResult(
                Bliss.ProjectRule.Analyzer.DiagnosticIds.TREE_ACCESS_CONSTRAINT_RULE_ID,
                Microsoft.CodeAnalysis.DiagnosticSeverity.Error).WithLocation(i == 9 ? 6 : i > 9 ? i - 1 : i));
        await test.RunAsync();
    }
}
