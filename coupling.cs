#!/usr/bin/env dotnet
#:include eng/Repository.cs
#:package Microsoft.CodeAnalysis.AnalyzerUtilities
#:package Microsoft.CodeAnalysis.CSharp.Workspaces
#:package Microsoft.CodeAnalysis.Workspaces.MSBuild
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeMetrics;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.MSBuild;

if (!OperatingSystem.IsWindows())
    throw new PlatformNotSupportedException("The Windows metrics build needs the WinUI XAML compiler on Windows.");

// MSBuildWorkspace opens the solution in this process.
Directory.SetCurrentDirectory(Repository.Root);
var output = Repository.Artifact("coupling", "report.json");
var observedPath = Repository.Artifact("coupling", "observed.json");
var baseline = Repository.LoadBaseline();

const string solutionPath = "AuthBridge.slnx";
// WinUI's design-time XAML compiler resolves referenced assemblies from the Release output.
var build = Repository.Dotnet("build", solutionPath, "-c", "Release", "--nologo", "--verbosity", "quiet");
if (build != 0)
    return build;

using var workspace = MSBuildWorkspace.Create(new Dictionary<string, string>
{
    ["Configuration"] = "Release",
    // Keep the design-time XAML pass separate from previous builds and publishes.
    ["IntermediateOutputPath"] = Path.Combine("obj", "coupling") + Path.DirectorySeparatorChar,
    ["EnableWinUIDesignTimeGeneratedXamlCompileItems"] = "false",
});
var solution = await workspace.OpenSolutionAsync(solutionPath);
var errors = workspace.Diagnostics.Where(d => d.Kind == WorkspaceDiagnosticKind.Failure).Select(d => d.Message).ToArray();
if (errors.Length != 0)
    throw new InvalidDataException(string.Join(Environment.NewLine, errors));

var sourceRoot = Path.Combine(Repository.Root, "src") + Path.DirectorySeparatorChar;
var typeMetrics = new List<CodeAnalysisMetricData>();
var sourceTrees = new HashSet<SyntaxTree>();
foreach (var project in solution.Projects.Where(p => p.FilePath!.StartsWith(sourceRoot, StringComparison.OrdinalIgnoreCase)))
{
    var compilation = await project.GetCompilationAsync() ?? throw new InvalidDataException($"Cannot compile {project.Name}.");
    var diagnostics = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
    if (diagnostics.Length != 0)
        throw new InvalidDataException(string.Join(Environment.NewLine, diagnostics.Select(d => d.ToString())));
    var metrics = await CodeAnalysisMetricData.ComputeAsync(new CodeMetricsAnalysisContext(compilation, CancellationToken.None));
    typeMetrics.AddRange(metrics.Children.SelectMany(ns => ns.Children));
    var projectRoot = Path.GetDirectoryName(project.FilePath!)!;
    foreach (var document in project.Documents.Where(d => d.FilePath is { } path &&
        Path.GetRelativePath(projectRoot, path).Split(Path.DirectorySeparatorChar)[0] is not (".." or "bin" or "obj")))
    {
        if (await document.GetSyntaxTreeAsync() is { } tree &&
            compilation.Options.SyntaxTreeOptionsProvider?.IsGenerated(tree, CancellationToken.None) != GeneratedKind.MarkedGenerated)
            sourceTrees.Add(tree);
    }
}
var types = typeMetrics
    .Select(type => new
    {
        type = type.Symbol.ToDisplayString(),
        classCoupling = type.CoupledNamedTypes.Count,
        depthOfInheritance = type.DepthOfInheritance ?? throw new InvalidDataException($"No inheritance metric for {type.Symbol}."),
        dependencies = type.CoupledNamedTypes.Select(t => t.ToDisplayString()).Order(StringComparer.Ordinal).ToArray(),
        // Property and event accessors are children of their member rather than of the type.
        methods = type.Children.Concat(type.Children.SelectMany(member => member.Children))
            .Where(member => member.Symbol is IMethodSymbol && member.Symbol.DeclaringSyntaxReferences.Any(IsMethodDeclaration))
            .Select(member => new
            {
                method = member.Symbol.ToDisplayString(),
                maintainabilityIndex = member.MaintainabilityIndex,
                cyclomaticComplexity = member.CyclomaticComplexity,
                sourceLines = member.SourceLines,
                executableLines = member.ExecutableLines,
            }).OrderBy(row => row.method, StringComparer.Ordinal).ToArray(),
    })
    .OrderByDescending(row => row.classCoupling).ThenBy(row => row.type, StringComparer.Ordinal).ToArray();
var methods = types.SelectMany(type => type.methods).ToArray();
if (types.Length == 0 || methods.Length == 0)
    throw new InvalidDataException("Expected both type and handwritten method metrics for AuthBridge.");

var json = new JsonSerializerOptions { WriteIndented = true };
File.WriteAllBytes(output, JsonSerializer.SerializeToUtf8Bytes(types, json));
Console.WriteLine("Class coupling (distinct referenced types):");
foreach (var row in types.Take(10))
    Console.WriteLine($"  {row.classCoupling,3}  {row.type}");

var observed = new Dictionary<string, long>();
var passed = true;
Console.WriteLine($"Roslyn baselines for {types.Length} types and {methods.Length} methods:");
Check("maxClassCoupling", types, t => (t.type, t.classCoupling));
Check("maxTypeDepthOfInheritance", types, t => (t.type, t.depthOfInheritance));
Check("minMethodMaintainabilityIndex", methods, m => (m.method, m.maintainabilityIndex), minimum: true);
Check("maxMethodCyclomaticComplexity", methods, m => (m.method, m.cyclomaticComplexity));
Check("maxMethodSourceLines", methods, m => (m.method, m.sourceLines));
Check("maxMethodExecutableLines", methods, m => (m.method, m.executableLines));
File.WriteAllBytes(observedPath, JsonSerializer.SerializeToUtf8Bytes(observed, json));
return passed ? 0 : 1;

bool IsMethodDeclaration(SyntaxReference declaration) =>
    sourceTrees.Contains(declaration.SyntaxTree) &&
    // Roslyn uses the whole type's source span for a primary constructor.
    declaration.GetSyntax() is not TypeDeclarationSyntax;

void Check<T>(string key, IEnumerable<T> rows, Func<T, (string Symbol, long Value)> measure, bool minimum = false)
{
    var limit = (long)baseline[key];
    if (limit < 0 || (minimum && limit > 100))
        throw new InvalidDataException($"Invalid baseline for {key}: {limit}.");
    var values = rows.Select(measure);
    var worst = minimum ? values.MinBy(row => row.Value) : values.MaxBy(row => row.Value);
    observed.Add(key, worst.Value);
    var message = $"{key}: {worst.Value} (baseline {limit}) - {worst.Symbol}";
    if (minimum ? worst.Value < limit : worst.Value > limit)
    {
        Console.Error.WriteLine($"FAIL {message}");
        passed = false;
    }
    else
        Console.WriteLine(message);
}
