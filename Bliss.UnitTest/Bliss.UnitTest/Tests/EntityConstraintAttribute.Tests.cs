using System.Reflection;
using Bliss.Core;

namespace Bliss.Tests;

/// <summary>Verifies the declarative entity constraint contracts.</summary>
public class EntityConstraintAttributeTests
{
    private const int READ_ACCESS_VALUE = 1;
    private const int MUTATE_ACCESS_VALUE = 2;
    private const int READ_AND_MUTATE_ACCESS_VALUE = 3;

    /// <summary>Read and mutation are independent flags with fixed public numeric values.</summary>
    [Test]
    public void TreeAccessFlagsAreIndependentAndComposable()
    {
        Assert.That(typeof(ETreeAccess).IsDefined(typeof(FlagsAttribute), false), Is.True);
        Assert.That((int)ETreeAccess.Read, Is.EqualTo(READ_ACCESS_VALUE));
        Assert.That((int)ETreeAccess.Mutate, Is.EqualTo(MUTATE_ACCESS_VALUE));
        Assert.That((int)(ETreeAccess.Read | ETreeAccess.Mutate), Is.EqualTo(READ_AND_MUTATE_ACCESS_VALUE));
    }

    [ChildOf(typeof(string), typeof(int))]
    [ChildOf(typeof(bool))]
    private class ChildSample { }
    private class ChildDerived : ChildSample { }

    [ComponentOf(typeof(string), typeof(int))]
    [ComponentOf(typeof(bool))]
    private class ComponentSample { }
    private class ComponentDerived : ComponentSample { }

    [ChildOf(typeof(string), null)]
    private class NullParamsAttributeSyntaxFixture { }

    /// <summary>Invalid null params syntax is preserved in attribute metadata.</summary>
    [Test]
    public void NullParamsAttributeSyntaxMetadataIsPreserved()
    {
        CustomAttributeData childAttribute = typeof(NullParamsAttributeSyntaxFixture)
            .GetCustomAttributesData()
            .Single(attribute => attribute.AttributeType == typeof(ChildOfAttribute));

        Assert.That(childAttribute.ConstructorArguments, Has.Count.EqualTo(2));
        Assert.That(childAttribute.ConstructorArguments[0].Value, Is.EqualTo(typeof(string)));
        Assert.That(childAttribute.ConstructorArguments[1].ArgumentType, Is.EqualTo(typeof(Type[])));
        Assert.That(childAttribute.ConstructorArguments[1].Value, Is.Null);
    }

    /// <summary>Ownership declarations reject null required and optional type arguments.</summary>
    [Test]
    public void OwnershipConstructorsRejectNullTypes()
    {
        ArgumentNullException childNullFirstParentException = Assert.Throws<ArgumentNullException>(() => new ChildOfAttribute(null!))!;
        ArgumentNullException componentNullFirstParentException = Assert.Throws<ArgumentNullException>(() => new ComponentOfAttribute(null!))!;
        ArgumentNullException childNullParentTypesException = Assert.Throws<ArgumentNullException>(() => new ChildOfAttribute(typeof(string), (Type[])null!))!;
        ArgumentNullException componentNullParentTypesException = Assert.Throws<ArgumentNullException>(() => new ComponentOfAttribute(typeof(string), (Type[])null!))!;

        Assert.That(childNullFirstParentException.ParamName, Is.EqualTo("firstParentType"));
        Assert.That(componentNullFirstParentException.ParamName, Is.EqualTo("firstParentType"));
        Assert.That(childNullParentTypesException.ParamName, Is.EqualTo("otherParentTypes"));
        Assert.That(componentNullParentTypesException.ParamName, Is.EqualTo("otherParentTypes"));

        Type[] nullParentTypes = { null! };
        ArgumentException childNullParentElementException = Assert.Throws<ArgumentException>(() => new ChildOfAttribute(typeof(string), nullParentTypes))!;
        ArgumentException componentNullParentElementException = Assert.Throws<ArgumentException>(() => new ComponentOfAttribute(typeof(string), nullParentTypes))!;

        Assert.That(childNullParentElementException.ParamName, Is.EqualTo("otherParentTypes"));
        Assert.That(componentNullParentElementException.ParamName, Is.EqualTo("otherParentTypes"));
        Assert.That(childNullParentElementException.Message, Does.StartWith("The parent type list cannot contain null types."));
        Assert.That(componentNullParentElementException.Message, Does.StartWith("The parent type list cannot contain null types."));
    }

