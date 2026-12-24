using Verify = Microsoft.CodeAnalysis.CSharp.Testing.CSharpAnalyzerTest<Bliss.ProjectRule.Analyzer.TreeAccessConstraintAnalyzer, Microsoft.CodeAnalysis.Testing.DefaultVerifier>;

namespace TestProject1;

/// <summary>实体树访问约束与拥有约束分析器测试。</summary>
public partial class TreeAccessConstraintAnalyzerTests
{
    /// <summary>验证未声明关系约束时仍保持开放。</summary>
    [Test]
    public async Task UnconstrainedRelationshipRemainsOpen()
    {
        const string source = @"
namespace Bliss
{
    public class Entity
    {
        public int ChildCount { get { return 0; } }
        public void AddChild(Entity entity) { }
    }

    public class Caller : Entity
    {
        public void Use(Entity entity)
        {
            _ = entity.ChildCount;
            entity.AddChild(new Entity());
        }
    }
}";

        await new Verify { TestCode = source }.RunAsync();
    }

    /// <summary>验证空白名单拒绝读取和变更。</summary>
    [Test]
    public async Task EmptyWhitelistRejectsReadAndMutateOutsideDeclaration()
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
    [Bliss.Core.ChildrenAccess(Bliss.Core.ETreeAccess.Read, new Type[0])]
    [Bliss.Core.ChildrenAccess(Bliss.Core.ETreeAccess.Mutate, new Type[0])]
    public class Entity
    {
        public int ChildCount { get { return 0; } }
        public void AddChild(Entity entity) { }
    }

