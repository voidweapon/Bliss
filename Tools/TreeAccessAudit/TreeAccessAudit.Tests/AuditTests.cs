using System.Text.Json;
using NUnit.Framework;

namespace TreeAccessAudit;

[NonParallelizable]
internal sealed class AuditTests
{
    private const string CONTRACTS = """
        namespace Bliss.Base { public class SubClassOf<T> {} }
        namespace Bliss.Core {
            /// <summary>Distinguishes read and mutation permissions.</summary>
            public enum ETreeAccess { Read = 1, Mutate = 2 }
            /// <summary>Declares who can access a fixture entity's children.</summary>
            public class ChildrenAccessAttribute(ETreeAccess access, params System.Type[] callers) : System.Attribute {}
            /// <summary>Declares who can access a fixture entity's parent.</summary>
            public class ParentAccessAttribute(ETreeAccess access, params System.Type[] callers) : System.Attribute {}
            /// <summary>Declares who can access a fixture entity's scene context.</summary>
            public class SceneContextAccessAttribute(ETreeAccess access, params System.Type[] callers) : System.Attribute {}
        }
        namespace Bliss {
            /// <summary>Provides the fixture API that the analyzer recognizes as an entity.</summary>
            public class Entity {
                /// <summary>Gets the parent used for read-access cases.</summary>
                public Entity Parent { get; }
                /// <summary>Models a child lookup without constructing a tree.</summary>
                public Entity GetChild() => this;
                /// <summary>Models child insertion using a runtime type.</summary>
                public void AddChild(System.Type type) {}
            }
            /// <summary>Provides an interface-typed child lookup for unresolved access cases.</summary>
            public interface ITree { Entity GetChild(); }
            /// <summary>Provides the static scene API used to test anchor selection.</summary>
            public static class LevelSceneFactory { public static void Enable(Entity entity) {} }
        }
        """;
    private const string VISITS = """
        using System;
        using Bliss;
        using Bliss.Base;
        using Bliss.Core;
        [ParentAccess(ETreeAccess.Read), SceneContextAccess(ETreeAccess.Mutate, typeof(Caller))]
        sealed class Subject : Entity { public Entity Own() => this.Parent; }
        sealed class Open : Entity {}
        [ChildrenAccess(ETreeAccess.Read)]
        sealed class Unused : Entity {}
        [ChildrenAccess(ETreeAccess.Read, typeof(SubClassOf<Caller>))]
        sealed class AllowedToDescendant : Entity {}
        class Caller {
            /// <summary>Exercises direct, indirect, and static scene accesses from one caller.</summary>
            public void Visit(Subject s, Open o, Entity b, ITree i, Type type, AllowedToDescendant a) {
                _ = s.Parent;
                _ = o.GetChild();
                _ = b.GetChild();
                _ = i.GetChild();
                s.AddChild(type);
                _ = typeof(Subject).GetProperty(nameof(Subject.Parent));
                _ = typeof(string).GetProperty("Parent");
                LevelSceneFactory.Enable(s);
                _ = a.GetChild();
            }
        }
        sealed class Derived : Caller {
            public Entity Visit(AllowedToDescendant a) => a.GetChild();
        }
        """;
    private string _root = null!;

    /// <summary>Creates the fixture input directory.</summary>
    [SetUp]
    public void SetUp() => _root = Directory.CreateDirectory(
        Path.Combine(TestContext.CurrentContext.TestDirectory, Guid.NewGuid().ToString("N"))).FullName;

    /// <summary>Removes this test's input directory.</summary>
    [TearDown]
    public void TearDown() => Directory.Delete(_root, recursive: true);

    /// <summary>Checks each access classification against its source position and JSON representation.</summary>
    [Test]
    public async Task ClassifiesReportByExactSourceLocation()
    {
        File.WriteAllText(Path.Combine(_root, "Contracts.cs"), CONTRACTS);
        File.WriteAllText(Path.Combine(_root, "Visits.cs"), VISITS);
        var report = await Audit.run(_root);

        Assert.That(report.ScanWarnings, Is.Empty);
        Assert.That(report.TargetTypes, Is.EqualTo(new[] { "AllowedToDescendant", "Open", "Subject" }));
        Assert.That(report.DeclaredConstraints.Select(item => item.Target),
            Is.EqualTo(new[] { "AllowedToDescendant", "Subject", "Subject", "Unused" }));
        Assert.That(report.OpenAccesses.Select(item => (item.Path, item.Line, item.Column, item.Operation)),
            Is.EqualTo(new[] { ("Visits.cs", 16, 13, "Read") }));
        Assert.That(report.CoveredAccesses.Select(item => (item.Line, item.Operation)),
            Is.EqualTo(new[] { (6, "Read"), (22, "Mutate"), (27, "Read") }));
        Assert.That(report.DeniedAccesses.Select(item => item.Line), Is.EqualTo(new[] { 15, 23 }));
        Assert.That(report.UnresolvedAccesses.Select(item => (item.Line, item.Reason)),
            Is.EqualTo(new[] { (17, "non_concrete_target"), (18, "non_concrete_target"), (19, "runtime_type"), (20, "reflection") }));

        using var output = new StringWriter();
        var original = Console.Out;
        try
        {
            Console.SetOut(output);
            Assert.That(await Program.Main(["--root", _root, "--format", "json", "--fail-on-uncovered"]), Is.EqualTo(1));
            using var json = JsonDocument.Parse(output.ToString());
            Assert.That(json.RootElement.GetProperty("schemaVersion").GetInt32(), Is.EqualTo(1));
            var open = json.RootElement.GetProperty("openAccesses")[0];
            Assert.That(open.GetProperty("path").GetString(), Is.EqualTo("Visits.cs"));
            Assert.That(open.GetProperty("attribute").GetString(), Is.EqualTo("Bliss.Core.ChildrenAccessAttribute"));
            Assert.That(open.GetProperty("reason").ValueKind, Is.EqualTo(JsonValueKind.Null));
        }
        finally
        {
            Console.SetOut(original);
        }
    }

