using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;
using Arietta.Core;
using Arietta.Frameworks;
using Arietta.Helpers;
using Arietta.Localization;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace Arietta.Features.GamePacks;

public sealed partial class PackSettingsPage : PageBase
{

    private sealed class RowModel
    {
        public string Key = "";
        public string Label = "";
        public string Control = "number";
        public long Value;
        public bool Found;
        public long On = 1;
        public long Off;
        public List<(long Value, string Label, Dictionary<string, long>? Writes)> Options = new();
        public double Min;
        public double Max = 100;
        public double Step = 0.1;
        public double Scale = 1;
        public Dictionary<string, long>? Writes;

        public List<(string Key, long Value)> VisibleWhen = new();
        public List<(string Key, long Value)> EnabledWhen = new();

        public string Hint = "";

        public string Join = "";

        public string ExclusiveGroup = "";

        public bool UiOnly;

        public List<string> MirrorTo = new();
    }

    private sealed class GroupModel
    {
        public string Label = "";
        public int Column;

        public string Style = "list";
        public string Description = "";
        public List<RowModel> Rows = new();
    }

    private GamePack? _pack;
    private string? _registrySubKey;
    private bool _loading;
    private readonly List<(RowModel Row, FrameworkElement Control)> _rows = new();

    private bool _suppressExclusive;
    private readonly Dictionary<string, long> _pending = new();


    public bool IsApplyButtonEnable { get; private set => SetProperty(ref field, value); }

    public string ErrorMessage { get; set => SetProperty(ref field, value); } = Lang.Instance.GameSettingPage_SettingNotEffect;


    public PackSettingsPage()
    {
        InitializeComponent();
    }


    protected override void OnLoaded()
    {

        try
        {

            if (TryAttachPluginContent())
            {
                return;
            }
            _ = LoadAsync();
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("GamePack").LogError(ex, "Pack settings page failed");
            ShowError(ex.Message);
        }
    }

    private bool TryAttachPluginContent()
    {

        void Fail(string reason)
        {
            AppConfig.GetLogger("GamePack").LogWarning("Pack settings: plugin content not attached: {Reason}", reason);
        }
        try
        {
            GamePack? pack = ViewHost.MainView.CurrentGameEntry?.Pack;
            if (pack is null)
            {
                Fail("no current pack");
                return false;
            }
            if (PluginContentHost is null || NativeContent is null)
            {
                Fail("shell content hosts missing in XAML");
                return false;
            }
            var plugin = Arietta.Features.PluginHost.PluginLoader.ForPack(pack.PluginId);
            Type? pageType = plugin?.ResolveContentType("game-settings");
            if (plugin is null)
            {
                Fail($"no plugin loaded for pack {pack.PluginId}");
                return false;
            }
            if (pageType is null)
            {
                Fail("plugin does not declare game-settings content page");
                return false;
            }
            object page = Activator.CreateInstance(pageType)
                ?? throw new InvalidOperationException($"Cannot create pack content page {pageType.FullName}");
            PluginContentHost.Content = page;
            NativeContent.Visibility = Visibility.Collapsed;
            PluginContentHost.Visibility = Visibility.Visible;
            if (page is Arietta.PluginApi.IPluginPageInitialize init)
            {
                _ = init.InitializeAsync();
            }
            AppConfig.GetLogger("GamePack").LogInformation(
                "Pack settings: attached plugin content page {Type}", pageType.FullName);
            return true;
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("GamePack").LogError(ex, "Attach pack settings content failed");
            return false;
        }
    }


