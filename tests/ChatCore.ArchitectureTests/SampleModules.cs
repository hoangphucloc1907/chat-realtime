using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace ChatCore.ArchitectureTests;

/// <summary>Compiles small sample modules and runs the boundary rules on them, to prove that each rule reports a violation.</summary>
internal static class SampleModules
{
    // The real modules are left out so that a sample can define an assembly with the same name.
    private static readonly MetadataReference[] _platformReferences =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(path => !Path.GetFileName(path).StartsWith("ChatCore.", StringComparison.Ordinal))
            .Select(path => MetadataReference.CreateFromFile(path)),
    ];

    /// <summary>Each sample may use the samples listed before it. The Platform library is not a module and is not checked.</summary>
    public static IReadOnlyList<Violation> FindViolations(params (string AssemblyName, string Source)[] samples)
    {
        var directory = Directory.CreateTempSubdirectory("chatcore-architecture-").FullName;
        try
        {
            var references = new List<MetadataReference>(_platformReferences);
            foreach (var (assemblyName, source) in samples)
            {
                var path = Path.Combine(directory, assemblyName + ".dll");
                var compilation = CSharpCompilation.Create(
                    assemblyName,
                    [CSharpSyntaxTree.ParseText(source)],
                    references,
                    new CSharpCompilationOptions(
                        OutputKind.DynamicallyLinkedLibrary,
                        optimizationLevel: OptimizationLevel.Release));
                var result = compilation.Emit(path);
                if (!result.Success)
                {
                    throw new InvalidOperationException(
                        $"Sample {assemblyName} does not compile:\n{string.Join('\n', result.Diagnostics)}");
                }

                references.Add(MetadataReference.CreateFromFile(path));
            }

            return ModuleBoundaries.FindViolations(directory, [
                .. samples.Select(sample => sample.AssemblyName).Where(name => name != "ChatCore.Platform"),
            ]);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Checks one member of a class in the given layer of the Messaging module.</summary>
    public static IReadOnlyList<Violation> CheckMember(string layer, string member) =>
        FindViolations(("ChatCore.Messaging", $$"""
            #nullable enable
            namespace ChatCore.Messaging.{{layer}} { internal sealed class Sample { {{member}} } }
            """));

    /// <summary>Every violation belongs to the expected rule, so that a sample cannot pass for another reason.</summary>
    public static void AssertReported(IReadOnlyList<Violation> violations, Rule rule, string detail)
    {
        Assert.NotEmpty(violations);
        Assert.All(violations, violation => Assert.Equal(rule, violation.Rule));
        Assert.Contains(violations, violation => violation.ToString().Contains(detail, StringComparison.Ordinal));
    }
}
