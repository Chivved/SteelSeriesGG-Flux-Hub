using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Flux;

/// <summary>Finds apps, polls their state once a second, starts/stops them and restarts crashed ones.</summary>
public sealed class Hub : ObservableObject
{
    public HubSettings Settings { get; }
    public HubOptions Options { get; }
    public ObservableCollection<HubApp> Apps { get; } = new();
    public event Action? Ticked;

    DispatcherTimer? _timer;
    readonly Dictionary<string, List<DateTime>> _restarts = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _gaveUp = new(StringComparer.OrdinalIgnoreCase);

    public Hub(HubSettings settings)
    {
        Available.CollectionChanged += (_, _) => Raise(nameof(HasAvailable));
        Settings = settings;
        Updater.Configure(settings);
        Options = new HubOptions(this);
        Apps.CollectionChanged += (_, _) => { Raise(nameof(AppCountText)); Raise(nameof(HasApps)); };
    }

    public static readonly string DefaultAppsFolder = FindDefaultAppsFolder();

    public string AppsFolder => string.IsNullOrWhiteSpace(Settings.AppsFolder) ? DefaultAppsFolder : Settings.AppsFolder!;
    public string AppCountText => Apps.Count == 1 ? "1 app installed" : $"{Apps.Count} apps installed";
    public bool HasApps => Apps.Count > 0;

