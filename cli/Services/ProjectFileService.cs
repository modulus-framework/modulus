using System.Xml.Linq;

namespace Modulus.Cli.Services;

/// <summary>
/// Parses and updates <c>.csproj</c> files and <c>Directory.Packages.props</c>
/// to reflect new package versions. Supports dry-run mode for previewing changes.
/// </summary>
internal static class ProjectFileService
{
    private static readonly XNamespace MsBuild = "http://schemas.microsoft.com/developer/msbuild/2003";

    // ── Discovery ────────────────────────────────────────────────────

    /// <summary>Finds the <c>Directory.Packages.props</c> file in the app tree.</summary>
    public static string? FindDirectoryPackagesProps(string appRoot)
    {
        // Check the root first, then walk up.
        var candidate = Path.Combine(appRoot, "Directory.Packages.props");
        if (File.Exists(candidate)) return candidate;

        // Walk up from appRoot (for when appRoot is a subdirectory).
        var dir = appRoot;
        while (dir is not null)
        {
            candidate = Path.Combine(dir, "Directory.Packages.props");
            if (File.Exists(candidate)) return candidate;
            dir = Directory.GetParent(dir)?.FullName;
        }

        return null;
    }

    /// <summary>Finds all <c>.csproj</c> files under the solution directory.</summary>
    public static IReadOnlyList<string> FindAllProjectFiles(string appRoot)
    {
        if (!Directory.Exists(appRoot)) return [];
        return Directory.GetFiles(appRoot, "*.csproj", SearchOption.AllDirectories)
            .Where(p => !p.Contains("bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                     && !p.Contains("obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .ToList();
    }

    /// <summary>
    /// Every file of the app that can name a package version: <c>Directory.Packages.props</c>, and the
    /// <c>Directory.Build.props</c> and <c>.csproj</c> files under the solution directory (services included).
    /// </summary>
    public static IReadOnlyList<string> FindVersionFiles(string appRoot)
    {
        var files = new List<string>();
        if (FindDirectoryPackagesProps(appRoot) is { } central)
            files.Add(central);
        if (!Directory.Exists(appRoot))
            return files;

        files.AddRange(Directory.GetFiles(appRoot, "Directory.Build.props", SearchOption.AllDirectories));
        files.AddRange(FindAllProjectFiles(appRoot));
        return files;
    }

    // ── Reading current versions ─────────────────────────────────────

    /// <summary>
    /// The versions the app names, wherever it names them. Where files disagree the oldest wins, so an update is offered
    /// while any file is behind. Versions that are not literals (<c>$(Property)</c>) are left alone.
    /// </summary>
    public static Dictionary<string, string> ReadVersions(string appRoot)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in FindVersionFiles(appRoot))
        {
            var found = ParseDirectoryPackagesProps(file).Concat(ParseCsprojPackageReferences(file));
            foreach (var (id, version) in found.Where(f => char.IsAsciiDigit(f.Value[0])))
            {
                if (!result.TryGetValue(id, out var current) || NuGetVersionService.IsNewer(current, version))
                    result[id] = version;
            }
        }

        return result;
    }

    /// <summary>
    /// Writes <paramref name="updates"/> into every file that names one of the packages at an older version, and returns the
    /// changes per file. <paramref name="beforeWrite"/> is called for each file about to change (to back it up).
    /// </summary>
    public static IReadOnlyList<PackageChange> ApplyVersions(
        string appRoot,
        IReadOnlyDictionary<string, string> updates,
        bool dryRun = false,
        Action<string>? beforeWrite = null)
    {
        var changes = new List<PackageChange>();
        foreach (var file in FindVersionFiles(appRoot))
        {
            var found = UpdateVersions(file, updates, dryRun: true);
            if (found.Count == 0)
                continue;
            changes.AddRange(found);
            if (dryRun)
                continue;
            beforeWrite?.Invoke(file);
            UpdateVersions(file, updates, dryRun: false);
        }

        return changes;
    }