    private async Task LoadAsync()
    {
        try
        {
            Panel_Left.Children.Clear();
            Panel_Right.Children.Clear();
            _rows.Clear();
            _pending.Clear();
            GamePack? pack = ViewHost.MainView.CurrentGameEntry?.Pack;

            bool pluginOwnsModel = pack is not null
                && Arietta.Features.PluginHost.PluginLoader.ForPack(pack.PluginId)?.Handles("settings-model") == true;
            if (pack is null || (pack.Settings is null && pack.SettingsProvider is null && !pluginOwnsModel))
            {
                ShowError(Lang.Instance.GamePackPage_SettingsEmpty);
                return;
            }

            _pack = pack;
            string? storePath = pack.Settings?.Store.Path;
            List<GroupModel> groups;
            if (pluginOwnsModel || pack.SettingsProvider is not null)
            {

                JsonElement result = await GamePackService.RunProviderAsync(
                    pack, pack.SettingsProvider, "settings-model", null, timeoutSeconds: 30);
                groups = ParseProviderModel(result);

                if (string.IsNullOrWhiteSpace(storePath)
                    && result.TryGetProperty("store", out JsonElement store)
                    && store.ValueKind == JsonValueKind.String)
                {
                    storePath = store.GetString();
                }
            }
            else
            {
                groups = ParseJsonTable(pack.Settings!);
            }
            _registrySubKey = string.IsNullOrWhiteSpace(storePath) ? null : NormalizeSubKey(storePath);

            _loading = true;
            try
            {
                foreach (GroupModel group in groups)
                {
                    StackPanel panel = group.Column == 1 ? Panel_Right : Panel_Left;
                    panel.Children.Add(new TextBlock
                    {
                        Text = group.Label,
                        FontSize = 20,
                        FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                        Margin = new Thickness(0, 0, 0, 6),
                    });
                    panel.Children.Add(BuildGroupRows(group));
                }
                NormalizeExclusiveGroups();
                RefreshConditions();
            }
            finally
            {
                _loading = false;
            }
            IsApplyButtonEnable = false;
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("GamePack").LogError(ex, "Pack settings page failed");
            ShowError(ex.Message);
        }
    }


    private void ShowError(string message)
    {
        Panel_Left.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
    }

