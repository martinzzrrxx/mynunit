using System.Diagnostics;
using System.Xml.Linq;
using Avalonia.Media;

namespace MyNUnit.Desktop;

internal sealed class RunProgress : Bindable
{
    private const int MinimumTileWidth = 18;
    private readonly List<RunTile> tiles = [];
    private readonly Dictionary<string, RunTile> byId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RunTile> byName = new(StringComparer.Ordinal);
    private readonly Stopwatch clock = new();
    private int page;
    private int pageSize = 10;
    private bool follow;
    public bool IsPointerOver { get; set; }

    public bool IsVisible => clock.IsRunning || Total > 0;
    public int Completed { get; private set; }
    public int Passed { get; private set; }
    public int Failed { get; private set; }
    public int Skipped { get; private set; }
    public int Other => Completed - Passed - Failed - Skipped;
    public bool HasOther => Other > 0;
    public int Total => tiles.Count;
    public string Summary => $"{Completed:N0}/{Total:N0} · {clock.Elapsed.TotalSeconds:0.0} s";
    public IReadOnlyList<RunTile> VisibleTiles { get; private set; } = [];
    private int LastPage => Math.Max(0, (Total - 1) / pageSize);
    public bool HasPages => LastPage > 0;
    public bool CanGoBack => page > 0;
    public bool CanGoForward => page < LastPage;
    public string PageText => $"{page + 1:N0}/{LastPage + 1:N0}";

    public void Start(IEnumerable<string> names)
    {
        clock.Restart();
        SetCases(names.Select(name => new RunTile(name, name)));
    }

    public void SetDiscoveredCases(IEnumerable<XElement> cases) => SetCases(cases
        .Where(test => test.Attribute("fullname") is not null)
        .Select(test => new RunTile((string)test.Attribute("fullname")!,
            (string?)test.Attribute("name") ?? (string)test.Attribute("fullname")!, (string?)test.Attribute("id"))));

    private void SetCases(IEnumerable<RunTile> cases)
    {
        tiles.Clear();
        byId.Clear();
        byName.Clear();
        Completed = Passed = Failed = Skipped = 0;
        page = 0;
        follow = true;
        foreach (var tile in cases)
            Add(tile);
        RefreshPage();
        NotifyCounts();
    }

    public RunTile? FindCase(string fullName) => byName.GetValueOrDefault(fullName);

    private RunTile Add(RunTile tile)
    {
        tile.Index = tiles.Count;
        tiles.Add(tile);
        byName.TryAdd(tile.FullName, tile);
        if (tile.Id is { } id)
            byId.TryAdd(id, tile);
        return tile;
    }

    private RunTile FindOrAdd(string fullName, XElement node)
    {
        var id = (string?)node.Attribute("id");
        if (id is not null && byId.TryGetValue(id, out var tile))
            return tile;
        if (byName.TryGetValue(fullName, out tile) && (id is null || tile.Id is null))
        {
            if (id is not null)
            {
                tile.Id = id;
                byId.Add(id, tile);
            }
            return tile;
        }
        tile = Add(new RunTile(fullName, (string?)node.Attribute("name") ?? fullName, id));
        RefreshPage();
        NotifyCounts();
        return tile;
    }

    public void TestStarted(string name, XElement node) => FindOrAdd(name, node).Mark("Running");

    public void TestFinished(string name, XElement node, string duration)
    {
        var tile = FindOrAdd(name, node);
        var previous = tile.Outcome;
        var firstReport = tile.Result is null;
        tile.Complete(node, duration);
        if (!firstReport && previous == tile.Outcome)
            return;
        if (!firstReport)
            CountOutcome(previous, -1);
        CountOutcome(tile.Outcome, 1);
        if (firstReport)
        {
            Completed++;
            var tilePage = tile.Index / pageSize;
            if (follow && !IsPointerOver && tilePage > page)
            {
                page = tilePage;
                RefreshPage();
            }
        }
        NotifyCounts();
    }