    static string FindDefaultAppsFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "STEELSERIES_APP_SETUP.txt"))) return dir.FullName;
        return @"C:\Tools\SteelseriesApps";
    }

    public void SetAppsFolder(string? folder)
    {
        Settings.AppsFolder = string.Equals(folder, DefaultAppsFolder, StringComparison.OrdinalIgnoreCase) ? null : folder;
        Settings.Save();
        Log.Write("Apps folder: " + AppsFolder);
        Scan();
        Options.RaiseAll();
    }

    /// <summary>Apps are &lt;AppsFolder&gt;\*\app\*.exe.</summary>
    public void Scan()
    {
        var found = new List<string>();
        try
        {
            if (Directory.Exists(AppsFolder))
                foreach (var dir in Directory.EnumerateDirectories(AppsFolder))
                {
                    var appDir = Path.Combine(dir, "app");
                    if (!Directory.Exists(appDir)) continue;
                    foreach (var exe in Directory.EnumerateFiles(appDir, "*.exe"))
                    {
                        var full = Path.GetFullPath(exe);
                        if (!string.Equals(full, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) found.Add(full);
                    }
                }
        }
        catch (Exception ex) { Log.Write("Scanning for apps failed: " + ex.Message); }

        foreach (var gone in Apps.Where(a => !found.Contains(a.ExePath, StringComparer.OrdinalIgnoreCase)).ToList())
            Apps.Remove(gone);
        RememberInstalled(found.Select(f => Path.GetFileNameWithoutExtension(f)));

        foreach (var exe in found)
        {
            var existing = Apps.FirstOrDefault(a => string.Equals(a.ExePath, exe, StringComparison.OrdinalIgnoreCase));
            if (existing != null) { existing.ReloadInfoIfChanged(); continue; }
            var app = new HubApp(this, exe);
            app.Refresh();
            int i = 0;
            while (i < Apps.Count && string.Compare(Apps[i].DisplayName, app.DisplayName, StringComparison.CurrentCultureIgnoreCase) < 0) i++;
            Apps.Insert(i, app);
        }
    }

    /// <summary>Adds installed apps that come with Flux to HubSettings.KnownApps (so deleting one later is remembered).</summary>
    void RememberInstalled(IEnumerable<string> names)
    {
        Settings.KnownApps ??= new List<string>();
        Updater.Known = Settings.KnownApps;
        bool changed = false;
        foreach (var n in names)
            if (Updater.IsOfficial(n) && !Settings.KnownApps.Contains(n, StringComparer.OrdinalIgnoreCase)) { Settings.KnownApps.Add(n); changed = true; }
        if (changed) Settings.Save();
    }

    /// <summary>Apps in the latest release that aren't installed: shown under "More apps" with an Install button.</summary>
    public ObservableCollection<AvailableApp> Available { get; } = new();
    public bool HasAvailable => Available.Count > 0;

    string _moreAppsNote = "";
    /// <summary>The result of the last "Check for apps" under More apps.</summary>
    public string MoreAppsNote { get => _moreAppsNote; set { _moreAppsNote = value; Raise(); Raise(nameof(HasMoreAppsNote)); } }
    public bool HasMoreAppsNote => _moreAppsNote.Length > 0;

    /// <summary>
    /// After reading a release: installs apps it has that this Flux has never had (new apps), and lists the rest that
    /// aren't installed (ones you deleted) under "More apps". Installed apps are never touched here; they update on their
    /// own page. Returns the names of the apps it added.
    /// </summary>
    public Task<List<string>> SyncAvailableAsync(Dictionary<string, Updater.Entry> release)
    {
        // One at a time (a double click, or a click during the startup check): two would install the same app
        // into the same folder at once. A second request just waits for the one already running.
        if (_sync is { IsCompleted: false }) return _sync;
        return _sync = SyncCoreAsync(release);
    }

    Task<List<string>>? _sync;

    async Task<List<string>> SyncCoreAsync(Dictionary<string, Updater.Entry> release)
    {
        var added = new List<string>();
        Settings.KnownApps ??= new List<string>();
        foreach (var e in release.Values.Where(e => !e.Name.Equals("Flux", StringComparison.OrdinalIgnoreCase)))
        {
            if (Apps.Any(a => a.Name.Equals(e.Name, StringComparison.OrdinalIgnoreCase))) continue;
            if (Settings.KnownApps.Contains(e.Name, StringComparer.OrdinalIgnoreCase)) continue;
            try
            {
                await Updater.InstallNewAppAsync(this, e);
                Settings.KnownApps.Add(e.Name);
                added.Add(e.Title);
            }
            catch (Exception ex) { Log.Write($"Could not add {e.Name}: {ex.Message}"); }
        }
        if (added.Count > 0) { Settings.Save(); Scan(); }
        Available.Clear();
        foreach (var e in release.Values.Where(e => !e.Name.Equals("Flux", StringComparison.OrdinalIgnoreCase)
                     && !Apps.Any(a => a.Name.Equals(e.Name, StringComparison.OrdinalIgnoreCase))).OrderBy(e => e.Title))
            Available.Add(new AvailableApp(this, e));
        return added;
    }

    /// <summary>"Get apps": reads the latest release and lists what isn't installed.</summary>
    public async Task<string> FindAppsAsync()
    {
        try
        {
            var list = await Updater.FetchAsync();
            var added = await SyncAvailableAsync(list);
            return added.Count > 0 ? "Added " + string.Join(", ", added) + "."
                 : Available.Count > 0 ? "" : "Every app is installed.";
        }
        catch (UpdateException ex) { return ex.Message; }
    }

    public void StartTimer()
    {
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Tick(), Dispatcher.CurrentDispatcher);
    }

    int _ticks;

    void Tick()
    {
        foreach (var a in Apps) a.Refresh();
        // Every 2 s: notice an exe, schema or icon replaced under a running hub (an update, a rebuild).
        if (++_ticks % 2 == 0) foreach (var a in Apps) a.ReloadInfoIfChanged();
        Watchdog();
        Ticked?.Invoke();
    }

    // ---- enable / start / stop ----

    public bool IsEnabled(HubApp app) => Settings.EnabledApps.Contains(app.Name, StringComparer.OrdinalIgnoreCase);

    void SetEnabled(HubApp app, bool on)
    {
        Settings.EnabledApps.RemoveAll(n => string.Equals(n, app.Name, StringComparison.OrdinalIgnoreCase));
        if (on) Settings.EnabledApps.Add(app.Name);
        Settings.Save();
    }

    /// <summary>
    /// The toggle: turn an app on (start it, remember it) or off (stop it, forget it).
    /// Invariant: the clicked app goes busy (switch locked at the new position) BEFORE any await,
    /// including while other apps are stopped for one-at-a-time. Otherwise IsOn would read the old
    /// process state during that wait and the switch would snap back, inviting a second click.
    /// </summary>
    public async Task SetAppOnAsync(HubApp app, bool on)
    {
        if (app.IsBusy) return;
        SetEnabled(app, on);
        app.BeginBusy(on ? "Starting…" : "Stopping…", on);
        try
        {
            if (!on) { await StopCore(app); return; }
            if (Settings.OneScreenAppAtATime)
            {
                // Two apps driving the same output (the OLED, or the lighting) just flicker between each other.
                // Apps on different outputs (an OLED app and a lighting app) run side by side.
                var others = Apps.Where(o => o != app && o.SharesOutputWith(app) && (o.IsRunning || IsEnabled(o))).ToList();
                foreach (var o in others) SetEnabled(o, false);
                await Task.WhenAll(others.Where(o => o.IsRunning && !o.IsBusy).Select(StopAppAsync));
            }
            await StartCore(app);
        }
        finally { app.EndBusy(); }
    }

    public async Task StartAppAsync(HubApp app)
    {
        if (app.IsBusy) return;
        app.BeginBusy("Starting…", true);
        try { await StartCore(app); }
        finally { app.EndBusy(); }
    }

    public async Task StopAppAsync(HubApp app)
    {
        if (app.IsBusy) return;
        app.BeginBusy("Stopping…", false);
        try { await StopCore(app); }
        finally { app.EndBusy(); }
    }

    // *Core: the work only. Callers own BeginBusy/EndBusy.

    async Task StartCore(HubApp app)
    {
        try
        {
            if (!AppProcess.IsRunning(app.Name))
            {
                Log.Write($"Starting {app.Name}");
                AppProcess.Launch(app.ExePath, app.Dir);
                for (int i = 0; i < 200 && !AppProcess.IsRunning(app.Name); i++) await Task.Delay(30);
                if (!AppProcess.IsRunning(app.Name)) Log.Write($"{app.Name} didn't start (check its log.txt)");
            }
            app.SuppressCrash = false;
        }
        catch (Exception ex)
        {
            Log.Write($"Could not start {app.Name}: {ex.Message}");
            app.HubError = "Couldn't start: " + ex.Message;
        }
    }

    async Task StopCore(HubApp app)
    {
        var sw = Stopwatch.StartNew();
        int code = await AppProcess.StopAsync(app.Name, app.ExePath, app.Dir, app.Pid);
        if (code == 2) app.SuppressCrash = true; // killed: status.json still says running, but that's us
        Log.Write($"Stopped {app.Name} in {sw.ElapsedMilliseconds} ms" + (code == 2 ? " (killed)" : code == 1 ? " (wasn't running)" : ""));
    }

    /// <summary>Checks for an update to the app and installs it if there is one (the app comes back up if it was running).</summary>
    public async Task CheckForUpdateAsync(HubApp app)
    {
        if (app.IsBusy || !app.IsOfficial) return;
        app.UpdateStatus = "Checking for updates…";
        app.BeginBusy("Checking…", app.IsRunning || IsEnabled(app));
        try
        {
            var list = await Updater.FetchAsync();
            if (!list.TryGetValue(app.Name, out var e)) { app.UpdateStatus = "No updates found."; return; }
            if (!Updater.IsNewer(e, app.Version)) { app.UpdateStatus = "No updates found."; return; }
            app.UpdateStatus = $"Installing version {Updater.Show(e.Version)}…";
            app.SetBusyText("Updating…");
            app.UpdateStatus = await Updater.InstallAppAsync(this, app, e);
        }
        catch (UpdateException ex) { app.UpdateStatus = ex.Message; }
        catch (Exception ex)
        {
            Log.Write($"Update of {app.Name} failed: {ex}");
            app.UpdateStatus = "The update failed: " + ex.Message;
        }
        finally { app.EndBusy(); }
    }

    /// <summary>
    /// Updates every installed app that comes with Flux and has a newer version in this release (the ones that were
    /// running come back up). Returns what was updated, and what failed.
    /// </summary>
    public async Task<(List<string> updated, List<string> failed)> UpdateInstalledAppsAsync(Dictionary<string, Updater.Entry> release)
    {
        var updated = new List<string>();
        var failed = new List<string>();
        foreach (var app in Apps.Where(a => a.IsOfficial && !a.IsBusy).ToList())
        {
            if (!release.TryGetValue(app.Name, out var e) || !Updater.IsNewer(e, app.Version)) continue;
            app.UpdateStatus = $"Installing version {Updater.Show(e.Version)}…";
            app.BeginBusy("Updating…", app.IsRunning || IsEnabled(app));
            try
            {
                app.UpdateStatus = await Updater.InstallAppAsync(this, app, e);
                updated.Add($"{app.DisplayName} {Updater.Show(e.Version)}");
            }
            catch (Exception ex)
            {
                Log.Write($"Update of {app.Name} failed: {ex}");
                app.UpdateStatus = "The update failed: " + ex.Message;
                failed.Add(app.DisplayName);
            }
            finally { app.EndBusy(); }
        }
        return (updated, failed);
    }

    internal Task StopForUpdateAsync(HubApp app) => StopCore(app);
    internal Task StartAfterUpdateAsync(HubApp app) => StartCore(app);

    public async Task RestartAppAsync(HubApp app)
    {
        if (app.IsBusy) return;
        app.BeginBusy("Restarting…", true);
        try { await StopCore(app); await StartCore(app); }
        finally { app.EndBusy(); }
    }

    /// <summary>
    /// Uninstall: deletes every app (as <see cref="DeleteAppAsync"/> does: stopped, removed from GG, folder deleted),
    /// turns off Start with Windows, and removes Flux's shortcuts and Installed apps entry. Returns the errors (empty
    /// = all done). Flux's own folder can't be deleted while it runs: <see cref="DeleteFluxAfterExit"/> does that.
    /// </summary>
    public async Task<List<string>> UninstallAppsAsync()
    {
        var errors = new List<string>();
        foreach (var app in Apps.ToList())
            if (await DeleteAppAsync(app) is { } err) errors.Add($"{app.DisplayName}: {err}");
        AutoStart.Set(false);
        foreach (var lnk in new[]
                 {
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Flux.lnk"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Flux.lnk"),
                 })
            try { if (File.Exists(lnk)) File.Delete(lnk); } catch (Exception ex) { errors.Add(ex.Message); }
        try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\FluxHub", throwOnMissingSubKey: false); }
        catch (Exception ex) { errors.Add(ex.Message); }
        Log.Write("Uninstall: apps deleted" + (errors.Count > 0 ? " with errors: " + string.Join("; ", errors) : ""));
        return errors;
    }

    /// <summary>
    /// Once Flux has exited, Windows' command prompt deletes Flux's own folder (the one holding hub\), the setup and
    /// guide files next to it, and the apps folder itself if nothing else is left in it.
    /// </summary>
    public void DeleteFluxAfterExit()
    {
        var hubDir = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd('\\'));
        string root = AppsFolder.TrimEnd('\\');
        string cmd;
        // Only a real install (<apps>\Flux\hub\Flux.exe) has its whole folder removed. Flux run from anywhere else
        // (Downloads, the desktop...) deletes just its own files, never the folder it happens to sit in.
        bool installed = hubDir.Name.Equals("hub", StringComparison.OrdinalIgnoreCase)
                         && hubDir.Parent is { } parent && parent.Name.Equals("Flux", StringComparison.OrdinalIgnoreCase);
        if (installed)
        {
            string fluxDir = hubDir.Parent!.FullName;
            cmd = $"/c timeout /t 3 /nobreak >nul & rd /s /q \"{fluxDir}\"" +
                  $" & del /f /q \"{Path.Combine(root, "FluxSetup.exe")}\" \"{Path.Combine(root, "STEELSERIES_APP_SETUP.txt")}\"" +
                  $" & rd \"{root}\"";
            Log.Write("Uninstall: removing " + fluxDir);
        }
        else
        {
            var own = new[] { Path.GetFileName(Environment.ProcessPath ?? "Flux.exe"), "settings.json", "log.txt", "resume.json" }
                .Select(f => $"\"{Path.Combine(hubDir.FullName, f)}\"");
            cmd = $"/c timeout /t 3 /nobreak >nul & del /f /q {string.Join(' ', own)}";
            Log.Write("Uninstall: Flux isn't in an apps folder, removing only its own files from " + hubDir.FullName);
        }
        Process.Start(new ProcessStartInfo("cmd.exe", cmd) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath() });
    }

    /// <summary>
    /// Removes every trace of the app, permanently: stops it, unregisters its game from SteelSeries GG,
    /// forgets it in Flux's settings, and deletes its whole folder (&lt;AppsFolder&gt;\&lt;X&gt;\: source,
    /// app\, config, logs, backups). Returns an error message, or null.
    /// </summary>
    public async Task<string?> DeleteAppAsync(HubApp app)
    {
        if (app.IsBusy) return "It's busy; try again in a moment.";
        var folder = app.FolderDir;
        if (!IsDeletableAppFolder(folder))
        {
            app.HubError = "Couldn't delete: its folder isn't directly inside the apps folder";
            return $"{folder} isn't an app folder directly inside {AppsFolder}, so it was left alone.";
        }

        var game = app.GameId; // read before the files go
        SetEnabled(app, false);
        app.BeginBusy("Deleting…", false);
        string? error = null;
        try
        {
            await StopCore(app);
            if (game != null) await GameSense.RemoveGameAsync(game);
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                        File.SetAttributes(f, FileAttributes.Normal); // read-only files would stop Directory.Delete
                    Directory.Delete(folder, recursive: true);
                    Log.Write($"Deleted {app.Name}: {folder}" + (game != null ? $" (GG game {game})" : ""));
                    break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 6)
                {
                    await Task.Delay(300); // exe or log still closing
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Could not delete {app.Name}: {ex.Message}");
            error = ex.Message;
        }
        finally { app.EndBusy(); }

        _restarts.Remove(app.Name);
        _gaveUp.Remove(app.Name);
        if (error != null) app.HubError = "Couldn't delete: " + error;
        Scan();
        return error;
    }

    /// <summary>Only ever a single folder directly inside the apps folder, and never the one Flux runs from.</summary>
    bool IsDeletableAppFolder(string folder)
    {
        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            var apps = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppsFolder));
            var parent = Path.GetDirectoryName(full);
            if (parent == null || !string.Equals(parent, apps, StringComparison.OrdinalIgnoreCase)) return false;
            var self = Environment.ProcessPath ?? "";
            return !self.StartsWith(full + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public async void StartEnabledApps()
    {
        foreach (var app in Apps.Where(a => IsEnabled(a) && !a.IsRunning).ToList())
            await StartAppAsync(app);
    }

    /// <summary>Restart enabled apps that died (status.json says running, but the process is gone). Max 3 per 10 min.</summary>
    void Watchdog()
    {
        if (!Settings.RestartCrashedApps) return;
        foreach (var app in Apps.ToList())
        {
            if (!app.Crashed || app.IsBusy || !IsEnabled(app)) continue;
            if (!_restarts.TryGetValue(app.Name, out var times)) _restarts[app.Name] = times = new();
            times.RemoveAll(t => DateTime.UtcNow - t > TimeSpan.FromMinutes(10));
            if (times.Count >= 3)
            {
                if (_gaveUp.Add(app.Name)) Log.Write($"{app.Name} keeps crashing; not restarting it again for now.");
                continue;
            }
            times.Add(DateTime.UtcNow);
            _gaveUp.Remove(app.Name);
            Log.Write($"{app.Name} stopped unexpectedly; restarting it.");
            _ = StartAppAsync(app);
        }
    }
}

