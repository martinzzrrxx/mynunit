using System.Xml.Linq;
using dnlib.DotNet;

namespace MyNUnit.Desktop;

internal sealed class TestGroup(string path, string name)
{
    public string Path { get; } = path;
    public string Name { get; } = name;
    public int CaseCount { get; set; }
}

internal sealed record TestCase(string Name, string FullName, TestGroup[] Groups, HashSet<string> Categories,
    string? ClassName = null, string? MethodName = null);

internal static class TestCatalog
{
    public static TestCase[] Read(string xml) => XElement.Parse(xml).Descendants("test-case").Select(ParseCase).ToArray();

    public static string DuplicateNameError(TestCase[] tests, string assemblyPath)
    {
        var duplicates = tests.CountBy(test => test.FullName, StringComparer.Ordinal)
            .Where(pair => pair.Value > 1).Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);
        if (duplicates.Count == 0)
            return "";

        var repeated = tests.Where(test => duplicates.Contains(test.FullName)).ToArray();
        var locations = FindLocations(assemblyPath, repeated);
        string Describe(TestCase test)
        {
            var group = string.Join(" / ", test.Groups.Select(g => g.Name));
            return locations.TryGetValue(test, out var location) ? $"{group} — {location}" : group;
        }

        var conflicts = repeated
            .GroupBy(test => test.FullName, StringComparer.Ordinal)
            .Select(group => $"{group.Key} ({group.Count()} cases)" + Environment.NewLine +
                string.Join(Environment.NewLine, group.Select(test => $"  • {Describe(test)}")));
        return "Duplicate test names. Give each test a unique full name within the assembly. " +
            "Results for these tests may be incorrect:" + Environment.NewLine +
            string.Join(Environment.NewLine, conflicts);
    }

    private static Dictionary<TestCase, string> FindLocations(string path, TestCase[] cases)
    {
        var locations = new Dictionary<TestCase, string>();
        try
        {
            // Read metadata only. A custom TestName can be unrelated to the actual method.
            using var module = ModuleDefMD.Load(path);
            if (module.PdbState is null)
                return locations;

            foreach (var test in cases)
            {
                if (test.ClassName is null || test.MethodName is null)
                    continue;
                var visited = new HashSet<TypeDef>();
                for (var type = module.Find(test.ClassName, true); type != null && visited.Add(type);
                     type = type.BaseType as TypeDef)
                {
                    var methods = type.Methods.Where(m => m.Name.String == test.MethodName).Take(2).ToArray();
                    if (methods.Length == 0)
                        continue;
                    // NUnit does not provide a signature to disambiguate overloads.
                    if (methods.Length == 1 && methods[0].Body is { } body)
                    {
                        var point = body.Instructions.Select(i => i.SequencePoint)
                            .FirstOrDefault(p => p is { StartLine: > 0 and not 0xFEEFEE, Document.Url.Length: > 0 });
                        if (point != null)
                            locations[test] = $"{point.Document.Url}:{point.StartLine}";
                    }
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Missing or damaged symbols must not suppress the duplicate-name error.
            System.Diagnostics.Debug.WriteLine(ex);
        }
        return locations;
    }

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
            (string?)test.Attribute("classname"), (string?)test.Attribute("methodname"));
    }
}
