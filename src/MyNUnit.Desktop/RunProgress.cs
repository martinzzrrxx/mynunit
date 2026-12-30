using System.Diagnostics;
using System.Xml.Linq;
using Avalonia.Media;

namespace MyNUnit.Desktop;

internal enum OutcomeFilter { All, Failed, Ignored, Passed, Skipped, Other }

internal static class OutcomeFilters
{
    public static OutcomeFilter Classify(XElement? result) => (string?)result?.Attribute("result") switch
    {
        "Failed" => OutcomeFilter.Failed,
        "Passed" => OutcomeFilter.Passed,
        "Ignored" => OutcomeFilter.Ignored,
        "Skipped" when (string?)result!.Attribute("label") == "Ignored" => OutcomeFilter.Ignored,
        "Skipped" => OutcomeFilter.Skipped,
        _ => OutcomeFilter.Other
    };

    public static bool Matches(this OutcomeFilter filter, XElement? result) =>
        filter == OutcomeFilter.All || (result != null && Classify(result) == filter);
}

internal sealed class RunProgress : Bindable
{
    private readonly List<RunTile> tiles = [];
    private readonly List<RunTile> filtered = [];
    private readonly Dictionary<string, RunTile> byId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RunTile> byName = new(StringComparer.Ordinal);
    private readonly Stopwatch clock = new();
    private TimeSpan restoredElapsed;
    public TimeSpan Elapsed => restoredElapsed + clock.Elapsed;
    private int capacity = 1;
    private RunGroup[] groups = [];
    private RunGroup[]? filteredGroups;
    private RunTile? selectedTile;
    private int filteredIndex = -1;
    public RunTile? SelectedTile
    {
        get => selectedTile;
        set
        {
            if (selectedTile == value)
                return;
            selectedTile = value;
            filteredIndex = IsFiltered && value != null ? filtered.IndexOf(value) : -1;
            SelectionChanged?.Invoke();
        }
    }
    public int SelectedIndex => IsFiltered ? filteredIndex : SelectedTile?.Index ?? -1;
    public event Action? SelectionChanged;
    public OutcomeFilter[] Filters { get; } = Enum.GetValues<OutcomeFilter>();
    private OutcomeFilter filter;
    public OutcomeFilter Filter
    {
        get => filter;
        set
        {
            if (filter == value)
                return;
            filter = value;
            filtered.Clear();
            if (IsFiltered)
                foreach (var tile in tiles)
                    if (filter.Matches(tile.Result))
                        filtered.Add(tile);
            filteredIndex = SelectedTile is null ? -1 : filtered.IndexOf(SelectedTile);
            filteredGroups = null;
            Notify(nameof(Filter));
            Notify(nameof(IsFiltered));
            Notify(nameof(FailuresOnly));
            Notify(nameof(ClearFilterText));
            Notify(nameof(NoResults));
            LayoutChanged?.Invoke();
        }
    }
    public bool FailuresOnly
    {
        get => Filter == OutcomeFilter.Failed;
        set => Filter = value ? OutcomeFilter.Failed : OutcomeFilter.All;
    }
    public bool IsFiltered => Filter != OutcomeFilter.All;
    public string ClearFilterText => $"{Filter}  ×";
    public bool NoResults => IsFiltered && filtered.Count == 0;
    public IReadOnlyList<RunGroup> Groups => IsFiltered ? filteredGroups ??= BuildGroups(Filter) : groups;
    public IReadOnlyList<RunTile> DisplayTiles => IsFiltered ? filtered : tiles;
    public IReadOnlyList<RunTile> Tiles => tiles;
    public event Action? LayoutChanged;
    public event Action<RunGroup>? GroupChanged;

    public bool IsVisible => clock.IsRunning || Total > 0;
    public int Completed { get; private set; }
    public int Passed { get; private set; }
    public int Failed { get; private set; }
    public int Skipped { get; private set; }
    public int Other => Completed - Passed - Failed - Skipped;
    public bool HasOther => Other > 0;
    public int Total => tiles.Count;
    private double Percent => Total == 0 ? 0 : Math.Floor(1000d * Completed / Total) / 10;
    public string Summary => $"{Completed:N0}/{Total:N0} · {Percent:0.#}% · {FormatElapsed(Elapsed)}";

    private static string FormatElapsed(TimeSpan elapsed)
    {
        if (elapsed.TotalHours >= 1)
            return $"{(long)elapsed.TotalHours}h {elapsed.Minutes:00}m {elapsed.Seconds:00}s";
        if (elapsed.TotalMinutes >= 1)
            return $"{elapsed.Minutes}m {elapsed.Seconds:00}s";
        return $"{Math.Truncate(elapsed.TotalSeconds * 10) / 10:0.0} s";
    }