public sealed record StatusField(string Label, string Value);

/// <summary>One app folder: &lt;AppsFolder&gt;\&lt;X&gt;\app\&lt;Name&gt;.exe plus its config/schema/status/log.</summary>
public sealed class HubApp : ObservableObject
{
    readonly Hub _hub;

    public HubApp(Hub hub, string exePath)
    {
        _hub = hub;
        ExePath = exePath;
        Dir = Path.GetDirectoryName(exePath)!;
        Name = Path.GetFileNameWithoutExtension(exePath);
        LoadInfo();
    }

    public string Name { get; }
    public string ExePath { get; }
    public string Dir { get; }
    public string StatusPath => Path.Combine(Dir, "status.json");
    public string ConfigPath => Path.Combine(Dir, "config.json");
    public string SchemaPath => Path.Combine(Dir, "config.schema.json");
    public string LogPath => Path.Combine(Dir, "log.txt");
    /// <summary>The app's own folder, &lt;AppsFolder&gt;\&lt;X&gt;, holding app\ and its source.</summary>
    public string FolderDir => Path.GetDirectoryName(Dir)!;

    /// <summary>
    /// The app's SteelSeries GG game id: config.schema.json's top-level "x-game", else
    /// <c>const string Game = "…"</c> in the app's source. Null if neither says.
    /// </summary>
    public string? GameId
    {
        get
        {
            try
            {
                if (File.Exists(SchemaPath)
                    && JsonNode.Parse(File.ReadAllText(SchemaPath), null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })?["x-game"] is JsonValue v
                    && v.TryGetValue(out string? id) && !string.IsNullOrWhiteSpace(id))
                    return id.Trim();
                foreach (var cs in Directory.EnumerateFiles(FolderDir, "*.cs"))
                {
                    var m = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(cs), @"const\s+string\s+Game\s*=\s*""([A-Z0-9_\-]+)""");
                    if (m.Success) return m.Groups[1].Value;
                }
            }
            catch { }
            return null;
        }
    }

    // ---- identity (from the exe's version info, optional icon.png next to it) ----

    public string DisplayName { get; private set; } = "";
    public string Description { get; private set; } = "";
    public bool HasDescription => Description.Length > 0;
    public string Version { get; private set; } = "";
    /// <summary>
    /// What the app drives, from config.schema.json's top-level "x-outputs" (e.g. ["oled"], ["lighting"]).
    /// Missing = ["oled"], which every app was before the tag existed.
    /// </summary>
    public string[] Outputs { get; private set; } = { "oled" };
    public bool SharesOutputWith(HubApp other) => Outputs.Intersect(other.Outputs, StringComparer.OrdinalIgnoreCase).Any();
    public ImageSource? IconImage { get; private set; }
    public string Initials { get; private set; } = "";
    public Brush TileBrush { get; private set; } = Brushes.Gray;
    DateTime _exeStamp;

    static readonly (string, string)[] TileColors =
    {
        ("#9B7BFF", "#5B32D6"), ("#FF7AA8", "#C2336B"), ("#4FD1C5", "#1E8C8A"),
        ("#FFB35C", "#D9692B"), ("#6AA8FF", "#2E5FD6"), ("#7EE08A", "#2E9E4E"),
    };

    void LoadInfo()
    {
        string? product = null, description = null, version = null;
        try
        {
            _exeStamp = InfoStamp();
            var info = FileVersionInfo.GetVersionInfo(ExePath);
            product = info.ProductName;
            // csproj <Description> lands in "Comments"; FileDescription is <AssemblyTitle> (defaults to the exe name).
            description = !string.IsNullOrWhiteSpace(info.Comments) ? info.Comments : info.FileDescription;
            version = info.ProductVersion?.Split('+')[0];
        }
        catch { }

        Outputs = ReadOutputs();
        DisplayName = !string.IsNullOrWhiteSpace(product) && product != Name ? product! : Text.Spaced(Name);
        Description = !string.IsNullOrWhiteSpace(description) && description != Name && description != product ? description! : "";
        Version = version ?? "";

        var words = DisplayName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Initials = words.Length >= 2 ? $"{words[0][0]}{words[1][0]}".ToUpperInvariant()
                 : DisplayName.Length >= 2 ? DisplayName[..2] : DisplayName;

        int hash = 0;
        foreach (char c in Name) hash = unchecked(hash * 31 + c);
        var (a, b) = TileColors[(int)((uint)hash % TileColors.Length)];
        var brush = new LinearGradientBrush((Color)ColorConverter.ConvertFromString(a), (Color)ColorConverter.ConvertFromString(b), 45);
        brush.Freeze();
        TileBrush = brush;

        IconImage = null;
        foreach (var file in IconFiles)
        {
            var path = Path.Combine(Dir, file);
            if (!File.Exists(path)) continue;
            try
            {
                var img = new BitmapImage();
                img.BeginInit();
                img.CacheOption = BitmapCacheOption.OnLoad; // don't lock the file
                img.UriSource = new Uri(path);
                img.DecodePixelWidth = 128;
                img.EndInit();
                img.Freeze();
                IconImage = img;
                break;
            }
            catch { }
        }
        Raise(string.Empty);
    }

    string[] ReadOutputs()
    {
        try
        {
            if (File.Exists(SchemaPath)
                && JsonNode.Parse(File.ReadAllText(SchemaPath), null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })?["x-outputs"] is JsonArray arr)
            {
                var list = arr.Select(n => n?.GetValue<string>()?.Trim().ToLowerInvariant()).Where(s => !string.IsNullOrEmpty(s)).Select(s => s!).ToArray();
                if (list.Length > 0) return list;
            }
        }
        catch { }
        return new[] { "oled" };
    }

    public void ReloadInfoIfChanged()
    {
        try { if (InfoStamp() != _exeStamp) LoadInfo(); } catch { }
    }

    /// <summary>Changes when the exe, its schema or its icon file is replaced, added or removed.</summary>
    DateTime InfoStamp()
    {
        var stamp = File.GetLastWriteTimeUtc(ExePath);
        foreach (var file in IconFiles.Append("config.schema.json"))
        {
            var path = Path.Combine(Dir, file);
            if (File.Exists(path)) stamp = new DateTime(Math.Max(stamp.Ticks, File.GetLastWriteTimeUtc(path).Ticks) + 1, DateTimeKind.Utc);
        }
        return stamp;
    }

    static readonly string[] IconFiles = { "icon.png", "icon.ico" };

    // ---- live state ----

    bool _running;
    public bool IsRunning
    {
        get => _running;
        private set { if (Set(ref _running, value)) Raise(nameof(IsOn)); }
    }

    string? _busy;
    bool _desired;
    public bool IsBusy => _busy != null;
    public bool IsNotBusy => _busy == null;

    /// <summary>Bound to the toggle. Shows what's happening (or about to); setting it starts/stops the app.</summary>
    public bool IsOn
    {
        get => _busy != null ? _desired : _running;
        set
        {
            if (value == IsOn) return;
            if (IsBusy) { Application.Current.Dispatcher.BeginInvoke(() => Raise(nameof(IsOn))); return; }
            _ = _hub.SetAppOnAsync(this, value);
        }
    }

    /// <summary>status.json says running, but the process is gone.</summary>
    public bool Crashed { get; private set; }
    /// <summary>Set after the hub killed the app, so the stale status.json isn't read as a crash.</summary>
    public bool SuppressCrash { get; set; }

    /// <summary>Comes with Flux (not someone else's app): gets "Check for updates".</summary>
    public bool IsOfficial => Updater.IsOfficial(Name);

    string _updateStatus = "";
    /// <summary>The last update check's result, shown under the buttons.</summary>
    public string UpdateStatus { get => _updateStatus; set { Set(ref _updateStatus, value); Raise(nameof(HasUpdateStatus)); } }
    public bool HasUpdateStatus => _updateStatus.Length > 0;

    public JsonObject? Status { get; private set; }
    public int? Pid { get; private set; }
    public string? LastError { get; private set; }
    public bool HasLastError => !string.IsNullOrEmpty(LastError);
    public IReadOnlyList<StatusField> StatusFields { get; private set; } = Array.Empty<StatusField>();
    public bool HasStatusFields => IsRunning && StatusFields.Count > 0;
    bool _hadStatusFields; // last value raised, so the 1 s tick only notifies on change

    string? _hubError;
    public string? HubError { get => _hubError; set { Set(ref _hubError, value); UpdateStatusText(); } }

    public string StatusText { get; private set; } = "";
    /// <summary>on / off / busy / warn / error: drives the dot colour.</summary>
    public string StatusKind { get; private set; } = "off";
    public string StateLabel { get; private set; } = "";

    DateTime _statusStamp = DateTime.MinValue.AddTicks(1);

    internal void BeginBusy(string text, bool desired)
    {
        _desired = desired;
        _busy = text;
        HubError = null;
        RaiseBusy();
    }

    internal void SetBusyText(string text)
    {
        if (_busy == null) return;
        _busy = text;
        RaiseBusy();
    }

    internal void EndBusy()
    {
        _busy = null;
        Refresh();
        RaiseBusy();
    }

    void RaiseBusy()
    {
        Raise(nameof(IsBusy)); Raise(nameof(IsNotBusy)); Raise(nameof(IsOn));
        UpdateStatusText();
    }

    public void Refresh()
    {
        IsRunning = AppProcess.IsRunning(Name);
        ReadStatusIfChanged();
        bool statusSaysRunning = Status?["running"] is JsonValue v && v.TryGetValue(out bool r) && r;
        bool crashed = !IsRunning && _busy == null && !SuppressCrash && statusSaysRunning;
        if (crashed != Crashed) { Crashed = crashed; Raise(nameof(Crashed)); }
        if (HasStatusFields != _hadStatusFields) { _hadStatusFields = HasStatusFields; Raise(nameof(HasStatusFields)); }
        UpdateStatusText();
    }

    void ReadStatusIfChanged()
    {
        DateTime stamp;
        try { stamp = File.Exists(StatusPath) ? File.GetLastWriteTimeUtc(StatusPath) : DateTime.MinValue; }
        catch { return; }
        if (stamp == _statusStamp) return;

        JsonObject? status = null;
        if (stamp != DateTime.MinValue)
        {
            for (int attempt = 0; ; attempt++)
            {
                try { status = JsonNode.Parse(File.ReadAllText(StatusPath)) as JsonObject; break; }
                catch (IOException) when (attempt == 0) { Thread.Sleep(50); } // mid-swap: retry once
                catch (IOException) { return; }
                catch (JsonException) { return; } // try again next tick
            }
        }
        _statusStamp = stamp;
        Status = status;
        Pid = Int(status?["pid"]);
        LastError = Str(status?["lastError"]);

        var fields = new List<StatusField>();
        if (status != null)
            foreach (var (key, node) in status)
            {
                if (key is "running" or "pid" or "lastError" or "updatedUtc") continue;
                if (node is null || (node is JsonValue sv && sv.TryGetValue(out string? empty) && string.IsNullOrEmpty(empty))) continue;
                fields.Add(new StatusField(Text.Label(key), Format(node)));
            }
        StatusFields = fields;
        _hadStatusFields = HasStatusFields;
        Raise(nameof(Status)); Raise(nameof(Pid)); Raise(nameof(LastError)); Raise(nameof(HasLastError));
        Raise(nameof(StatusFields)); Raise(nameof(HasStatusFields));
    }

    static string Format(JsonNode? node) => node switch
    {
        null => "—",
        JsonValue v when v.TryGetValue(out bool b) => b ? "Yes" : "No",
        JsonValue v when v.TryGetValue(out string? s) => string.IsNullOrEmpty(s) ? "—" : Text.Capitalize(s),
        _ => node.ToJsonString(),
    };

    static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue(out string? s) ? s : null;
    static int? Int(JsonNode? n) => n is JsonValue v && v.TryGetValue(out int i) ? i : null;

    void UpdateStatusText()
    {
        string kind, text, label;
        if (_busy != null) { kind = "busy"; text = label = _busy; }
        else if (HubError != null) { kind = "error"; text = HubError; label = "Error"; }
        else if (IsRunning)
        {
            kind = "on"; label = "Running";
            bool statusFresh = Status?["running"] is JsonValue rv && rv.TryGetValue(out bool r) && r;
            bool ggDown = statusFresh && Status?["ggConnected"] is JsonValue gv && gv.TryGetValue(out bool gg) && !gg;
            if (ggDown) { kind = "warn"; text = "Waiting for SteelSeries GG"; }
            else
            {
                var parts = new List<string>();
                var state = statusFresh ? Str(Status?["state"]) : null;
                if (!string.IsNullOrEmpty(state)) parts.Add(Text.Capitalize(state));
                var title = statusFresh ? Str(Status?["title"]) : null;
                var artist = statusFresh ? Str(Status?["artist"]) : null;
                if (!string.IsNullOrEmpty(title)) parts.Add(string.IsNullOrEmpty(artist) ? title : $"{title} — {artist}");
                text = parts.Count > 0 ? string.Join(" · ", parts) : "Running";
            }
        }
        else if (Crashed) { kind = "error"; text = "Stopped unexpectedly"; label = "Crashed"; }
        else { kind = "off"; text = label = "Off"; }

        if (text != StatusText) { StatusText = text; Raise(nameof(StatusText)); }
        if (kind != StatusKind) { StatusKind = kind; Raise(nameof(StatusKind)); }
        if (label != StateLabel) { StateLabel = label; Raise(nameof(StateLabel)); }
    }
}

