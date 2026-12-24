using System.Diagnostics;
using Spectre.Console;

namespace Modulus.Cli.Services;

/// <summary>
/// Central UX surface for the CLI: TTY-aware interactive prompts,
/// coloured output, dry-run-aware filesystem writes, and a status
/// spinner wrapper for long-running operations.
///
/// <para><b>Backward-compatibility contract.</b> Every existing CLI
/// invocation keeps working unchanged: when stdin is redirected (CI,
/// scripts, pipes) no prompt is ever shown — the call falls back to the
/// supplied default or throws a clear "missing required argument" error.
/// Interactive prompts fire only on a real terminal.</para>
/// </summary>
internal static class Ux
{
    // ── Global flags (set by each command's Execute from its settings) ──
    public static bool DryRun { get; set; }
    public static bool Force { get; set; }
    public static bool Verbose { get; set; }
    public static bool Quiet { get; set; }

    /// <summary>
    /// <c>--json</c>: the human output is silenced, prompts never fire, and the command ends with one JSON document on
    /// stdout (<see cref="CommandRunner"/>) listing what it wrote, so another tool can drive the CLI.
    /// </summary>
    public static bool Json { get; private set; }

    /// <summary>A file the command created or updated (or, under <c>--dry-run</c>, would have).</summary>
    internal sealed record FileChange(string Path, string Action);

    private static readonly List<FileChange> s_changes = [];
    private static IAnsiConsole? s_console;

    /// <summary>The files written by the current command, in order (each path once).</summary>
    public static IReadOnlyList<FileChange> Changes => s_changes;

    /// <summary>A command-specific result for the <c>--json</c> document (e.g. <c>describe</c>'s inventory).</summary>
    public static object? Result { get; set; }

