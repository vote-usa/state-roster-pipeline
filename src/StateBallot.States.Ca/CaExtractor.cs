using StateBallot.Core;
using StateBallot.Core.Extraction;

namespace StateBallot.States.Ca;

/// <summary>
/// California's data payloads as source tables, for column mapping. The certified list is a
/// PDF, read with the same selectors the collector's parser uses.
/// </summary>
[StateCode("CA")]
public sealed class CaExtractor(string inputDataRoot) : StateExtractor
{
    private readonly CaSelectors _selectors = CaSelectors.Load(DataPaths.SelectorsPath(inputDataRoot, "CA"));

    protected override IReadOnlyList<SourceTableSpec> SourceTables =>
    [
        SourceTableSpec.Custom(CaCollector.CertifiedListRole, SourceFormat.Pdf, f => [CertifiedListPdfParser.ReadTable(f.Bytes(), _selectors)]),
    ];
}
