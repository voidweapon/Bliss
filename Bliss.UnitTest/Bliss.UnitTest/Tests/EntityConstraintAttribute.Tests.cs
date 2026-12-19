using Bliss.Core;

namespace Bliss.Tests;

/// <summary>Verifies the declarative entity constraint contracts.</summary>
public class EntityConstraintAttributeTests
{
    /// <summary>Read and mutation are independent and composable access flags.</summary>
    [Test]
    public void TreeAccessFlagsAreIndependentAndComposable()
    {
        Assert.That(typeof(ETreeAccess).IsDefined(typeof(FlagsAttribute), false), Is.True);
        Assert.That((int)ETreeAccess.Read, Is.EqualTo(1));
        Assert.That((int)ETreeAccess.Mutate, Is.EqualTo(2));
        Assert.That(ETreeAccess.Read | ETreeAccess.Mutate, Is.EqualTo((ETreeAccess)3));
    }

    [ChildOf(typeof(string), typeof(int))]
    [ChildOf(typeof(bool))]
    private class ChildSample { }
    private class ChildDerived : ChildSample { }

    /// <summary>Each ownership declaration retains its own parent types.</summary>
    [Test]
    public void ChildDeclarationsPreserveParentTypes()
    {
        ChildOfAttribute[] attributes = (ChildOfAttribute[])typeof(ChildSample).GetCustomAttributes(typeof(ChildOfAttribute), false);
        Assert.That(attributes.Select(attribute => attribute.ParentTypes), Is.EquivalentTo(new[]
        {
            new[] { typeof(string), typeof(int) }, new[] { typeof(bool) }
        }));
        Assert.That(typeof(ChildOfAttribute).GetConstructor(Type.EmptyTypes), Is.Null);
    }

    [ComponentOf(typeof(string), typeof(int))]
    [ComponentOf(typeof(bool))]
    private class ComponentSample { }
    private class ComponentDerived : ComponentSample { }

    /// <summary>Each component ownership declaration retains its own parent types.</summary>
    [Test]
    public void ComponentDeclarationsPreserveParentTypes()
    {
        ComponentOfAttribute[] attributes = (ComponentOfAttribute[])typeof(ComponentSample).GetCustomAttributes(typeof(ComponentOfAttribute), false);
        Assert.That(attributes.Select(attribute => attribute.ParentTypes), Is.EquivalentTo(new[]
        {
            new[] { typeof(string), typeof(int) }, new[] { typeof(bool) }
        }));
        Assert.That(typeof(ComponentOfAttribute).GetConstructor(Type.EmptyTypes), Is.Null);
    }

    /// <summary>Ownership declarations are inherited with their parent types.</summary>
    [TestCase(typeof(ChildDerived), typeof(ChildOfAttribute))]
    [TestCase(typeof(ComponentDerived), typeof(ComponentOfAttribute))]
    public void OwnershipDeclarationsAreInherited(Type derivedType, Type attributeType)
    {
        object[] attributes = derivedType.GetCustomAttributes(attributeType, true);
        Assert.That(attributes.Select(attribute => (Type[])attributeType.GetProperty("ParentTypes")!.GetValue(attribute)!),
            Is.EquivalentTo(new[] { new[] { typeof(string), typeof(int) }, new[] { typeof(bool) } }));
    }

    [ParentAccess(ETreeAccess.Read, typeof(string), typeof(int))]
    [ParentAccess(ETreeAccess.Mutate)]
    private class ParentAccessSample { }

    /// <summary>Parent access declarations retain access flags and caller lists.</summary>
    [Test]
    public void ParentAccessDeclarationsPreserveValues()
    {
        ParentAccessAttribute[] attributes = (ParentAccessAttribute[])typeof(ParentAccessSample).GetCustomAttributes(typeof(ParentAccessAttribute), false);
        Assert.That(attributes.Select(attribute => attribute.Access), Is.EquivalentTo(new[] { ETreeAccess.Read, ETreeAccess.Mutate }));
        Assert.That(attributes.Single(attribute => attribute.Access == ETreeAccess.Read).Callers, Is.EqualTo(new[] { typeof(string), typeof(int) }));
        Assert.That(attributes.Single(attribute => attribute.Access == ETreeAccess.Mutate).Callers, Is.Empty);
    }

