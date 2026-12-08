namespace Modulus.Cli.Services;

/// <summary>The installed CLI's identity, shown in the header line every command prints (like <c>ABP CLI 9.0.0</c>).</summary>
internal static class CliInfo
{
    public const string PackageId = "Synvro.Modulus.Cli";

    public const string DocsUrl = "https://modulus.dev";

    /// <summary>The installed version without build metadata, or <c>dev</c> for a build without one.</summary>
    public static string Version => CliUpdateNotifier.InstalledVersion() ?? "dev";

    public static string Header => $"Modulus CLI {Version}";
}
