using System.Reflection;
using Innovayse.Hostpanel.Plugins.Inecobank.Application;
using Innovayse.Hostpanel.Plugins.Inecobank.Application.Interfaces;
using Innovayse.Hostpanel.Plugins.Inecobank.Infrastructure;

namespace Innovayse.Hostpanel.Plugins.Inecobank.Tests.Architecture;

/// <summary>
/// The plugin's layers point inward only: Infrastructure may use Application and Domain, Application may use
/// Domain, and Domain uses neither. The scan reads the signatures of every type (base types, interfaces, fields,
/// properties, method and constructor parameters and returns), which is where a dependency between layers shows.
/// </summary>
public sealed class LayerDependencyTests
{
    /// <summary>The root namespace of the plugin, the parent of the three layer namespaces.</summary>
    private const string Root = "Innovayse.Hostpanel.Plugins.Inecobank";

    /// <summary>Every member, whatever its visibility, declared by the type itself.</summary>
    private const BindingFlags AllMembers =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    /// <summary>The plugin assembly under inspection.</summary>
    private static readonly Assembly Plugin = typeof(InecobankPaymentGateway).Assembly;

    /// <summary>The plugin entry point named in <c>plugin.json</c>; the one Application type that composes Infrastructure.</summary>
    private static readonly Type EntryPoint = typeof(InecobankPaymentGateway);

    /// <summary>Domain holds the pure gateway rules and references neither Application nor Infrastructure.</summary>
    [Fact]
    public void Domain_ReferencesNeitherApplicationNorInfrastructure()
    {
        var offenders = Violations("Domain", ["Application", "Infrastructure"], entryPointExempt: false);

        offenders.Should().BeEmpty("Domain is the innermost layer");
    }

    /// <summary>Application depends on Domain and its own ports; only the entry point may name an Infrastructure type, to compose it.</summary>
    [Fact]
    public void Application_ReferencesNoInfrastructure_ExceptInTheEntryPoint()
    {
        var offenders = Violations("Application", ["Infrastructure"], entryPointExempt: true);

        offenders.Should().BeEmpty("Application reaches the outside only through ports, and the entry point composes the adapter");
    }

    /// <summary>The scan sees real references: the Infrastructure client names the Application port it implements.</summary>
    [Fact]
    public void Scan_SeesTheClientsReferenceToItsPort()
    {
        var referenced = Referenced(typeof(InecobankApiClient));

        referenced.Should().Contain(typeof(IInecobankApi));
    }

    /// <summary>Every plugin type lives in one of the three layer namespaces, so the rules above cover all the code.</summary>
    [Fact]
    public void EveryType_LivesInALayer()
    {
        var strays = Plugin.GetTypes()
            .Where(type => type.DeclaringType is null && !IsCompilerGenerated(type))
            .Where(type => !LayerNames.Any(layer => InLayer(type, layer)))
            .Select(type => type.FullName);

        strays.Should().BeEmpty();
    }

    /// <summary>Gets the layer folder names.</summary>
    private static string[] LayerNames => ["Domain", "Application", "Infrastructure"];

    /// <summary>Finds the types of a layer that reference a forbidden layer.</summary>
    /// <param name="layer">The layer to scan.</param>
    /// <param name="forbidden">The layers it must not reference.</param>
    /// <param name="entryPointExempt">Whether the plugin entry point, and the types nested in it, are skipped.</param>
    /// <returns>One line per offending type and the type it references.</returns>
    private static List<string> Violations(string layer, string[] forbidden, bool entryPointExempt)
    {
        var offenders = new List<string>();
        foreach (var type in Plugin.GetTypes().Where(type => InLayer(type, layer)))
        {
            if (entryPointExempt && Outermost(type) == EntryPoint)
            {
                continue;
            }

            foreach (var referenced in Referenced(type))
            {
                if (forbidden.Any(other => InLayer(referenced, other)))
                {
                    offenders.Add($"{type.FullName} -> {referenced.FullName}");
                }
            }
        }

        return offenders;
    }

    /// <summary>Tells whether a type is declared in a layer's namespace or one below it.</summary>
    /// <param name="type">The type.</param>
    /// <param name="layer">The layer folder name.</param>
    /// <returns>True when the type's namespace is the layer's or a child of it.</returns>
    private static bool InLayer(Type type, string layer)
    {
        var ns = type.Namespace ?? string.Empty;
        var prefix = $"{Root}.{layer}";
        return ns == prefix || ns.StartsWith(prefix + ".", StringComparison.Ordinal);
    }

    /// <summary>Walks out of nested types to the type declared directly in a namespace.</summary>
    /// <param name="type">The type, possibly nested.</param>
    /// <returns>The outermost declaring type.</returns>
    private static Type Outermost(Type type)
    {
        while (type.DeclaringType is not null)
        {
            type = type.DeclaringType;
        }

        return type;
    }

    /// <summary>Tells whether a type was generated by the compiler (closures, state machines, generated regexes).</summary>
    /// <param name="type">The type.</param>
    /// <returns>True when its name carries a compiler-generated marker.</returns>
    private static bool IsCompilerGenerated(Type type)
    {
        return type.Name.Contains('<') || type.Name.Contains('>');
    }

    /// <summary>Lists a type and every type nested in it.</summary>
    /// <param name="type">The outer type.</param>
    /// <returns>The type and its nested types, at any depth.</returns>
    private static IEnumerable<Type> Nested(Type type)
    {
        yield return type;
        foreach (var inner in type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic).SelectMany(Nested))
        {
            yield return inner;
        }
    }

    /// <summary>Collects the plugin types a type names in its signatures.</summary>
    /// <param name="type">The type to read.</param>
    /// <returns>The plugin types it refers to, generic arguments and element types unwrapped.</returns>
    private static IEnumerable<Type> Referenced(Type type)
    {
        var found = new List<Type?> { type.BaseType };
        found.AddRange(type.GetInterfaces());
        found.AddRange(type.GetFields(AllMembers).Select(field => field.FieldType));
        found.AddRange(type.GetProperties(AllMembers).Select(property => property.PropertyType));
        foreach (var method in type.GetMethods(AllMembers))
        {
            found.Add(method.ReturnType);
            found.AddRange(method.GetParameters().Select(parameter => parameter.ParameterType));
        }

        foreach (var constructor in type.GetConstructors(AllMembers))
        {
            found.AddRange(constructor.GetParameters().Select(parameter => parameter.ParameterType));
        }

        return found
            .Where(candidate => candidate is not null)
            .SelectMany(candidate => Unwrap(candidate!))
            .Where(candidate => candidate.Assembly == Plugin)
            .Distinct();
    }

    /// <summary>Unwraps arrays, references and generic arguments down to the types they are made of.</summary>
    /// <param name="type">The type to unwrap.</param>
    /// <returns>The type itself and every type inside it.</returns>
    private static IEnumerable<Type> Unwrap(Type type)
    {
        if (type.HasElementType)
        {
            return Unwrap(type.GetElementType()!);
        }

        var inner = type.IsGenericType ? type.GetGenericArguments().SelectMany(Unwrap) : [];
        return inner.Append(type);
    }
}
