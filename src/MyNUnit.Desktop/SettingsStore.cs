using System.Text.Json;
using System.Text.Json.Serialization;

namespace MyNUnit.Desktop;

internal sealed record CategoryPreset(string Name, bool MatchAll, string AdvancedRule, string[] Include, string[] Exclude);

internal sealed record AssemblySelection(string Search, bool MatchAll, string AdvancedRule,
    string[] Include, string[] Exclude, string[] CheckedTests)
{
    [JsonPropertyName("Favorites"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? LegacyFavorites { get; init; }
    public string[] CheckedGroups { get; init; } = [];
    public Dictionary<string, bool> GroupExpansion { get; init; } = [];
    public Dictionary<string, bool> SearchExpansion { get; init; } = [];
    public string? SelectedTest { get; init; }
    public static AssemblySelection Empty { get; } = new("", false, "", [], [], []);

    public AssemblySelection ResolveGroups(TestCase[] catalog)
    {
        if (CheckedGroups.Length == 0)
            return this;
        var requested = CheckedGroups.ToHashSet(StringComparer.Ordinal);
        var found = new HashSet<string>(StringComparer.Ordinal);
        var names = CheckedTests.ToHashSet(StringComparer.Ordinal);
        foreach (var test in catalog)
            foreach (var group in test.Groups)
                if (requested.Contains(group.Path))
                {
                    found.Add(group.Path);
                    names.Add(test.FullName);
                }
        return this with { CheckedGroups = found.ToArray(), CheckedTests = names.ToArray() };
    }
}

internal sealed record WindowLayout(double Width, double Height, bool Maximized,
    double ExplorerWidthRatio, double TestTreeHeightRatio, double DetailsHeightRatio);

internal sealed record DesktopSettings(string[] RecentAssemblies, CategoryPreset[] Presets, string BuildRoot, string LocalRoot)
{
    public static DesktopSettings Empty { get; } = new([], [], "", "");
    public string[] FavoriteCategories { get; init; } = [];
    public Dictionary<string, AssemblySelection> AssemblySelections { get; init; } = new();
    public WindowLayout? WindowLayout { get; init; }
    public string ColorTheme { get; init; } = "System";
    [System.Diagnostics.CodeAnalysis.AllowNull]
    public SlowdownThreshold Slowdown
    {
        get;
        init => field = value is { Percent: >= 0 and <= 1000000, Seconds: >= 0 and <= 86400 } ? value : new();
    } = new();
}

internal sealed class SettingsStore(string path)
{
    public string HistoryDirectory => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "LastRuns");
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    public static SettingsStore ForCurrentUser() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MyNUnit", "settings.json"));

    public DesktopSettings Load()
    {
        if (!File.Exists(path))
            return DesktopSettings.Empty;

        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var settings = JsonSerializer.Deserialize<DesktopSettings>(file, Options) ??
            throw new InvalidDataException("The settings file is empty.");

        // Merge older per-assembly stars once. The next save drops the old keys, even after unfavoriting.
        HashSet<string>? merged = null;
        foreach (var (path, selection) in settings.AssemblySelections)
        {
            if (selection.LegacyFavorites is not { } stars)
                continue;
            merged ??= new(settings.FavoriteCategories, StringComparer.Ordinal);
            merged.UnionWith(stars);
            settings.AssemblySelections[path] = selection with { LegacyFavorites = null };
        }
        return merged == null ? settings : settings with { FavoriteCategories = merged.Order(StringComparer.Ordinal).ToArray() };
    }

    public DesktopSettings Update(Func<DesktopSettings, DesktopSettings> update)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var fileLock = File.Open(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var settings = update(Load());
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var file = File.Open(temporary, FileMode.CreateNew))
                JsonSerializer.Serialize(file, settings, Options);
            File.Move(temporary, path, overwrite: true);
            return settings;
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