    public void Start(IEnumerable<string> names, IReadOnlyDictionary<string, string>? originals = null)
    {
        restoredElapsed = default;
        clock.Restart();
        SetCases(names.Select(name => new RunTile(name, originals?.GetValueOrDefault(name) ?? name,
            originalName: originals?.GetValueOrDefault(name))));
    }

    public void SetDiscoveredCases(IEnumerable<XElement> cases) => SetCases(cases
        .Where(test => test.Attribute("fullname") is not null)
        .Select(test => new RunTile((string)test.Attribute("fullname")!,
            (string?)test.Attribute("name") ?? (string)test.Attribute("fullname")!, (string?)test.Attribute("id"),
            (string?)test.Attribute("mynunit-original"))));

    private void SetCases(IEnumerable<RunTile> cases)
    {
        SelectedTile = null;
        tiles.Clear();
        filtered.Clear();
        byId.Clear();
        byName.Clear();
        Completed = Passed = Failed = Skipped = 0;
        foreach (var tile in cases)
        {
            Add(tile);
            if (tile.Result is null)
                continue;
            Completed++;
            CountOutcome(tile.Outcome, 1);
            if (IsFiltered && Filter.Matches(tile.Result))
                filtered.Add(tile);
        }
        Regroup();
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
        tile = Add(new RunTile(fullName, (string?)node.Attribute("name") ?? fullName, id, (string?)node.Attribute("mynunit-original")));
        Regroup();
        NotifyCounts();
        return tile;
    }

    public void TestStarted(string name, XElement node)
    {
        var tile = FindOrAdd(name, node);
        if (tile.Result is not null)
            return;
        var previous = tile.Outcome;
        tile.Mark("Running");
        UpdateGroup(tile, previous);
    }

    public void TestFinished(string name, XElement node, string duration)
    {
        var tile = FindOrAdd(name, node);
        var previous = tile.Outcome;
        var firstReport = tile.Result is null;
        var wasVisible = Filter.Matches(tile.Result);
        tile.Complete(node, duration);
        if (wasVisible != Filter.Matches(node))
        {
            // Append in report order so new results do not shift an open heatmap.
            filteredGroups = null;
            if (!wasVisible)
            {
                if (tile == SelectedTile)
                    filteredIndex = filtered.Count;
                filtered.Add(tile);
            }
            else
            {
                filtered.Remove(tile);
                filteredIndex = SelectedTile is null ? -1 : filtered.IndexOf(SelectedTile);
                LayoutChanged?.Invoke();
            }
        }
        UpdateGroup(tile, previous);
        if (!firstReport && previous == tile.Outcome)
        {
            if (wasVisible != Filter.Matches(node))
                Notify(nameof(NoResults));
            return;
        }
        if (!firstReport)
            CountOutcome(previous, -1);
        CountOutcome(tile.Outcome, 1);
        if (firstReport)
            Completed++;
        NotifyCounts();
    }

    private void CountOutcome(string outcome, int delta)
    {
        switch (outcome)
        {
            case "Passed": Passed += delta; break;
            case "Failed": Failed += delta; break;
            case "Skipped" or "Ignored": Skipped += delta; break;
        }
    }

    public void StopTiming()
    {
        clock.Stop();
        Notify(nameof(Summary));
    }

    public void Finish(string unfinishedOutcome)
    {
        clock.Stop();
        foreach (var group in groups)
        {
            if (group.Filled == group.Count && group.Running == 0)
                continue;
            for (var i = group.Start; i < group.Start + group.Count; i++)
            {
                var tile = tiles[i];
                if (tile.Result is not null)
                    continue;
                group.CountOutcome(tile.Outcome, -1);
                tile.Mark(tile.Outcome == "Running" ? unfinishedOutcome : "Not run");
                group.CountOutcome(tile.Outcome, 1);
            }
            GroupChanged?.Invoke(group);
        }
        NotifyCounts();
    }

    public void Clear()
    {
        restoredElapsed = default;
        clock.Reset();
        SetCases([]);
    }

    public void Restore(RunTile[] saved, TimeSpan elapsed)
    {
        clock.Reset();
        restoredElapsed = elapsed;
        SetCases(saved);
    }

    public void FitWidth(double width)
    {
        if (!double.IsFinite(width) || width <= 0)
            return;
        var next = Math.Max(1, (int)(width / 14));
        if (capacity == next)
            return;
        capacity = next;
        if (groups.Length != Math.Min(capacity, Total))
            Regroup();
    }

