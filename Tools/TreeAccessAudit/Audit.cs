using System.Collections.Immutable;
using Bliss.ProjectRule.Analyzer;
using Microsoft.Build.Construction;
using Microsoft.Build.Evaluation;
using Microsoft.Build.Exceptions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.MSBuild;

namespace TreeAccessAudit;

internal sealed record Warning(string Code, string Message);
internal sealed record Declaration(string Target, string Attribute, int Access, string[] Callers);
internal sealed record Access(string Path, int Line, int Column, string Target, string Attribute, string Operation, string? Reason);
internal sealed record Totals(int Targets, int Declared, int Covered, int Open, int Unresolved, int Denied);
internal sealed record Report(string[] TargetTypes, Declaration[] DeclaredConstraints, Access[] CoveredAccesses,
    Access[] OpenAccesses, Access[] UnresolvedAccesses, Access[] DeniedAccesses, Warning[] ScanWarnings)
{
    /// <summary>Gets the version of the serialized report format.</summary>
    public int SchemaVersion => 1;

    /// <summary>Gets the counts of types, declarations, and access sites in the report.</summary>
    public Totals Summary => new(TargetTypes.Length, DeclaredConstraints.Length, CoveredAccesses.Length,
        OpenAccesses.Length, UnresolvedAccesses.Length, DeniedAccesses.Length);

    internal void writeText(TextWriter writer)
    {
        writer.WriteLine($"Targets: {Summary.Targets}; declared: {Summary.Declared}; covered: {Summary.Covered}; "
            + $"open: {Summary.Open}; unresolved: {Summary.Unresolved}; denied: {Summary.Denied}");
        foreach (Declaration item in DeclaredConstraints)
            writer.WriteLine($"{item.Target}: {item.Attribute} ({item.Access}) [{string.Join(", ", item.Callers)}]");
        writeAccesses(writer, "covered", CoveredAccesses);
        writeAccesses(writer, "open", OpenAccesses);
        writeAccesses(writer, "unresolved", UnresolvedAccesses);
        writeAccesses(writer, "denied", DeniedAccesses);
        foreach (Warning warning in ScanWarnings)
            writer.WriteLine($"{warning.Code}: {warning.Message}");
    }

    private static void writeAccesses(TextWriter writer, string category, Access[] accesses)
    {
        foreach (Access item in accesses)
            writer.WriteLine($"{item.Path}:{item.Line}:{item.Column} {category} {item.Target} {item.Attribute} {item.Operation} {item.Reason}".TrimEnd());
    }
}

