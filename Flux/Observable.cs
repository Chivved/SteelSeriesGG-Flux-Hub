using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Windows.Input;

namespace Flux;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }
}

public sealed class RelayCommand(Action<object?> run, Func<object?, bool>? canRun = null) : ICommand
{
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }
    public bool CanExecute(object? parameter) => canRun?.Invoke(parameter) ?? true;
    public void Execute(object? parameter) => run(parameter);
}

static partial class Text
{
    [GeneratedRegex(@"[A-Z]?[a-z]+|[A-Z]+(?![a-z])|\d+")]
    private static partial Regex WordRegex();

    static readonly Dictionary<string, string> Acronyms = new(StringComparer.OrdinalIgnoreCase)
    {
        ["fps"] = "FPS", ["gg"] = "GG", ["ui"] = "UI", ["id"] = "ID", ["url"] = "URL",
        ["rgb"] = "RGB", ["oled"] = "OLED", ["cpu"] = "CPU", ["gpu"] = "GPU", ["ms"] = "(ms)",
        ["spotify"] = "Spotify", ["windows"] = "Windows", ["discord"] = "Discord", ["youtube"] = "YouTube",
        ["steelseries"] = "SteelSeries", ["twitch"] = "Twitch",
    };

    /// <summary>"idleAfterPauseSeconds" → "Idle after pause seconds", "showAmPm" → "Show AM/PM".</summary>
    public static string Label(string key)
    {
        var words = new List<string>();
        foreach (Match m in WordRegex().Matches(key)) words.Add(m.Value.ToLowerInvariant());
        if (words.Count == 0) return key;
        for (int i = 0; i < words.Count; i++)
        {
            if (words[i] == "am" && i + 1 < words.Count && words[i + 1] == "pm") { words[i] = "AM/PM"; words.RemoveAt(i + 1); }
            else if (Acronyms.TryGetValue(words[i], out var a)) words[i] = a;
        }
        if (char.IsLower(words[0][0])) words[0] = char.ToUpperInvariant(words[0][0]) + words[0][1..];
        return string.Join(' ', words);
    }

    /// <summary>"NowPlayingPlus" → "Now Playing Plus" (keeps the original casing).</summary>
    public static string Spaced(string name)
    {
        var words = new List<string>();
        foreach (Match m in WordRegex().Matches(name)) words.Add(m.Value);
        return words.Count == 0 ? name : string.Join(' ', words);
    }

    public static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
