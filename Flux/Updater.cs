using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Flux;

/// <summary>
/// "Check for updates" for Flux and the apps that ship with it (never apps someone else made).
///
/// Where updates come from: the latest GitHub release of <see cref="Repo"/>. Its "updates.json" asset lists each
/// app's version, zip and SHA-256: {"apps": {"Prism": {"version": "1.1.0", "file": "Prism.zip", "sha256": "…"}, …}}.
///
/// How an update is installed, kept plain so antivirus has nothing to object to: no scripts, no helper exe, nothing
/// run from %TEMP%. The zip is downloaded over HTTPS into the app's own folder (…\update\), checked against its
/// SHA-256, and unpacked there. The app is stopped (its normal stop signal), its files are swapped by moving them
/// (the old ones go to …\backup\before-update-&lt;version&gt;\), and it's started again if it was running.
/// config.json, status.json and log.txt are never touched. Flux updates itself the same way: Windows lets a
/// running exe be renamed, so Flux.exe becomes Flux.exe.old, the new Flux.exe takes its place and is started,
/// and this copy exits; the new one deletes Flux.exe.old.
/// </summary>
public static class Updater
{
    public const string DefaultRepo = "Chivved/SteelSeriesGG-Flux-Hub";

    /// <summary>Another repository to take releases from (null = <see cref="DefaultRepo"/>), and a token if it's private.</summary>
    public static string? Source;
    public static string? Token;

    public static string Repo => CleanRepo(Source) ?? DefaultRepo;

    /// <summary>"owner/name" from what was typed: also takes a pasted address ("https://github.com/owner/name", ".git" too).
    /// Null if it isn't one.</summary>
    public static string? CleanRepo(string? text)
    {
        string t = (text ?? "").Trim();
        int gh = t.IndexOf("github.com", StringComparison.OrdinalIgnoreCase);
        if (gh >= 0) t = t[(gh + "github.com".Length)..];
        t = t.Trim('/', ':', ' ');
        if (t.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) t = t[..^4];
        var parts = t.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? parts[0] + "/" + parts[1] : null;
    }

    /// <summary>Reads the update source from the hub's settings (the token is stored encrypted for this Windows user).</summary>
    public static void Configure(HubSettings s)
    {
        Source = CleanRepo(s.UpdateSource);
        Token = Secret.Unprotect(s.UpdateToken);
    }

