using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using Modulus.OpenTelemetry;
using Xunit;

namespace Modulus.Observability.Tests;

/// <summary>A meter or activity source left out of these lists is created but never exported.</summary>
[Trait("Category", "Unit")]
public sealed partial class TelemetryNamesTests
{
    [Fact]
    public void Every_meter_in_the_framework_is_subscribed() =>
        Names(MeterDeclaration()).Should().BeSubsetOf(ModulusMeters.AllMeters);

    [Fact]
    public void Every_activity_source_in_the_framework_is_subscribed() =>
        Names(SourceDeclaration()).Should().BeSubsetOf(ModulusActivitySources.All);

    private static string[] Names(Regex declaration, [CallerFilePath] string here = "")
    {
        var src = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "../../../src"));
        var names = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .SelectMany(file => declaration.Matches(File.ReadAllText(file)))
            .Select(match => match.Groups["name"].Value)
            .Distinct()
            .ToArray();
        names.Should().NotBeEmpty();
        return names;
    }

    [GeneratedRegex(@"(?:MeterName = |\bMeter [^=;(]*= new(?: Meter)?\()""(?<name>Modulus\.[^""]+)""")]
    private static partial Regex MeterDeclaration();

    [GeneratedRegex(@"(?:SourceName = |\b(?:ActivitySource )?[^=;(]*Source = new\()""(?<name>Modulus\.[^""]+)""")]
    private static partial Regex SourceDeclaration();
}
