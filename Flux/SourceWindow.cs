using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Flux;

/// <summary>Where "Check for updates" looks: the public repository, or another one (with a token if it's private).</summary>
sealed class SourceWindow : DialogWindow
{
    readonly Hub _hub;
    readonly TextBox _repo;
    readonly PasswordBox _token;
    readonly TextBlock _status;

    public SourceWindow(Hub hub) : base("Update source", 480)
    {
        _hub = hub;
        var stack = new StackPanel { Margin = new Thickness(24, 4, 24, 22) };
        stack.Children.Add(Label("Update source", 18, FontWeights.SemiBold));
        stack.Children.Add(Muted($"Default: {Updater.DefaultRepo}"));

        stack.Children.Add(Label("Repository (owner/name)", 13, FontWeights.Normal, top: 18));
        _repo = new TextBox { Text = hub.Settings.UpdateSource ?? "", Margin = new Thickness(0, 6, 0, 0), Height = 38, Padding = new Thickness(10, 0, 10, 0) };
        stack.Children.Add(_repo);

        stack.Children.Add(Label("Access token (for a private repository)", 13, FontWeights.Normal, top: 14));
        _token = new PasswordBox { Margin = new Thickness(0, 6, 0, 0), Height = 38, Padding = new Thickness(10, 0, 10, 0) };
        if (!string.IsNullOrEmpty(Updater.Token)) _token.Password = Updater.Token;
        stack.Children.Add(_token);
        stack.Children.Add(Muted("A fine-grained token with read access to Contents of that repository. Stored encrypted for this Windows user."));

        var statusCard = new Border { Background = Brush("Surface"), BorderBrush = Brush("Stroke"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 9, 12, 10), Margin = new Thickness(0, 16, 0, 0) };
        _status = Muted(Current());
        _status.Margin = new Thickness(0);
        statusCard.Child = _status;
        stack.Children.Add(statusCard);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(Button("Reset to main", "SecondaryButton", (_, _) => Save(null, null)));
        buttons.Children.Add(Button("Test", "SecondaryButton", async (_, _) => await TestAsync()));
        buttons.Children.Add(Button("Link", "AccentButton", (_, _) => Save(_repo.Text, _token.Password)));
        stack.Children.Add(buttons);
        Body = stack;
        Loaded += (_, _) => _repo.Focus();
    }

    static string Current() => "Updates come from: " + Updater.Repo + (string.IsNullOrEmpty(Updater.Token) ? "" : " (with token)");

    void Save(string? repo, string? token)
    {
        if (!string.IsNullOrWhiteSpace(repo))
        {
            repo = Updater.CleanRepo(repo);
            if (repo is null) { _status.Text = "Write it as owner/name, or paste the repository's address."; return; }
        }
        bool isDefault = string.IsNullOrEmpty(repo) || string.Equals(repo, Updater.DefaultRepo, StringComparison.OrdinalIgnoreCase);
        _hub.Settings.UpdateSource = isDefault ? null : repo;
        _hub.Settings.UpdateToken = isDefault ? null : Secret.Protect(token);
        _hub.Settings.Save();
        Updater.Configure(_hub.Settings);
        if (isDefault) { _repo.Text = ""; _token.Password = ""; }
        else _repo.Text = repo;
        _status.Text = Current();
        Log.Write("Update source: " + Updater.Repo);
    }

    async System.Threading.Tasks.Task TestAsync()
    {
        string? oldSource = Updater.Source, oldToken = Updater.Token;
        Updater.Source = Updater.CleanRepo(_repo.Text);
        Updater.Token = string.IsNullOrEmpty(_token.Password) ? null : _token.Password;
        _status.Text = "Checking " + Updater.Repo + "…";
        try
        {
            var list = await Updater.FetchAsync();
            _status.Text = list.Count == 0 ? "Reached it, but its latest release lists no apps."
                : "OK: " + string.Join(", ", list.Values.Select(e => $"{e.Name} {Updater.Show(e.Version)}"));
        }
        catch (Exception ex) { _status.Text = ex is UpdateException ? ex.Message : "Failed: " + ex.Message; }
        finally { Updater.Source = oldSource; Updater.Token = oldToken; }
    }

    TextBlock Label(string text, double size, FontWeight weight, double top = 0) =>
        new() { Text = text, FontSize = size, FontWeight = weight, Margin = new Thickness(0, top, 0, 0), Foreground = Brush("Text") };

    TextBlock Muted(string text) =>
        new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Foreground = Brush("TextMuted"), FontSize = 12 };

    Button Button(string text, string style, RoutedEventHandler click)
    {
        var b = new Button { Content = text, Margin = new Thickness(8, 0, 0, 0), Style = (Style)FindResource(style) };
        b.Click += click;
        return b;
    }
}
