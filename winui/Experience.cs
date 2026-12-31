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
    private readonly ListView fileList = new() { MaxHeight = 185 };
    private readonly TextBlock fileCount = new();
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
    private readonly TextBlock reviewEmpty = Wrap("Choose files and preview your rules from the batch editor.");
    private readonly TextBlock summary = Wrap("");
    private readonly StackPanel applyActions = new();
    private readonly ListView rowList = new() { Height = 300 };
    private readonly TextBlock rowDetails = Wrap("");
    private readonly ComboBox filter = new() { Items = { "All rows", "Changes", "Blocked", "Skipped or unchanged" }, SelectedIndex = 0 };
    private readonly TextBox search = new() { PlaceholderText = "Filter original and output paths or errors" };
    private readonly TextBlock range = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly ComboBox runs = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock historyEmpty = Wrap("");
    private readonly StackPanel runDetails = new() { Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly ListView records = new() { Height = 232 };
    private readonly TextBlock recordDetail = Wrap("");
    private readonly TextBlock undoWarning = Wrap("");
    private readonly StackPanel report = new() { Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly TextBlock completed = Wrap("");
    private readonly ListView outcomes = new() { MaxHeight = 224 };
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
        return hint;
    }

    private static StackPanel BatchTools(params FrameworkElement[] actions)
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var item in actions) bar.Children.Add(item);
        return bar;
    }

    private static Grid BatchColumns(FrameworkElement left, FrameworkElement right)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }

    private static Grid BatchPair(FrameworkElement left, FrameworkElement right)
    {
        var grid = BatchColumns(left, right);
        grid.ColumnDefinitions[1].Width = GridLength.Auto;
        return grid;
    }

    private Button LocalButton(string text, Action action) =>
        ActionButton(text, () => { action(); return Task.CompletedTask; });

    private Grid BatchPage(params FrameworkElement[] content)
    {
        var body = new StackPanel { Spacing = 12 };
        foreach (var item in content) body.Children.Add(item);
        var scroll = new ScrollViewer { Content = body, HorizontalScrollMode = ScrollMode.Disabled };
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
        liveStatus.Text = liveDetail.Text = "";
        if (liveRows.Length > 0)
        {
            liveRows = [];
            int selected = fileList.SelectedIndex;
            fileList.ItemsSource = files.ToArray();
            fileList.SelectedIndex = Math.Min(selected, files.Count - 1);
        }
        if (live.IsChecked == true && files.Count > 0)
        {
            liveStatus.Text = "Checking the draft…";
            liveTimer.Start();
        }
        previewId = 0;
        rows = visibleRows = [];
        rowList.Items.Clear();
        review.Visibility = Visibility.Collapsed;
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
        fileList.ItemsSource = liveRows.Select(row =>
            $"{row.GetProperty("before").GetString()}  →  {row.GetProperty("after").GetString()}  ·  {row.GetProperty("action").GetString()}").ToArray();
        fileList.SelectedIndex = selected;
        if (selected >= 0) fileList.ScrollIntoView(fileList.SelectedItem);
        ShowLiveDetail();
    }

    private void ShowLiveDetail()
    {
        int index = fileList.SelectedIndex;
        if (index < 0 || index >= liveRows.Length) { liveDetail.Text = ""; return; }
        var row = liveRows[index];
        liveDetail.Text = $"{row.GetProperty("source").GetString()}\n→ {row.GetProperty("target").GetString()}";
        if (row.GetProperty("details").GetString() is { Length: > 0 } detail) liveDetail.Text += $"\n{detail}";
    }

    private void RefreshFiles(int selected)
    {
        live.IsEnabled = files.Count > 0;
        if (files.Count == 0) live.IsChecked = false;
        InvalidateBatch();
        fileList.ItemsSource = files.ToArray();
        fileList.SelectedIndex = Math.Min(files.Count - 1, selected);
        fileCount.Text = files.Count == 0 ? "Drop files or folders here. Only direct files in folders are added." : $"{files.Count:N0} files in processing order";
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
        var fileTools = BatchTools(ActionButton("Add files", AddFiles, true), ActionButton("Add folders", AddFolders), ActionButton("Clear list", async () =>
        {
            if (files.Count == 0 || !await ConfirmAsync("Clear the file list?", "The rules stay in place. No files will be deleted.", "Clear")) return;
            files.Clear();
            RefreshFiles(0);
        }));
        var filesCard = Card(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                BatchPair(Heading("Files"), fileTools), BatchPair(fileCount, live), liveStatus, fileList, liveDetail,
                BatchTools(LocalButton("Move up", () => EditFile(-1)), LocalButton("Move down", () => EditFile(1)),
                    LocalButton("Remove", () => EditFile(0)),
                    ActionButton("Copy path", () => CopyBatchText(SelectedFile ?? "")),
                    ActionButton("Preview changes", PreviewBatch))
            }
        });
        var recipe = new ComboBox
        {
            Items = { "Number a series", "Sort by type", "Web images", "Camera clock" },
            HorizontalAlignment = HorizontalAlignment.Stretch, SelectedIndex = 0
        };
        AutomationProperties.SetName(recipe, "Starting recipe");
        var kind = new ComboBox { ItemsSource = RuleNames, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(kind, "New rule type");
        var rulesCard = Card(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Heading("Rules"), Hint("Enabled rules run from top to bottom. Numbering follows the file list."),
                BatchPair(recipe, ActionButton("Use recipe", () => Recipe(recipe.SelectedIndex))),
                BatchPair(kind, LocalButton("Add rule", () => AddRule(kind.SelectedIndex)))
            }
        });
        return BatchPage(filesCard, rulesCard, ruleStack, ActionButton("Preview changes", PreviewBatch, true));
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
        summary.Text = BatchCounts(plan);
        if (plan.GetProperty("correction").GetString() is string correction)
        {
            var sample = rows.First(row => row.GetProperty("action").GetString() == "Copy" && row.GetProperty("capture").ValueKind == JsonValueKind.String);
            summary.Text += $"\nJPEG capture and related EXIF dates: {correction}. No pixel re-encoding or time-zone conversion."
                + $"\nFirst capture: {sample.GetProperty("capture").GetString()} → {sample.GetProperty("corrected").GetString()}";
        }
        if (blocked > 0) summary.Text += "\nResolve every blocked row in the editor before applying.";
        else if (moves + copies == 0) summary.Text += "\nNo files would change.";
        else previewId = plan.GetProperty("id").GetUInt64();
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

    private void ShowRows()
    {
        rowList.Items.Clear();
        var start = page * PageSize;
        foreach (var row in visibleRows.Skip(start).Take(PageSize))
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
            var cell = BatchColumns(new TextBlock { Text = before, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = after, TextTrimming = TextTrimming.CharacterEllipsis });
            var tag = Caption(action);
            tag.Width = 78;
            var item = new ListViewItem
            {
                Content = BatchPair(cell, tag), HorizontalContentAlignment = HorizontalAlignment.Stretch,
                ContextFlyout = PathMenu(source, target)
            };
            ((MenuFlyout)item.ContextFlyout).Items.Add(BatchMenu("Remove from list", () => EditReviewed(0, source)));
            ToolTipService.SetToolTip(item, $"{source}\n→ {target}\n{details}");
            AutomationProperties.SetName(item, $"{before} to {after}: {action}");
            rowList.Items.Add(item);
        }
        range.Text = visibleRows.Length == 0 ? "No matches" : $"{start + 1:N0}–{start + rowList.Items.Count:N0} of {visibleRows.Length:N0}";
        rowDetails.Text = "";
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
        var nav = BatchTools(LocalButton("Previous", () => { if (page > 0) { page--; ShowRows(); } }),
            LocalButton("Next", () => { if ((page + 1) * PageSize < visibleRows.Length) { page++; ShowRows(); } }));
        var status = Label("Action");
        status.Width = 78;
        review.Children.Add(Card(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                BatchPair(summary, applyActions), BatchPair(filter, nav), search, range,
                BatchPair(BatchColumns(Label("Before"), Label("After")), status), rowList, rowDetails,
                BatchTools(ActionButton("Move up", () => EditReviewed(-1)), ActionButton("Move down", () => EditReviewed(1)),
                    ActionButton("Remove from list", () => EditReviewed(0))),
                Hint("Review the full paths and any image or date changes above. Filtering never changes what is applied.")
            }
        }));
        return BatchPage(BatchTools(LocalButton("Edit batch", () => GoTo(0)), ActionButton("Refresh preview", PreviewBatch)), reviewEmpty, review);
    }

    private async Task ApplyBatch()
    {
        if (previewId == 0) return;
        if (!await ConfirmAsync("Apply all changes?", summary.Text +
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
            $"{item.GetProperty("state").GetString()}  ·  {item.GetProperty("source").GetString()}").ToArray();
        outcomeDetails.Text = "";
        if (visibleOutcomes.Length > 0) outcomes.SelectedIndex = 0;
    }

    private Task LoadHistory() => BatchTask("Reading this preview’s undo records…", async () =>
    {
        undoId = 0;
        runDetails.Visibility = Visibility.Collapsed;
        runs.ItemsSource = null;
        var data = await CallAsync(new { op = "history" });
        historyId = data.GetProperty("revision").GetUInt64();
        var labels = data.GetProperty("runs").EnumerateArray().Select(run =>
            $"{run.GetProperty("label").GetString()}  ·  {run.GetProperty("count").GetInt32():N0} records").ToArray();
        runs.ItemsSource = labels;
        historyEmpty.Text = labels.Length == 0 ? "No recorded changes. Completed batches appear here, including after restart."
            : "Select a batch and inspect its records before reversing it.";
        if (labels.Length > 0) runs.SelectedIndex = 0;
    });

    private Task ReviewUndo() => BatchTask("Preparing undo details…", async () =>
    {
        if (runs.SelectedIndex < 0) { Notify("Select a recorded batch."); return; }
        var result = await CallAsync(new { op = "reviewUndo", revision = historyId, index = runs.SelectedIndex });
        undoId = result.GetProperty("id").GetUInt64();
        runLabel = result.GetProperty("label").GetString() ?? "";
        undoRecords = result.GetProperty("records").EnumerateArray().ToArray();
        records.Items.Clear();
        int issues = 0;
        foreach (var record in undoRecords)
        {
            var source = record.GetProperty("source").GetString() ?? "";
            var target = record.GetProperty("target").GetString() ?? "";
            var issue = record.GetProperty("issue").GetString();
            var action = record.GetProperty("copy").GetBoolean() ? "Remove copy" : "Restore";
            if (issue != null) issues++;
            var item = new ListViewItem
            {
                Content = $"{(issue != null ? "Check · " : "")}{action}  ·  {target}",
                ContextFlyout = PathMenu(source, target)
            };
            ToolTipService.SetToolTip(item, $"{target}\nOriginal: {source}\n{issue}");
            records.Items.Add(item);
        }
        undoWarning.Text = issues == 0 ? "Locations checked. File identity and contents are verified when you confirm undo."
            : $"{issues:N0} paths need attention. Unavailable or conflicting changes cannot be undone; failed records remain available.";
        if (undoRecords.Length > 0) records.SelectedIndex = 0;
        runDetails.Visibility = Visibility.Visible;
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
                completed, incompleteOnly, outcomes, outcomeDetails, retryActions
            }
        }));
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
                Heading("Recorded actions"), undoWarning, records, recordDetail,
                Hint("Undo newer overlapping batches first. Edited outputs and occupied originals are never overwritten."),
                BatchTools(ActionButton("Undo batch", () => Reverse(false), true), ActionButton("Forget records", () => Reverse(true)))
            }
        }));
        return BatchPage(report, Card(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                BatchPair(Heading("Saved batches"), ActionButton("Refresh", LoadHistory)), historyEmpty,
                BatchPair(runs, ActionButton("Review records", ReviewUndo))
            }
        }), runDetails);
    }
}
