using FluentAssertions;
using Modulus.Cli.Commands;
using Spectre.Console;
using Spectre.Console.Cli;
using Xunit;

namespace Modulus.Cli.Tests;

/// <summary>
/// The CLI creates APIs only. The removed <c>--kind</c> and <c>--ui-engine</c> are still parsed (hidden), so they are refused
/// with the reason: a script that asks for a web app must not silently get an API.
/// </summary>
[Trait("Category", "Unit")]
public sealed class RetiredOptionsTests
{
    private static ILookup<string, string?> Options(string name, string? value)
        => new[] { (name, value) }.ToLookup(o => o.name, o => o.value);

    [Theory]
    [InlineData("--kind", "webapp+api")]
    [InlineData("--kind", "web")]
    [InlineData("kind", "webapp")]
    [InlineData("--ui-engine", "mvc")]
    [InlineData("--ui-engine", null)]
    public void A_request_for_a_ui_is_refused(string name, string? value)
        => FluentActions.Invoking(() => NewAppCommand.RefuseRetiredOptions(Options(name, value)))
            .Should().Throw<ArgumentException>().WithMessage("*creates APIs only*");

    [Theory]
    [InlineData("--kind", "api")]
    [InlineData("--ui-engine", "none")]
    [InlineData("--something-else", "mvc")]
    public void An_option_that_asks_for_no_ui_is_accepted(string name, string value)
        => FluentActions.Invoking(() => NewAppCommand.RefuseRetiredOptions(Options(name, value))).Should().NotThrow();

    [Fact]
    public void Auth_none_warns_that_no_scheme_is_registered()
        => NewAppCommand.AuthNote("none").Should().Contain("no authentication scheme");

    [Fact]
    public void The_local_token_server_note_explains_the_development_sign_in()
    {
        NewAppCommand.AuthNote("openiddict").Should().Contain("bearer token").And.Contain("Before production");
        NewAppCommand.AuthNote("keycloak").Should().BeNull();
    }
}

/// <summary><c>generate-crud</c> once scaffolded pages; asking it for a UI engine must fail, not quietly generate the API only.</summary>
[Trait("Category", "Unit")]
[Collection(UxStateCollection.Name)]
public sealed class GenerateCrudRetiredOptionsTests
{
    [Fact]
    public void Generate_crud_refuses_a_ui_engine()
    {
        var output = new StringWriter();
        var previous = AnsiConsole.Console;
        AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(output), Interactive = InteractionSupport.No });
        try
        {
            var parsed = new[] { ("--ui-engine", (string?)"razor") }.ToLookup(o => o.Item1, o => o.Item2);
            var ctx = new CommandContext(["Product", "--ui-engine", "razor"], new Remaining(parsed), "generate-crud", null);

            new GenerateCrudCommand().Execute(ctx, new GenerateCrudCommand.Settings { Entity = "Product" }).Should().Be(1);
            output.ToString().Should().Contain("creates APIs only");
        }
        finally
        {
            AnsiConsole.Console = previous;
        }
    }

    private sealed class Remaining(ILookup<string, string?> parsed) : IRemainingArguments
    {
        public ILookup<string, string?> Parsed { get; } = parsed;
        public IReadOnlyList<string> Raw { get; } = [];
    }
}
