using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using Windows.System;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private readonly List<(ScrollViewer Body, StackPanel Status, ProgressBar Bar, TextBlock Label, Button Stop)> batchPages = [];
    private readonly List<string> files = [];
    private readonly BatchTable fileTable = new();
    private ListView fileList => fileTable.Rows;
    private readonly TextBlock fileCount = new();
    private readonly Border filesEmpty = new();
    private readonly StackPanel queue = new() { Spacing = 8 };
    private readonly TextBlock ruleCount = new();
    private readonly ScrollViewer ruleScroll = new() { MaxHeight = 350, HorizontalScrollMode = ScrollMode.Disabled };
    private Button? previewChanges;
    private readonly CheckBox live = new() { Content = "Live dry run for these files", IsEnabled = false };
    private readonly TextBlock liveStatus = Wrap("");
    private readonly TextBlock liveDetail = Wrap("");
    private readonly DispatcherTimer liveTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private JsonElement[] liveRows = [];
    private int draftVersion;
    private bool checkingDraft;
    private string? SelectedFile => fileList.SelectedIndex >= 0 && fileList.SelectedIndex < files.Count
        ? files[fileList.SelectedIndex] : null;
    private readonly StackPanel review = new() { Spacing = 10, Visibility = Visibility.Collapsed };
    private readonly Border reviewEmpty = new();
    private readonly Border reviewCounts = new();
    private readonly TextBlock reviewNotice = Wrap("");
    private string summary = "";
    private readonly StackPanel applyActions = new();
    private readonly BatchTable reviewTable = new();
    private ListView rowList => reviewTable.Rows;
    private readonly StackPanel rowInspector = new() { Spacing = 8 };
    private readonly Border noMatches = new();
    private readonly Button previous = new() { Content = "Previous" };
    private readonly Button next = new() { Content = "Next" };
    private readonly TextBlock rowDetails = Wrap("");
    private readonly ComboBox filter = new() { Items = { "All rows", "Changes", "Blocked", "Skipped or unchanged" }, SelectedIndex = 0 };
    private readonly TextBox search = new() { PlaceholderText = "Filter original and output paths or errors" };
    private readonly TextBlock range = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly ComboBox runs = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Border historyEmpty = new();
    private readonly StackPanel runPicker = new() { Spacing = 8 };
    private readonly StackPanel runDetails = new() { Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly BatchTable undoTable = new();
    private ListView records => undoTable.Rows;
    private readonly TextBlock recordDetail = Wrap("");
    private readonly TextBlock undoWarning = Wrap("");
    private readonly StackPanel report = new() { Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly TextBlock completed = Wrap("");
    private readonly BatchTable resultTable = new();
    private ListView outcomes => resultTable.Rows;
    private readonly CheckBox incompleteOnly = new() { Content = "Failed or not started only" };
    private readonly TextBlock outcomeDetails = Wrap("");
    private readonly StackPanel retryActions = new() { Spacing = 4 };
    private JsonElement[] lastResults = [], visibleOutcomes = [];
    private string[] lastErrors = [];
    private JsonElement[] rows = [], visibleRows = [], undoRecords = [];
    private int page;
    private ulong previewId, historyId, undoId;
    private string runLabel = "";
    private bool batchBusy, canStop, reviewLatest;
    private const int PageSize = 100;

    private static TextBlock Wrap(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, VerticalAlignment = VerticalAlignment.Center
    };

    private static TextBlock Hint(string text)
    {
        var hint = Caption(text);
        hint.TextWrapping = TextWrapping.Wrap;
        hint.TextTrimming = TextTrimming.None;
        return hint;
    }

    private static Grid BatchPair(FrameworkElement left, FrameworkElement right)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }

    private Button LocalButton(string text, Action action) =>
        ActionButton(text, () => { action(); return Task.CompletedTask; });

    private Grid BatchPage(params FrameworkElement[] content)
    {
        var body = new StackPanel { Spacing = 12, Padding = new(0, 0, 6, 4) };
        foreach (var item in content) body.Children.Add(item);
        var scroll = new ScrollViewer { Content = body, HorizontalScrollMode = ScrollMode.Disabled };
        var index = batchPages.Count;
        scroll.SizeChanged += (_, args) =>
        {
            var height = args.NewSize.Height;
            if (index == 0)
            {
                fileList.MaxHeight = Math.Clamp(height - 300, 180, 690);
                ruleScroll.MaxHeight = Math.Clamp(height - 240, 225, 820);
            }
            else if (index == 1) rowList.MaxHeight = Math.Clamp(height - 325, 185, 740);
            else
            {
                records.MaxHeight = Math.Clamp(height - 295, 175, 580);
                outcomes.MaxHeight = Math.Clamp(height * .35, 150, 400);
            }
        };
        var bar = new ProgressBar();
        var label = Caption("");
        label.VerticalAlignment = VerticalAlignment.Center;
        var stop = ActionButton("Stop", StopBatch);
        var status = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed, Children = { BatchPair(label, stop), bar } };
        batchPages.Add((scroll, status, bar, label, stop));
        var page = new Grid { RowSpacing = 8 };
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition());
        Grid.SetRow(scroll, 1);
        page.Children.Add(status);
        page.Children.Add(scroll);
        return page;
    }

    private async Task BatchTask(string title, Func<Task> work, bool allowStop = false)
    {
        if (batchBusy) return;
        batchBusy = true;
        canStop = allowStop;
        try
        {
            foreach (var part in batchPages)
            {
                part.Body.IsEnabled = false;
                part.Status.Visibility = Visibility.Visible;
                part.Stop.Visibility = ShowIf(allowStop);
                part.Bar.IsIndeterminate = true;
                part.Label.Text = title;
            }
            await work();
        }
        finally
        {
            batchBusy = false;
            canStop = false;
            foreach (var part in batchPages)
            {
                part.Body.IsEnabled = true;
                part.Status.Visibility = Visibility.Collapsed;
                part.Bar.IsIndeterminate = false;
            }
        }
    }

    private void BuildPages()
    {
        ReceivePathsAsync = inputs => batchBusy
            ? throw new InvalidOperationException("Finish the current task before adding files.") : AddInputs(inputs);
        CanClosePreviewAsync = async () =>
        {
            if (batchBusy) { Notify("Let this task finish or stop the batch before closing."); return false; }
            return (files.Count == 0 && rules.Count == 0) ||
                await ConfirmAsync("Discard this batch?", "Your current rule and file lists are not saved. Undo history will remain available.", "Discard");
        };
        AutomationProperties.SetName(fileList, "Files in processing order");
        AutomationProperties.SetName(rowList, "Before and after comparison");
        AutomationProperties.SetName(filter, "Filter preview rows");
        AutomationProperties.SetName(search, "Search paths or errors");
        AutomationProperties.SetName(runs, "Recorded batches");
        AutomationProperties.SetName(records, "Planned undo actions");
        AutomationProperties.SetName(outcomes, "Individual results of the last operation");
        reviewTable.SetTitles("Before", "After", "Action");
        resultTable.SetTitles("Source", "Related path", "Result");
        undoTable.SetTitles("Current path", "Original path", "Undo action");
        fileList.SelectionChanged += (_, _) => ShowLiveDetail();
        live.Click += (_, _) => InvalidateBatch();
        liveTimer.Tick += async (_, _) =>
        {
            liveTimer.Stop();
            if (batchBusy || checkingDraft) { liveTimer.Start(); return; }
            await GuardAsync(CheckDraft);
        };
        AddPage("Batch editor", "\uE8B7", EditorPage());
        AddPage("Review", "\uE8A1", ReviewPage());
        AddPage("Undo history", "\uE7A7", HistoryPage(), async () =>
        {
            var latest = reviewLatest;
            reviewLatest = false;
            await LoadHistory();
            if (latest && runs.SelectedIndex >= 0) await ReviewUndo();
        });
        BatchCommands();
        RefreshFiles(0);
    }

    partial void OnPreviewClosed() => liveTimer.Stop();

    private async Task StopBatch()
    {
        if (!canStop) return;
        await CallAsync(new { op = "stop" });
        Notify("Stopping after the current file. Completed changes will remain recorded.");
    }

    private void BatchCommands()
    {
        Root.AllowDrop = true;
        Root.DragOver += (_, args) =>
        {
            args.Handled = true;
            args.AcceptedOperation = !batchBusy && !hostDialog && args.DataView.Contains(StandardDataFormats.StorageItems)
                ? DataPackageOperation.Copy : DataPackageOperation.None;
            args.DragUIOverride.Caption = "Add files and folder contents to the batch";
        };
        Root.Drop += async (_, args) =>
        {
            args.Handled = true;
            if (batchBusy || hostDialog || !args.DataView.Contains(StandardDataFormats.StorageItems)) return;
            var deferral = args.GetDeferral();
            try
            {
                await GuardAsync(async () =>
                {
                    var items = await args.DataView.GetStorageItemsAsync();
                    await AddInputs(items.Select(item => item.Path).ToArray());
                });
            }
            finally { deferral.Complete(); }
        };
        void Shortcut(VirtualKey key, Func<Task> action, VirtualKeyModifiers modifiers = VirtualKeyModifiers.Control) =>
            AddAccelerator(key, modifiers, async () => { if (!batchBusy) await GuardAsync(action); });
        Shortcut(VirtualKey.O, AddFiles);
        Shortcut(VirtualKey.O, AddFolders, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift);
        Shortcut(VirtualKey.Enter, () => hostIndex == 2 ? ReviewUndo() : PreviewBatch());
        Shortcut(VirtualKey.F5, async () =>
        {
            await LoadHistory();
            if (hostIndex != 2 && files.Count > 0 && rules.Any(rule => rule.Enabled.IsChecked == true))
                await PreviewBatch();
        }, VirtualKeyModifiers.None);
        AddAccelerator(VirtualKey.F, VirtualKeyModifiers.Control, () =>
        {
            if (batchBusy || rows.Length == 0) return;
            GoTo(1);
            search.Focus(FocusState.Programmatic);
            search.SelectAll();
        });
        var undo = new KeyboardAccelerator { Key = VirtualKey.Z, Modifiers = VirtualKeyModifiers.Control };
        undo.Invoked += (_, args) =>
        {
            if (batchBusy || hostClosing || hostCheckingClose || hostDialog ||
                FocusManager.GetFocusedElement(Root.XamlRoot) is TextBox or NumberBox) return;
            args.Handled = true;
            reviewLatest = true;
            GoTo(2);
        };
        Root.KeyboardAccelerators.Add(undo);
        AddAccelerator(VirtualKey.Escape, VirtualKeyModifiers.None, async () =>
        {
            if (canStop) await GuardAsync(StopBatch);
            else if (!batchBusy) GoTo(0);
        });
        fileList.KeyDown += (_, args) =>
        {
            if (!batchBusy && args.Key == VirtualKey.Delete) { args.Handled = true; EditFile(0); }
        };
    }

    private Task CopyBatchText(string value)
    {
        if (value.Length == 0) { Notify("There is nothing to copy."); return Task.CompletedTask; }
        var data = new DataPackage();
        data.SetText(value);
        var copied = Clipboard.SetContentWithOptions(data, new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false });
        Notify(copied ? "Copied." : "Clipboard unavailable.");
        return Task.CompletedTask;
    }

    private MenuFlyoutItem BatchMenu(string text, Func<Task> action)
    {
        var item = new MenuFlyoutItem { Text = text };
        item.Click += async (_, _) => { if (!batchBusy) await GuardAsync(action); };
        return item;
    }

    private MenuFlyout PathMenu(string source, string target) => new()
    {
        Items =
        {
            BatchMenu("Copy original path", () => CopyBatchText(source)),
            BatchMenu("Copy output path", () => CopyBatchText(target))
        }
    };

    private void InvalidateBatch()
    {
        draftVersion++;
        liveTimer.Stop();
        var enabled = rules.Count(rule => rule.Enabled.IsChecked == true);
        ruleCount.Text = rules.Count == 0 ? "Rules" : $"Rules · {enabled:N0} of {rules.Count:N0} enabled";
        if (previewChanges != null) previewChanges.IsEnabled = files.Count > 0 && enabled > 0;
        liveStatus.Text = "";
        liveStatus.Visibility = ShowIf(live.IsChecked == true);
        if (liveRows.Length > 0)
        {
            liveRows = [];
            ShowQueue(fileList.SelectedIndex);
        }
        if (live.IsChecked == true && files.Count > 0)
        {
            liveStatus.Text = "Checking the draft…";
            liveTimer.Start();
        }
        previewId = 0;
        rows = visibleRows = [];
        rowList.ItemsSource = null;
        review.Visibility = applyActions.Visibility = Visibility.Collapsed;
        reviewEmpty.Visibility = Visibility.Visible;
    }

    private object[] EnabledRules() => rules.Where(rule => rule.Enabled.IsChecked == true).Select(rule => rule.Read()).ToArray();

    private static string BatchCounts(JsonElement plan) =>
        $"{plan.GetProperty("moves").GetInt32():N0} moves or renames  ·  {plan.GetProperty("copies").GetInt32():N0} copies  ·  "
        + $"{plan.GetProperty("skipped").GetInt32():N0} skipped  ·  {plan.GetProperty("unchanged").GetInt32():N0} unchanged  ·  "
        + $"{plan.GetProperty("blocked").GetInt32():N0} blocked";

    private async Task CheckDraft()
    {
        if (live.IsChecked != true || files.Count == 0 || previewId != 0) return;
        int version = draftVersion;
        checkingDraft = true;
        try
        {
            var plan = await CallAsync(new { op = "preview", files = files.ToArray(), rules = EnabledRules(), live = true });
            if (version != draftVersion || hostClosing) return;
            ShowLiveRows(plan);
        }
        catch (Exception error) when (error is PreviewException or InvalidOperationException)
        {
            if (version == draftVersion && !hostClosing) liveStatus.Text = error.Message;
        }
        finally { checkingDraft = false; }
    }

    private void ShowLiveRows(JsonElement plan)
    {
        int selected = fileList.SelectedIndex;
        liveRows = plan.GetProperty("rows").EnumerateArray().ToArray();
        liveStatus.Text = BatchCounts(plan);
        if (plan.GetProperty("correction").GetString() is string correction) liveStatus.Text += $"\nCamera clock: {correction}";
        fileTable.SetTitles("Before", "After", "Action");
        fileList.ItemsSource = liveRows.Select(row => Comparison(row, false)).ToArray();
        fileList.SelectedIndex = selected;
        if (selected >= 0) fileList.ScrollIntoView(fileList.SelectedItem);
        ShowLiveDetail();
    }

    private void ShowLiveDetail()
    {
        int index = fileList.SelectedIndex;
        if (index < 0 || index >= liveRows.Length) { liveDetail.Text = SelectedFile ?? ""; return; }
        var row = liveRows[index];
        liveDetail.Text = $"{row.GetProperty("source").GetString()}\n→ {row.GetProperty("target").GetString()}";
        if (row.GetProperty("details").GetString() is { Length: > 0 } detail) liveDetail.Text += $"\n{detail}";
    }

    private void ShowQueue(int selected)
    {
        fileTable.SetTitles("File", "Folder", "Order", true);
        fileList.ItemsSource = files.Select((path, i) => new BatchLine(Path.GetFileName(path),
            Path.GetDirectoryName(path) ?? "", $"{i + 1:N0}", $"{i + 1:N0}. {path}", Numeric: true)).ToArray();
        fileList.SelectedIndex = Math.Min(files.Count - 1, selected);
        if (fileList.SelectedIndex >= 0) fileList.ScrollIntoView(fileList.SelectedItem);
        ShowLiveDetail();
    }

    private void RefreshFiles(int selected)
    {
        live.IsEnabled = files.Count > 0;
        if (files.Count == 0) live.IsChecked = false;
        liveRows = [];
        InvalidateBatch();
        ShowQueue(selected);
        fileCount.Text = files.Count == 0 ? "Files" : $"Files · {files.Count:N0}";
        filesEmpty.Visibility = ShowIf(files.Count == 0);
        queue.Visibility = ShowIf(files.Count > 0);
    }

    private Task AddInputs(string[] inputs) => BatchTask("Checking selected paths…", async () =>
    {
        var result = await CallAsync(new { op = "add", files = files.ToArray(), inputs });
        var old = files.Count;
        if (old == result.GetArrayLength()) { Notify("No additional files found. Duplicates and subfolders are ignored."); return; }
        live.IsChecked = false;
        files.Clear();
        files.AddRange(result.EnumerateArray().Select(file => file.GetString() ?? ""));
        RefreshFiles(old);
        GoTo(0);
    });

    private async Task AddFiles()
    {
        var picker = new FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);
        picker.FileTypeFilter.Add("*");
        var selected = await picker.PickMultipleFilesAsync();
        if (selected.Count > 0) await AddInputs(selected.Select(file => file.Path).ToArray());
    }

    private async Task AddFolders()
    {
        var picker = new Microsoft.Windows.Storage.Pickers.FolderPicker(AppWindow.Id);
        var folders = await picker.PickMultipleFoldersAsync();
        if (folders.Count > 0) await AddInputs(folders.Select(folder => folder.Path).ToArray());
    }

    private void EditFile(int offset)
    {
        int i = fileList.SelectedIndex;
        if (i < 0) { Notify("Select a file first."); return; }
        if (i + offset < 0 || i + offset >= files.Count) return;
        var path = files[i];
        files.RemoveAt(i);
        if (offset != 0) files.Insert(i + offset, path);
        RefreshFiles(i + offset);
    }

    private Grid EditorPage()
    {
        var fileTools = RustyUi.Toolbar(ActionButton("Add files", AddFiles, true), ActionButton("Add folders", AddFolders));
        var clear = ActionButton("Clear list", async () =>
        {
            if (files.Count == 0 || !await ConfirmAsync("Clear the file list?", "The rules stay in place. No files will be deleted.", "Clear")) return;
            files.Clear();
            RefreshFiles(0);
        });
        fileCount.Style = ruleCount.Style = StyleFor("SectionTitle");
        filesEmpty.Child = RustyUi.Empty("\uE8B7", "Drop files or folders here",
            "Only files directly inside each folder are added. The list order determines numbering.");
        var up = IconButton("\uE70E", "Move selected file up");
        var down = IconButton("\uE70D", "Move selected file down");
        up.Click += (_, _) => EditFile(-1);
        down.Click += (_, _) => EditFile(1);
        queue.Children.Add(live);
        queue.Children.Add(liveStatus);
        queue.Children.Add(fileTable);
        queue.Children.Add(RustyUi.Toolbar(up, down, LocalButton("Remove", () => EditFile(0)),
            ActionButton("Copy path", () => CopyBatchText(SelectedFile ?? "")), clear));
        queue.Children.Add(RustyUi.Inset(liveDetail));
        var filesCard = Card(new StackPanel
        {
            Spacing = 10, Children = { BatchPair(fileCount, fileTools), filesEmpty, queue }
        });
        filesCard.VerticalAlignment = VerticalAlignment.Top;
        var recipe = new ComboBox
        {
            Items = { "Number a series", "Sort by type", "Web images", "Camera clock" },
            HorizontalAlignment = HorizontalAlignment.Stretch, SelectedIndex = 0
        };
        AutomationProperties.SetName(recipe, "Starting recipe");
        var kind = new ComboBox { ItemsSource = RuleNames, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(kind, "New rule type");
        previewChanges = ActionButton("Preview changes", PreviewBatch, true);
        ToolTipService.SetToolTip(previewChanges, "Preview changes (Ctrl+Enter)");
        var rulesCard = Card(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                BatchPair(ruleCount, previewChanges),
                Hint("Enabled rules run from top to bottom. Numbering follows the file list."),
                BatchPair(recipe, ActionButton("Use recipe", () => Recipe(recipe.SelectedIndex))),
                BatchPair(kind, LocalButton("Add rule", () => AddRule(kind.SelectedIndex)))
            }
        });
        ruleStack.Padding = new(0, 0, 5, 0);
        ruleScroll.Content = ruleStack;
        AutomationProperties.SetName(ruleScroll, "Rules in execution order");
        var rulePane = new StackPanel { Spacing = 10, Children = { rulesCard, ruleScroll } };
        return BatchPage(RustyUi.Pair(filesCard, rulePane, 810, 1.05));
    }

    private Task PreviewBatch() => BatchTask("Checking paths, conflicts and file metadata…", async () =>
    {
        InvalidateBatch();
        liveTimer.Stop();
        liveStatus.Text = "";
        var plan = await CallAsync(new { op = "preview", files = files.ToArray(), rules = EnabledRules() });
        if (live.IsChecked == true) ShowLiveRows(plan);
        rows = plan.GetProperty("rows").EnumerateArray().ToArray();
        int moves = plan.GetProperty("moves").GetInt32(), copies = plan.GetProperty("copies").GetInt32();
        int blocked = plan.GetProperty("blocked").GetInt32();
        var skipped = plan.GetProperty("skipped").GetInt32();
        var unchanged = plan.GetProperty("unchanged").GetInt32();
        reviewCounts.Child = RustyUi.Toolbar(RustyUi.Badge($"{moves:N0} moves or renames"),
            RustyUi.Badge($"{copies:N0} copies"), RustyUi.Badge($"{skipped:N0} skipped"),
            RustyUi.Badge($"{unchanged:N0} unchanged"), RustyUi.Badge($"{blocked:N0} blocked"));
        var notices = new List<string>();
        if (plan.GetProperty("correction").GetString() is string correction)
        {
            var sample = rows.First(row => row.GetProperty("action").GetString() == "Copy" && row.GetProperty("capture").ValueKind == JsonValueKind.String);
            notices.Add($"JPEG capture and related EXIF dates: {correction}. No pixel re-encoding or time-zone conversion."
                + $"\nFirst capture: {sample.GetProperty("capture").GetString()} → {sample.GetProperty("corrected").GetString()}");
        }
        if (blocked > 0) notices.Add("Resolve every blocked row in the editor before applying.");
        else if (moves + copies == 0) notices.Add("No files would change.");
        else previewId = plan.GetProperty("id").GetUInt64();
        reviewNotice.Text = string.Join("\n", notices);
        reviewNotice.Visibility = ShowIf(notices.Count > 0);
        summary = BatchCounts(plan) + (notices.Count == 0 ? "" : $"\n{reviewNotice.Text}");
        applyActions.Visibility = ShowIf(previewId != 0);
        search.Text = "";
        filter.SelectedIndex = blocked > 0 ? 2 : 0;
        FilterRows();
        reviewEmpty.Visibility = Visibility.Collapsed;
        review.Visibility = Visibility.Visible;
        GoTo(1);
    });

    private void FilterRows()
    {
        var needle = search.Text.Trim();
        visibleRows = rows.Where(row =>
        {
            if (needle.Length > 0 && !(row.GetProperty("source").GetString()?.Contains(needle, StringComparison.OrdinalIgnoreCase) == true ||
                row.GetProperty("target").GetString()?.Contains(needle, StringComparison.OrdinalIgnoreCase) == true ||
                row.GetProperty("details").GetString()?.Contains(needle, StringComparison.OrdinalIgnoreCase) == true)) return false;
            var action = row.GetProperty("action").GetString();
            return filter.SelectedIndex switch
            {
                1 => action is "Rename" or "Move" or "Copy",
                2 => action == "Blocked",
                3 => action is "Skipped" or "Unchanged",
                _ => true
            };
        }).ToArray();
        page = 0;
        ShowRows();
    }

    private BatchLine Comparison(JsonElement row, bool editable)
    {
        var before = row.GetProperty("before").GetString() ?? "";
        var after = row.GetProperty("after").GetString() ?? "";
        var action = row.GetProperty("action").GetString() ?? "";
        var source = row.GetProperty("source").GetString() ?? "";
        var target = row.GetProperty("target").GetString() ?? "";
        var details = row.GetProperty("details").GetString();
        if (row.GetProperty("capture").GetString() is string capture)
        {
            before += $"\n{capture}";
            after += $"\n{row.GetProperty("corrected").GetString()}";
        }
        MenuFlyout Commands()
        {
            var menu = PathMenu(source, target);
            if (editable) menu.Items.Add(BatchMenu("Remove from list", () => EditReviewed(0, source)));
            return menu;
        }
        return new BatchLine(before, after, action, $"{action}: {source}\n→ {target}\n{details}", Menu: Commands);
    }

    private void ShowRows()
    {
        var start = page * PageSize;
        rowList.ItemsSource = visibleRows.Skip(start).Take(PageSize).Select(row => Comparison(row, true)).ToArray();
        reviewTable.Visibility = ShowIf(visibleRows.Length > 0);
        noMatches.Visibility = ShowIf(visibleRows.Length == 0);
        previous.Visibility = next.Visibility = ShowIf(visibleRows.Length > PageSize);
        previous.IsEnabled = page > 0;
        next.IsEnabled = start + PageSize < visibleRows.Length;
        range.Text = visibleRows.Length == 0 ? "No matches" : $"{start + 1:N0}–{start + rowList.Items.Count:N0} of {visibleRows.Length:N0}";
        rowDetails.Text = "";
        rowInspector.Visibility = ShowIf(rowList.Items.Count > 0);
        if (rowList.Items.Count > 0) rowList.SelectedIndex = 0;
    }

    private async Task EditReviewed(int offset, string? selected = null)
    {
        if (selected == null && rowList.SelectedIndex >= 0)
            selected = visibleRows[page * PageSize + rowList.SelectedIndex].GetProperty("source").GetString();
        if (selected == null) { Notify("Select a preview row."); return; }
        int index = files.IndexOf(selected);
        if (index < 0 || index + offset < 0 || index + offset >= files.Count) return;
        fileList.SelectedIndex = index;
        EditFile(offset);
        if (files.Count == 0) { GoTo(0); return; }
        var path = files[fileList.SelectedIndex];
        await PreviewBatch();
        var next = Array.FindIndex(visibleRows, row => row.GetProperty("source").GetString() == path);
        if (next < 0) return;
        page = next / PageSize;
        ShowRows();
        rowList.SelectedIndex = next % PageSize;
        rowList.ScrollIntoView(rowList.SelectedItem);
    }

    private Grid ReviewPage()
    {
        reviewEmpty.Child = RustyUi.Empty("\uE8A1", "No changes to review",
            "Add files and enable at least one rule in the batch editor, then preview changes with Ctrl+Enter.");
        noMatches.Child = RustyUi.Empty("\uE721", "No matching changes", "Try another search or choose All rows.");
        filter.SelectionChanged += (_, _) => FilterRows();
        search.TextChanged += (_, _) => FilterRows();
        rowList.SelectionChanged += (_, _) =>
        {
            int index = rowList.SelectedIndex;
            if (index < 0) return;
            var row = visibleRows[page * PageSize + index];
            fileList.SelectedIndex = files.IndexOf(row.GetProperty("source").GetString() ?? "");
            rowDetails.Text = $"{row.GetProperty("source").GetString()}\n→ {row.GetProperty("target").GetString()}\n{row.GetProperty("details").GetString()}";
            if (row.GetProperty("size") is { ValueKind: JsonValueKind.Number } size) rowDetails.Text += $"\n{size.GetUInt64():N0} bytes";
        };
        applyActions.Children.Add(ActionButton("Review and apply", ApplyBatch, true));
        previous.Click += (_, _) => { if (page > 0) { page--; ShowRows(); } };
        next.Click += (_, _) => { if ((page + 1) * PageSize < visibleRows.Length) { page++; ShowRows(); } };
        rowInspector.Children.Add(RustyUi.Inset(rowDetails));
        rowInspector.Children.Add(RustyUi.Toolbar(ActionButton("Move up", () => EditReviewed(-1)),
            ActionButton("Move down", () => EditReviewed(1)), ActionButton("Remove from list", () => EditReviewed(0))));
        review.Children.Add(reviewCounts);
        review.Children.Add(reviewNotice);
        review.Children.Add(Card(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                BatchPair(search, filter), BatchPair(range, RustyUi.Toolbar(previous, next)),
                reviewTable, noMatches, rowInspector,
                Hint("Review the full paths and any image or date changes above. Filtering never changes what is applied.")
            }
        }));
        return BatchPage(RustyUi.Toolbar(LocalButton("Edit batch", () => GoTo(0)),
            ActionButton("Refresh preview", PreviewBatch), applyActions), reviewEmpty, review);
    }

    private async Task ApplyBatch()
    {
        if (previewId == 0) return;
        if (!await ConfirmAsync("Apply all changes?", summary +
            "\n\nAll changed rows will be processed, including filtered ones. Image originals stay in place. Existing files cannot be replaced. Each change is recorded for undo, but a batch can partially complete.", "Apply changes")) return;
        var id = previewId;
        live.IsChecked = false;
        InvalidateBatch();
        await ExecuteBatch(new { op = "apply", id }, "Apply changes", true);
    }

    private async Task ExecuteBatch(object request, string title, bool applying)
    {
        await BatchTask("Rechecking the reviewed files…", async () =>
        {
            await CallAsync(request);
            while (true)
            {
                var result = await CallAsync(new { op = "status" });
                if (!result.GetProperty("running").GetBoolean())
                {
                    int done = result.GetProperty("done").GetInt32();
                    lastErrors = result.GetProperty("errors").EnumerateArray().Select(error => error.GetString() ?? "").ToArray();
                    lastResults = result.GetProperty("items").EnumerateArray().ToArray();
                    var pending = lastResults.Where(item => item.GetProperty("state").GetString() != "Completed")
                        .Select(item => item.GetProperty("source").GetString() ?? "").ToArray();
                    completed.Text = $"{title}  ·  {done:N0} completed  ·  {lastErrors.Length:N0} errors  ·  {pending.Length - lastErrors.Length:N0} not started"
                        + (result.GetProperty("stopped").GetBoolean() ? "  ·  Stopped" : "");
                    incompleteOnly.IsChecked = pending.Length > 0;
                    incompleteOnly.IsEnabled = pending.Length > 0;
                    DisplayResults();
                    report.Visibility = Visibility.Visible;
                    retryActions.Visibility = ShowIf(applying && pending.Length > 0);
                    if (applying)
                    {
                        files.Clear();
                        files.AddRange(pending);
                        RefreshFiles(0);
                    }
                    break;
                }
                int index = result.GetProperty("index").GetInt32();
                int count = result.GetProperty("count").GetInt32();
                if (count > 0)
                {
                    foreach (var part in batchPages)
                    {
                        part.Bar.IsIndeterminate = false;
                        part.Bar.Value = 100d * index / count;
                        part.Label.Text = $"{title}  ·  {index + 1:N0} of {count:N0}  ·  {result.GetProperty("path").GetString()}";
                    }
                }
                await Task.Delay(160);
            }
        }, true);
        GoTo(2);
    }

    private void DisplayResults()
    {
        visibleOutcomes = lastResults.Where(item => incompleteOnly.IsChecked != true || item.GetProperty("state").GetString() != "Completed").ToArray();
        outcomes.ItemsSource = visibleOutcomes.Select(item =>
        {
            var source = item.GetProperty("source").GetString() ?? "";
            var target = item.GetProperty("target").GetString() ?? "";
            var state = item.GetProperty("state").GetString() ?? "";
            return new BatchLine(source, target, state, $"{state}: {source}\n{target}\n{item.GetProperty("error").GetString()}");
        }).ToArray();
        resultTable.Visibility = ShowIf(visibleOutcomes.Length > 0);
        outcomeDetails.Text = "";
        if (visibleOutcomes.Length > 0) outcomes.SelectedIndex = 0;
    }

    private Task LoadHistory() => BatchTask("Reading undo records…", async () =>
    {
        undoId = 0;
        runDetails.Visibility = Visibility.Collapsed;
        runs.ItemsSource = null;
        var data = await CallAsync(new { op = "history" });
        historyId = data.GetProperty("revision").GetUInt64();
        var labels = data.GetProperty("runs").EnumerateArray().Select(run =>
            $"{run.GetProperty("label").GetString()}  ·  {run.GetProperty("count").GetInt32():N0} records").ToArray();
        runs.ItemsSource = labels;
        historyEmpty.Visibility = ShowIf(labels.Length == 0);
        runPicker.Visibility = ShowIf(labels.Length > 0);
        if (labels.Length > 0) runs.SelectedIndex = 0;
    });

    private Task ReviewUndo() => BatchTask("Preparing undo details…", async () =>
    {
        if (runs.SelectedIndex < 0) { Notify("Select a recorded batch."); return; }
        var result = await CallAsync(new { op = "reviewUndo", revision = historyId, index = runs.SelectedIndex });
        undoId = result.GetProperty("id").GetUInt64();
        runLabel = result.GetProperty("label").GetString() ?? "";
        undoRecords = result.GetProperty("records").EnumerateArray().ToArray();
        int issues = 0;
        records.ItemsSource = undoRecords.Select(record =>
        {
            var source = record.GetProperty("source").GetString() ?? "";
            var target = record.GetProperty("target").GetString() ?? "";
            var issue = record.GetProperty("issue").GetString();
            var action = record.GetProperty("copy").GetBoolean() ? "Remove copy" : "Restore";
            if (issue != null) issues++;
            return new BatchLine(target, source, issue != null ? $"Check · {action}" : action,
                $"{action}: {target}\nOriginal: {source}\n{issue}", Menu: () => PathMenu(source, target));
        }).ToArray();
        undoWarning.Text = issues == 0 ? "Locations checked. File identity and contents are verified when you confirm undo."
            : $"{issues:N0} paths need attention. Unavailable or conflicting changes cannot be undone; failed records remain available.";
        if (undoRecords.Length > 0) records.SelectedIndex = 0;
        runDetails.Visibility = Visibility.Visible;
        runDetails.StartBringIntoView();
    });

    private async Task Reverse(bool forget)
    {
        if (undoId == 0) return;
        var title = forget ? "Forget records" : "Undo batch";
        var message = forget ? "Permanently remove only these undo records? Your files will not change."
            : "Restore moved files and remove unchanged generated copies? File identity and contents are checked first. Conflicts stay in place.";
        if (!await ConfirmAsync(title, $"{runLabel}\n{undoRecords.Length:N0} records\n\n{message}" +
            (forget ? "" : $"\n\n{undoWarning.Text}"), title)) return;
        var id = undoId;
        undoId = 0;
        runDetails.Visibility = Visibility.Collapsed;
        live.IsChecked = false;
        InvalidateBatch();
        await ExecuteBatch(new { op = "undo", id, forget }, title, false);
    }

    private Grid HistoryPage()
    {
        incompleteOnly.Click += (_, _) => DisplayResults();
        outcomes.SelectionChanged += (_, _) =>
        {
            if (outcomes.SelectedIndex < 0 || outcomes.SelectedIndex >= visibleOutcomes.Length) return;
            var row = visibleOutcomes[outcomes.SelectedIndex];
            outcomeDetails.Text = $"{row.GetProperty("source").GetString()}\nRelated path: {row.GetProperty("target").GetString()}"
                + (row.GetProperty("error").GetString() is string error ? $"\n{error}" : "");
        };
        retryActions.Children.Add(Hint("Failed and unstarted files remain in the editor. Numbering follows the new queue. Preview again before retrying."));
        retryActions.Children.Add(LocalButton("Review remaining files in editor", () => GoTo(0)));
        report.Children.Add(Card(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                BatchPair(Heading("Last operation"), ActionButton("Copy errors", () => CopyBatchText(string.Join("\n", lastErrors)))),
                completed, incompleteOnly, resultTable, RustyUi.Inset(outcomeDetails), retryActions
            }
        }));
        historyEmpty.Child = RustyUi.Empty("\uE7A7", "No recorded changes",
            "Completed batches appear here, including after restart. Review their recorded actions before undoing them.");
        runPicker.Children.Add(Hint("Select a batch and inspect its records before reversing it."));
        runPicker.Children.Add(BatchPair(runs, ActionButton("Review records", ReviewUndo)));
        runs.SelectionChanged += (_, _) => { undoId = 0; runDetails.Visibility = Visibility.Collapsed; };
        records.SelectionChanged += (_, _) =>
        {
            if (records.SelectedIndex < 0) return;
            var record = undoRecords[records.SelectedIndex];
            recordDetail.Text = $"Output: {record.GetProperty("target").GetString()}\nOriginal: {record.GetProperty("source").GetString()}"
                + (record.GetProperty("issue").GetString() is string issue ? $"\n{issue}" : "");
        };
        runDetails.Children.Add(Card(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Heading("Recorded actions"), undoWarning, undoTable, RustyUi.Inset(recordDetail),
                Hint("Undo newer overlapping batches first. Edited outputs and occupied originals are never overwritten."),
                RustyUi.Toolbar(ActionButton("Undo batch", () => Reverse(false), true), ActionButton("Forget records", () => Reverse(true)))
            }
        }));
        return BatchPage(report, Card(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                BatchPair(Heading("Saved batches"), ActionButton("Refresh", LoadHistory)), historyEmpty, runPicker
            }
        }), runDetails);
    }
}
