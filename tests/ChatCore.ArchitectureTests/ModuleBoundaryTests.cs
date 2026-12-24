using System.Xml.Linq;

namespace ChatCore.ArchitectureTests;

/// <summary>NFR-040: the modules in src/Modules respect the boundary rules.</summary>
public sealed class ModuleBoundaryTests
{
    private static readonly string _modulesDirectory = Path.Combine(FindRepositoryRoot(), "src", "Modules");

    private static readonly string[] _projectFiles =
        Directory.GetFiles(_modulesDirectory, "*.csproj", SearchOption.AllDirectories);

    [Fact]
    public void Modules_respect_the_boundary_rules()
    {
        var assemblyNames = _projectFiles.Select(file => Path.GetFileNameWithoutExtension(file)).ToArray();

        // A project missing from the output folder would otherwise go unchecked.
        Assert.NotEmpty(assemblyNames);
        Assert.All(assemblyNames, name => Assert.True(
            File.Exists(Path.Combine(AppContext.BaseDirectory, name + ".dll")),
            $"{name} is not referenced by ChatCore.Host, so the boundary rules cannot check it."));

        AssertNone(ModuleBoundaries.FindViolations(AppContext.BaseDirectory, assemblyNames));
    }

    [Fact]
    public void Module_projects_reference_other_modules_only_through_contracts()
    {
        AssertNone([.. _projectFiles.SelectMany(file => ModuleBoundaries.FindProjectReferenceViolations(
            Path.GetFileNameWithoutExtension(file),
            XDocument.Load(file)))]);
    }

    private static void AssertNone(IReadOnlyList<Violation> violations) =>
        Assert.True(violations.Count == 0, string.Join('\n', violations));

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "ChatCore.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("ChatCore.slnx was not found.");
    }
}
