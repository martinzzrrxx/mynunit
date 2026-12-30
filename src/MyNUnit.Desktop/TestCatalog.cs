using System.Xml.Linq;

namespace MyNUnit.Desktop;

internal sealed class TestGroup(string path, string name)
{
    public string Path { get; } = path;
    public string Name { get; } = name;
    public int CaseCount { get; set; }
}

internal sealed record TestCase(string Name, string FullName, TestGroup[] Groups, HashSet<string> Categories,
    string? OriginalName = null)
{
    public string NUnitFullName => OriginalName ?? FullName;
}

internal static class TestCatalog
{
    public static TestCase[] Read(string xml) => XElement.Parse(xml).Descendants("test-case").Select(ParseCase).ToArray();

    private static TestCase ParseCase(XElement test)
    {
        var categories = test.AncestorsAndSelf()
            .SelectMany(node => node.Element("properties")?.Elements("property") ?? [])
            .Where(property => (string?)property.Attribute("name") is "Category" or "_CATEGORIES")
            .Select(property => (string?)property.Attribute("value"))
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);

        // NUnit assigns fresh IDs during discovery. Share one stable, escaped path per suite.
        var groups = new List<TestGroup>();
        foreach (var suite in test.Ancestors("test-suite").Reverse())
        {
            var type = (string?)suite.Attribute("type");
            if (type == "Assembly")
                continue;
            var group = suite.Annotation<TestGroup>();
            if (group is null)
            {
                var name = (string?)suite.Attribute("name") ?? "Suite";
                var path = $"{groups.LastOrDefault()?.Path}/{type}:{Uri.EscapeDataString(name)}";
                group = new TestGroup(path, name);
                suite.AddAnnotation(group);
            }
            group.CaseCount++;
            groups.Add(group);
        }

        return new TestCase((string?)test.Attribute("name") ?? "",
            (string?)test.Attribute("fullname") ?? "", groups.ToArray(), categories,
            (string?)test.Attribute("mynunit-original"));
    }
}