    /// <summary>Turns <c>--json</c> on or off for the current command.</summary>
    public static void SetJson(bool json)
    {
        Json = json;
        if (json)
        {
            s_console ??= AnsiConsole.Console;
            AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
            {
                Out = new AnsiConsoleOutput(TextWriter.Null),
                Interactive = InteractionSupport.No,
                Ansi = AnsiSupport.No,
            });
        }
        else if (s_console is not null)
        {
            AnsiConsole.Console = s_console;
            s_console = null;
        }
    }

    /// <summary>
    /// Records a write (call before writing, so "created" vs "updated" is known); <see cref="WriteFile"/> does it itself,
    /// other writers (csproj edits, ejected views) call it.
    /// </summary>
    public static void RecordWrite(string path)
    {
        var full = System.IO.Path.GetFullPath(path);
        if (s_changes.Any(c => string.Equals(c.Path, full, StringComparison.OrdinalIgnoreCase)))
            return;
        s_changes.Add(new FileChange(full, File.Exists(full) ? "updated" : "created"));
    }

    /// <summary>
    /// Resets all global flags. Each command sets its own at start; this
    /// keeps state from leaking between invocations in the same process
    /// (the test harness, future REPL, etc.).
    /// </summary>
    public static void Reset()
    {
        DryRun = false;
        Force = false;
        Verbose = false;
        Quiet = false;
        s_changes.Clear();
        Result = null;
        SetJson(false);
    }

    /// <summary>
    /// True when stdin is attached to a real terminal (we may prompt).
    /// False when stdin is a pipe/redirect (CI, scripts) — must not block.
    /// </summary>
    public static bool IsInteractive => !Json && !Console.IsInputRedirected;

    // ── Output ────────────────────────────────────────────────────────
    // One vocabulary for every command: a title, a result headline, the files it touched, warnings, notes and next steps.
    // Arguments named "markup" are Spectre markup (escape user values); "message" and "path" arguments are plain or
    // pre-escaped text as noted. --quiet keeps errors and the result headline only.

    /// <summary>A symbol the console can draw, or its ASCII stand-in on a legacy code page.</summary>
    private static string Symbol(string unicode, string ascii)
        => AnsiConsole.Profile.Capabilities.Unicode ? unicode : ascii;

    public static void Info(string message, string? detail = null)
    {
        if (Quiet) return;
        if (detail is null)
            AnsiConsole.MarkupLine($"[grey]>[/] {message}");
        else
            AnsiConsole.MarkupLine($"[grey]>[/] {message} [grey]{detail}[/]");
    }

    public static void Success(string message, string? detail = null)
    {
        if (Quiet) return;
        var suffix = detail is null ? "" : $" [grey]{detail}[/]";
        AnsiConsole.MarkupLine($"[green]{Symbol("✓", "OK")}[/] {message}{suffix}");
    }

    public static void Warning(string message)
    {
        if (Quiet) return;
        AnsiConsole.MarkupLine($"[yellow]![/] {message}");
    }

    public static void Error(string message)
        => AnsiConsole.MarkupLine($"[red]{Symbol("✗", "x")}[/] {message}");

    /// <summary>The banner of a command that reports rather than creates (<c>doctor</c>, <c>outdated</c>, ...).</summary>
    public static void Title(string title, string subtitle)
    {
        if (Quiet) return;
        AnsiConsole.Write(new Rule($"[bold cyan]{Markup.Escape(title)}[/] [grey]{Markup.Escape(subtitle)}[/]")
        {
            Justification = Justify.Left,
            Style = Style.Parse("grey"),
        });
        AnsiConsole.WriteLine();
    }

    /// <summary>The result of a command: always shown, also under <c>--quiet</c>.</summary>
    public static void Done(string markup, params object[] args)
    {
        if (s_nested) return;
        Write($"[green]{Symbol("✓", "OK")}[/] [bold]" + markup + "[/]", args);
    }

    private static bool s_nested;

    /// <summary>Runs a command as a step of another one: the outer command reports the result, so this one prints nothing.</summary>
    public static void Silently(Action action)
    {
        var quiet = Quiet;
        Quiet = s_nested = true;
        try
        {
            action();
        }
        finally
        {
            Quiet = quiet;
            s_nested = false;
        }
    }

    /// <summary>A file (relative path, plain text) the command created or updated, labelled with which of the two.</summary>
    public static void FileLine(string path)
    {
        if (Quiet) return;
        // Some callers add what happened: "Shop.Api.csproj (updated)".
        var bracket = path.IndexOf(" (", StringComparison.Ordinal);
        var note = bracket < 0 ? "" : path[bracket..];
        var file = bracket < 0 ? path : path[..bracket];
        var suffix = "/" + file.Replace('\\', '/').TrimStart('.', '/');
        var change = s_changes.LastOrDefault(c => c.Path.Replace('\\', '/').EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
        var action = change?.Action ?? note switch
        {
            " (created)" => "created",
            " (updated)" or " (package reference)" => "updated",
            _ => null,
        };
        if (note is " (created)" or " (updated)")
            path = file;
        var label = action switch
        {
            "created" => "[green]create[/]",
            "updated" => "[cyan]update[/]",
            _ => $"[green]{Symbol("→", "->")}[/]     ",
        };
        AnsiConsole.MarkupLine($"  {label}  [grey]{Markup.Escape(path)}[/]");
    }

    /// <summary>A file (plain text) left as it was because it already exists.</summary>
    public static void Skipped(string path)
    {
        if (Quiet) return;
        AnsiConsole.MarkupLine($"  [yellow]skip[/]    [grey]{Markup.Escape(path)} (exists)[/]");
    }

    /// <summary>Something (plain text) the developer still has to do or check.</summary>
    public static void Attention(string message)
    {
        if (Quiet) return;
        AnsiConsole.MarkupLine($"  [yellow]![/] {Markup.Escape(message)}");
    }

    /// <summary>An indented line of guidance under the result.</summary>
    public static void Hint(string markup, params object[] args)
    {
        if (Quiet) return;
        Write("  " + markup, args);
    }

    /// <summary>
    /// The commands to run next. Each step is plain text; a non-empty comment says what it does. Printed without a border
    /// so the lines can be copied as they are.
    /// </summary>
    public static void NextSteps(params (string Command, string? Comment)[] steps)
    {
        if (Quiet || steps.Length == 0) return;
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[bold]Next steps[/]");
        var grid = new Grid()
            .AddColumn(new GridColumn().PadLeft(2).PadRight(3))
            .AddColumn(new GridColumn());
        foreach (var (command, comment) in steps)
            grid.AddRow($"[cyan]{Markup.Escape(command)}[/]", comment is null ? "" : $"[grey]{Markup.Escape(comment)}[/]");
        AnsiConsole.Write(grid);
    }

    private static void Write(string format, object[] args)
    {
        if (args.Length == 0)
            AnsiConsole.MarkupLine(format);
        else
            AnsiConsole.MarkupLine(format, args);
    }

    public static void Detail(string message)
    {
        if (Quiet || !Verbose) return;
        AnsiConsole.MarkupLine("[grey]  {0}[/]", message);
    }

    public static void DryRunNote(string message)
    {
        if (!DryRun) return;
        AnsiConsole.MarkupLine("[blue]DRY-RUN[/] [grey]{0}[/]", message);
    }

    // ── Interactive prompts (TTY-aware) ───────────────────────────────

    /// <summary>
    /// Prompts for a string when interactive; otherwise returns
    /// <paramref name="fallback"/>. Use for optional args the user may
    /// prefer to type at a prompt rather than on the command line.
    /// </summary>
    public static string AskOrFallback(string prompt, string fallback, string? defaultValue = null)
    {
        if (!IsInteractive) return fallback;
        var text = new TextPrompt<string>(prompt)
            .DefaultValue(defaultValue ?? fallback)
            .AllowEmpty();
        return AnsiConsole.Prompt(text).Trim();
    }

    /// <summary>
    /// Prompts for a required string when interactive; throws
    /// <see cref="InvalidOperationException"/> otherwise (so the command
    /// surfaces a clean error via <see cref="CommandRunner"/>).
    /// </summary>
    public static string AskRequired(string prompt, string? defaultValue = null, string? ciHint = null)
    {
        if (!IsInteractive)
            throw new InvalidOperationException(
                "Missing required argument and stdin is not interactive (CI mode). " +
                (ciHint ?? "Pass the argument on the command line."));
        var text = new TextPrompt<string>(prompt);
        if (defaultValue is not null)
            text.DefaultValue(defaultValue);
        text.Validate(v => !string.IsNullOrWhiteSpace(v)
            ? Spectre.Console.ValidationResult.Success()
            : Spectre.Console.ValidationResult.Error("[red]Value cannot be empty.[/]"));
        return AnsiConsole.Prompt(text).Trim();
    }

    /// <summary>
    /// Shows a single-choice selection list when interactive; otherwise
    /// returns <paramref name="fallback"/>.
    /// </summary>
    public static string SelectOrFallback(string prompt, IEnumerable<string> choices, string fallback)
    {
        var list = choices.ToList();
        if (!IsInteractive) return fallback;
        var promptObj = new SelectionPrompt<string>()
            .Title(prompt)
            .PageSize(10)
            .AddChoices(list)
            .HighlightStyle(Style.Parse("cyan"));
        var picked = AnsiConsole.Prompt(promptObj);
        return picked;
    }

    /// <summary>
    /// Yes/no confirmation when interactive; otherwise returns
    /// <paramref name="nonInteractiveDefault"/> (so <c>--force</c>
    /// short-circuits confirmations on CI).
    /// </summary>
    public static bool Confirm(string prompt, bool nonInteractiveDefault = true)
    {
        if (Force) return true;
        if (!IsInteractive) return nonInteractiveDefault;
        return AnsiConsole.Confirm(prompt, defaultValue: nonInteractiveDefault);
    }

    // ── Spinner / status ──────────────────────────────────────────────

    /// <summary>
    /// Runs <paramref name="action"/> under a status spinner with the
    /// given label. Output from the action via <see cref="Info"/>/
    /// <see cref="Detail"/> still appears (the status is suppressed while
    /// they write).
    /// </summary>
    public static T Status<T>(string label, Func<T> action)
    {
        if (Quiet || !IsInteractive)
            return action();
        return AnsiConsole.Status()
            .Spinner(Spinner.Known.Dots)
            .SpinnerStyle(Style.Parse("cyan"))
            .Start(label, _ => action());
    }

    public static void Status(string label, Action action)
        => Status<object?>(label, () => { action(); return null; });

    /// <summary>
    /// Runs an async <paramref name="action"/> under a status spinner with the
    /// given label. Use this for async operations like network calls.
    /// </summary>
    public static async Task<T> StatusAsync<T>(string label, Func<Task<T>> action)
    {
        if (Quiet || !IsInteractive)
            return await action();
        return await AnsiConsole.Status()
            .Spinner(Spinner.Known.Dots)
            .SpinnerStyle(Style.Parse("cyan"))
            .StartAsync(label, _ => action());
    }

    // ── Filesystem (dry-run aware) ────────────────────────────────────

    /// <summary>
    /// Writes a file, creating parent directories as needed. Under
    /// <c>--dry-run</c> nothing is written; the path is reported instead.
    /// </summary>
    public static void WriteFile(string path, string content)
    {
        RecordWrite(path);
        if (DryRun)
        {
            DryRunNote($"would write [cyan]{path}[/]");
            return;
        }
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(path, content);
    }

    /// <summary>
    /// Creates a directory. No-op under <c>--dry-run</c> (the writes
    /// that would populate it report themselves).
    /// </summary>
    public static void CreateDirectory(string path)
    {
        if (DryRun)
        {
            DryRunNote($"would create directory [cyan]{path}[/]");
            return;
        }
        Directory.CreateDirectory(path);
    }

    /// <summary>
    /// Deletes a directory recursively. No-op under <c>--dry-run</c>.
    /// </summary>
    public static void DeleteDirectory(string path)
    {
        if (DryRun)
        {
            DryRunNote($"would delete [cyan]{path}[/]");
            return;
        }
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
    }

    // ── Process runner (captured/streamed output) ─────────────────────

    /// <summary>
    /// Runs an external process, returning its exit code. Under
    /// <c>--dry-run</c> the command is echoed and 0 is returned without
    /// launching it. With <c>--verbose</c> output is streamed live;
    /// otherwise stdout is suppressed and shown only on failure (stderr
    /// always goes to the console).
    /// </summary>
    public static int RunProcess(
        string fileName,
        string args,
        string workingDir,
        string dryRunLabel)
    {
        if (DryRun)
        {
            DryRunNote($"would run [cyan]{fileName} {args}[/]");
            return 0;
        }

        var psi = new ProcessStartInfo(fileName, args)
        {
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        if (fileName == "dotnet")
        {
            // The child picks its SDK from the app's global.json. MSBuild paths inherited from a parent build or test run would
            // point it at another SDK, and a build server left behind would keep the app's folder and our output pipes open.
            foreach (var name in new[] { "MSBuildSDKsPath", "MSBuildExtensionsPath", "MSBUILD_EXE_PATH", "DOTNET_HOST_PATH" })
                psi.Environment.Remove(name);
            psi.Environment["MSBUILDDISABLENODEREUSE"] = "1";
            psi.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
            psi.Environment["UseSharedCompilation"] = "false";
        }

        var stdout = new List<string>();
        var stderr = new List<string>();

        using var proc = new Process { StartInfo = psi };

        proc.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            if (Verbose && !Quiet)
                AnsiConsole.MarkupLine("[grey]{0}[/]", Markup.Escape(e.Data));
            else
                stdout.Add(e.Data);
        };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            stderr.Add(e.Data);
            if (!Quiet)
                AnsiConsole.MarkupLine("[red]{0}[/]", Markup.Escape(e.Data));
        };

        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        WaitForExit(proc);

        if (proc.ExitCode != 0 && !Verbose && !Quiet)
        {
            // Replay captured stdout on failure so the user sees the real error.
            foreach (var line in stdout)
                AnsiConsole.MarkupLine("[grey]{0}[/]", Markup.Escape(line));
        }

        return proc.ExitCode;
    }

    /// <summary>
    /// Waits for the process, not for its output pipes to close: a build server that <c>dotnet</c> leaves running inherits
    /// them, and <see cref="Process.WaitForExit()"/> would then never return.
    /// </summary>
    private static void WaitForExit(Process proc)
    {
        while (!proc.WaitForExit(500))
        {
        }

        // The remaining output gets a few seconds to arrive, then reading stops.
        if (!Task.Run(proc.WaitForExit).Wait(TimeSpan.FromSeconds(5)))
        {
            proc.CancelOutputRead();
            proc.CancelErrorRead();
        }
    }
}