/// <summary>Bindable view of the hub's own settings (Settings tab). Each change saves immediately.</summary>
public sealed class HubOptions : ObservableObject
{
    readonly Hub _hub;
    public HubOptions(Hub hub) => _hub = hub;
    HubSettings S => _hub.Settings;

    void Save(Action change, string name)
    {
        change();
        S.Save();
        Raise(name);
    }

    public bool StartWithWindows
    {
        get => AutoStart.IsEnabled;
        set { AutoStart.Set(value); Raise(); }
    }
    public bool StartMinimized { get => S.StartMinimized; set => Save(() => S.StartMinimized = value, nameof(StartMinimized)); }
    public bool StartEnabledApps { get => S.StartEnabledApps; set => Save(() => S.StartEnabledApps = value, nameof(StartEnabledApps)); }
    public bool CloseToTray { get => S.CloseToTray; set => Save(() => S.CloseToTray = value, nameof(CloseToTray)); }
    public bool MinimizeToTray { get => S.MinimizeToTray; set => Save(() => S.MinimizeToTray = value, nameof(MinimizeToTray)); }
    public bool RestartCrashedApps { get => S.RestartCrashedApps; set => Save(() => S.RestartCrashedApps = value, nameof(RestartCrashedApps)); }
    public bool OneScreenAppAtATime { get => S.OneScreenAppAtATime; set => Save(() => S.OneScreenAppAtATime = value, nameof(OneScreenAppAtATime)); }

