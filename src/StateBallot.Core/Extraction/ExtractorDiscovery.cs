using System.Reflection;

namespace StateBallot.Core.Extraction;

/// <summary>
/// Discovers <see cref="StateExtractor"/> subclasses via [StateCode("XX")], the same way
/// <see cref="CollectorDiscovery"/> finds collectors. The factory takes the pipeline data root,
/// which only extractors with a (string inputDataRoot) constructor receive.
/// </summary>
public static class ExtractorDiscovery
{
    public static Dictionary<string, Func<string, StateExtractor>> Discover(IEnumerable<Assembly>? assemblies = null)
    {
        CollectorDiscovery.EnsureStateAssembliesLoaded();

        var map = new Dictionary<string, Func<string, StateExtractor>>(StringComparer.OrdinalIgnoreCase);

        foreach (var assembly in assemblies ?? AppDomain.CurrentDomain.GetAssemblies())
        {
            foreach (var type in CollectorDiscovery.LoadableTypes(assembly))
            {
                if (type.IsAbstract || !typeof(StateExtractor).IsAssignableFrom(type))
                    continue;

                var attr = type.GetCustomAttribute<StateCodeAttribute>();
                if (attr is null)
                    continue;

                if (map.ContainsKey(attr.Code))
                    throw new InvalidOperationException(
                        $"Duplicate [StateCode(\"{attr.Code}\")] on {type.FullName} and another extractor.");

                if (type.GetConstructor([typeof(string)]) is { } withInput)
                    map[attr.Code] = inputRoot => (StateExtractor)withInput.Invoke([inputRoot]);
                else if (type.GetConstructor(Type.EmptyTypes) is { } plain)
                    map[attr.Code] = _ => (StateExtractor)plain.Invoke([]);
                else
                    throw new InvalidOperationException(
                        $"{type.FullName} is marked [StateCode(\"{attr.Code}\")] but lacks a public " +
                        "parameterless or (string inputDataRoot) constructor.");
            }
        }

        return map;
    }
}
