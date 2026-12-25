using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ArchUnitNET.Domain;
using ArchUnitNET.Loader;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace ChatCore.ArchitectureTests;

internal enum Rule
{
    /// <summary>ADR-0002 rule 1: a module uses another module only through its Contracts.</summary>
    ModuleReference,

    /// <summary>CG-11: every type of a main project belongs to one of the layer namespaces.</summary>
    LayerPlacement,

    /// <summary>CG-13: dependencies between layers follow the diagram.</summary>
    LayerDirection,

    /// <summary>CG-05: domain and application do not reference infrastructure SDKs or ASP.NET Core.</summary>
    InfrastructureSdk,

    /// <summary>CG-12: the only public type outside Contracts is the composition class.</summary>
    PublicType,

    /// <summary>ADR-0002 rule 2: a module does not use the PostgreSQL schema of another module.</summary>
    SchemaAccess,
}

internal sealed record Violation(Rule Rule, string Source, string Detail);

/// <summary>
/// The module boundary rules (NFR-040). References and visibility are read from the compiled assemblies;
/// ArchUnitNET supplies the dependencies of each type, Mono.Cecil the assembly metadata and string literals.
/// </summary>
internal static partial class ModuleBoundaries
{
    private const string Prefix = "ChatCore.";
    private const string ContractsSuffix = ".Contracts";
    private const string Domain = "Domain";
    private const string Application = "Application";
    private const string Ports = "Application.Ports";
    private const string Infrastructure = "Infrastructure";
    private const string Endpoints = "Endpoints";

    // Schemas in docs/03-design/data-model.md. A new module must be added here; null means "has no database access".
    private static readonly Dictionary<string, string?> _schemaByModule = new()
    {
        ["Analytics"] = "analytics",
        ["Identity"] = "identity",
        ["Media"] = "media",
        ["Messaging"] = "messaging",
        ["Notification"] = "notification",
        ["Presence"] = "presence",
        ["Realtime"] = null,
        ["TrustSafety"] = "trust",
    };

    // "platform" is written only through the Platform library (IOutboxWriter and others), never by a module directly.
    private static readonly string[] _schemas = [.. _schemaByModule.Values.OfType<string>(), "platform", "search"];

    // The arrows of the CG-13 diagram, plus Ports -> Domain, because port signatures use domain types.
    // Every layer may also use the Contracts of its own module.
    private static readonly Dictionary<string, string[]> _allowedLayers = new()
    {
        [Domain] = [],
        [Application] = [Ports, Domain],
        [Ports] = [Domain],
        [Infrastructure] = [Ports, Domain],
        [Endpoints] = [Application],
    };

    private static readonly string[] _layersUsingOtherContracts = [Application, Ports];
    private static readonly string[] _layersWithoutSdks = [Domain, Application, Ports];

    private static readonly HashSet<string> _baseClassLibrary =
    [
        .. Directory.GetFiles(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "*.dll")
            .Select(file => Path.GetFileNameWithoutExtension(file)),
    ];

    // Database and network clients in the base class library: used only behind a port, like an SDK.
    private static readonly string[] _clientLibraries =
        ["System.Data.Common", "System.Net.Http", "System.Net.Sockets", "System.Net.WebSockets.Client"];

    // EF Core methods whose last string argument is a schema, as in ToTable("users", "identity").
    private static readonly string[] _mappingMethods = ["ToTable", "ToView", "ToFunction", "HasSequence"];