    /// <summary>Empty inputs and inputs with unapplied attributes both return an empty report.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task NoApplicationsProducesEmptyReport(bool withSource)
    {
        if (withSource)
        {
            File.WriteAllText(Path.Combine(_root, "Contracts.cs"), CONTRACTS);
            File.WriteAllText(Path.Combine(_root, "Use.cs"),
                "sealed class Open : Bliss.Entity { void Visit(Open other) { _ = other.GetChild(); } }");
        }
        var report = await Audit.run(_root);
        Assert.That(report.Summary, Is.EqualTo(new Totals(0, 0, 0, 0, 0, 0)));
        Assert.That(report.ScanWarnings.Select(item => item.Code), Is.EqualTo(new[] { "no_access_declarations" }));
        using var text = new StringWriter();
        report.writeText(text);
        Assert.That(text.ToString(), Does.Contain("An empty report does not mean there are no open tree accesses."));
    }

    /// <summary>Reports malformed MSBuild input on stderr without emitting a coverage report.</summary>
    [TestCase("Server/Server.sln")]
    [TestCase("Unity/Unity.sln")]
    [TestCase("Server/Server.csproj")]
    public async Task MalformedMsbuildInputExitsTwo(string path)
    {
        File.WriteAllText(Path.Combine(_root, "Contracts.cs"), CONTRACTS);
        createSolution("Server");
        createSolution("Unity");
        if (path.EndsWith(".csproj", StringComparison.Ordinal))
        {
            File.AppendAllText(Path.Combine(_root, "Server", "Server.sln"), """

                Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Unity", "../Unity/Unity.csproj", "{C0836551-B2A2-48BA-A48B-2EB90C4AA1A4}"
                EndProject
                """);
        }
        File.WriteAllText(Path.Combine(_root, path), "invalid MSBuild input");

        using var output = new StringWriter();
        using var error = new StringWriter();
        var originalOutput = Console.Out;
        var originalError = Console.Error;
        try
        {
            Console.SetOut(output);
            Console.SetError(error);
            Assert.That(await Program.Main(["--root", _root, "--format", "json"]), Is.EqualTo(2));
        }
        finally
        {
            Console.SetOut(originalOutput);
            Console.SetError(originalError);
        }
        Assert.That(output.ToString(), Is.Empty);
        Assert.That(error.ToString(), Does.Contain(Path.GetFileName(path)));
    }

    /// <summary>Shared source is counted once across contexts; generated directories never contribute.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task CountsSharedSourceOnceAcrossAvailableContexts(bool withUnity)
    {
        File.WriteAllText(Path.Combine(_root, "Contracts.cs"), CONTRACTS);
        File.WriteAllText(Path.Combine(_root, "Shared.cs"), """
            using Bliss;
            using Bliss.Core;
            [ParentAccess(ETreeAccess.Read)]
            sealed class Shared : Entity { Entity Read() => this.Parent; }
            """);
        createSolution("Server");
        var generated = Directory.CreateDirectory(Path.Combine(_root, "Server", "Model", "Generated"));
        File.WriteAllText(Path.Combine(generated.FullName, "Pollution.cs"), """
            [Bliss.Core.ParentAccess(Bliss.Core.ETreeAccess.Read)]
            sealed class GeneratedTarget : Bliss.Entity
            {
                Bliss.Entity Read() => this.Parent;
            }
            """);
        if (withUnity)
        {
            createSolution("Unity");
            File.WriteAllText(Path.Combine(_root, "Unity", "Client.cs"),
                "sealed class Client : Bliss.Entity { void Read(Client other) { _ = other.GetChild(); } }");
        }

        if (!Microsoft.Build.Locator.MSBuildLocator.IsRegistered)
            Microsoft.Build.Locator.MSBuildLocator.RegisterDefaults();
        var report = await Audit.run(_root);
        Assert.That(report.CoveredAccesses.Select(item => item.Path), Is.EqualTo(new[] { "Shared.cs" }));
        Assert.That(report.DeclaredConstraints, Has.Length.EqualTo(1));
        Assert.That(report.OpenAccesses.Select(item => item.Path),
            Is.EqualTo(withUnity ? new[] { "Unity/Client.cs" } : Array.Empty<string>()));
        Assert.That(report.ScanWarnings.Count(item => item.Code == "unity_project_context_missing"),
            Is.EqualTo(withUnity ? 0 : 1));
    }

    private void createSolution(string name)
    {
        var path = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
        File.WriteAllText(Path.Combine(path, $"{name}.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup><Compile Include="../*.cs" /></ItemGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(path, $"{name}.sln"), $$"""
            Microsoft Visual Studio Solution File, Format Version 12.00
            Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "{{name}}", "{{name}}.csproj", "{C0836551-B2A2-48BA-A48B-2EB90C4AA1A3}"
            EndProject
            """);
    }
}