    public bool AutoApplySettings { get => S.AutoApplySettings; set => Save(() => S.AutoApplySettings = value, nameof(AutoApplySettings)); }

    public string AppsFolder => _hub.AppsFolder;
    public bool IsCustomFolder => !string.IsNullOrWhiteSpace(S.AppsFolder);

    public string Version => "Flux " + Updater.FluxVersion;

    string _updateStatus = "";
    public string UpdateStatus { get => _updateStatus; set { _updateStatus = value; Raise(nameof(UpdateStatus)); Raise(nameof(HasUpdateStatus)); } }
    public bool HasUpdateStatus => _updateStatus.Length > 0;
    bool _checking;
    public bool CanCheckForUpdates => !_checking;

    /// <summary>Checks for a new Flux and installs it: Flux restarts and comes back to the page you were on.</summary>
    public async Task CheckForFluxUpdateAsync()
    {
        if (_checking) return;
        _checking = true; Raise(nameof(CanCheckForUpdates));
        UpdateStatus = "Checking for updates…";
        try
        {
            var list = await Updater.FetchAsync();
            var added = await _hub.SyncAvailableAsync(list); // new apps from the release
            // Installed apps that come with Flux are brought up to date too, before Flux itself (which restarts).
            UpdateStatus = "Updating apps…";
            var (updated, failed) = await _hub.UpdateInstalledAppsAsync(list);
            string addedText = (added.Count > 0 ? " Added " + string.Join(", ", added) + "." : "")
                + (updated.Count > 0 ? " Updated " + string.Join(", ", updated) + "." : "")
                + (failed.Count > 0 ? " Couldn't update " + string.Join(", ", failed) + " (see its page)." : "");
            bool fluxNewer = list.TryGetValue("Flux", out var e) && Updater.IsNewer(e, Updater.FluxVersion);
            if (!fluxNewer)
            {
                UpdateStatus = updated.Count + added.Count + failed.Count > 0 ? ("Flux is up to date." + addedText).Trim() : "No updates found.";
                return;
            }
            UpdateStatus = $"Installing Flux {Updater.Show(e!.Version)}… Flux restarts in a moment.";
            await Updater.InstallFluxAsync(e);
            ((App)Application.Current).ExitHub(resume: true);
        }
        catch (UpdateException ex) { UpdateStatus = ex.Message; }
        catch (Exception ex)
        {
            Log.Write("Flux update failed: " + ex);
            UpdateStatus = "The update failed: " + ex.Message;
        }
        finally { _checking = false; Raise(nameof(CanCheckForUpdates)); }
    }