internal static class Audit
{
    private const string SERVER_SOLUTION = "Server/Server.sln";
    private const string UNITY_SOLUTION = "Unity/Unity.sln";
    private static readonly HashSet<string> ExcludedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "bin", "obj", "Library", "Packages", "Temp", "LocalArtifacts", "ThirdParty",
        "Plugins", "Tools", "Tests", "PlayModeTests", "Editor", "EditorTools", "BuildTools", "Generated"
    };

    internal static bool isBlissCheckout(string root) =>
        Directory.Exists(Path.Combine(root, "Unity/Assets/Scripts")) || File.Exists(Path.Combine(root, SERVER_SOLUTION));

    internal static async Task<Report> run(string root)
    {
        var warnings = new List<Warning>();
        var compilations = new List<Compilation>();
        if (isBlissCheckout(root))
        {
            await loadSolution(root, SERVER_SOLUTION, compilations, warnings);
            if (File.Exists(Path.Combine(root, UNITY_SOLUTION)))
                await loadSolution(root, UNITY_SOLUTION, compilations, warnings);
            else
                warnings.Add(new("unity_project_context_missing",
                    "Unity-only project context was not scanned; this is not a complete repository coverage report."));
        }
        else
        {
            var trees = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
                .Where(file => isSource(root, file))
                .Select(file => CSharpSyntaxTree.ParseText(File.ReadAllText(file), path: file));
            var platform = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
            compilations.Add(CSharpCompilation.Create("AuditSources", trees,
                platform.Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path)),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)));
            addCompilationWarnings(compilations[0], warnings);
        }

        var declarations = new Dictionary<(string Path, int Offset), Declaration>();
        var bases = new HashSet<string>(StringComparer.Ordinal);
        foreach (Compilation compilation in compilations)
        foreach (SyntaxTree tree in compilation.SyntaxTrees.Where(tree => isSource(root, tree.FilePath)))
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var syntax in tree.GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (model.GetDeclaredSymbol(syntax) is not INamedTypeSymbol type)
                    continue;

                if (type.BaseType is { } parent)
                    bases.Add(parent.OriginalDefinition.ToDisplayString());
                foreach (var attribute in type.GetAttributes())
                {
                    if (attribute.ApplicationSyntaxReference is not { } syntaxRef || syntaxRef.SyntaxTree != tree
                        || !TreeAccessConstraintAnalyzer.IsAccessAttribute(attribute.AttributeClass))
                        continue;
                    var arguments = attribute.ConstructorArguments;
                    if (arguments.Length == 2 && arguments[0].Value is int access)
                        declarations.TryAdd((tree.FilePath, syntaxRef.Span.Start),
                            new(type.OriginalDefinition.ToDisplayString(), attribute.AttributeClass!.ToDisplayString(), access,
                                arguments[1].IsNull ? [] : arguments[1].Values.Select(caller => caller.Value?.ToString() ?? "").ToArray()));
                }
            }
        }

        var observations = new Dictionary<(string Path, int Start, int Length, string Attribute, string Operation),
            (Access Site, string Decision)>();
        if (declarations.Count == 0)
            warnings.Add(new("no_access_declarations", "An empty report does not mean there are no open tree accesses."));
        else
        {
            foreach (Compilation compilation in compilations)
            {
                var diagnostics = await compilation.WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(
                    new TreeAccessConstraintAnalyzer(observe))).GetAnalyzerDiagnosticsAsync();
                foreach (Diagnostic diagnostic in diagnostics)
                    warnings.Add(new("analyzer_failure", diagnostic.GetMessage()));
            }
        }

        var rows = observations.Values.OrderBy(row => row.Site.Path, StringComparer.Ordinal)
            .ThenBy(row => row.Site.Line).ThenBy(row => row.Site.Column)
            .ThenBy(row => row.Site.Attribute, StringComparer.Ordinal).ThenBy(row => row.Site.Operation, StringComparer.Ordinal).ToArray();
        var types = rows.Where(row => row.Site.Reason == null).Select(row => row.Site.Target)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        return new(types, declarations.Values
            .OrderBy(item => item.Target, StringComparer.Ordinal).ThenBy(item => item.Attribute, StringComparer.Ordinal)
            .ThenBy(item => item.Access).ThenBy(item => string.Join("|", item.Callers), StringComparer.Ordinal).ToArray(),
            sites("covered"), sites("open"), sites("unresolved"), sites("denied"),
            warnings.Distinct().OrderBy(item => item.Code, StringComparer.Ordinal).ThenBy(item => item.Message, StringComparer.Ordinal).ToArray());

        Access[] sites(string category) => rows.Where(row => row.Decision == category).Select(row => row.Site).ToArray();

        void observe(ITypeSymbol receiver, string attribute, string operation, Location location, string decision)
        {
            var span = location.GetLineSpan();
            if (!isSource(root, span.Path))
                return;
            string path = relative(root, span.Path);
            string target = receiver.OriginalDefinition.ToDisplayString();
            if (bases.Contains(target) && decision is "covered" or "open" or "denied")
                decision = "non_concrete_target";
            string? reason = decision is "covered" or "open" or "denied" ? null : decision;
            var site = new Access(path, span.StartLinePosition.Line + 1, span.StartLinePosition.Character + 1,
                target, attribute, operation, reason);
            var key = (path, location.SourceSpan.Start, location.SourceSpan.Length, attribute, operation);
            string category = reason == null ? decision : "unresolved";
            if (observations.TryGetValue(key, out var previous) && (previous.Site != site || previous.Decision != category))
                site = site with { Target = "", Reason = "context_conflict" };
            observations[key] = (site, site.Reason == null ? decision : "unresolved");
        }
    }

    private static async Task loadSolution(string root, string path, List<Compilation> compilations, List<Warning> warnings)
    {
        using var workspace = MSBuildWorkspace.Create();
        Solution solution;
        try
        {
            string solutionPath = Path.Combine(root, path);
            using var projects = new ProjectCollection();
            // Workspace loading can skip an invalid project while still returning the other projects.
            foreach (var project in SolutionFile.Parse(solutionPath).ProjectsInOrder)
            {
                if (project.AbsolutePath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
                    && File.Exists(project.AbsolutePath))
                    ProjectRootElement.Open(project.AbsolutePath, projects);
            }
            solution = await workspace.OpenSolutionAsync(solutionPath);
        }
        catch (InvalidProjectFileException error)
        {
            throw new InvalidOperationException($"Could not load {path}: {error.ProjectFile}: {error.Message}", error);
        }
        int previousCount = compilations.Count;
        foreach (var project in solution.Projects.Where(project => project.Language == LanguageNames.CSharp
            && project.Documents.Any(document => isSource(root, document.FilePath))))
        {
            if (await project.GetCompilationAsync() is not { } compilation)
                throw new InvalidOperationException($"Could not obtain compilation for {project.Name}.");
            compilations.Add(compilation);
            addCompilationWarnings(compilation, warnings);
        }
        if (compilations.Count == previousCount)
            throw new InvalidOperationException($"No production C# context could be loaded from {path}.");
        warnings.AddRange(workspace.Diagnostics.Select(item => new Warning("project_load", item.Message)));
    }

    private static void addCompilationWarnings(Compilation compilation, List<Warning> warnings)
    {
        foreach (var errors in compilation.GetDiagnostics().Where(item => item.Severity == DiagnosticSeverity.Error)
            .GroupBy(item => item.Id))
            warnings.Add(new("compilation_error", $"{compilation.AssemblyName}: {errors.Count()} {errors.Key} diagnostic(s); first: {errors.First()}"));
    }

    private static string relative(string root, string file) => Path.GetRelativePath(root, file).Replace('\\', '/');

    private static bool isSource(string root, string? file)
    {
        if (string.IsNullOrEmpty(file))
            return false;
        string path = relative(root, file);
        return !path.StartsWith("../", StringComparison.Ordinal)
            && !path.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase)
            && !path.EndsWith(".generated.cs", StringComparison.OrdinalIgnoreCase)
            && !path.Split('/').SkipLast(1).Any(ExcludedDirectories.Contains);
    }
}
