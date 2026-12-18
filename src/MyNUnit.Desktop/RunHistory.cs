using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace MyNUnit.Desktop;

internal sealed record HistoryRow(RunHistory.Entry Run, RunHistory.Totals? Stats, bool Pinned)
{
    public string Name { get; init; } = "";
    public string Notes { get; init; } = "";
    public long Bytes { get; init; }
    public string Size => RunHistory.FormatBytes(Bytes);
    public string Description => Name.Length > 0 ? Name : Notes.Split('\n', 2)[0];
    public string Hint => string.Join(Environment.NewLine, new[] { Name, Notes, Stats?.Scope }
        .Where(text => !string.IsNullOrWhiteSpace(text)));
    public override string ToString() => Name.Length == 0 ? Run.ToString() : $"{Name} · {Run}";
    public string Label => Stats == null ? "Unreadable" : Pinned ? "Baseline" : "";
}

// Keep the original single-run archive readable alongside immutable runs.
internal sealed partial class RunHistory(string directory)
{
    private sealed record Case(string FullName, string Name, string? Id, string Outcome, string Duration,
        bool Ignored = false, decimal? Seconds = null);
    private sealed record Summary(string Version, string FileStem, TimeSpan Elapsed, Case[] Cases,
        Dictionary<string, RunnerErrorCode> Codes);

    internal sealed record Snapshot(RunArtifacts Artifacts, LogStorage Storage, LogRows Log,
        Dictionary<string, LogRows> Output, Dictionary<string, RunnerErrorCode> Codes,
        RunTile[] Tiles, Dictionary<string, XElement> Results, TimeSpan Elapsed, bool PreviousBuild, Entry Entry) : IDisposable
    {
        public void Dispose()
        {
            Storage.Dispose();
            Artifacts.Dispose();
        }
    }

    internal sealed record Entry(string File, DateTime Saved)
    {
        public override string ToString() => Saved.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff");
    }

    internal sealed record Totals(int Total, int Passed, int Failed, int Skipped, TimeSpan Elapsed, string Version,
        string? Scope = null)
    {
        public string Duration => Elapsed.ToString(@"hh\:mm\:ss\.fff");
    }

    private static Totals Count(Case[] cases, TimeSpan elapsed, string version) =>
        new(cases.Length, cases.Count(c => c.Outcome == "Passed"), cases.Count(c => c.Outcome == "Failed"),
            cases.Count(c => c.Outcome is "Skipped" or "Ignored"), elapsed, version);