    private void CountOutcome(string outcome, int delta)
    {
        switch (outcome)
        {
            case "Passed": Passed += delta; break;
            case "Failed": Failed += delta; break;
            case "Skipped": Skipped += delta; break;
        }
    }

    public void Finish(string unfinishedOutcome)
    {
        clock.Stop();
        foreach (var tile in tiles.Where(tile => tile.Result is null))
            tile.Mark(tile.Outcome == "Running" ? unfinishedOutcome : "Not run");
        NotifyCounts();
    }

    public void Clear()
    {
        clock.Reset();
        SetCases([]);
    }

    public void MovePage(int offset)
    {
        follow = false;
        page = Math.Clamp(page + offset, 0, LastPage);
        RefreshPage();
    }

    public void FitWidth(double width)
    {
        if (!double.IsFinite(width) || width <= 0)
            return;

        var capacity = Math.Max(1, (int)(width / MinimumTileWidth));
        if (capacity == pageSize)
            return;

        var firstVisible = page * pageSize;
        pageSize = capacity;
        page = Math.Min(firstVisible / pageSize, LastPage);
        RefreshPage();
    }

    public void PauseFollowing() => follow = false;

    public void Tick()
    {
        if (clock.IsRunning)
            Notify(nameof(Summary));
    }

    private void RefreshPage()
    {
        VisibleTiles = tiles.Skip(page * pageSize).Take(pageSize).ToArray();
        Notify(nameof(VisibleTiles));
        Notify(nameof(HasPages));
        Notify(nameof(CanGoBack));
        Notify(nameof(CanGoForward));
        Notify(nameof(PageText));
    }

    private void NotifyCounts()
    {
        Notify(nameof(IsVisible));
        Notify(nameof(Total));
        Notify(nameof(Passed));
        Notify(nameof(Failed));
        Notify(nameof(Skipped));
        Notify(nameof(Other));
        Notify(nameof(HasOther));
        Notify(nameof(Completed));
        Notify(nameof(Summary));
    }
}

internal sealed class RunTile(string fullName, string name, string? id = null) : Bindable
{
    private static readonly IBrush Passed = Brush.Parse("#10B981");
    private static readonly IBrush Failed = Brush.Parse("#EF4444");
    private static readonly IBrush Running = Brush.Parse("#3B82F6");
    private static readonly IBrush Skipped = Brush.Parse("#F5D000");
    private static readonly IBrush Warning = Brush.Parse("#D97706");
    private static readonly IBrush Pending = Brush.Parse("#64748B");
    private static readonly IBrush PendingTile = Brush.Parse("#33808080");
    private static readonly IBrush Unfinished = Brush.Parse("#8B5CF6");

    public string FullName { get; } = fullName;
    public string Name { get; } = name;
    public string? Id { get; set; } = id;
    public int Index { get; set; }
    public string Outcome { get; private set; } = "Queued";
    public string Duration { get; private set; } = "";
    public XElement? Result { get; private set; }
    public string Summary => Duration.Length == 0 ? $"{FullName}\n{Outcome}" : $"{FullName}\n{Outcome} · {Duration}";
    public IBrush Fill => Outcome == "Queued" ? PendingTile : ColorFor(Outcome);
    public static IBrush ColorFor(string outcome) => outcome switch
    {
        "Passed" => Passed,
        "Failed" => Failed,
        "Running" => Running,
        "Skipped" or "Ignored" => Skipped,
        "Inconclusive" or "Warning" => Warning,
        "Queued" => Pending,
        _ => Unfinished
    };

    public void Mark(string outcome)
    {
        Outcome = outcome;
        Notify(nameof(Summary));
        Notify(nameof(Fill));
    }

    public void Complete(XElement result, string duration)
    {
        Result = result;
        Duration = duration;
        Mark((string?)result.Attribute("result") ?? "Completed");
    }
}