    public void RaiseAll() => Raise(string.Empty);
}

/// <summary>An app in the latest release that isn't installed, with its Install button.</summary>
public sealed class AvailableApp : ObservableObject
{
    readonly Hub _hub;
    public Updater.Entry Entry { get; }
    public AvailableApp(Hub hub, Updater.Entry e)
    {
        _hub = hub; Entry = e;
        InstallCommand = new RelayCommand(async _ => await InstallAsync(), _ => !_busy);
    }

    public string Title => Entry.Title;
    public string Description => Entry.Description;
    public bool HasDescription => Entry.Description.Length > 0;
    public string VersionText => "Version " + Updater.Show(Entry.Version);
    public RelayCommand InstallCommand { get; }

    bool _busy;
    string _status = "";
    public string Status { get => _status; private set => Set(ref _status, value); }

    async Task InstallAsync()
    {
        _busy = true; Status = "Installing…"; System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        try
        {
            await Updater.InstallNewAppAsync(_hub, Entry);
            _hub.Settings.KnownApps ??= new List<string>();
            if (!_hub.Settings.KnownApps.Contains(Entry.Name, StringComparer.OrdinalIgnoreCase)) { _hub.Settings.KnownApps.Add(Entry.Name); _hub.Settings.Save(); }
            _hub.Scan();
            _hub.Available.Remove(this);
        }
        catch (Exception ex) { Status = ex is UpdateException ? ex.Message : "Couldn't install: " + ex.Message; }
        finally { _busy = false; System.Windows.Input.CommandManager.InvalidateRequerySuggested(); }
    }
}
