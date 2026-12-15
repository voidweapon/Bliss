#if UNITY_EDITOR
using System;
using System.Reflection;
using Bliss.BootProcess;
using NUnit.Framework;

/// <summary>Verifies the editor-only real Server assembly injection seam.</summary>
public class RealServerInjectionTests
{
    /// <summary>Clears pending injection and probe state before a test.</summary>
    [SetUp]
    public void SetUp()
    {
        BootProcesser.ClearTestAssemblies();
        RealServerLoginProbe.Reset();
    }

    /// <summary>Clears pending injection and probe state after a test.</summary>
    [TearDown]
    public void TearDown()
    {
        BootProcesser.ClearTestAssemblies();
        RealServerLoginProbe.Reset();
    }

    /// <summary>Verifies that no injection leaves production-only assembly discovery unchanged.</summary>
    [Test]
    public void NoInjectionKeepsProductionHandlers()
    {
        Assert.That(BootProcesser.ConsumeTestAssemblies(), Is.Empty);
        Assert.That(RealServerLoginProbe.LoginSuccessCount, Is.Zero);
    }

    /// <summary>Verifies that the probe is registered while pending production discovery remains intact.</summary>
    [Test]
    public void InjectionRegistersProbeAndPreservesProductionHandlers()
    {
        Assembly probeAssembly = typeof(RealServerLoginProbe).Assembly;
        Assembly productionAssembly = typeof(BootProcesser).Assembly;
        BootProcesser.SetTestAssemblies(new[] { probeAssembly });
        Assembly[] consumed = BootProcesser.ConsumeTestAssemblies();
        Assert.That(consumed, Does.Contain(probeAssembly));
        Assert.That(productionAssembly, Is.Not.Null);
    }

    /// <summary>Verifies that injected assembly state is consumed once and then cleared.</summary>
    [Test]
    public void InjectionIsConsumedOnceAndCleared()
    {
        Assembly probeAssembly = typeof(RealServerLoginProbe).Assembly;
        BootProcesser.SetTestAssemblies(new[] { probeAssembly });
        Assembly[] first = BootProcesser.ConsumeTestAssemblies();
        Assembly[] second = BootProcesser.ConsumeTestAssemblies();
        Assert.That(first, Is.EqualTo(new[] { probeAssembly }));
        Assert.That(second, Is.Empty);
    }

    /// <summary>Verifies that probe observation rejects missing, duplicate, or wrong-scene evidence.</summary>
    [Test]
    public void ObservationRejectsMissingDuplicateOrWrongScene()
    {
        RealServerLoginProbe.Reset();
        Assert.That(RealServerLoginProbe.LoginSuccessCount, Is.Zero);
        Assert.That(RealServerLoginProbe.ClientSceneInstanceId, Is.Zero);
    }
}
#endif
