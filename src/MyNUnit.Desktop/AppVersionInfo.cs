using System.Reflection;

namespace MyNUnit.Desktop;

internal sealed record AppVersionInfo(string Text, string Details)
{
    public static AppVersionInfo Current { get; } = FromAssembly(typeof(AppVersionInfo).Assembly);

    public static AppVersionInfo FromAssembly(Assembly assembly) => Create(
        assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
        assembly.GetName().Version);

    public static AppVersionInfo Create(string? informationalVersion, Version? assemblyVersion)
    {
        var (core, metadata) = Split(informationalVersion, assemblyVersion);
        if (core.Length == 0)
            return new("", "MyNUnit");

        var text = $"v{core}";
        if (metadata.Length == 0)
            return new(text, $"MyNUnit {text}");

        var shortMetadata = metadata.Length > 7 && metadata.All(char.IsAsciiHexDigit) ? metadata[..7] : metadata;
        return new(text, $"MyNUnit {text} ({shortMetadata})");
    }

    private static (string Core, string Metadata) Split(string? informationalVersion, Version? assemblyVersion)
    {
        var raw = informationalVersion?.Trim();
        if (!string.IsNullOrEmpty(raw))
        {
            var plus = raw.IndexOf('+');
            var core = (plus >= 0 ? raw[..plus] : raw).Trim().TrimStart('v', 'V');
            var metadata = plus >= 0 ? raw[(plus + 1)..].Trim() : "";
            if (core.Length > 0)
                return (core, metadata);
        }

        if (assemblyVersion is null)
            return ("", "");

        var fallback = assemblyVersion.Revision > 0
            ? assemblyVersion.ToString(4)
            : assemblyVersion.Build >= 0
                ? assemblyVersion.ToString(3)
                : assemblyVersion.ToString();
        return (fallback, "");
    }
}
