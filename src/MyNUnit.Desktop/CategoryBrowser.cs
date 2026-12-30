namespace MyNUnit.Desktop;

internal sealed partial class Workspace
{
    private KeyValuePair<string, int>[] categoryCounts = [];
    private readonly HashSet<string> favorites = new(StringComparer.Ordinal);
    private string categorySearch = "";
    private int categoryTab;
    private int countSort;

    public string CategorySearch
    {
        get => categorySearch;
        set
        {
            if (!Set(ref categorySearch, value ?? ""))
                return;
            Notify(nameof(HasCategorySearch));
            FilterCategories();
        }
    }

    public bool HasCategorySearch => CategorySearch.Length > 0;
    public int CategoryTab
    {
        get => categoryTab;
        set
        {
            if (!Set(ref categoryTab, value))
                return;
            Notify(nameof(AllCategories));
            Notify(nameof(IncludedCategories));
            Notify(nameof(ExcludedCategories));
            FilterCategories();
        }
    }

    public bool AllCategories => CategoryTab == 0;
    public bool IncludedCategories => CategoryTab == 1;
    public bool ExcludedCategories => CategoryTab == 2;
    public int IncludedCount => Categories.Count(c => c.Included);
    public int ExcludedCount => Categories.Count(c => c.Excluded);
    public string TestsHeading => countSort switch { -1 => "Tests ↓", 1 => "Tests ↑", _ => "Tests" };
    public IReadOnlyList<CategoryChoice> VisibleCategories { get; private set; } = [];
    public bool NoCategories => VisibleCategories.Count == 0;

    public void SortCategories()
    {
        countSort = countSort switch { 0 => -1, -1 => 1, _ => 0 };
        Notify(nameof(TestsHeading));
        FilterCategories();
    }

    public void ClearCategoryMode(int mode)
    {
        foreach (var name in CategoryNames(mode))
            categoryModes.Remove(name);
        RefreshCategories();
        UpdateFilterSelection();
    }

    public void ToggleFavorite(CategoryChoice category)
    {
        var pin = !category.Favorite;
        SaveSettings(settings =>
        {
            var updated = settings.FavoriteCategories.ToHashSet(StringComparer.Ordinal);
            if (pin)
                updated.Add(category.Name);
            else
                updated.Remove(category.Name);
            return settings with { FavoriteCategories = updated.Order(StringComparer.Ordinal).ToArray() };
        });
    }

    private void RefreshCategories()
    {
        Categories = categoryCounts.Select(pair => new CategoryChoice(pair.Key, pair.Value,
            favorites.Contains(pair.Key), categoryModes.GetValueOrDefault(pair.Key), ChangeCategory)).ToArray();
        Notify(nameof(Categories));
        Notify(nameof(IncludedCount));
        Notify(nameof(ExcludedCount));
        FilterCategories();
    }

    private void ChangeCategory(CategoryChoice category)
    {
        if (category.Mode == 0)
            categoryModes.Remove(category.Name);
        else
            categoryModes[category.Name] = category.Mode;
        Notify(nameof(IncludedCount));
        Notify(nameof(ExcludedCount));
        if (!AllCategories)
            FilterCategories();
        UpdateFilterSelection();
    }

    // Search and sorting touch only the category index, never the test tree.
    private void FilterCategories()
    {
        var query = CategorySearch.Trim();
        VisibleCategories = Categories.Where(c => (AllCategories || c.Mode == CategoryTab) && c.Match(query))
            .OrderBy(c => c.MatchRank)
            .ThenByDescending(c => c.Favorite)
            .ThenBy(c => c.TestCount * countSort)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Notify(nameof(VisibleCategories));
        Notify(nameof(NoCategories));
    }
}

internal sealed class CategoryChoice(string name, int count, bool favorite, int mode, Action<CategoryChoice> changed) : Bindable
{
    private int selection = mode;
    private bool pinned = favorite;
    public string Name { get; } = name;
    public int TestCount { get; } = count;
    public bool Favorite { get => pinned; set => Set(ref pinned, value); }
    public bool Included
    {
        get => Mode == 1;
        set { if (value || Included) Mode = value ? 1 : 0; }
    }
    public bool Excluded
    {
        get => Mode == 2;
        set { if (value || Excluded) Mode = value ? 2 : 0; }
    }
    public int Mode
    {
        get => selection;
        set
        {
            if (value is >= 0 and <= 2 && Set(ref selection, value))
            {
                Notify(nameof(Included));
                Notify(nameof(Excluded));
                changed(this);
            }
        }
    }

    public string Before { get; private set; } = name;
    public string Highlight { get; private set; } = "";
    public string After { get; private set; } = "";
    public int MatchRank { get; private set; }

    public bool Match(string query)
    {
        var index = Name.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
            return false;
        MatchRank = query.Length == 0 || Name.Length == query.Length ? 0 : index == 0 ? 1 : 2;
        Before = Name[..index];
        Highlight = Name.Substring(index, query.Length);
        After = Name[(index + query.Length)..];
        Notify(nameof(Before));
        Notify(nameof(Highlight));
        Notify(nameof(After));
        return true;
    }
}
