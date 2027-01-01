using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace RustyPreview;

public sealed record BatchLine(string First, string Second, string Status, string Description,
    bool Numeric = false, Func<MenuFlyout>? Menu = null)
{
    public TextAlignment Alignment => Numeric ? TextAlignment.Right : TextAlignment.Left;
    public override string ToString() => Description;
}

public sealed partial class BatchTable : UserControl
{
    public BatchTable()
    {
        InitializeComponent();
        Entries.ItemContainerTransitions = new();
    }

    internal ListView Rows => Entries;

    internal void SetTitles(string first, string second, string status, bool numeric = false)
    {
        Titles.Child = RustyUi.Cells((RustyUi.Cell(first, muted: true), 2.2),
            (RustyUi.Cell(second, muted: true), 2.2), (RustyUi.Cell(status, numeric, true), 1.15));
    }

    private void PrepareEntry(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        args.ItemContainer.ContextFlyout = !args.InRecycleQueue && args.Item is BatchLine row ? row.Menu?.Invoke() : null;
    }
}
