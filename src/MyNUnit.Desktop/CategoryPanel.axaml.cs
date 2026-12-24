using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;

namespace MyNUnit.Desktop;

internal sealed partial class CategoryPanel : UserControl
{
    public CategoryPanel() => InitializeComponent();

    private Workspace Model => (Workspace)DataContext!;
    public void OpenRule() => RuleButton.Flyout?.ShowAt(RuleButton);

    public void FocusSearch()
    {
        CategorySearchBox.Focus();
        CategorySearchBox.SelectAll();
    }

    private void SearchCategories(object? sender, RoutedEventArgs e) => FocusSearch();

    private void SearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Model.HasCategorySearch)
        {
            Model.CategorySearch = "";
            e.Handled = true;
        }
    }

    private void ClearSearch(object? sender, RoutedEventArgs e)
    {
        Model.CategorySearch = "";
        FocusSearch();
    }

    private void ShowAll(object? sender, RoutedEventArgs e) => Model.CategoryTab = 0;
    private void ShowIncluded(object? sender, RoutedEventArgs e) => Model.CategoryTab = 1;
    private void ShowExcluded(object? sender, RoutedEventArgs e) => Model.CategoryTab = 2;
    private void SortTests(object? sender, RoutedEventArgs e) => Model.SortCategories();
    private void ClearIncluded(object? sender, RoutedEventArgs e) => Model.ClearCategoryMode(1);
    private void ClearExcluded(object? sender, RoutedEventArgs e) => Model.ClearCategoryMode(2);
    private void ClearCategoryFilters(object? sender, RoutedEventArgs e) => Model.ClearCategoryFilters();
    private void SavePreset(object? sender, RoutedEventArgs e) => Model.SavePreset();
    private void ApplyPreset(object? sender, RoutedEventArgs e) => Model.ApplyPreset();
    private void RemoveRule(object? sender, RoutedEventArgs e) => Model.AdvancedRule = "";
    private void MatchAny(object? sender, RoutedEventArgs e) => Model.MatchAll = false;
    private void MatchAll(object? sender, RoutedEventArgs e) => Model.MatchAll = true;

    private void Favorite(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: CategoryChoice category })
            Model.ToggleFavorite(category);
    }

    private void Include(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: CategoryChoice category })
            category.Included = !category.Included;
    }

    private void Exclude(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: CategoryChoice category })
            category.Excluded = !category.Excluded;
    }

    private void OpenMenu(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Border { DataContext: CategoryChoice category } row)
            return;

        var menu = new MenuFlyout();
        void Add(string label, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = label, IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        if (Model.CanEdit)
        {
            Add(category.Favorite ? "Remove favorite" : "Add favorite", () => Model.ToggleFavorite(category));
            Add("Include", () => category.Included = true, !Model.HasAdvancedRule);
            Add("Exclude", () => category.Excluded = true, !Model.HasAdvancedRule);
            Add("Clear selection", () => category.Mode = 0, !Model.HasAdvancedRule && category.Mode != 0);
        }
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            Add("Copy category name", async () => await clipboard.SetTextAsync(category.Name));
        if (menu.Items.Count > 0)
            menu.ShowAt(row, showAtPointer: e.TryGetPosition(row, out _));
        e.Handled = true;
    }
}