    private static IReadOnlyList<PackageChange> UpdateVersions(string file, IReadOnlyDictionary<string, string> updates, bool dryRun)
    {
        // Keep the file's layout and comments.
        var doc = XDocument.Load(file, LoadOptions.PreserveWhitespace);
        var changes = new List<PackageChange>();
        foreach (var element in doc.Descendants().Where(e => e.Name.LocalName is "PackageReference" or "PackageVersion"))
        {
            var id = element.Attribute("Include")?.Value;
            var version = element.Attribute("Version");
            if (id is null || version is null || version.Value.Length == 0 || !char.IsAsciiDigit(version.Value[0]))
                continue;
            var target = updates.FirstOrDefault(u => string.Equals(u.Key, id, StringComparison.OrdinalIgnoreCase)).Value;
            if (target is null || !NuGetVersionService.IsNewer(target, version.Value))
                continue;

            changes.Add(new PackageChange(id, version.Value, target));
            version.Value = target;
        }

        if (changes.Count > 0 && !dryRun)
        {
            Ux.RecordWrite(file);
            File.WriteAllText(file, doc.ToString(SaveOptions.DisableFormatting));
        }

        return changes;
    }

    /// <summary>
    /// Reads all <c>&lt;PackageVersion&gt;</c> entries from
    /// <c>Directory.Packages.props</c> (CPM file).
    /// </summary>
    public static Dictionary<string, string> ParseDirectoryPackagesProps(string packagesPropsPath)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(packagesPropsPath)) return result;

        var doc = XDocument.Load(packagesPropsPath);
        foreach (var element in doc.Descendants("PackageVersion"))
        {
            var id = element.Attribute("Include")?.Value;
            var version = element.Attribute("Version")?.Value;
            if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(version))
                result[id] = version;
        }

        return result;
    }

    /// <summary>
    /// Reads all <c>&lt;PackageReference&gt;</c> versions from a <c>.csproj</c> file.
    /// Used for non-CPM projects or to find references that override CPM.
    /// </summary>
    public static Dictionary<string, string> ParseCsprojPackageReferences(string csprojPath)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(csprojPath)) return result;

        var doc = XDocument.Load(csprojPath);
        foreach (var element in doc.Descendants("PackageReference"))
        {
            var id = element.Attribute("Include")?.Value;
            var version = element.Attribute("Version")?.Value;
            if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(version))
                result[id] = version;
        }

        return result;
    }

    /// <summary>
    /// Detects the current framework version by looking for the first
    /// <c>Modulus.*</c> package reference in the solution's
    /// <c>Directory.Packages.props</c> or any <c>.csproj</c> file.
    /// </summary>
    public static string? DetectCurrentFrameworkVersion(string appRoot)
    {
        // 1. Try Directory.Packages.props (CPM — most likely location)
        var propsPath = FindDirectoryPackagesProps(appRoot);
        if (propsPath is not null)
        {
            var propsVersions = ParseDirectoryPackagesProps(propsPath);
            var frameworkPkg = propsVersions
                .FirstOrDefault(kvp => ThirdPartyPackages.IsFrameworkPackage(kvp.Key));
            if (frameworkPkg.Key is not null)
                return frameworkPkg.Value;
        }

        // 2. Scan .csproj files for Modulus.* references
        var csprojFiles = FindAllProjectFiles(appRoot);
        foreach (var csproj in csprojFiles)
        {
            var refs = ParseCsprojPackageReferences(csproj);
            var frameworkRef = refs
                .FirstOrDefault(kvp => ThirdPartyPackages.IsFrameworkPackage(kvp.Key));
            if (frameworkRef.Key is not null)
                return frameworkRef.Value;
        }

        return null;
    }

    // ── Writing / updating ───────────────────────────────────────────

    /// <summary>
    /// Updates <c>&lt;PackageVersion&gt;</c> entries in
    /// <c>Directory.Packages.props</c>. Returns a list of changes made.
    /// </summary>
    public static IReadOnlyList<PackageChange> UpdateDirectoryPackagesProps(
        string packagesPropsPath,
        IReadOnlyDictionary<string, string> updates,
        bool dryRun = false)
    {
        if (!File.Exists(packagesPropsPath))
            throw new FileNotFoundException($"Directory.Packages.props not found: {packagesPropsPath}");

        var changes = new List<PackageChange>();
        var doc = XDocument.Load(packagesPropsPath);
        var modified = false;

        foreach (var element in doc.Descendants("PackageVersion"))
        {
            var id = element.Attribute("Include")?.Value;
            if (id is null || !updates.TryGetValue(id, out var newVersion)) continue;

            var oldVersion = element.Attribute("Version")?.Value;
            if (oldVersion is null || oldVersion == newVersion) continue;

            changes.Add(new PackageChange(id, oldVersion, newVersion));

            if (!dryRun)
            {
                element.Attribute("Version")!.Value = newVersion;
                modified = true;
            }
        }

        if (modified && !dryRun)
        {
            // Preserve the original formatting (indentation).
            var content = doc.ToString();
            Ux.RecordWrite(packagesPropsPath);
            File.WriteAllText(packagesPropsPath, content);
        }

        return changes;
    }

    /// <summary>
    /// Updates <c>&lt;PackageReference&gt;</c> versions in a <c>.csproj</c> file.
    /// Used for non-CPM projects or when a specific project overrides CPM.
    /// </summary>
    public static IReadOnlyList<PackageChange> UpdateCsprojPackageReferences(
        string csprojPath,
        IReadOnlyDictionary<string, string> updates,
        bool dryRun = false)
    {
        if (!File.Exists(csprojPath))
            throw new FileNotFoundException($"Project file not found: {csprojPath}");

        var changes = new List<PackageChange>();
        var doc = XDocument.Load(csprojPath);
        var modified = false;

        foreach (var element in doc.Descendants("PackageReference"))
        {
            var id = element.Attribute("Include")?.Value;
            if (id is null || !updates.TryGetValue(id, out var newVersion)) continue;

            var oldVersion = element.Attribute("Version")?.Value;
            if (oldVersion is null || oldVersion == newVersion) continue;

            changes.Add(new PackageChange(id, oldVersion, newVersion));

            if (!dryRun)
            {
                element.Attribute("Version")!.Value = newVersion;
                modified = true;
            }
        }

        if (modified && !dryRun)
        {
            Ux.RecordWrite(csprojPath);
            File.WriteAllText(csprojPath, doc.ToString());
        }

        return changes;
    }

    /// <summary>
    /// Ensures a <c>&lt;PackageReference&gt;</c> exists in a <c>.csproj</c> file,
    /// appending it to the first <c>ItemGroup</c> that already holds package
    /// references (or a new trailing <c>ItemGroup</c> when none does).
    /// Idempotent: returns <c>false</c> and touches nothing when the reference
    /// already exists (any version). Generated apps are non-CPM (explicit
    /// versions in each csproj), so the version is stamped on the reference.
    /// </summary>
    /// <returns>True when the reference was missing (added, or would be added under <paramref name="dryRun"/>).</returns>
    public static bool EnsureCsprojPackageReference(
        string csprojPath,
        string packageId,
        string version,
        bool dryRun = false)
    {
        if (!File.Exists(csprojPath))
            throw new FileNotFoundException($"Project file not found: {csprojPath}");

        // Keep the file's own whitespace: without it the inserted indent text switches the parent to mixed content
        // and the closing </ItemGroup> ends up glued to the new line.
        var doc = XDocument.Load(csprojPath, LoadOptions.PreserveWhitespace);
        var existing = doc.Descendants("PackageReference").FirstOrDefault(e =>
            string.Equals(e.Attribute("Include")?.Value, packageId, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
            return false;

        if (!dryRun)
        {
            var reference = new XElement("PackageReference",
                new XAttribute("Include", packageId),
                new XAttribute("Version", version));

            var group = doc.Descendants("ItemGroup")
                .FirstOrDefault(g => g.Elements("PackageReference").Any());
            if (group is not null)
            {
                // Clone the last reference's indentation so the new element
                // inherits the file's style instead of gluing onto a line.
                var last = group.Elements("PackageReference").Last();
                var indent = (last.PreviousNode as XText)?.Value ?? "\n    ";
                last.AddAfterSelf(new XText(indent), reference);
            }
            else
            {
                doc.Root!.Add(
                    new XElement("ItemGroup", new XText("\n    "), reference, new XText("\n  ")));
            }

            Ux.RecordWrite(csprojPath);
            File.WriteAllText(csprojPath, doc.ToString());
        }

        return true;
    }

    /// <summary>
    /// Creates a backup of a file before modification.
    /// Returns the backup path.
    /// </summary>
    public static string BackupFile(string filePath)
    {
        var backupPath = filePath + ".bak";
        if (File.Exists(filePath) && !File.Exists(backupPath))
            File.Copy(filePath, backupPath);
        return backupPath;
    }

    /// <summary>Restores a file from its backup.</summary>
    public static void RestoreFromBackup(string filePath)
    {
        var backupPath = filePath + ".bak";
        if (File.Exists(backupPath))
        {
            File.Copy(backupPath, filePath, overwrite: true);
            File.Delete(backupPath);
        }
    }

    /// <summary>Deletes a backup file if it exists.</summary>
    public static void DeleteBackup(string filePath)
    {
        var backupPath = filePath + ".bak";
        if (File.Exists(backupPath))
            File.Delete(backupPath);
    }
}

/// <summary>Describes a single package version change.</summary>
internal sealed record PackageChange(string PackageId, string OldVersion, string NewVersion);