    public class Caller
    {
        public void Use(Entity entity)
        {
            _ = {|#0:entity.ChildCount|};
            {|#1:entity.AddChild|}(new Entity());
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
        await test.RunAsync();
    }

    /// <summary>验证读取和变更分别检查调用方白名单。</summary>
    [Test]
    public async Task CallerWhitelistChecksReadAndMutateSeparately()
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
    [Bliss.Core.ChildrenAccess(Bliss.Core.ETreeAccess.Read, typeof(Reader))]
    [Bliss.Core.ChildrenAccess(Bliss.Core.ETreeAccess.Mutate, typeof(Mutator))]
    public class Entity
    {
        public int ChildCount { get { return 0; } }
        public void AddChild(Entity entity) { }
    }

    public class Reader
    {
        public void Use(Entity entity)
        {
            _ = entity.ChildCount;
            {|#0:entity.AddChild|}(new Entity());
        }
    }

    public class Mutator
    {
        public void Use(Entity entity)
        {
                int value = {|#1:entity.ChildCount|};
            entity.AddChild(new Entity());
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
        await test.RunAsync();
    }

    /// <summary>验证基类合并和接口静态接收者语义。</summary>
    [Test]
    public async Task BaseAndInterfaceRulesUseStaticReceiverSemantics()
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

namespace Bliss.Base
{
    public class SubClassOf<T> { }
}

namespace Bliss
{
    [Bliss.Core.ChildrenAccess(Bliss.Core.ETreeAccess.Read, typeof(DerivedCaller))]
    public abstract class BaseEntity
    {
        public int ChildCount { get { return 0; } }
        public void AddChild(BaseEntity child) { }
    }

    public class Entity : BaseEntity
    {
        public void AddChild(Entity entity) { }
    }

    public interface IRestricted
    {
        int ChildCount { get; }
    }

    [Bliss.Core.ChildrenAccess(Bliss.Core.ETreeAccess.Read)]
    public interface IContract : IRestricted
    {
        void AddChild(Entity entity);
    }

    public class Implementation : IContract
    {
        public int ChildCount { get { return 0; } }
        public void AddChild(Entity entity) { }
    }

    public class DerivedCaller : CallerBase { }
    public class CallerBase { }

    public class Caller
    {
        public void Use(Entity entity, IContract contract, Implementation implementation)
        {
            int x = {|#0:entity.ChildCount|};
            int y = {|#1:contract.ChildCount|};
            {|#2:contract.AddChild|}(entity);
            int z = implementation.ChildCount;
            implementation.AddChild(entity);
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

    /// <summary>验证 SetParent 和 AddChild 的拥有约束及未知类型边界。</summary>
    [Test]
    public async Task OwnershipConstraintRejectsDisallowedSetParentAndTypeOverloadsSkip()
    {
        const string source = @"
using System;

namespace Bliss.Core
{
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    public class ChildOfAttribute : Attribute
    {
        public ChildOfAttribute(Type parent, params Type[] others) { }
    }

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
        public void SetParent(Entity parent) { }
        public Entity AddChild(Entity entity) { entity.SetParent(this); return entity; }
        public Entity AddChild(Type type) { return new Entity(); }
        public Entity AddComponent(Entity component) { return component; }
    }

    [Bliss.Core.ChildOf(typeof(AllowedParent), typeof(OtherAllowedParent))]
    [Bliss.Core.ChildOf(typeof(ThirdAllowedParent))]
    public class Child : Entity { }

    public class AllowedParent : Entity { }
    public class OtherAllowedParent : Entity { }
    public class ThirdAllowedParent : Entity { }
    public class WrongParent : Entity { }

    public class Caller
    {
        public void Use(Child child, WrongParent wrong, Entity baseEntity, OtherAllowedParent otherAllowed,
            ThirdAllowedParent thirdAllowed)
        {
            child.SetParent(otherAllowed);
            child.SetParent(thirdAllowed);
            {|#0:child.SetParent|}(wrong);
            {|#1:wrong.AddChild|}(child);
            child.SetParent(new AllowedParent());
            baseEntity.AddChild(typeof(Child));
        }
    }
}";

        Verify test = new Verify { TestCode = source };
        test.ExpectedDiagnostics.Add(new Microsoft.CodeAnalysis.Testing.DiagnosticResult(
            Bliss.ProjectRule.Analyzer.DiagnosticIds.OWNERSHIP_CONSTRAINT_RULE_ID,
            Microsoft.CodeAnalysis.DiagnosticSeverity.Error).WithLocation(0));
        test.ExpectedDiagnostics.Add(new Microsoft.CodeAnalysis.Testing.DiagnosticResult(
            Bliss.ProjectRule.Analyzer.DiagnosticIds.OWNERSHIP_CONSTRAINT_RULE_ID,
            Microsoft.CodeAnalysis.DiagnosticSeverity.Error).WithLocation(1));
        await test.RunAsync();
    }

    /// <summary>验证 SubClassOf 只匹配严格派生调用方。</summary>
    [Test]
    public async Task SubClassOfMatchesOnlyStrictDerivedCaller()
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

namespace Bliss.Base
{
    public class SubClassOf<T> { }
}

namespace Bliss
{
    [Bliss.Core.ChildrenAccess(Bliss.Core.ETreeAccess.Read,
        typeof(Bliss.Base.SubClassOf<CallerBase>),
        typeof(Bliss.Base.SubClassOf<ICallerContract>))]
    public class Entity
    {
        public int ChildCount { get { return 0; } }
    }

    public interface ICallerContract { }

    public class InterfaceCaller : ICallerContract
    {
        public void UseInterface(Entity entity)
        {
            int interfaceValue = {|#1:entity.ChildCount|};
        }
    }

    public class CallerBase
    {
        public void Use(Entity entity)
        {
            int baseValue = {|#0:entity.ChildCount|};
        }
    }

    public class DerivedCaller : CallerBase
    {
        public void UseDerived(Entity entity)
        {
            int derivedValue = entity.ChildCount;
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
        await test.RunAsync();
    }

    /// <summary>验证静态场景 API 锚点的 Mutate 和 Children 约束。</summary>
    [Test]
    public async Task StaticSceneApiAnchorsUseRequiredAccess()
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
    public class ChildrenAccessAttribute : Attribute
    {
        public ChildrenAccessAttribute(ETreeAccess access, params Type[] callers) { }
    }
}

namespace Bliss
{
    [Bliss.Core.SceneContextAccess(Bliss.Core.ETreeAccess.Mutate)]
    public class GameplayWorld { }

    [Bliss.Core.ChildrenAccess(Bliss.Core.ETreeAccess.Mutate)]
    public class Entity { }

    public class LevelSceneFactory
    {
        public static void Create(Entity parent, GameplayWorld gameplayWorld) { }
        public static void Enable(GameplayWorld levelScene) { }
    }

    public class GameplaySubtreeMigration
    {
        public static void MigrateAsync(Entity subtree, GameplayWorld destination) { }
    }

    public class GameplayWorldFactory
    {
        public static void Create(Entity parent) { }
    }

    public class LogicSceneFactoryCore
    {
        public static void CreateLogicScene(Entity parent) { }
    }

    public class Caller
    {
        public void Use(Entity parent, GameplayWorld world)
        {
            dynamic unknown = null;
            {|#0:LevelSceneFactory.Create|}(parent, world);
            {|#1:LevelSceneFactory.Enable|}(world);
            {|#2:GameplaySubtreeMigration.MigrateAsync|}(parent, world);
            {|#3:GameplayWorldFactory.Create|}(parent);
            {|#4:LogicSceneFactoryCore.CreateLogicScene|}(parent);
            {|#5:LevelSceneFactory.Create|}(parent, unknown);
        }
    }
}";

        Verify test = new Verify { TestCode = source };
        for (int i = 0; i < 6; i++)
        {
            test.ExpectedDiagnostics.Add(new Microsoft.CodeAnalysis.Testing.DiagnosticResult(
                Bliss.ProjectRule.Analyzer.DiagnosticIds.TREE_ACCESS_CONSTRAINT_RULE_ID,
                Microsoft.CodeAnalysis.DiagnosticSeverity.Error).WithLocation(i));
        }
        await test.RunAsync();
    }
}
