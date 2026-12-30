namespace MyNUnit.Desktop;

internal sealed record RunResult(string FullName, string Outcome, string Duration, decimal? Seconds = null,
    string Message = "", string Stack = "", string? OriginalName = null);

internal sealed record SlowdownThreshold(decimal Percent = 50, decimal Seconds = 1)
{
    public bool Matches(RunDifference row) => row.Before?.Outcome == "Passed" && row.After?.Outcome == "Passed" &&
        row.DeltaSeconds > Seconds && row.DeltaPercent > Percent;
}

internal sealed record RunDifference(string FullName, RunResult? Before, RunResult? After, string Change)
{
    public string BeforeText => Describe(Before);
    public string DisplayName => After?.OriginalName ?? Before?.OriginalName ?? FullName;
    public string AfterText => Describe(After);
    public bool Regression => Change == "Regression";
    public bool Fixed => Change == "Fixed";
    public bool Slower { get; init; }
    public bool ReasonChanged => Change == "Still failed" && Before!.Message != After!.Message;
    public bool StackChanged => Change == "Still failed" && Before!.Stack != After!.Stack;
    public bool CanInspect => Before?.Outcome == "Failed" || After?.Outcome == "Failed";
    public bool OutcomeChanged => Change is "Regression" or "Fixed" or "Changed";
    public string Label => Slower ? "Slowdown" : ReasonChanged ? "New reason" : StackChanged ? "New stack" : Change;
    public decimal? DeltaSeconds => Before?.Outcome is "Passed" or "Failed" && After?.Outcome is "Passed" or "Failed"
        ? After.Seconds - Before.Seconds : null;
    public decimal? DeltaPercent
    {
        get
        {
            if (Before?.Seconds is not > 0 || DeltaSeconds is not { } delta)
                return null;
            try { return delta * 100 / Before.Seconds; }
            catch (OverflowException) { return null; }
        }
    }
    public string DeltaText => DeltaSeconds is not { } delta ? "—" :
        Math.Abs(delta) >= 1 ? $"{delta:+0.###;-0.###;0} s" : $"{delta * 1000:+0.###;-0.###;0} ms";
    public string PercentText => DeltaPercent is { } percent ? $"{percent:+0.#;-0.#;0}%" : "—";
    private static string Describe(RunResult? result) => result == null ? "—" :
        $"{result.Outcome}  {result.Duration}".TrimEnd();

    public bool Matches(string? filter) => filter switch
    {
        "All tests" => true,
        "Differences" => Change is not ("Unchanged" or "Still failed") || ReasonChanged || StackChanged || Slower,
        "Changed outcomes" => OutcomeChanged,
        "New reason" => ReasonChanged,
        "New stack" => StackChanged,
        "Slowdowns" => Slower,
        _ => Change == filter
    };

    public static IEnumerable<RunDifference> Sort(IEnumerable<RunDifference> rows, string? order) => order switch
    {
        "Largest increase" => rows.OrderByDescending(r => r.DeltaSeconds),
        "Largest decrease" => rows.OrderBy(r => r.DeltaSeconds == null).ThenBy(r => r.DeltaSeconds),
        "Largest % first" => rows.OrderByDescending(r => r.DeltaPercent),
        "Smallest % first" => rows.OrderBy(r => r.DeltaPercent == null).ThenBy(r => r.DeltaPercent),
        _ => rows
    };

    public static RunDifference[] Compare(RunResult[] before, RunResult[] after)
    {
        // IDs are local to a run. Never pair duplicate names by discovery order.
        var left = before.ToLookup(test => test.FullName, StringComparer.Ordinal);
        var right = after.ToLookup(test => test.FullName, StringComparer.Ordinal);
        var rows = new List<RunDifference>();
        foreach (var name in left.Select(group => group.Key).Union(right.Select(group => group.Key), StringComparer.Ordinal))
        {
            var a = left[name];
            var b = right[name];
            if (a.Count() > 1 || b.Count() > 1 || name.Length == 0)
            {
                rows.AddRange(a.Select(test => new RunDifference(name, test, null, "Ambiguous")));
                rows.AddRange(b.Select(test => new RunDifference(name, null, test, "Ambiguous")));
                continue;
            }
            var old = a.SingleOrDefault();
            var current = b.SingleOrDefault();
            var change = (old?.Outcome, current?.Outcome) switch
            {
                (null, _) => "Only in B",
                (_, null) => "Only in A",
                ("Failed", "Failed") => "Still failed",
                var (x, y) when x == y => "Unchanged",
                ("Failed", "Passed") => "Fixed",
                ("Passed", "Failed") => "Regression",
                _ => "Changed"
            };
            rows.Add(new RunDifference(name, old, current, change));
        }
        return rows.OrderBy(row => row.Change switch
        {
            "Regression" => 0, "Fixed" => 1, "Changed" => 2, "Unchanged" => 4, _ => 3
        }).ThenBy(row => row.FullName, StringComparer.Ordinal).ToArray();
    }
}