    // A schema-qualified name where SQL expects a table or type, optionally preceded by the database name. Matching the
    // position keeps out aliases (media.id), feature flags (presence.typing) and most log messages.
    [GeneratedRegex(
        """
        (?: \bfrom\s+ (?:[\w."\s]+,\s*)*                  # FROM a, b
          | \b(?:join|into|table|only|using|truncate|references|view|sequence)\s+
          | \bupdate\s+ (?=[^;]*\bset\b)
          | \bindex\b [^;()]* \bon\s+
          | :: )
        (?:"?\w+"?\.)? "?(?<schema>\w+)"?\."?\w+\b(?!\.\w)
        """,
        RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex QualifiedTable();

    public static IReadOnlyList<Violation> FindViolations(string directory, IReadOnlyCollection<string> assemblyNames)
    {
        var violations = new List<Violation>();
        var loader = new ArchLoader()
            // The cache is global and keyed by module name only, so two samples of the same module would share a result.
            .WithoutArchitectureCache();

        foreach (var name in assemblyNames)
        {
            loader.LoadFilteredDirectory(directory, name + ".dll");
            using var assembly = AssemblyDefinition.ReadAssembly(Path.Combine(directory, name + ".dll"));
            violations.AddRange(FindModuleReferences(name, assembly.MainModule));
            violations.AddRange(FindSchemaAccess(name, assembly.MainModule));
            if (IsContracts(name))
            {
                violations.AddRange(FindSdksInContracts(name, assembly.MainModule));
            }
            else
            {
                violations.AddRange(FindForbiddenCatches(name, assembly.MainModule));
                violations.AddRange(FindPublicTypes(name, assembly.MainModule));
            }
        }

        var mainAssemblies = assemblyNames.Where(name => !IsContracts(name)).ToHashSet();
        foreach (var type in loader.Build().Types.Where(type => mainAssemblies.Contains(AssemblyName(type))))
        {
            violations.AddRange(FindLayerViolations(AssemblyName(type), type));
        }

        return [.. violations.Distinct()];
    }

    /// <summary>
    /// Checks the project file as well, because the compiler leaves no trace of a reference that is unused
    /// or used only for constants.
    /// </summary>
    public static IReadOnlyList<Violation> FindProjectReferenceViolations(string projectName, XDocument project) =>
    [
        .. project.Descendants("ProjectReference")
            .Select(reference => ((string?)reference.Attribute("Include") ?? "").Split('/', '\\')[^1])
            .Select(file => Path.GetFileNameWithoutExtension(file))
            .Where(target => IsForeignInternal(projectName, target))
            .Select(target => new Violation(Rule.ModuleReference, projectName, target)),
    ];

    private static IEnumerable<Violation> FindModuleReferences(string assemblyName, ModuleDefinition module) =>
        module.GetTypeReferences()
            .Where(type => IsForeignInternal(assemblyName, type.Scope.Name))
            .Select(type => new Violation(Rule.ModuleReference, assemblyName, type.FullName));

    /// <summary>Domain and application use Contracts, so an SDK type there would reach them in every module.</summary>
    private static IEnumerable<Violation> FindSdksInContracts(string assemblyName, ModuleDefinition module) =>
        module.GetTypeReferences()
            .Where(type => !IsModuleAssembly(type.Scope.Name) && !IsAllowedInDomainAndApplication(type.Scope.Name))
            .Select(type => new Violation(
                Rule.InfrastructureSdk, assemblyName, $"{type.FullName} ({type.Scope.Name})"));

    private static IEnumerable<Violation> FindPublicTypes(string assemblyName, ModuleDefinition module) =>
        module.GetTypes()
            .Where(type => IsVisible(type) && type.FullName != $"{assemblyName}.{ModuleOf(assemblyName)}Module")
            .Select(type => new Violation(Rule.PublicType, assemblyName, type.FullName));

    // Names with '<' come from the compiler, for example for extension blocks.
    private static bool IsVisible(TypeDefinition type) =>
        !type.Name.Contains('<', StringComparison.Ordinal)
        && (type.IsNested ? type.IsNestedPublic && IsVisible(type.DeclaringType) : type.IsPublic);

    private static IEnumerable<Violation> FindLayerViolations(string assemblyName, IType type)
    {
        var layer = LayerOf(assemblyName, type.FullName);
        if (layer is null)
        {
            // The composition class wires all layers together; source generators choose their own namespaces.
            var isGenerated = type.Attributes.Any(attribute => attribute.Name == "GeneratedCodeAttribute")
                && !type.FullName.StartsWith(Prefix, StringComparison.Ordinal);
            var compositionClass = $"{assemblyName}.{ModuleOf(assemblyName)}Module";
            if (type.FullName != compositionClass
                && !type.FullName.StartsWith(compositionClass + "+", StringComparison.Ordinal)
                && !isGenerated)
            {
                yield return new Violation(Rule.LayerPlacement, assemblyName, type.FullName);
            }

            yield break;
        }

        // A generic parameter (T) is a dependency for ArchUnitNET; its constraints are separate dependencies.
        foreach (var target in type.Dependencies
            .Select(dependency => dependency.Target)
            .Where(target => target is not ArchUnitNET.Domain.GenericParameter))
        {
            var targetAssembly = AssemblyName(target);
            if (FindForbiddenDependency(assemblyName, layer, target.FullName, targetAssembly) is { } rule)
            {
                yield return new Violation(rule, type.FullName, $"{target.FullName} ({targetAssembly})");
            }
        }
    }

    /// <summary>ArchUnitNET 0.13.5 does not see a type that appears only in a catch clause.</summary>
    private static IEnumerable<Violation> FindForbiddenCatches(string assemblyName, ModuleDefinition module)
    {
        var catches =
            from type in module.GetTypes()
            let layer = LayerOf(assemblyName, type.FullName)
            where layer is not null
            from method in type.Methods
            where method.HasBody
            from handler in method.Body.ExceptionHandlers
            where handler.CatchType is not null and not Mono.Cecil.GenericParameter
            select (type, layer, handler.CatchType);

        foreach (var (type, layer, target) in catches)
        {
            var targetAssembly = target.Scope is ModuleDefinition ? assemblyName : target.Scope.Name;
            if (FindForbiddenDependency(assemblyName, layer, target.FullName, targetAssembly) is { } rule)
            {
                yield return new Violation(rule, type.FullName, $"{target.FullName} ({targetAssembly})");
            }
        }
    }

    private static Rule? FindForbiddenDependency(
        string assemblyName, string layer, string targetName, string targetAssembly)
    {
        if (targetAssembly == assemblyName)
        {
            var targetLayer = LayerOf(assemblyName, targetName);
            // A target outside the layers is reported by LayerPlacement, except for the composition class.
            return targetLayer == layer || (targetLayer is not null && _allowedLayers[layer].Contains(targetLayer))
                ? null
                : Rule.LayerDirection;
        }

        if (targetAssembly == assemblyName + ContractsSuffix || IsForeignInternal(assemblyName, targetAssembly))
        {
            return null; // The second case is reported by ModuleReference.
        }

        if (IsModuleAssembly(targetAssembly))
        {
            return _layersUsingOtherContracts.Contains(layer) ? null : Rule.LayerDirection;
        }

        return _layersWithoutSdks.Contains(layer) && !IsAllowedInDomainAndApplication(targetAssembly)
            ? Rule.InfrastructureSdk
            : null;
    }

    private static bool IsAllowedInDomainAndApplication(string assemblyName) =>
        (_baseClassLibrary.Contains(assemblyName) && !_clientLibraries.Contains(assemblyName))
        || assemblyName == "ChatCore.Platform" // Result (CG-25), IOutboxWriter (ADR-0014)
        || (assemblyName.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal)
            && assemblyName.EndsWith(".Abstractions", StringComparison.Ordinal));

    /// <summary>
    /// Looks at the string literals of the assembly: SQL text with a schema-qualified name, and schema names passed to
    /// EF Core. Not detected: names assembled or read from a field at run time, and unqualified names resolved by
    /// search_path.
    /// </summary>
    private static IEnumerable<Violation> FindSchemaAccess(string assemblyName, ModuleDefinition module)
    {
        if (!_schemaByModule.TryGetValue(ModuleOf(assemblyName), out var ownSchema))
        {
            yield return new Violation(
                Rule.SchemaAccess, assemblyName, $"Add the module to {nameof(_schemaByModule)} with its schema.");
            yield break;
        }

        var foreignSchemas = _schemas.Where(schema => schema != ownSchema).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var type in module.GetTypes())
        {
            foreach (var schema in FindSchemas(type).Where(foreignSchemas.Contains))
            {
                yield return new Violation(Rule.SchemaAccess, type.FullName, $"schema {schema}");
            }
        }
    }

