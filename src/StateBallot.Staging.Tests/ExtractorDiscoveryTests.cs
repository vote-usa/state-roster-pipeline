using StateBallot.Core;
using StateBallot.Core.Extraction;
using Xunit;

namespace StateBallot.Staging.Tests;

/// <summary>Every collector has an extractor beside it, and each constructs from the pipeline data root.</summary>
public class ExtractorDiscoveryTests
{
    [Fact]
    public void EveryDiscoveredCollector_HasAnExtractor()
    {
        var extractors = ExtractorDiscovery.Discover();

        foreach (var code in CollectorDiscovery.Discover().Keys)
            Assert.True(extractors.ContainsKey(code),
                $"'{code}' has a collector but no [StateCode(\"{code}\")] StateExtractor was discovered.");
    }

    [Fact]
    public void EveryDiscoveredExtractor_ConstructsWithoutThrowing()
    {
        var dataRoot = CollectorRunner.FindDataRoot();
        var extractors = ExtractorDiscovery.Discover();

        Assert.NotEmpty(extractors);

        foreach (var (code, factory) in extractors)
        {
            var ex = Record.Exception(() => Assert.Equal(code, factory(dataRoot).StateCode));
            Assert.True(ex is null, $"{code} extractor failed to construct: {ex}");
        }
    }
}
