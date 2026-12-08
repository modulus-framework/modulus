using System.Text.RegularExpressions;
using FluentAssertions;
using Modulus.Cli.Services;
using Xunit;

namespace Modulus.Cli.Tests;

/// <summary>The ABP-style help (<c>modulus</c>, <c>modulus help</c>), <c>help &lt;command&gt;</c> and <c>--version</c>.</summary>
[Trait("Category", "Unit")]
public sealed class CommandCatalogTests
{
    [Fact]
    public void The_help_lists_exactly_the_registered_commands()
    {
        var program = File.ReadAllText(Path.Combine(RepoRoot(), "cli", "Program.cs"));
        var registered = Regex.Matches(program, @"(?<!migrate\.)AddCommand<[^>]+>\(""([^""]+)""\)").Select(m => m.Groups[1].Value)
            .Concat(Regex.Matches(program, @"migrate\.AddCommand<[^>]+>\(""([^""]+)""\)").Select(m => "migrate " + m.Groups[1].Value))
            .Append("help")
            .ToHashSet();

        CommandCatalog.Groups.SelectMany(g => g.Commands).Select(c => c.Name).Should().BeEquivalentTo(registered);
    }

    [Theory]
    [InlineData("help", "")]
    [InlineData("--help", "")]
    [InlineData("help add-service", "add-service --help")]
    [InlineData("help migrate add", "migrate add --help")]
    [InlineData("--version", "version")]
    [InlineData("-V", "version")]
    [InlineData("-v", "version")]
    [InlineData("add-module Orders -v", "add-module Orders -v")]
    [InlineData("app Shop", "app Shop")]
    public void Abp_style_forms_map_to_commands(string input, string expected)
        => CommandCatalog.Normalize(Split(input)).Should().Equal(Split(expected));

    [Theory]
    [InlineData("add-module Orders", true)]
    [InlineData("", false)]
    [InlineData("version", false)]
    [InlineData("describe --json", false)]
    [InlineData("add-module Orders -q", false)]
    [InlineData("add-module --help", false)]
    public void Commands_start_with_the_cli_header_except_machine_and_help_output(string input, bool expected)
        => CommandCatalog.ShowsHeader(Split(input)).Should().Be(expected);

    private static string[] Split(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "modulus.slnx")))
            dir = Path.GetDirectoryName(dir) ?? throw new InvalidOperationException("modulus.slnx not found above the test output.");
        return dir;
    }
}
