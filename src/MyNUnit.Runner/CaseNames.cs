using System.Xml.Linq;

namespace MyNUnit.Runner;

// NUnit IDs are local to a runner. Assign keys from the full catalog before filtering,
// so selecting just the second occurrence never renumbers it to the first.
internal sealed class CaseNames
{
    private const string Prefix = "mynunit:";
    private readonly Dictionary<string, string> keys = new(StringComparer.Ordinal);

    public string[] Resolve(string discovery, IReadOnlyCollection<string> requested)
    {
        var cases = XElement.Parse(discovery).Descendants("test-case").ToArray();
        var groups = cases.ToLookup(test => (string)test.Attribute("fullname")!, StringComparer.Ordinal);
        foreach (var group in groups)
        {
            if (group.Count() == 1)
            {
                // Escape real names in our namespace, even if there are no duplicates in this build.
                if (group.Key.StartsWith(Prefix, StringComparison.Ordinal))
                    keys.Add((string)group.First().Attribute("id")!, Prefix + "name:" + group.Key);
                continue;
            }
            // Only use discovery order when the method and containing suite also match.
            foreach (var method in group.GroupBy(t => (Class: (string?)t.Attribute("classname"),
                         Method: (string?)t.Attribute("methodname"), Suite: (string?)t.Parent?.Attribute("fullname"))))
            {
                var identity = System.Text.Json.JsonSerializer.Serialize(new[]
                    { group.Key, method.Key.Class, method.Key.Method, method.Key.Suite });
                var index = 0;
                foreach (var test in method)
                    keys.Add((string)test.Attribute("id")!, $"{Prefix}case:{identity}:{++index}");
            }
        }
        if (requested.Count == 0)
            return [];

        var pending = new HashSet<string>(requested, StringComparer.Ordinal);
        var ids = new List<string>();
        foreach (var test in cases)
        {
            var id = (string)test.Attribute("id")!;
            if (pending.Remove(keys.TryGetValue(id, out var key) ? key : (string)test.Attribute("fullname")!))
                ids.Add(id);
        }
        if (pending.Count > 0)
            throw new InvalidOperationException("The selected tests changed. Reload the assembly before running them.");
        return ids.ToArray();
    }

    public string? Apply(string? xml)
    {
        if (xml == null || keys.Count == 0)
            return xml;
        var root = XElement.Parse(xml, LoadOptions.PreserveWhitespace);
        foreach (var test in root.DescendantsAndSelf().Where(t => t.Name == "test-case" || t.Name == "start-test"))
        {
            if ((string?)test.Attribute("id") is not { } id || !keys.TryGetValue(id, out var key))
                continue;
            if (test.Attribute("fullname") is { } name)
            {
                test.SetAttributeValue("mynunit-original", name.Value);
                name.Value = key;
            }
        }
        return root.ToString(SaveOptions.DisableFormatting);
    }
}