    /// <summary>Access declarations reject null caller arrays and entries.</summary>
    [Test]
    public void AccessConstructorsRejectNullCallers()
    {
        Type[] nullCallers = null!;
        Type[] nullCallerEntry = { null! };
        Func<Type[], Attribute>[] accessConstructors =
        {
            callers => new ParentAccessAttribute(ETreeAccess.Read, callers),
            callers => new ChildrenAccessAttribute(ETreeAccess.Read, callers),
            callers => new ComponentAccessAttribute(ETreeAccess.Read, callers),
            callers => new SceneContextAccessAttribute(ETreeAccess.Read, callers)
        };

        foreach (Func<Type[], Attribute> createAttribute in accessConstructors)
        {
            ArgumentNullException nullCallersException = Assert.Throws<ArgumentNullException>(() => createAttribute(nullCallers))!;
            ArgumentException nullCallerEntryException = Assert.Throws<ArgumentException>(() => createAttribute(nullCallerEntry))!;

            Assert.That(nullCallersException.ParamName, Is.EqualTo("callers"));
            Assert.That(nullCallerEntryException.ParamName, Is.EqualTo("callers"));
            Assert.That(nullCallerEntryException.Message, Does.StartWith("The caller list cannot contain null types."));
        }
    }

    /// <summary>Omitting optional caller lists remains an empty declaration.</summary>
    [Test]
    public void AccessConstructorsAllowOmittedCallers()
    {
        Assert.That(new ParentAccessAttribute(ETreeAccess.Read).Callers, Is.Empty);
        Assert.That(new ChildrenAccessAttribute(ETreeAccess.Read).Callers, Is.Empty);
        Assert.That(new ComponentAccessAttribute(ETreeAccess.Read).Callers, Is.Empty);
        Assert.That(new SceneContextAccessAttribute(ETreeAccess.Read).Callers, Is.Empty);
    }

    /// <summary>Access declarations retain their construction-time caller list when the input changes.</summary>
    [Test]
    public void AccessConstructorsSnapshotCallerArrays()
    {
        Type[] callers = { typeof(string) };
        ParentAccessAttribute parentAccess = new(ETreeAccess.Read, callers);
        ChildrenAccessAttribute childrenAccess = new(ETreeAccess.Read, callers);
        ComponentAccessAttribute componentAccess = new(ETreeAccess.Read, callers);
        SceneContextAccessAttribute sceneContextAccess = new(ETreeAccess.Read, callers);

        callers[0] = typeof(int);

        Assert.That(parentAccess.Callers, Is.EqualTo(new[] { typeof(string) }));
        Assert.That(childrenAccess.Callers, Is.EqualTo(new[] { typeof(string) }));
        Assert.That(componentAccess.Callers, Is.EqualTo(new[] { typeof(string) }));
        Assert.That(sceneContextAccess.Callers, Is.EqualTo(new[] { typeof(string) }));
    }

    /// <summary>Each ownership declaration retains its parent types and requires an explicit parent.</summary>
    /// <param name="sampleType">The type whose ownership declarations are inspected.</param>
    /// <param name="attributeType">The ownership attribute type to inspect.</param>
    [TestCase(typeof(ChildSample), typeof(ChildOfAttribute))]
    [TestCase(typeof(ComponentSample), typeof(ComponentOfAttribute))]
    public void OwnershipDeclarationsPreserveParentTypes(Type sampleType, Type attributeType)
    {
        object[] attributes = sampleType.GetCustomAttributes(attributeType, false);
        Assert.That(attributes.Select(attribute => (Type[])attributeType.GetProperty("ParentTypes")!.GetValue(attribute)!), Is.EquivalentTo(new[]
        {
            new[] { typeof(string), typeof(int) }, new[] { typeof(bool) }
        }));
        Assert.That(attributeType.GetConstructor(Type.EmptyTypes), Is.Null);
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