    /// <summary>A GET with the token attached when one is set (only ever sent to GitHub).</summary>
    static HttpRequestMessage Get(string url, bool binary = false)
    {
        var m = new HttpRequestMessage(HttpMethod.Get, url);
        string host = new Uri(url).Host;
        if (!string.IsNullOrEmpty(Token) && (host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase)))
            m.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Token);
        if (binary) { m.Headers.Accept.Clear(); m.Headers.Accept.ParseAdd("application/octet-stream"); }
        return m;
    }

    /// <summary>Apps that come with Flux (exe names). Only these get a "Check for updates" button.</summary>
    static readonly string[] OfficialApps = { "Prism", "Ambient" };

    public static bool IsOfficial(string exeName) =>
        OfficialApps.Contains(exeName, StringComparer.OrdinalIgnoreCase) || (Known?.Contains(exeName, StringComparer.OrdinalIgnoreCase) ?? false);

    /// <summary>Apps that came from a release later on (HubSettings.KnownApps): they count as official too.</summary>
    public static List<string>? Known;

    /// <summary>Files an update never replaces: the user's settings and what the app writes at run time.</summary>
    static readonly string[] Keep = { "config.json", "status.json", "log.txt", "settings.json" };

    static readonly HttpClient Http = MakeClient();

    static HttpClient MakeClient()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Flux-Updater/1.0");
        h.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return h;
    }

    public sealed record Entry(string Name, Version Version, string Url, string Sha256, string Title = "", string Description = "");

    /// <summary>The latest release's list of versions. Throws with a message fit to show.</summary>
    public static async Task<Dictionary<string, Entry>> FetchAsync()
    {
        // Any network or format problem becomes a message to show, never an unhandled error.
        try { return await FetchCoreAsync(); }
        catch (HttpRequestException ex) { throw new UpdateException("Couldn't reach GitHub (" + ex.Message + ")."); }
        catch (TaskCanceledException) { throw new UpdateException("GitHub didn't answer in time."); }
        catch (System.Text.Json.JsonException) { throw new UpdateException("The update list couldn't be read. Try again later."); }
        catch (InvalidOperationException ex) { throw new UpdateException("The update list couldn't be read (" + ex.Message + ")."); }
    }

    static async Task<Dictionary<string, Entry>> FetchCoreAsync()
    {
        JsonNode? release;
        try
        {
            using var res = await Http.SendAsync(Get($"https://api.github.com/repos/{Repo}/releases/latest"));
            if (res.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                // No "latest" (e.g. only pre-releases): take the newest published release, if the repository is reachable at all.
                using var all = await Http.SendAsync(Get($"https://api.github.com/repos/{Repo}/releases?per_page=10"));
                if (all.StatusCode == System.Net.HttpStatusCode.NotFound)
                    throw new UpdateException(string.IsNullOrEmpty(Token) ? "No updates found." : $"Can't see {Repo}. Check the name, and that the token can read it.");
                Fail(all);
                release = (JsonNode.Parse(await all.Content.ReadAsStringAsync()) as JsonArray)?.OfType<JsonObject>()
                    .FirstOrDefault(r => r["draft"]?.GetValue<bool>() != true)
                    ?? throw new UpdateException("No updates found.");
            }
            else
            {
                Fail(res);
                release = JsonNode.Parse(await res.Content.ReadAsStringAsync());
            }
        }
        catch (HttpRequestException ex) { throw new UpdateException("Couldn't reach GitHub (" + ex.Message + ")."); }
        catch (TaskCanceledException) { throw new UpdateException("GitHub didn't answer in time."); }

        // With a token (a private repository) files come through the API address, which accepts it.
        bool api = !string.IsNullOrEmpty(Token);
        var assets = (release?["assets"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
            .ToDictionary(a => SettingVM.Str(a["name"]) ?? "", a => SettingVM.Str(a[api ? "url" : "browser_download_url"]) ?? "", StringComparer.OrdinalIgnoreCase);
        if (!assets.TryGetValue("updates.json", out var manifestUrl)) throw new UpdateException("No updates found.");
        JsonNode? manifest;
        using (var mres = await Http.SendAsync(Get(manifestUrl, binary: api)))
        {
            Fail(mres);
            manifest = JsonNode.Parse(await mres.Content.ReadAsStringAsync());
        }

        var result = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, node) in manifest?["apps"] as JsonObject ?? new JsonObject())
        {
            if (node is not JsonObject o || !Version.TryParse(SettingVM.Str(o["version"]), out var v)) continue;
            string file = SettingVM.Str(o["file"]) ?? "", sha = (SettingVM.Str(o["sha256"]) ?? "").Trim().ToLowerInvariant();
            if (assets.TryGetValue(file, out var url) && sha.Length == 64)
                result[name] = new Entry(name, v, url, sha, SettingVM.Str(o["title"]) ?? Text.Spaced(name), SettingVM.Str(o["description"]) ?? "");
        }
        return result;
    }

    static void Fail(HttpResponseMessage res)
    {
        if (res.IsSuccessStatusCode) return;
        int code = (int)res.StatusCode;
        throw new UpdateException(code == 401 ? "GitHub didn't accept the token (expired or mistyped?)."
            : code == 403 ? "GitHub refused (the token may lack access, or too many checks: try again later)."
            : $"GitHub answered {code}. Try again later.");
    }

    /// <summary>"1.2.0" or "1.2.0.0" or "1.2.0+abc" as a Version (0.0 if it can't be read).</summary>
    public static Version ParseVersion(string? s) =>
        Version.TryParse((s ?? "").Split('+', '-')[0].Trim(), out var v) ? Normalize(v) : new Version(0, 0);

    static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    public static bool IsNewer(Entry e, string installed) => Normalize(e.Version) > ParseVersion(installed);

    public static string Show(Version v) => v.Revision > 0 ? v.ToString(4) : v.ToString(3);

    /// <summary>Downloads, checks and unpacks an update into &lt;folder&gt;\update\new. Returns that folder.</summary>
    static async Task<string> StageAsync(Entry e, string folder, string exeName)
    {
        string root = Path.Combine(folder, "update"), zip = Path.Combine(root, e.Name + ".zip"), unpacked = Path.Combine(root, "new");
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        Directory.CreateDirectory(root);
        try
        {
            // The client's timeout only covers the headers: a stalled download is cut off here instead.
            using (var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromMinutes(5)))
            using (var res = await Http.SendAsync(Get(e.Url, binary: !string.IsNullOrEmpty(Token)), HttpCompletionOption.ResponseHeadersRead, cts.Token))
            {
                if (!res.IsSuccessStatusCode) throw new UpdateException($"Download failed ({(int)res.StatusCode}).");
                await using var fs = File.Create(zip);
                await res.Content.CopyToAsync(fs, cts.Token);
            }
            string hash;
            await using (var fs = File.OpenRead(zip)) hash = Convert.ToHexString(await SHA256.HashDataAsync(fs)).ToLowerInvariant();
            if (hash != e.Sha256) throw new UpdateException("The download didn't match its checksum, so it wasn't installed.");

            ZipFile.ExtractToDirectory(zip, unpacked);
            // Every file must land inside the folder (no "..\" paths), and the app's exe must be there.
            var full = Path.GetFullPath(unpacked) + Path.DirectorySeparatorChar;
            if (Directory.EnumerateFiles(unpacked, "*", SearchOption.AllDirectories).Any(f => !Path.GetFullPath(f).StartsWith(full, StringComparison.OrdinalIgnoreCase)))
                throw new UpdateException("The update has files outside its folder, so it wasn't installed.");
            if (!File.Exists(Path.Combine(unpacked, exeName + ".exe"))) throw new UpdateException($"The update has no {exeName}.exe.");
            File.Delete(zip);
            return unpacked;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new UpdateException("Couldn't unpack the update (" + ex.Message + ").");
        }
        catch (OperationCanceledException) { throw new UpdateException("The download stalled. Try again later."); }
        catch (HttpRequestException ex) { throw new UpdateException("The download failed (" + ex.Message + ")."); }
    }

    /// <summary>
    /// Moves the staged files over the installed ones. Old files go to the backup folder; files in <see cref="Keep"/>
    /// stay as they are. Running exes may be renamed but not overwritten, so <paramref name="renameRunning"/> parks
    /// that one as "&lt;exe&gt;.old" first.
    /// </summary>
    static void Swap(string staged, string target, string backup, string? renameRunning = null)
    {
        Directory.CreateDirectory(backup);
        foreach (var src in Directory.EnumerateFiles(staged, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(staged, src);
            if (Keep.Contains(Path.GetFileName(rel), StringComparer.OrdinalIgnoreCase) && !rel.Contains(Path.DirectorySeparatorChar)) continue;
            string dst = Path.Combine(target, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            if (File.Exists(dst))
            {
                if (renameRunning != null && string.Equals(Path.GetFullPath(dst), Path.GetFullPath(renameRunning), StringComparison.OrdinalIgnoreCase))
                {
                    string old = dst + ".old";
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(dst, old);
                    try { File.Copy(old, Path.Combine(backup, rel), overwrite: true); } catch { }
                }
                else
                {
                    string b = Path.Combine(backup, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(b)!);
                    File.Move(dst, b, overwrite: true);
                }
            }
            File.Move(src, dst);
        }
    }

    /// <summary>
    /// <see cref="Swap"/>, retried while files are still locked (the exe closing, antivirus, the indexer). If it
    /// still fails, the files already replaced are put back from the backup so the app isn't left half updated.
    /// </summary>
    static async Task SwapWithRetryAsync(string staged, string target, string backup, string? renameRunning = null)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { Swap(staged, target, backup, renameRunning); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt < 10) { await Task.Delay(300); continue; }
                Restore(backup, target);
                throw new UpdateException("Some files were in use, so the update was undone (" + ex.Message + ").");
            }
        }
    }

    static void Restore(string backup, string target)
    {
        if (!Directory.Exists(backup)) return;
        foreach (var b in Directory.EnumerateFiles(backup, "*", SearchOption.AllDirectories))
        {
            string dst = Path.Combine(target, Path.GetRelativePath(backup, b));
            try { Directory.CreateDirectory(Path.GetDirectoryName(dst)!); File.Copy(b, dst, overwrite: true); }
            catch (Exception ex) { Log.Write($"Undoing the update: couldn't put back {dst}: {ex.Message}"); }
        }
    }

    static string BackupDir(string folder, string version) =>
        Path.Combine(folder, "backup", "before-update-" + (string.IsNullOrEmpty(version) ? "unknown" : version) + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));

    /// <summary>Installs an app's update: stop, swap, start again if it was running. Returns what to show.</summary>
    public static async Task<string> InstallAppAsync(Hub hub, HubApp app, Entry e)
    {
        string staged = await StageAsync(e, app.FolderDir, app.Name);
        bool wasRunning = app.IsRunning;
        if (wasRunning) await hub.StopForUpdateAsync(app);
        try { await SwapWithRetryAsync(staged, app.Dir, BackupDir(app.FolderDir, app.Version)); }
        finally
        {
            try { Directory.Delete(Path.Combine(app.FolderDir, "update"), recursive: true); } catch { }
            if (wasRunning) await hub.StartAfterUpdateAsync(app);
        }
        Log.Write($"Updated {app.Name} to {Show(e.Version)}");
        app.ReloadInfoIfChanged();
        return $"Updated to {Show(e.Version)}" + (wasRunning ? " and restarted." : ".");
    }

    /// <summary>
    /// Installs an app from the release that isn't installed yet into &lt;apps folder&gt;\&lt;Name&gt;\app. It isn't started.
    /// </summary>
    public static async Task InstallNewAppAsync(Hub hub, Entry e)
    {
        string folder = Path.Combine(hub.AppsFolder, e.Name), app = Path.Combine(folder, "app");
        if (File.Exists(Path.Combine(app, e.Name + ".exe"))) return; // already there
        Directory.CreateDirectory(folder);
        string staged = await StageAsync(e, folder, e.Name);
        try
        {
            if (Directory.Exists(app)) Swap(staged, app, BackupDir(folder, "")); // a leftover app\ (e.g. only its config)
            else Directory.Move(staged, app);
        }
        finally { try { Directory.Delete(Path.Combine(folder, "update"), recursive: true); } catch { } }
        Log.Write($"Installed {e.Name} {Show(e.Version)}");
    }

    // ---- Flux itself ----

    public static string FluxExe => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Flux.exe");

    public static string FluxVersion =>
        (Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "").Split('+')[0];

    /// <summary>Installs Flux's update and starts the new Flux (which waits for this one to exit). The caller exits.</summary>
    public static async Task InstallFluxAsync(Entry e)
    {
        string dir = Path.GetDirectoryName(FluxExe)!;
        string staged = await StageAsync(e, dir, "Flux");
        try { Swap(staged, dir, BackupDir(dir, FluxVersion), renameRunning: FluxExe); }
        finally { try { Directory.Delete(Path.Combine(dir, "update"), recursive: true); } catch { } }
        Log.Write($"Updated Flux to {Show(e.Version)}; restarting");
        Process.Start(new ProcessStartInfo(FluxExe, "--after-update") { UseShellExecute = false, WorkingDirectory = dir })?.Dispose();
    }

    /// <summary>On start: remove the exe a self-update left behind.</summary>
    public static void CleanUpOld()
    {
        string old = FluxExe + ".old";
        for (int i = 0; i < 20 && File.Exists(old); i++)
        {
            try { File.Delete(old); }
            catch { System.Threading.Thread.Sleep(250); } // the old Flux is still exiting
        }
    }
}

/// <summary>Encrypts a value for the current Windows user (DPAPI), so settings.json never holds it in the clear.</summary>
static class Secret
{
    public static string? Protect(string? plain)
    {
        if (string.IsNullOrEmpty(plain)) return null;
        var bytes = ProtectedData.Protect(System.Text.Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(bytes);
    }

    public static string? Unprotect(string? stored)
    {
        if (string.IsNullOrEmpty(stored)) return null;
        try { return System.Text.Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored), null, DataProtectionScope.CurrentUser)); }
        catch { return null; }
    }
}

public sealed class UpdateException : Exception
{
    public UpdateException(string message) : base(message) { }
}