    private void Regroup()
    {
        filteredGroups = null;
        groups = BuildGroups(OutcomeFilter.All);
        LayoutChanged?.Invoke();
    }

    private RunGroup[] BuildGroups(OutcomeFilter scope)
    {
        var length = scope != OutcomeFilter.All ? filtered.Count : Total;
        var count = Math.Min(capacity, length);
        var result = new RunGroup[count];
        for (var i = 0; i < count; i++)
        {
            var start = (int)((long)i * length / count);
            var end = (int)((long)(i + 1) * length / count);
            var group = result[i] = new RunGroup(start, end - start, scope);
            if (scope != OutcomeFilter.All)
                group.CountOutcome(scope.ToString(), group.Count);
            else
                for (var j = start; j < end; j++)
                    group.CountOutcome(tiles[j].Outcome, 1);
        }
        return result;
    }

    private void UpdateGroup(RunTile tile, string previous)
    {
        // Inverse of the floor-divided boundaries in Regroup, including uneven groups.
        var group = groups[((long)(tile.Index + 1) * groups.Length - 1) / Total];
        group.CountOutcome(previous, -1);
        group.CountOutcome(tile.Outcome, 1);
        GroupChanged?.Invoke(group);
    }

    public void Tick()
    {
        if (clock.IsRunning)
            Notify(nameof(Summary));
    }

    private void NotifyCounts()
    {
        Notify(nameof(IsVisible));
        Notify(nameof(Total));
        Notify(nameof(Passed));
        Notify(nameof(Failed));
        Notify(nameof(NoResults));
        Notify(nameof(Skipped));
        Notify(nameof(Other));
        Notify(nameof(HasOther));
        Notify(nameof(Completed));
        Notify(nameof(Summary));
    }
}

internal sealed class RunGroup(int start, int count, OutcomeFilter scope)
{
    public int Start => start;
    public int Count => count;
    public int Passed { get; private set; }
    public int Failed { get; private set; }
    public int Skipped { get; private set; }
    public int Running { get; private set; }
    public int Other { get; private set; }
    public int Filled => Passed + Failed + Skipped + Running + Other;
    public string Title => $"{(scope == OutcomeFilter.All ? "Tests" : scope.ToString())} #{Start + 1:N0} – #{Start + Count:N0}";
    public string Summary => $"{Title}\n{Passed:N0} passed · {Failed:N0} failed · {Skipped:N0} skipped\n" +
        $"{Running:N0} running · {Count - Filled:N0} pending" + (Other > 0 ? $" · {Other:N0} other" : "");
    public IBrush Fill => RunTile.ColorFor(Failed > 0 ? "Failed" : Running > 0 ? "Running" :
        Other > 0 ? "Warning" : Skipped > 0 ? "Skipped" : "Passed");

    public void CountOutcome(string outcome, int delta)
    {
        switch (outcome)
        {
            case "Queued" or "Not run": break;
            case "Running": Running += delta; break;
            case "Passed": Passed += delta; break;
            case "Failed": Failed += delta; break;
            case "Skipped" or "Ignored": Skipped += delta; break;
            default: Other += delta; break;
        }
    }
}

internal sealed class RunTile(string fullName, string name, string? id = null, string? originalName = null)
{
    private static readonly IBrush Passed = Brush.Parse("#10B981");
    private static readonly IBrush Failed = Brush.Parse("#EF4444");
    private static readonly IBrush Running = Brush.Parse("#3B82F6");
    private static readonly IBrush Skipped = Brush.Parse("#F5D000");
    private static readonly IBrush Warning = Brush.Parse("#D97706");
    private static readonly IBrush Pending = Brush.Parse("#64748B");
    internal static readonly IBrush PendingTile = Brush.Parse("#33808080");
    private static readonly IBrush Unfinished = Brush.Parse("#8B5CF6");

    public string FullName { get; } = fullName;
    public string DisplayName { get; } = originalName ?? fullName;
    public string Name { get; } = name;
    public string? Id { get; set; } = id;
    public int Index { get; set; }
    public string Outcome { get; private set; } = "Queued";
    public string Duration { get; private set; } = "";
    public XElement? Result { get; private set; }
    public string Summary => Duration.Length == 0 ? $"{DisplayName}\n{Outcome}" : $"{DisplayName}\n{Outcome} · {Duration}";
    public IBrush Fill => Outcome is "Queued" or "Not run" ? PendingTile : ColorFor(Outcome);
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

    public void Mark(string outcome) => Outcome = outcome;

    public void Complete(XElement result, string duration)
    {
        Result = result;
        Duration = duration;
        Mark((string?)result.Attribute("result") ?? "Completed");
    }
}
