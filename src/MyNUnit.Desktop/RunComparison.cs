namespace MyNUnit.Desktop;

internal sealed record RunResult(string FullName, string Outcome, string Duration);

internal sealed record RunDifference(string FullName, RunResult? Before, RunResult? After, string Change)
{
    public string BeforeText => Describe(Before);
    public string AfterText => Describe(After);
    public bool Regression => Change == "Regression";
    public bool Fixed => Change == "Fixed";
    private static string Describe(RunResult? result) => result == null ? "—" :
        $"{result.Outcome}  {result.Duration}".TrimEnd();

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
