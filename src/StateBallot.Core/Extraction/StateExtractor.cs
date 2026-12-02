using System.Reflection;
using StateBallot.Core.Raw;

namespace StateBallot.Core.Extraction;

/// <summary>
/// One per state, beside its collector: which of the capture's fetch roles hold data and how
/// to read each into <see cref="SourceTable"/>s, exactly as the source has them, for column
/// mapping. It reads only the saved capture, never the network, and is independent of the
/// collector's normalize. Mark the class with <see cref="StateCodeAttribute"/> and give it a
/// public parameterless constructor, or one taking (string inputDataRoot) when reading needs
/// the state's input files, for <see cref="ExtractorDiscovery"/>.
/// </summary>
public abstract class StateExtractor
{
    protected StateExtractor()
    {
        StateCode = GetType().GetCustomAttribute<StateCodeAttribute>()?.Code
            ?? throw new InvalidOperationException($"{GetType().FullName} is missing [StateCode(\"XX\")].");
    }

    /// <summary>Two-letter state code, read from the class's [StateCode] attribute.</summary>
    public string StateCode { get; }

    /// <summary>The roles whose payloads hold the state's data, and how to read each into tables.</summary>
    protected abstract IReadOnlyList<SourceTableSpec> SourceTables { get; }

    /// <summary>The capture's data payloads as source tables, unmapped.</summary>
    public IReadOnlyList<SourceTable> Extract(CaptureReader capture) => SourceTableExtractor.Extract(capture, SourceTables);
}
