using FluentAssertions;
using Spectre.Console;
using Xunit;

namespace Modulus.Cli.Tests;

/// <summary>A mistyped option or command fails instead of being ignored. Runs the real command line.</summary>
[Trait("Category", "Unit")]
[Collection(UxStateCollection.Name)]
public sealed class StrictParsingTests
{
    [Theory]
    [InlineData("list", "--bogus")]
    [InlineData("app", "Shop", "--databse", "PostgreSQL", "--dry-run")]
    [InlineData("verson")]
    public void An_unknown_option_or_command_fails(params string[] args)
        => Run(args).ExitCode.Should().NotBe(0);

    [Theory]
    [InlineData("--kind", "webapp")]
    [InlineData("--ui-engine", "mvc")]
    public void A_removed_ui_option_still_says_why(string option, string value)
    {
        var (exitCode, output) = Run(["app", "Shop", option, value, "--dry-run"]);

        exitCode.Should().Be(1);
        output.Should().Contain("creates APIs only");
    }

    private static (int ExitCode, string Output) Run(string[] args)
    {
        var output = new StringWriter();
        var previous = AnsiConsole.Console;
        AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(output), Interactive = InteractionSupport.No });
        var updateCheck = Environment.GetEnvironmentVariable("MODULUS_NO_UPDATE_CHECK");
        Environment.SetEnvironmentVariable("MODULUS_NO_UPDATE_CHECK", "1");
        try
        {
            return (Program.Main(args), output.ToString());
        }
        finally
        {
            Environment.SetEnvironmentVariable("MODULUS_NO_UPDATE_CHECK", updateCheck);
            AnsiConsole.Console = previous;
        }
    }
}