    private static IEnumerable<string> FindSchemas(TypeDefinition type)
    {
        var mapped = type.CustomAttributes
            .Where(attribute => attribute.AttributeType.Name == "TableAttribute")
            .SelectMany(attribute => attribute.Properties)
            .Where(property => property.Name == "Schema")
            .Select(property => property.Argument.Value)
            .OfType<string>();

        return mapped.Concat(type.Methods.Where(method => method.HasBody).SelectMany(FindSchemas));
    }

    private static IEnumerable<string> FindSchemas(MethodDefinition method)
    {
        foreach (var instruction in method.Body.Instructions.Where(candidate => candidate.OpCode == OpCodes.Ldstr))
        {
            var literal = (string)instruction.Operand;
            foreach (Match match in QualifiedTable().Matches(literal))
            {
                yield return match.Groups["schema"].Value;
            }

            if (IsMappedSchema(instruction))
            {
                yield return literal;
            }
        }
    }

    /// <summary>True when the literal is the schema argument of an EF Core mapping method.</summary>
    private static bool IsMappedSchema(Instruction literal)
    {
        // The next string or call after the literal shows whether it is the last string argument, and of which method.
        var next = literal.Next;
        while (next is not null && next.OpCode != OpCodes.Ldstr && next.OpCode != OpCodes.Call
            && next.OpCode != OpCodes.Callvirt)
        {
            next = next.Next;
        }

        return next?.Operand is MethodReference method
            && method.DeclaringType.FullName.StartsWith("Microsoft.EntityFrameworkCore.", StringComparison.Ordinal)
            && (method.Name == "HasDefaultSchema"
                || (_mappingMethods.Contains(method.Name)
                    && method.Parameters.Count(parameter => parameter.ParameterType.FullName == "System.String") > 1));
    }

    /// <summary>The main assembly of another module, or the host: everything that is not its Contracts.</summary>
    private static bool IsForeignInternal(string assemblyName, string target) =>
        (IsModuleAssembly(target) || target == "ChatCore.Host")
        && !IsContracts(target)
        && ModuleOf(target) != ModuleOf(assemblyName);

    private static bool IsModuleAssembly(string assemblyName) =>
        assemblyName.StartsWith(Prefix, StringComparison.Ordinal) && _schemaByModule.ContainsKey(ModuleOf(assemblyName));

    private static bool IsContracts(string assemblyName) =>
        assemblyName.EndsWith(ContractsSuffix, StringComparison.Ordinal);

    private static string ModuleOf(string assemblyName) =>
        assemblyName[Prefix.Length..].Replace(ContractsSuffix, "", StringComparison.Ordinal);

    // Ports is a namespace inside Application, so the longest matching layer wins.
    private static string? LayerOf(string assemblyName, string typeName) =>
        _allowedLayers.Keys
            .Where(layer => typeName.StartsWith($"{assemblyName}.{layer}.", StringComparison.Ordinal))
            .MaxBy(layer => layer.Length);

    // ArchUnitNET stores the full assembly name, including version and public key token.
    private static string AssemblyName(IType type) => new AssemblyName(type.Assembly.FullName).Name!;
}
