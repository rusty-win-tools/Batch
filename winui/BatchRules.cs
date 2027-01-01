using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private sealed record BatchRule(Border View, CheckBox Enabled, Func<object> Read, Button Earlier, Button Later, Button Remove);
    private readonly List<BatchRule> rules = [];
    private readonly StackPanel ruleStack = new() { Spacing = 8 };
    private static readonly string[] RuleNames =
        ["Add text", "Replace", "Number", "Letter case", "Organize", "Resize", "Convert", "Camera clock"];

    private TextBox RuleText(string label, string value = "")
    {
        var box = new TextBox { Header = label, Text = value, MaxLength = 255 };
        box.TextChanged += (_, _) => InvalidateBatch();
        return box;
    }

    private NumberBox RuleNumber(string label, int value, int min, int max)
    {
        var box = new NumberBox
        {
            Header = label, Minimum = min, Maximum = max, Value = value, SmallChange = 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline
        };
        box.ValueChanged += (_, _) => InvalidateBatch();
        return box;
    }

    private static int Whole(NumberBox box)
    {
        if (!double.IsFinite(box.Value) || box.Value != Math.Truncate(box.Value))
            throw new InvalidOperationException($"Enter a whole number for {box.Header}.");
        return checked((int)box.Value);
    }

    private ComboBox RuleChoice(string label, int selected, params string[] choices)
    {
        var box = new ComboBox { Header = label, ItemsSource = choices, SelectedIndex = selected, HorizontalAlignment = HorizontalAlignment.Stretch };
        box.SelectionChanged += (_, _) => InvalidateBatch();
        return box;
    }

    private CheckBox RuleCheck(string label)
    {
        var check = new CheckBox
        {
            Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap },
            MinWidth = 0, IsChecked = true
        };
        AutomationProperties.SetName(check, label);
        check.Checked += (_, _) => InvalidateBatch();
        check.Unchecked += (_, _) => InvalidateBatch();
        return check;
    }

    private Func<object> ClockEditor(StackPanel fields)
    {
        var mode = RuleChoice("Correction", 0, "Offset", "Time pair");
        var direction = RuleChoice("Direction", 0, "Later (+)", "Earlier (−)");
        var days = RuleNumber("Days", 0, 0, 3652058);
        var hours = RuleNumber("Hours", 0, 0, 23);
        var minutes = RuleNumber("Minutes", 0, 0, 59);
        var seconds = RuleNumber("Seconds", 0, 0, 59);
        var offset = new StackPanel
        {
            Spacing = 6, Children = { direction, RustyUi.Tiles(new[] { days, hours, minutes, seconds }, 142, 4) }
        };
        var camera = RuleText("Camera showed");
        var correct = RuleText("Correct local time");
        Button FromPhoto(TextBox box)
        {
            var read = ActionButton("Use selected", async () =>
            {
                if (SelectedFile is not string path) { Notify("Select a JPEG with a capture date in Files or Review."); return; }
                await BatchTask("Reading the selected photo’s capture time…", async () =>
                {
                    var metadata = await CallAsync(new { op = "capture", path });
                    box.Text = metadata.GetProperty("capture").GetString() ?? "";
                });
            });
            read.VerticalAlignment = VerticalAlignment.Bottom;
            AutomationProperties.SetName(read, $"Use selected photo for {box.Header}");
            return read;
        }
        var pair = new StackPanel
        {
            Spacing = 6, Visibility = Visibility.Collapsed,
            Children =
            {
                BatchPair(camera, FromPhoto(camera)), BatchPair(correct, FromPhoto(correct)),
                Hint("YYYY-MM-DD HH:MM:SS. The shift is correct time minus camera time. Remove any reference-only photo before applying.")
            }
        };
        mode.SelectionChanged += (_, _) =>
        {
            pair.Visibility = ShowIf(mode.SelectedIndex == 1);
            offset.Visibility = ShowIf(mode.SelectedIndex == 0);
        };
        fields.Children.Add(mode);
        fields.Children.Add(offset);
        fields.Children.Add(pair);
        fields.Children.Add(Hint("JPEG copies only. Unsupported files are skipped entirely. Do not combine with Resize or Convert."));
        return () => mode.SelectedIndex == 1
            ? new { kind = "pair", recorded = camera.Text, actual = correct.Text }
            : new { kind = "offset", earlier = direction.SelectedIndex == 1, days = Whole(days),
                hours = Whole(hours), minutes = Whole(minutes), seconds = Whole(seconds) };
    }

    private Func<object> RuleEditor(StackPanel fields, int type, int option, string preset)
    {
        switch (type)
        {
            case 0:
                var prefix = RuleText("Prefix");
                var suffix = RuleText("Suffix before extension");
                fields.Children.Add(RustyUi.Pair(prefix, suffix, 330));
                return () => new { kind = "affix", prefix = prefix.Text, suffix = suffix.Text };
            case 1:
                var find = RuleText("Find (case-sensitive)");
                var replace = RuleText("Replace with");
                fields.Children.Add(RustyUi.Pair(find, replace, 330));
                return () => new { kind = "replace", find = find.Text, with = replace.Text };
            case 2:
                var start = RuleNumber("Start", 1, 0, 999999);
                var digits = RuleNumber("Minimum digits", 3, 1, 9);
                var append = RuleCheck("Append to current name with a hyphen");
                fields.Children.Add(RustyUi.Pair(start, digits, 310));
                fields.Children.Add(append);
                return () => new { kind = "number", start = Whole(start), digits = Whole(digits), append = append.IsChecked == true };
            case 3:
                var casing = RuleChoice("Letter case", 0, "lowercase", "UPPERCASE");
                fields.Children.Add(casing);
                return () => new { kind = "case", upper = casing.SelectedIndex == 1 };
            case 4:
                var group = RuleChoice("Subfolder", option, "Extension", "File type", "Modified month (UTC)", "Custom folder");
                string[] by = ["extension", "type", "month", "folder"];
                var folder = RuleText("Folder name", preset);
                folder.Visibility = ShowIf(option == 3);
                group.SelectionChanged += (_, _) => folder.Visibility = ShowIf(group.SelectedIndex == 3);
                fields.Children.Add(group);
                fields.Children.Add(folder);
                return () => new { kind = "organize", by = by[group.SelectedIndex], folder = folder.Text };
            case 5:
                var width = RuleNumber("Width (px)", 1600, 1, 16384);
                var height = RuleNumber("Height (px)", 1600, 1, 16384);
                var fit = RuleCheck("Fit inside, never enlarge (off stretches to exact size)");
                fields.Children.Add(RustyUi.Pair(width, height, 310));
                fields.Children.Add(fit);
                return () => new { kind = "resize", width = Whole(width), height = Whole(height), fit = fit.IsChecked == true };
            case 6:
                var format = RuleChoice("Image format", option, "PNG", "JPEG", "WebP", "BMP");
                fields.Children.Add(format);
                fields.Children.Add(Hint("Writes a new static image. Conversion can lose metadata, animation or transparency."));
                return () => new { kind = "convert", format = format.SelectedItem.ToString() };
            case 7:
                return ClockEditor(fields);
            default:
                throw new InvalidOperationException("Choose a rule.");
        }
    }

    private void NumberRules()
    {
        for (int i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            var name = $"{i + 1}. {rule.Enabled.Tag}";
            ((TextBlock)rule.Enabled.Content).Text = name;
            AutomationProperties.SetName(rule.Enabled, name);
            rule.Earlier.IsEnabled = i > 0;
            rule.Later.IsEnabled = i + 1 < rules.Count;
            AutomationProperties.SetName(rule.Earlier, $"Move rule {name} earlier");
            AutomationProperties.SetName(rule.Later, $"Move rule {name} later");
            AutomationProperties.SetName(rule.Remove, $"Remove rule {name}");
        }
    }

    private void AddRule(int type, int option = 0, string preset = "")
    {
        if (rules.Count == 32) { Notify("Up to 32 rules can run in a batch."); return; }
        var enabled = RuleCheck(RuleNames[type]);
        enabled.Tag = RuleNames[type];
        var fields = new StackPanel { Spacing = 6 };
        var read = RuleEditor(fields, type, option, preset);
        enabled.Checked += (_, _) => fields.Visibility = Visibility.Visible;
        enabled.Unchecked += (_, _) => fields.Visibility = Visibility.Collapsed;
        var up = IconButton("\uE70E", "Move rule earlier");
        var down = IconButton("\uE70D", "Move rule later");
        var remove = IconButton("\uE711", "Remove rule");
        var view = Card(new StackPanel
        {
            Spacing = 8, Children = { BatchPair(enabled, RustyUi.Toolbar(up, down, remove)), fields }
        });
        var rule = new BatchRule(view, enabled, read, up, down, remove);
        void Edit(int offset)
        {
            var i = rules.IndexOf(rule);
            if (i < 0 || i + offset < 0 || i + offset >= rules.Count) return;
            rules.RemoveAt(i);
            ruleStack.Children.RemoveAt(i);
            if (offset != 0)
            {
                rules.Insert(i + offset, rule);
                ruleStack.Children.Insert(i + offset, view);
            }
            NumberRules();
            InvalidateBatch();
            if (offset != 0) view.StartBringIntoView();
        }
        up.Click += (_, _) => Edit(-1);
        down.Click += (_, _) => Edit(1);
        remove.Click += (_, _) => Edit(0);
        rules.Add(rule);
        ruleStack.Children.Add(view);
        NumberRules();
        InvalidateBatch();
        view.StartBringIntoView();
    }

    private async Task Recipe(int index)
    {
        if (rules.Count > 0 && !await ConfirmAsync("Replace rules?", "Your current rule list will be replaced. The file list will stay the same.", "Replace")) return;
        rules.Clear();
        ruleStack.Children.Clear();
        switch (index)
        {
            case 0: AddRule(2); break;
            case 1: AddRule(4, 1); break;
            case 2: AddRule(5); AddRule(6, 2); AddRule(4, 3, "Export"); break;
            case 3: AddRule(7); AddRule(4, 3, "Corrected"); break;
        }
    }
}
