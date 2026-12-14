using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace MyNUnit.Desktop;

internal sealed class LogView : ListBox
{
    protected override Type StyleKeyOverride => typeof(ListBox);

    public LogView()
    {
        Focusable = true;
        SelectionMode = SelectionMode.Multiple;
        var copy = new MenuItem { Header = "Copy", InputGesture = new KeyGesture(Key.C, KeyModifiers.Control) };
        var copyAll = new MenuItem { Header = "Copy all" };
        var selectAll = new MenuItem { Header = "Select all", InputGesture = new KeyGesture(Key.A, KeyModifiers.Control) };
        var clear = new MenuItem { Header = "Clear selection" };
        copy.Click += async (_, _) => await CopyAsync(false);
        copyAll.Click += async (_, _) => await CopyAsync(true);
        selectAll.Click += (_, _) =>
        {
            SelectAll();
            Dispatcher.UIThread.Post(() => Focus(), DispatcherPriority.Input);
        };
        clear.Click += (_, _) => UnselectAll();
        ContextMenu = new ContextMenu { Items = { copy, copyAll, new Separator(), selectAll, clear } };
        ContextMenu.Opening += (_, _) =>
        {
            copy.IsEnabled = clear.IsEnabled = Selection.SelectedIndexes.Count > 0;
            selectAll.IsEnabled = copyAll.IsEnabled = ItemCount > 0;
        };
        AddHandler(PointerPressedEvent, SelectContextRow, RoutingStrategies.Tunnel);
    }

    private void SelectContextRow(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed &&
            (e.Source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { } row)
        {
            if (!row.IsSelected)
                SelectedIndex = IndexFromContainer(row);
            Focus();
            e.Handled = true;
        }
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.A or Key.C)
        {
            e.Handled = true;
            if (e.Key == Key.A)
                SelectAll();
            else
                await CopyAsync(false);
            return;
        }
        base.OnKeyDown(e);
    }

    private async Task CopyAsync(bool all)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard || ItemsSource is not IList<LogRow> rows)
            return;
        var indexes = all || Selection.SelectedIndexes.Count == rows.Count ? null : Selection.SelectedIndexes.Order().ToArray();
        if (indexes is { Length: 0 } || rows.Count == 0)
            return;
        var snapshot = indexes is null ? rows.ToArray() : indexes.Select(index => rows[index]).ToArray();
        try
        {
            var text = await Task.Run(() =>
            {
                var output = new StringBuilder();
                for (var i = 0; i < snapshot.Length; i++)
                {
                    if (i > 0 && indexes is not null && indexes[i] != indexes[i - 1] + 1 &&
                        output.Length > 0 && output[^1] != '\n')
                        output.AppendLine();
                    output.Append(snapshot[i].Raw);
                }
                return output.ToString();
            });
            await clipboard.SetTextAsync(text);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or System.Runtime.InteropServices.COMException)
        {
            if (DataContext is Workspace workspace)
                workspace.ReportExport($"Could not copy log: {ex.Message}");
        }
    }
}