    public HistoryRow[] ReadList(string path)
    {
        var runs = ListRuns(path);
        var pinned = Baseline(path, runs);
        return runs.Select(run =>
        {
            Totals? stats = null;
            try
            {
                using var zip = ZipFile.OpenRead(run.File);
                if (zip.GetEntry("totals.json") is { } totals)
                {
                    using var stream = totals.Open();
                    stats = JsonSerializer.Deserialize<Totals>(stream);
                }
                else
                {
                    var summary = ReadSummary(zip);
                    stats = Count(summary.Cases, summary.Elapsed, summary.Version);
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
            {
                // Keep damaged archives visible so they can be removed.
            }
            return DescribeRun(path, new HistoryRow(run, stats, run == pinned));
        }).ToArray();
    }

    public Entry? Baseline(string path, Entry[] runs)
    {
        var marker = Path.Combine(FolderFor(path), "baseline.txt");
        if (!File.Exists(marker))
            return null;
        var name = File.ReadAllText(marker);
        return runs.FirstOrDefault(run => Path.GetFileName(run.File) == name);
    }

    public void SetBaseline(string path, Entry? run)
    {
        using var guard = LockHistory(path);
        var marker = Path.Combine(FolderFor(path), "baseline.txt");
        if (run == null)
        {
            File.Delete(marker);
            return;
        }
        if (!ListRuns(path).Contains(run))
            throw new InvalidOperationException("The selected run is no longer available for this assembly.");
        WriteAtomic(marker, Path.GetFileName(run.File));
    }

    private string FolderFor(string path)
    {
        var key = OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path;
        return Path.Combine(directory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))));
    }

    public Entry[] ListRuns(string path)
    {
        var folder = FolderFor(path);
        var files = Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*.zip").Where(IsRunArchive) : [];
        if (File.Exists(folder + ".zip"))
            files = files.Append(folder + ".zip");
        return files.Select(file => new Entry(file, File.GetLastWriteTimeUtc(file)))
            .OrderByDescending(entry => entry.Saved).ThenByDescending(entry => entry.File, StringComparer.Ordinal).ToArray();
    }

    private static Summary ReadSummary(ZipArchive zip)
    {
        using var stream = zip.GetEntry("summary.json")?.Open() ?? throw new InvalidDataException("Missing run summary.");
        return JsonSerializer.Deserialize<Summary>(stream) ?? throw new InvalidDataException("Empty run summary.");
    }

    public static RunResult[] ReadResults(Entry entry, bool includeDetails = false)
    {
        using var zip = ZipFile.OpenRead(entry.File);
        var summary = ReadSummary(zip);
        var byId = new Dictionary<string, XElement>(StringComparer.Ordinal);
        var byName = new Dictionary<string, XElement>(StringComparer.Ordinal);
        if (includeDetails)
        {
            using var stream = zip.GetEntry("results.xml")?.Open() ?? throw new InvalidDataException("Missing results.xml.");
            foreach (var test in XDocument.Load(stream).Descendants("test-case"))
            {
                if ((string?)test.Attribute("id") is { } id) byId[id] = test;
                if ((string?)test.Attribute("fullname") is { } name) byName[name] = test;
            }
        }
        return summary.Cases.Select(c =>
        {
            var test = c.Id == null ? byName.GetValueOrDefault(c.FullName) : byId.GetValueOrDefault(c.Id);
            var ignored = c.Ignored || (string?)test?.Attribute("label") == "Ignored";
            var failed = c.Outcome == "Failed" && test != null;
            return new RunResult(c.FullName, ignored ? "Ignored" : c.Outcome, c.Duration,
                test == null ? null : Workspace.DurationSeconds(test),
                failed ? Workspace.ResultMessage(test!, summary.Codes).ReplaceLineEndings("\n") : "",
                failed ? Workspace.FailureStack(test!)?.TrimEnd().ReplaceLineEndings("\n") ?? "" : "");
        }).ToArray();
    }

    public async Task<Entry> SaveAsync(string path, string version, RunArtifacts artifacts, RunProgress progress,
        Dictionary<string, RunnerErrorCode> codes, LogRows log, Dictionary<string, LogRows> output, string scope)
    {
        var folder = Directory.CreateDirectory(FolderFor(path));
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff", System.Globalization.CultureInfo.InvariantCulture);
        var destination = Path.Combine(folder.FullName, $"{stamp}-{Guid.NewGuid():N}.zip");
        var temp = destination + ".tmp";
        try
        {
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                Stream Create(string name) => zip.CreateEntry(name, CompressionLevel.Fastest).Open();
                var cases = progress.Tiles.Select(t => new Case(t.FullName, t.Name, t.Id, t.Outcome, t.Duration,
                    (string?)t.Result?.Attribute("label") == "Ignored",
                    t.Result == null ? null : Workspace.DurationSeconds(t.Result))).ToArray();
                using (var stream = Create("totals.json"))
                    JsonSerializer.Serialize(stream, Count(cases, progress.Elapsed, version) with { Scope = scope });
                using (var stream = Create("summary.json"))
                    JsonSerializer.Serialize(stream, new Summary(version, artifacts.FileStem, progress.Elapsed, cases, codes));
                using (var stream = Create("results.xml"))
                {
                    // A stopped runner may have reported individual cases without a final report.
                    var report = artifacts.Report ?? new XDocument(new XElement("partial",
                        progress.Tiles.Select(t => t.Result).OfType<XElement>()));
                    report.Save(stream, SaveOptions.DisableFormatting);
                }
                if (artifacts.HasLog)
                {
                    using var stream = Create("export.log");
                    await artifacts.WriteLogAsync(stream);
                }
                using var writer = new BinaryWriter(Create("output.bin"));
                void WriteRows(LogRows rows)
                {
                    writer.Write(rows.Rows.Count);
                    foreach (var row in rows.Rows)
                        writer.Write(row.Raw);
                }
                WriteRows(log);
                writer.Write(output.Count);
                foreach (var (id, rows) in output)
                {
                    writer.Write(id);
                    WriteRows(rows);
                }
            }
            File.Move(temp, destination);
            return new Entry(destination, File.GetLastWriteTimeUtc(destination));
        }
        finally
        {
            File.Delete(temp);
        }
    }

    public Snapshot? Load(string path, string? version, TestCase[] catalog, CancellationToken token)
    {
        if (version is null || ListRuns(path).FirstOrDefault() is not { } latest)
            return null;
        return Open(latest, version, catalog, token);
    }

    public static Snapshot? Open(Entry latest, string? version = null, TestCase[]? catalog = null, CancellationToken token = default)
    {
        using var zip = ZipFile.OpenRead(latest.File);
        Stream Open(string name) => zip.GetEntry(name)?.Open() ?? throw new InvalidDataException(name);
        var summary = ReadSummary(zip);
        var previousBuild = version != null && summary.Version != version;
        HashSet<string>? matches = null;
        if (previousBuild)
        {
            // NUnit IDs belong to the saved run. Only unambiguous full names survive a rebuild.
            static IEnumerable<string> UniqueNames(IEnumerable<string> names) =>
                names.CountBy(name => name, StringComparer.Ordinal)
                    .Where(pair => pair.Value == 1 && pair.Key.Length > 0).Select(pair => pair.Key);

            matches = UniqueNames(catalog!.Select(test => test.FullName)).ToHashSet(StringComparer.Ordinal);
            matches.IntersectWith(UniqueNames(summary.Cases.Select(test => test.FullName)));
            if (matches.Count == 0)
                return null;
        }
        token.ThrowIfCancellationRequested();
        XDocument report;
        using (var stream = Open("results.xml"))
            report = XDocument.Load(stream, LoadOptions.PreserveWhitespace);
        var results = new Dictionary<string, XElement>(StringComparer.Ordinal);
        var byId = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var test in report.Descendants("test-case"))
        {
            if (matches != null && !matches.Contains((string?)test.Attribute("fullname") ?? ""))
                continue;
            if ((string?)test.Attribute("fullname") is { } name)
                results[name] = test;
            if ((string?)test.Attribute("id") is { } id)
                byId[id] = test;
        }
        var tiles = summary.Cases.Where(c => matches == null || matches.Contains(c.FullName)).Select(c =>
        {
            var tile = new RunTile(c.FullName, c.Name, c.Id);
            var result = c.Id is null ? results.GetValueOrDefault(c.FullName) : byId.GetValueOrDefault(c.Id);
            if (result != null)
                tile.Complete(result, c.Duration);
            else
                tile.Mark(c.Outcome);
            return tile;
        }).ToArray();
        var storage = new LogStorage();
        try
        {
            using var reader = new BinaryReader(Open("output.bin"));
            LogRows ReadRows()
            {
                var rows = new LogRows(storage);
                var count = reader.ReadInt32();
                for (var i = 0; i < count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    rows.Append(reader.ReadString());
                }
                rows.Publish();
                return rows;
            }
            var log = ReadRows();
            var output = new Dictionary<string, LogRows>(StringComparer.Ordinal);
            var testCount = reader.ReadInt32();
            for (var i = 0; i < testCount; i++)
                output.Add(reader.ReadString(), ReadRows());
            using var export = zip.GetEntry("export.log")?.Open();
            var artifacts = new RunArtifacts(summary.FileStem, report.Root?.Name == "partial" ? null : report, export);
            return new Snapshot(artifacts, storage, log, output, summary.Codes, tiles, results, summary.Elapsed, previousBuild, latest);
        }
        catch
        {
            storage.Dispose();
            throw;
        }
    }
}
