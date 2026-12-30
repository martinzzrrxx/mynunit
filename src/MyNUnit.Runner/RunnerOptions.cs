using System.Xml.Linq;
using System.Text.Json;

namespace MyNUnit.Runner;

internal sealed class RunnerOptions(string command, string assemblyPath)
{
    public string Command { get; } = command;
    public string AssemblyPath { get; } = assemblyPath;
    public string EventPath { get; private set; } = "";
    public CaseNames? Cases { get; private set; }
    public IReadOnlyCollection<string> Requested => testNames;

    private readonly List<string> testNames = [];
    private readonly List<string> includeCategories = [];
    private readonly List<string> excludeCategories = [];
    private bool matchAll;

    public static RunnerOptions Parse(string[] args)
    {
        if (args.Length < 2 || args[0] is not ("discover" or "run"))
            throw new ArgumentException("Specify discover or run and the path to a test assembly.");

        var options = new RunnerOptions(args[0], Path.GetFullPath(args[1]));
        for (var index = 2; index < args.Length; index++)
        {
            var option = args[index];
            if (option == "--identify-cases")
            {
                options.Cases = new CaseNames();
                continue;
            }
            if (option == "--match-all")
            {
                options.matchAll = true;
                continue;
            }

            if (option is not ("--events" or "--test" or "--test-list" or "--include" or "--exclude"))
                throw new ArgumentException($"Unknown option: {option}");
            if (++index >= args.Length || string.IsNullOrWhiteSpace(args[index]) ||
                args[index].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"Missing value for {option}.");

            var value = args[index];
            switch (option)
            {
                case "--events":
                    if (options.EventPath.Length != 0)
                        throw new ArgumentException("Specify only one event file.");
                    options.EventPath = Path.GetFullPath(value);
                    break;
                case "--test":
                    options.testNames.Add(value);
                    break;
                case "--test-list":
                    var names = JsonSerializer.Deserialize<string[]>(File.ReadAllText(value));
                    if (names is null || names.Length == 0 || names.Any(string.IsNullOrWhiteSpace))
                        throw new ArgumentException("The test list must contain at least one full test name.");
                    options.testNames.AddRange(names);
                    break;
                case "--include":
                    options.includeCategories.Add(value);
                    break;
                case "--exclude":
                    options.excludeCategories.Add(value);
                    break;
            }
        }

        if (options.EventPath.Length == 0)
            throw new ArgumentException("Specify an output path with --events.");
        if (options.Cases != null && (options.includeCategories.Count != 0 || options.excludeCategories.Count != 0))
            throw new ArgumentException("--identify-cases requires a prefiltered test list. Do not combine it with category options.");

        return options;
    }

    public string CreateFilter()
    {
        var clauses = new List<XElement>();
        if (Cases == null && testNames.Count > 0)
            clauses.Add(Combine("or", "test", testNames));
        if (includeCategories.Count > 0)
            clauses.Add(Combine(matchAll ? "and" : "or", "cat", includeCategories));
        if (excludeCategories.Count > 0)
            clauses.Add(new XElement("not", Combine("or", "cat", excludeCategories)));

        return new XElement("filter", clauses.Count > 1 ? new XElement("and", clauses) : clauses.SingleOrDefault())
            .ToString(SaveOptions.DisableFormatting);
    }

    private static XElement Combine(string operation, string element, List<string> values)
    {
        if (values.Count == 1)
            return new XElement(element, values[0]);
        return new XElement(operation, values.Select(value => new XElement(element, value)));
    }
}
