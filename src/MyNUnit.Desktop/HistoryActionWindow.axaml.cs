using Avalonia.Controls;

namespace MyNUnit.Desktop;

internal sealed partial class HistoryActionWindow : Window
{
    private HistoryActionWindow()
    {
        InitializeComponent();
        CancelAction.Click += (_, _) => Close(false);
        ConfirmAction.Click += (_, _) => Close(true);
    }

    public HistoryActionWindow(HistoryRow row) : this()
    {
        Title = "Edit name and notes";
        Message.Text = $"Saved {row.Run}";
        RunName.Text = row.Name;
        RunNotes.Text = row.Notes;
        Opened += (_, _) => RunName.Focus();
    }

    public HistoryActionWindow(HistoryRow[] rows, bool protectedBaseline, int? limit) : this()
    {
        Title = limit.HasValue ? $"Keep latest {limit} runs" : "Delete saved runs";
        Message.Text = $"Permanently delete {rows.Length:N0} saved run(s) and their notes " +
            $"({RunHistory.FormatBytes(rows.Sum(row => row.Bytes))})? This cannot be undone." +
            (protectedBaseline ? " The baseline will be kept." : "");
        Editor.IsVisible = false;
        Targets.IsVisible = true;
        Targets.ItemsSource = rows.Select(row => $"{row.Run}  {row.Description}").ToArray();
        ConfirmAction.Content = limit.HasValue ? "Delete and apply" : "Delete";
        Opened += (_, _) => CancelAction.Focus();
    }

    public string NameText => RunName.Text ?? "";
    public string NotesText => RunNotes.Text ?? "";
}
