using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace MyNUnit.Desktop;

// One replaceable archive per assembly. Never put test output in settings.json.
internal sealed class RunHistory(string directory)
{
    private sealed record Case(string FullName, string Name, string? Id, string Outcome, string Duration);
    private sealed record Summary(string Version, string FileStem, TimeSpan Elapsed, Case[] Cases,
        Dictionary<string, RunnerErrorCode> Codes);

    internal sealed record Snapshot(RunArtifacts Artifacts, LogStorage Storage, LogRows Log,
        Dictionary<string, LogRows> Output, Dictionary<string, RunnerErrorCode> Codes,
        RunTile[] Tiles, Dictionary<string, XElement> Results, TimeSpan Elapsed, bool PreviousBuild) : IDisposable
    {
        public void Dispose()
        {
            Storage.Dispose();
            Artifacts.Dispose();
        }
    }

    private string FileFor(string path)
    {
        var key = OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path;
        return Path.Combine(directory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".zip");
    }

    public async Task SaveAsync(string path, string version, RunArtifacts artifacts, RunProgress progress,
        Dictionary<string, RunnerErrorCode> codes, LogRows log, Dictionary<string, LogRows> output)
    {
        Directory.CreateDirectory(directory);
        var destination = FileFor(path);
        var temp = destination + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                Stream Create(string name) => zip.CreateEntry(name, CompressionLevel.Fastest).Open();
                var cases = progress.Tiles.Select(t => new Case(t.FullName, t.Name, t.Id, t.Outcome, t.Duration)).ToArray();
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
            File.Move(temp, destination, true);
            foreach (var old in new DirectoryInfo(directory).GetFiles("*.zip")
                .OrderByDescending(file => file.LastWriteTimeUtc).Skip(10))
                old.Delete();
        }
        finally
        {
            File.Delete(temp);
        }
    }

    public Snapshot? Load(string path, string? version, TestCase[] catalog, CancellationToken token)
    {
        var file = FileFor(path);
        if (version is null || !File.Exists(file))
            return null;
        using var zip = ZipFile.OpenRead(file);
        Stream Open(string name) => zip.GetEntry(name)?.Open() ?? throw new InvalidDataException(name);
        Summary summary;
        using (var stream = Open("summary.json"))
            summary = JsonSerializer.Deserialize<Summary>(stream) ?? throw new InvalidDataException();
        var previousBuild = summary.Version != version;
        HashSet<string>? matches = null;
        if (previousBuild)
        {
            // NUnit IDs belong to the saved run. Only unambiguous full names survive a rebuild.
            static IEnumerable<string> UniqueNames(IEnumerable<string> names) =>
                names.CountBy(name => name, StringComparer.Ordinal)
                    .Where(pair => pair.Value == 1 && pair.Key.Length > 0).Select(pair => pair.Key);

            matches = UniqueNames(catalog.Select(test => test.FullName)).ToHashSet(StringComparer.Ordinal);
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
            return new Snapshot(artifacts, storage, log, output, summary.Codes, tiles, results, summary.Elapsed, previousBuild);
        }
        catch
        {
            storage.Dispose();
            throw;
        }
    }
}
