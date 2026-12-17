namespace MyNUnit.Desktop;

internal sealed record FailureLine(string Before, string After, bool Changed)
{
    public static IEnumerable<FailureLine> Align(string before, string after)
    {
        var a = before.Length == 0 ? [] : before.Split('\n');
        var b = after.Length == 0 ? [] : after.Split('\n');
        // Bound memory when an assertion contains a large document.
        if ((long)a.Length * b.Length > 500_000 || a.Length == 0 || b.Length == 0)
            return ZipLines(a, b);

        // Align shared frames so an inserted line does not highlight the rest of the trace.
        var common = new int[a.Length + 1, b.Length + 1];
        for (var i = a.Length - 1; i >= 0; i--)
            for (var j = b.Length - 1; j >= 0; j--)
                common[i, j] = a[i] == b[j] ? 1 + common[i + 1, j + 1] :
                    Math.Max(common[i + 1, j], common[i, j + 1]);

        var rows = new List<FailureLine>();
        int x = 0, y = 0;
        while (x < a.Length || y < b.Length)
        {
            var startA = x;
            var startB = y;
            while (x < a.Length && y < b.Length && a[x] != b[y])
            {
                if (common[x + 1, y] >= common[x, y + 1]) x++;
                else y++;
            }
            if (x == a.Length || y == b.Length)
            {
                rows.AddRange(ZipLines(a[startA..], b[startB..]));
                break;
            }
            rows.AddRange(ZipLines(a[startA..x], b[startB..y]));
            rows.Add(new(a[x++], b[y++], false));
        }
        return rows;
    }

    private static IEnumerable<FailureLine> ZipLines(string[] a, string[] b)
    {
        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var left = a.ElementAtOrDefault(i);
            var right = b.ElementAtOrDefault(i);
            yield return new(left ?? "", right ?? "", left != right);
        }
    }
}
