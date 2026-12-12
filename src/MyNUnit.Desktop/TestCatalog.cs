using System.Xml.Linq;

namespace MyNUnit.Desktop;

internal sealed record TestGroup(string Path, string Name);

internal sealed record TestCase(string Name, string FullName, TestGroup[] Groups, HashSet<string> Categories);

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

        var groups = test.Ancestors("test-suite").Reverse()
            .Where(node => (string?)node.Attribute("type") != "Assembly")
            .Select(node => new TestGroup((string?)node.Attribute("id") ?? "", (string?)node.Attribute("name") ?? "Suite"))
            .ToArray();

        return new TestCase((string?)test.Attribute("name") ?? "",
            (string?)test.Attribute("fullname") ?? "", groups, categories);
    }
}
