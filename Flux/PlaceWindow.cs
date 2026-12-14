using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Flux;

/// <summary>
/// The place picker for "x-format": "place" settings: search a town by name (Open-Meteo's free geocoding, no
/// account) and pick the exact one from the list, so "Berea" in Ohio isn't mixed up with Berea in Kentucky.
/// Saves "Name, Region, CC @lat,lon".
/// </summary>
sealed class PlaceWindow : DialogWindow
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    readonly TextBox _query;
    readonly ListBox _list;
    readonly TextBlock _status;
    readonly List<(string label, string value)> _results = new();

    /// <summary>The saved text of the place picked (null = cancelled).</summary>
    public string? Picked { get; private set; }

    public PlaceWindow(string current) : base("Find a place", 480)
    {
        var root = new DockPanel { Margin = new Thickness(24, 4, 24, 22), Height = 440 };
        var heading = new TextBlock { Text = "Find a place", FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 14) };
        DockPanel.SetDock(heading, Dock.Top);
        root.Children.Add(heading);
        var top = new DockPanel();
        var search = new Button { Content = "Search", Style = (Style)FindResource("AccentButton"), Margin = new Thickness(8, 0, 0, 0), Height = 38, Padding = new Thickness(16, 0, 16, 0) };
        DockPanel.SetDock(search, Dock.Right);
        top.Children.Add(search);
        string start = current.Contains('@') ? current[..current.IndexOf('@')].Trim() : current;
        // Theme text box (no extra vertical padding, which clipped the text), a little taller than a settings field.
        _query = new TextBox { Text = start, Height = 38, Padding = new Thickness(10, 0, 10, 0) };
        top.Children.Add(_query);
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);

        _status = new TextBlock { Foreground = Brush("TextMuted"), FontSize = 12, Margin = new Thickness(2, 10, 0, 8), TextWrapping = TextWrapping.Wrap,
            Text = "Type a town or city, then pick it from the list." };
        DockPanel.SetDock(_status, Dock.Top);
        root.Children.Add(_status);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var cancel = new Button { Content = "Cancel", Style = (Style)FindResource("SecondaryButton"), IsCancel = true };
        var use = new Button { Content = "Use this place", Style = (Style)FindResource("AccentButton"), Margin = new Thickness(8, 0, 0, 0), IsEnabled = false };
        buttons.Children.Add(cancel);
        buttons.Children.Add(use);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);

        _list = new ListBox();
        root.Children.Add(_list);
        Body = root;

        search.Click += async (_, _) => await SearchAsync();
        _query.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await SearchAsync(); } };
        _list.SelectionChanged += (_, _) => use.IsEnabled = _list.SelectedIndex >= 0;
        _list.MouseDoubleClick += (_, _) => Use();
        use.Click += (_, _) => Use();
        Loaded += (_, _) => { _query.Focus(); _query.SelectAll(); };
    }

    void Use()
    {
        if (_list.SelectedIndex < 0) return;
        Picked = _results[_list.SelectedIndex].value;
        DialogResult = true;
    }

    async Task SearchAsync()
    {
        string q = _query.Text.Trim();
        if (q.Length < 2) { _status.Text = "Type at least two letters."; return; }
        // "Berea, Ohio": search the name, list matches for the rest first.
        string name = q.Split(',')[0].Trim(), hint = q.Contains(',') ? q[(q.IndexOf(',') + 1)..].Trim() : "";
        _status.Text = "Searching…";
        _list.Items.Clear();
        _results.Clear();
        try
        {
            string url = "https://geocoding-api.open-meteo.com/v1/search?count=20&language=en&format=json&name=" + Uri.EscapeDataString(name);
            var res = JsonNode.Parse(await Http.GetStringAsync(url))?["results"] as JsonArray ?? new JsonArray();
            var inv = CultureInfo.InvariantCulture;
            var rows = res.OfType<JsonObject>().Select(r => new
            {
                Name = SettingVM.Str(r["name"]) ?? "",
                Region = SettingVM.Str(r["admin1"]) ?? "",
                County = SettingVM.Str(r["admin2"]) ?? "",
                Country = SettingVM.Str(r["country"]) ?? "",
                Code = SettingVM.Str(r["country_code"]) ?? "",
                Lat = SettingVM.Num(r["latitude"]) ?? 0,
                Lon = SettingVM.Num(r["longitude"]) ?? 0,
            }).OrderByDescending(r => hint.Length > 0 && (r.Region.StartsWith(hint, StringComparison.OrdinalIgnoreCase)
                                                           || r.Country.StartsWith(hint, StringComparison.OrdinalIgnoreCase)
                                                           || r.Code.Equals(hint, StringComparison.OrdinalIgnoreCase)));
            foreach (var r in rows)
            {
                string label = string.Join(", ", new[] { r.Name, r.County, r.Region, r.Country }.Where(p => p.Length > 0).Distinct());
                string value = string.Join(", ", new[] { r.Name, r.Region, r.Code }.Where(p => p.Length > 0))
                               + " @" + r.Lat.ToString("0.####", inv) + "," + r.Lon.ToString("0.####", inv);
                _results.Add((label, value));
                _list.Items.Add(new ListBoxItem { Content = label });
            }
            _status.Text = _results.Count == 0 ? "Nothing found. Check the spelling, or try a bigger town nearby." : "Pick the right one:";
            if (_results.Count > 0) _list.SelectedIndex = 0;
        }
        catch (Exception ex) { _status.Text = "Couldn't search (" + ex.Message + ")."; }
    }
}