    [ParentAccess(ETreeAccess.Read, typeof(string))]
    [ChildrenAccess(ETreeAccess.Read, typeof(string))]
    [ComponentAccess(ETreeAccess.Read, typeof(string))]
    [SceneContextAccess(ETreeAccess.Read, typeof(string))]
    private interface IAccessSample { }

    /// <summary>Each relationship exposes its declared callers on interfaces.</summary>
    [TestCase(typeof(ParentAccessAttribute))]
    [TestCase(typeof(ChildrenAccessAttribute))]
    [TestCase(typeof(ComponentAccessAttribute))]
    [TestCase(typeof(SceneContextAccessAttribute))]
    public void InterfaceAccessDeclarationsPreserveValues(Type attributeType)
    {
        Attribute attribute = (Attribute)typeof(IAccessSample).GetCustomAttributes(attributeType, false).Single();
        Assert.That(attributeType.GetProperty("Access")!.GetValue(attribute), Is.EqualTo(ETreeAccess.Read));
        Assert.That(attributeType.GetProperty("Callers")!.GetValue(attribute), Is.EqualTo(new[] { typeof(string) }));
    }

    [ParentAccess(ETreeAccess.Read)]
    [ChildrenAccess(ETreeAccess.Read)]
    [ChildrenAccess(ETreeAccess.Mutate)]
    [ComponentAccess(ETreeAccess.Read)]
    [ComponentAccess(ETreeAccess.Mutate)]
    [SceneContextAccess(ETreeAccess.Read)]
    [SceneContextAccess(ETreeAccess.Mutate)]
    private class AccessBase { }
    private class AccessDerived : AccessBase { }
    private class Unannotated { }
    private class InterfaceImplementation : IAccessSample { }

    /// <summary>Each relationship supports inherited, repeatable class declarations and empty callers.</summary>
    [TestCase(typeof(ParentAccessAttribute), 1)]
    [TestCase(typeof(ChildrenAccessAttribute), 2)]
    [TestCase(typeof(ComponentAccessAttribute), 2)]
    [TestCase(typeof(SceneContextAccessAttribute), 2)]
    public void AccessAttributesAreInheritedAndAllowEmptyCallers(Type attributeType, int expectedCount)
    {
        object[] attributes = typeof(AccessDerived).GetCustomAttributes(attributeType, true);
        Assert.That(attributes, Has.Length.EqualTo(expectedCount));
        foreach (object attribute in attributes)
        {
            Assert.That(attributeType.GetProperty("Callers")!.GetValue(attribute), Is.Empty);
        }
        Assert.That(typeof(InterfaceImplementation).GetCustomAttributes(attributeType, true), Is.Empty);
        Assert.That(typeof(Unannotated).GetCustomAttributes(attributeType, true), Is.Empty);
    }

    /// <summary>Attribute usage matches the declared metadata contract.</summary>
    [TestCase(typeof(ChildOfAttribute), AttributeTargets.Class)]
    [TestCase(typeof(ComponentOfAttribute), AttributeTargets.Class)]
    [TestCase(typeof(ParentAccessAttribute), AttributeTargets.Class | AttributeTargets.Interface)]
    [TestCase(typeof(ChildrenAccessAttribute), AttributeTargets.Class | AttributeTargets.Interface)]
    [TestCase(typeof(ComponentAccessAttribute), AttributeTargets.Class | AttributeTargets.Interface)]
    [TestCase(typeof(SceneContextAccessAttribute), AttributeTargets.Class | AttributeTargets.Interface)]
    public void ConstraintAttributeUsageIsRepeatableAndInherited(Type attributeType, AttributeTargets targets)
    {
        AttributeUsageAttribute usage = (AttributeUsageAttribute)attributeType.GetCustomAttributes(typeof(AttributeUsageAttribute), false).Single();
        Assert.That(usage.ValidOn, Is.EqualTo(targets));
        Assert.That(usage.AllowMultiple, Is.True);
        Assert.That(usage.Inherited, Is.True);
    }

    /// <summary>Unmarked types have no direct ownership declarations.</summary>
    [TestCase(typeof(ChildOfAttribute))]
    [TestCase(typeof(ComponentOfAttribute))]
    public void UnannotatedTypeHasNoOwnershipDeclaration(Type attributeType)
    {
        Assert.That(typeof(Unannotated).GetCustomAttributes(attributeType, false), Is.Empty);
    }
}