    private static List<GroupModel> ParseProviderModel(JsonElement result)
    {
        var groups = new List<GroupModel>();
        if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("groups", out JsonElement array))
        {
            return groups;
        }
        foreach (JsonElement group in array.EnumerateArray())
        {
            var model = new GroupModel
            {
                Label = group.TryGetProperty("label", out JsonElement label) ? label.GetString() ?? "" : "",
                Column = group.TryGetProperty("column", out JsonElement column) && column.ValueKind == JsonValueKind.Number ? column.GetInt32() : 0,
                Style = group.TryGetProperty("style", out JsonElement style) ? style.GetString() ?? "list" : "list",
                Description = group.TryGetProperty("description", out JsonElement desc) ? desc.GetString() ?? "" : "",
            };
            if (group.TryGetProperty("rows", out JsonElement rows))
            {
                foreach (JsonElement row in rows.EnumerateArray())
                {
                    model.Rows.Add(ParseProviderRow(row));
                }
            }
            groups.Add(model);
        }
        return groups;
    }


    private static RowModel ParseProviderRow(JsonElement row)
    {
        var model = new RowModel
        {
            Key = row.TryGetProperty("key", out JsonElement key) ? key.GetString() ?? "" : "",
            Label = row.TryGetProperty("label", out JsonElement label) ? label.GetString() ?? "" : "",
            Control = row.TryGetProperty("control", out JsonElement control) ? control.GetString() ?? "number" : "number",
            Value = row.TryGetProperty("value", out JsonElement value) && value.ValueKind == JsonValueKind.Number ? value.GetInt64() : 0,
            Found = row.TryGetProperty("exists", out JsonElement exists) && exists.ValueKind == JsonValueKind.True,
            Hint = row.TryGetProperty("hint", out JsonElement hint) ? hint.GetString() ?? "" : "",
            Join = row.TryGetProperty("join", out JsonElement join) ? join.GetString() ?? "" : "",
            ExclusiveGroup = row.TryGetProperty("exclusiveGroup", out JsonElement group) ? group.GetString() ?? "" : "",
        };
        if (row.TryGetProperty("on", out JsonElement on)) model.On = on.GetInt64();
        if (row.TryGetProperty("off", out JsonElement off)) model.Off = off.GetInt64();
        if (row.TryGetProperty("min", out JsonElement min) && min.ValueKind == JsonValueKind.Number) model.Min = min.GetDouble();
        if (row.TryGetProperty("max", out JsonElement max) && max.ValueKind == JsonValueKind.Number) model.Max = max.GetDouble();
        if (row.TryGetProperty("step", out JsonElement step) && step.ValueKind == JsonValueKind.Number) model.Step = step.GetDouble();
        if (row.TryGetProperty("scale", out JsonElement scale) && scale.ValueKind == JsonValueKind.Number) model.Scale = scale.GetDouble();
        if (row.TryGetProperty("writes", out JsonElement writes)) model.Writes = ParseWrites(writes);
        if (row.TryGetProperty("uiOnly", out JsonElement uiOnly) && uiOnly.ValueKind == JsonValueKind.True) model.UiOnly = true;
        if (row.TryGetProperty("mirrorTo", out JsonElement mirror) && mirror.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in mirror.EnumerateArray())
            {
                if (item.GetString() is { Length: > 0 } mirrorKey)
                {
                    model.MirrorTo.Add(mirrorKey);
                }
            }
        }
        if (row.TryGetProperty("visibleWhen", out JsonElement visible)) model.VisibleWhen = ParseConditions(visible);
        if (row.TryGetProperty("enabledWhen", out JsonElement enabled)) model.EnabledWhen = ParseConditions(enabled);
        if (row.TryGetProperty("options", out JsonElement options) && options.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement option in options.EnumerateArray())
            {
                model.Options.Add((
                    option.GetProperty("value").GetInt64(),
                    option.TryGetProperty("label", out JsonElement ol) ? ol.GetString() ?? "" : "",
                    option.TryGetProperty("writes", out JsonElement ow) ? ParseWrites(ow) : null));
            }
        }
        return model;
    }


    private static Dictionary<string, long>? ParseWrites(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        var writes = new Dictionary<string, long>();
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.Number)
            {
                writes[property.Name] = property.Value.GetInt64();
            }
        }
        return writes;
    }

    private static List<(string Key, long Value)> ParseConditions(JsonElement element)
    {
        var result = new List<(string Key, long Value)>();
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
            {
                result.AddRange(ParseConditions(item));
            }
            return result;
        }
        if (element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty("key", out JsonElement key)
            && element.TryGetProperty("value", out JsonElement value))
        {
            result.Add((key.GetString() ?? "", value.ValueKind == JsonValueKind.Number ? value.GetInt64() : 0));
        }
        return result;
    }

    private static bool? _hasNvidia;

    private static bool HasNvidiaAdapter()
    {
        if (_hasNvidia.HasValue)
        {
            return _hasNvidia.Value;
        }
        bool found = true;
        try
        {
            const string classKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
            using RegistryKey? baseKey = Registry.LocalMachine.OpenSubKey(classKey);
            found = false;
            if (baseKey is not null)
            {
                foreach (string sub in baseKey.GetSubKeyNames())
                {
                    if (!int.TryParse(sub, out _))
                    {
                        continue;
                    }
                    using RegistryKey? subKey = baseKey.OpenSubKey(sub);
                    if (subKey?.GetValue("DriverDesc") is string desc
                        && desc.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
                    {
                        found = true;
                        break;
                    }
                }
            }
        }
        catch { }
        _hasNvidia = found;
        return found;
    }

    private static List<GroupModel> ParseJsonTable(GamePackSettings settings)
    {
        var groups = new List<GroupModel>();
        foreach (GamePackSettingGroup group in settings.Groups)
        {
            var model = new GroupModel { Label = group.Label, Column = group.Column };
            foreach (GamePackSettingItem item in group.Items)
            {
                if (item.NvidiaOnly && !HasNvidiaAdapter())
                {
                    continue;
                }
                var row = new RowModel
                {
                    Key = item.Key,
                    Label = item.Label,
                    Control = item.Type,
                    Min = item.Min,
                    Max = item.Max <= item.Min ? 100 : item.Max,
                    Step = item.Step,
                    Scale = item.Scale,
                    Writes = item.Sets,
                    VisibleWhen = item.VisibleIf is { } v ? new List<(string Key, long Value)> { (v.Key, v.Value) } : new(),
                    EnabledWhen = item.EnabledIf is { } e ? new List<(string Key, long Value)> { (e.Key, e.Value) } : new(),
                };
                (long Value, bool Found) current = ReadStaticValue(settings.Store.Path, item.Key);
                row.Found = current.Found;
                row.Value = current.Value;
                if (item.Type == "toggle")
                {

                    row.On = item.Options?.FirstOrDefault(o => o.Value != 0)?.Value ?? 1;
                    row.Off = 0;
                    row.Control = "toggle";
                }
                else if (item.Type == "slider")
                {
                    row.Control = "slider";
                }
                else if (item.Type == "enum")
                {
                    row.Control = "choice";
                    foreach (GamePackSettingOption option in item.Options ?? new List<GamePackSettingOption>())
                    {
                        if (option.NvidiaOnly && !HasNvidiaAdapter())
                        {
                            continue;
                        }
                        row.Options.Add((option.Value, option.Label, option.Sets));
                    }
                }
                model.Rows.Add(row);
            }
            groups.Add(model);
        }
        return groups;
    }


    private static (long Value, bool Found) ReadStaticValue(string storePath, string key)
    {
        try
        {
            using RegistryKey? root = Registry.CurrentUser.OpenSubKey(NormalizeSubKeyStatic(storePath));
            object? raw = root?.GetValue(key);
            return raw switch
            {
                int i => (i, true),
                long l => (l, true),
                string s when long.TryParse(s, out long parsed) => (parsed, true),
                _ => (0, false),
            };
        }
        catch
        {
            return (0, false);
        }
    }


    private static string NormalizeSubKeyStatic(string path)
    {
        string p = path.Trim();
        foreach (string prefix in new[] { "HKEY_CURRENT_USER\\", "HKCU\\" })
        {
            if (p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return p[prefix.Length..];
            }
        }
        return p;
    }

    private FrameworkElement BuildGroupRows(GroupModel group)
    {
        string style = group.Style;
        int columns = style == "compact" ? 2 : style == "cards" ? 3 : 0;
        if (columns == 0)
        {

            var list = new StackPanel { Spacing = style == "stack" ? 12 : style == "flow" ? 10 : 8 };
            if (!string.IsNullOrWhiteSpace(group.Description))
            {
                list.Children.Add(new TextBlock
                {
                    Text = group.Description,
                    Foreground = SecondaryBrush(),
                    TextWrapping = TextWrapping.Wrap,
                });
            }
            for (int i = 0; i < group.Rows.Count; i++)
            {
                RowModel row = group.Rows[i];

                if (!string.IsNullOrEmpty(row.Join) && i + 1 < group.Rows.Count)
                {
                    RowModel next = group.Rows[++i];
                    var pair = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
                    pair.Children.Add(BuildControl(row, style));
                    pair.Children.Add(new TextBlock
                    {
                        Text = row.Join,
                        FontSize = 20,
                        Foreground = SecondaryBrush(),
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                    pair.Children.Add(BuildControl(next, style));
                    list.Children.Add(DecorateRow(pair, row));
                }
                else
                {
                    list.Children.Add(BuildRow(row, style));
                }
            }
            return list;
        }

        var grid = new Grid
        {
            ColumnSpacing = style == "compact" ? 26 : 14,
            RowSpacing = style == "compact" ? 4 : 12,
        };
        for (int c = 0; c < columns; c++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        var placements = new List<(FrameworkElement Item, int Row, int Column, int Span)>();
        int gridRow = 0, gridCol = 0;
        foreach (RowModel rowModel in group.Rows)
        {
            if (style == "compact" && rowModel.Control == "slider")
            {
                if (gridCol != 0)
                {
                    gridRow++;
                    gridCol = 0;
                }
                placements.Add((BuildRow(rowModel, style, wide: true), gridRow, 0, columns));
                gridRow++;
                continue;
            }
            placements.Add((BuildRow(rowModel, style), gridRow, gridCol, 1));
            if (++gridCol >= columns)
            {
                gridCol = 0;
                gridRow++;
            }
        }
        int rowCount = gridRow + (gridCol > 0 ? 1 : 0);
        for (int r = 0; r < rowCount; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        foreach ((FrameworkElement item, int itemRow, int itemColumn, int span) in placements)
        {
            Grid.SetRow(item, itemRow);
            Grid.SetColumn(item, itemColumn);
            if (span > 1)
            {
                Grid.SetColumnSpan(item, span);
            }
            grid.Children.Add(item);
        }
        return grid;
    }


    private FrameworkElement BuildControl(RowModel row, string style)
    {
        FrameworkElement control = row.Control switch
        {
            "toggle" => BuildToggle(row, style),
            "check" => BuildCheck(row),
            "choice" => BuildChoice(row, style),
            "slider" => BuildSlider(row, style),
            _ => BuildNumber(row, style),
        };
        _rows.Add((row, control));
        return control;
    }


    private FrameworkElement BuildRow(RowModel row, string style = "list", bool wide = false)
    {
        bool compact = style == "compact";
        FrameworkElement control = BuildControl(row, style);
        bool vertical = style == "cards" || wide;
        var panel = new StackPanel
        {
            Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal,
            Spacing = vertical ? 6 : compact ? 8 : 12,

            Padding = style == "stack" ? new Thickness(0) : new Thickness(0, compact ? 2 : 4, 0, compact ? 2 : 4),
        };

        bool selfLabeled = row.Control == "check" || (style == "flow" && row.Control == "toggle");
        if (!selfLabeled && !string.IsNullOrEmpty(row.Label))
        {
            var label = new TextBlock
            {
                Text = row.Label,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                FontSize = compact ? 13 : 14,
            };

            if (!wide && (compact || style == "flow" || style == "list" || style == "stack"))
            {
                label.Width = 96;
            }
            panel.Children.Add(label);
        }

        if (compact && !wide)
        {
            control.VerticalAlignment = VerticalAlignment.Center;
        }
        if (wide)
        {
            control.HorizontalAlignment = HorizontalAlignment.Stretch;
        }
        panel.Children.Add(control);
        return DecorateRow(panel, row);
    }


    private FrameworkElement DecorateRow(FrameworkElement content, RowModel row)
    {

        if (!row.Found) content.Opacity = 0.55;
        if (!string.IsNullOrWhiteSpace(row.Hint)) ToolTipService.SetToolTip(content, row.Hint);
        return content;
    }


    private static Microsoft.UI.Xaml.Media.Brush SecondaryBrush()
    {
        if (Application.Current.Resources.TryGetValue("TextFillColorSecondaryBrush", out object? value)
            && value is Microsoft.UI.Xaml.Media.Brush brush)
        {
            return brush;
        }
        return new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Gray);
    }


    private CheckBox BuildCheck(RowModel row)
    {
        var check = new CheckBox
        {
            Content = row.Label,

            IsChecked = (row.UiOnly || row.Found) && row.Value == row.On,
            MinWidth = 0,
        };
        void Changed()
        {
            if (_loading || _suppressExclusive)
            {
                return;
            }
            bool on = check.IsChecked == true;

            if (on && !string.IsNullOrEmpty(row.ExclusiveGroup))
            {
                _suppressExclusive = true;
                try
                {
                    foreach (var (other, otherControl) in _rows)
                    {
                        if (ReferenceEquals(other, row) || other.ExclusiveGroup != row.ExclusiveGroup)
                        {
                            continue;
                        }
                        if (otherControl is CheckBox otherCheck)
                        {
                            otherCheck.IsChecked = false;
                        }
                        _pending[other.Key] = other.Off;
                    }
                }
                finally
                {
                    _suppressExclusive = false;
                }
            }
            Stage(row, check, on ? row.On : row.Off);
        }
        check.Checked += (_, _) => Changed();
        check.Unchecked += (_, _) => Changed();
        return check;
    }


    private ToggleSwitch BuildToggle(RowModel row, string style = "list")
    {
        var toggle = new ToggleSwitch
        {
            IsOn = row.Found && row.Value == row.On,
            OnContent = style == "flow" ? row.Label : "",
            OffContent = style == "flow" ? row.Label : "",
            MinWidth = 0,
        };
        toggle.Toggled += (_, _) =>
        {
            if (_loading)
            {
                return;
            }
            Stage(row, toggle, toggle.IsOn ? row.On : row.Off);
        };
        return toggle;
    }


    private ComboBox BuildChoice(RowModel row, string style = "list")
    {
        bool compact = style == "compact";
        var combo = new ComboBox
        {
            MinWidth = compact ? 86 : 160,
            ItemsSource = row.Options.Select(o => o.Label).ToList(),
        };
        int index = row.Options.FindIndex(o => o.Value == row.Value);

        combo.SelectedIndex = index >= 0 ? index : -1;
        combo.SelectionChanged += (_, _) =>
        {
            if (_loading || combo.SelectedIndex < 0 || combo.SelectedIndex >= row.Options.Count)
            {
                return;
            }
            (long value, _, Dictionary<string, long>? optionWrites) = row.Options[combo.SelectedIndex];
            Stage(row, combo, value);
            if (optionWrites is not null)
            {
                foreach (var (name, write) in optionWrites)
                {
                    _pending[name] = write;
                }
                RefreshConditions();
            }
        };
        return combo;
    }


    private Slider BuildSlider(RowModel row, string style = "list")
    {
        bool compact = style == "compact";
        double scale = row.Scale <= 0 ? 1 : row.Scale;
        double step = row.Step <= 0 ? 0.1 : row.Step;
        double max = row.Max <= row.Min ? 1 : row.Max;
        var slider = new Slider
        {
            MinWidth = compact ? 120 : 180,
            Minimum = row.Min,
            Maximum = max,
            StepFrequency = step,

            TickFrequency = step,
            TickPlacement = Microsoft.UI.Xaml.Controls.Primitives.TickPlacement.Outside,

            Style = Application.Current.Resources.TryGetValue("FatSliderStyle", out object? styleRes)
                ? styleRes as Style
                : null,
            Value = Math.Clamp(row.Value / scale, row.Min, max),
        };
        slider.ValueChanged += (_, args) =>
        {
            if (_loading || double.IsNaN(args.NewValue))
            {
                return;
            }
            Stage(row, slider, (long)Math.Round(args.NewValue * scale));
        };
        return slider;
    }


    private NumberBox BuildNumber(RowModel row, string style = "list")
    {
        bool compact = style == "compact";
        var box = new NumberBox
        {
            Value = row.Value,
            Minimum = row.Min,
            Maximum = row.Max <= row.Min ? 1_000_000 : row.Max,
            SpinButtonPlacementMode = compact ? NumberBoxSpinButtonPlacementMode.Hidden : NumberBoxSpinButtonPlacementMode.Compact,
            MinWidth = compact ? 86 : style == "stack" ? 120 : 180,
        };
        box.ValueChanged += (_, args) =>
        {
            if (_loading || double.IsNaN(args.NewValue))
            {
                return;
            }
            Stage(row, box, (long)args.NewValue);
        };
        return box;
    }


    private void Stage(RowModel row, FrameworkElement control, long value)
    {
        _pending[row.Key] = value;
        if (row.Writes is not null)
        {
            foreach (var (name, write) in row.Writes)
            {
                _pending[name] = write;
            }
        }

        if (row.MirrorTo.Count > 0)
        {
            foreach (string name in row.MirrorTo)
            {
                _pending[name] = value;
            }
        }

        if (!row.UiOnly)
        {
            IsApplyButtonEnable = true;
        }
        RefreshConditions();
    }

    private long Current(string key)
    {
        if (_pending.TryGetValue(key, out long staged))
        {
            return staged;
        }
        return _rows.FirstOrDefault(r => r.Row.Key == key).Row.Value;
    }

    private void NormalizeExclusiveGroups()
    {
        foreach (IGrouping<string, (RowModel Row, FrameworkElement Control)> group in
                 _rows.Where(r => !string.IsNullOrEmpty(r.Row.ExclusiveGroup)).GroupBy(r => r.Row.ExclusiveGroup))
        {
            bool seen = false;
            foreach (var (_, control) in group)
            {
                if (control is not CheckBox check || check.IsChecked != true)
                {
                    continue;
                }
                if (!seen)
                {
                    seen = true;
                    continue;
                }
                _suppressExclusive = true;
                try { check.IsChecked = false; } finally { _suppressExclusive = false; }
            }
        }
    }


    private void RefreshConditions()
    {
        foreach (var (row, control) in _rows)
        {
            FrameworkElement? panel = control.Parent as FrameworkElement;
            if (row.VisibleWhen.Count > 0 && panel is not null)
            {
                panel.Visibility = row.VisibleWhen.All(c => Current(c.Key) == c.Value)
                    ? Visibility.Visible : Visibility.Collapsed;
            }
            if (row.EnabledWhen.Count > 0 && control is Control target)
            {

                target.IsEnabled = row.EnabledWhen.All(c => Current(c.Key) == c.Value);
            }
        }
    }

    private static string NormalizeSubKey(string path)
    {
        return NormalizeSubKeyStatic(path);
    }


    [RelayCommand]
    private void ApplySetting()
    {
        try
        {

            var processes = (_pack?.ExeNames ?? Array.Empty<string>())
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => Path.GetFileNameWithoutExtension(n))
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .SelectMany(Process.GetProcessesByName)
                .ToList();
            if (processes.Count > 0)
            {
                foreach (Process process in processes)
                {
                    process.Dispose();
                }
                ErrorMessage = Lang.Instance.GamePackPage_GameRunning;
                return;
            }
            if (_pending.Count == 0)
            {
                return;
            }
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(_registrySubKey ?? "", writable: true);
            if (key is null)
            {
                throw new InvalidOperationException(Lang.Instance.GamePackPage_SettingsEmpty);
            }

            var uiOnlyKeys = _rows.Where(r => r.Row.UiOnly).Select(r => r.Row.Key).ToHashSet();
            foreach (var (name, value) in _pending)
            {
                if (uiOnlyKeys.Contains(name))
                {
                    continue;
                }
                key.SetValue(name, value is >= int.MinValue and <= int.MaxValue ? (int)value : value,
                    value is >= int.MinValue and <= int.MaxValue ? RegistryValueKind.DWord : RegistryValueKind.QWord);
            }
            key.Flush();

            foreach (var (name, value) in _pending)
            {
                foreach (var (row, _) in _rows.Where(r => r.Row.Key == name))
                {
                    row.Value = value;
                    row.Found = true;
                }
            }
            _pending.Clear();
            ErrorMessage = Lang.Instance.GameSettingPage_SettingNotEffect;
            IsApplyButtonEnable = false;
            InAppToast.MainWindow?.Success(Lang.Instance.Common_Apply, Lang.Instance.GameSettingPage_Applied);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            InAppToast.MainWindow?.Error(ex, Lang.Instance.GameSettingPage_ApplyFailed);
        }
    }

}
