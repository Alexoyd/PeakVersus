using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace PeakVersusInstaller;

internal readonly struct Step
{
    public readonly string Text;
    public readonly double Fraction;
    public Step(string text, double fraction) { Text = text; Fraction = fraction; }
}

// What has to change in the game folder to match the feed.
internal sealed class Plan
{
    public bool BepInEx;
    public List<FileEntry> Downloads = new();
    public List<string> Removals = new();
    public List<PackageEntry> Installs = new();
    public List<string> Uninstalls = new();
    public long Bytes;

    public bool Empty => !BepInEx && Downloads.Count == 0 && Removals.Count == 0 && Installs.Count == 0 && Uninstalls.Count == 0;

    public string Summary()
    {
        List<string> parts = new();
        if (BepInEx) { parts.Add("BepInEx"); }
        if (Downloads.Count > 0) { parts.Add(Downloads.Count == 1 ? "1 fichier" : $"{Downloads.Count} fichiers"); }
        parts.AddRange(Installs.Select(p => p.Name));
        if (Uninstalls.Count > 0) { parts.Add(Uninstalls.Count == 1 ? "1 module retiré" : $"{Uninstalls.Count} modules retirés"); }
        string size = Bytes > 0 ? $" ({Updater.Megabytes(Bytes)})" : "";
        return string.Join(", ", parts) + size;
    }
}

internal static class Updater
{
    // PEAKVERSUS_HOME lets tests run without touching the real state.
    public static readonly string Home = Environment.GetEnvironmentVariable("PEAKVERSUS_HOME") is { Length: > 0 } home
        ? home
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PeakVersus");
    public static string LauncherPath => Path.Combine(Home, "PeakVersus-Launcher.exe");
    static string CacheDir => Path.Combine(Home, "cache");
    static string StatePath => Path.Combine(Home, "state.json");

    // The feed: a manifest.json kept up to date by tools/publish_update.py on a GitHub release named "feed".
    // To use another server (a VPS), put its manifest URL in %LOCALAPPDATA%\PeakVersus\feed.txt.
    const string DefaultFeed = "https://github.com/Alexoyd/PeakVersus/releases/download/feed/manifest.json";
    const string BepInExFallback = "https://thunderstore.io/package/download/BepInEx/BepInExPack_PEAK/5.4.75301/";
    public const string ModPath = "BepInEx/plugins/PeakVersus/com.github.Alexoyd.PeakVersus.dll";

    public static string FeedUrl
    {
        get
        {
            string? env = Environment.GetEnvironmentVariable("PEAKVERSUS_FEED");
            if (!string.IsNullOrWhiteSpace(env)) { return env!.Trim(); }
            string file = Path.Combine(Home, "feed.txt");
            if (File.Exists(file))
            {
                string url = File.ReadAllText(file).Trim();
                if (url.Length > 0) { return url; }
            }
            return DefaultFeed;
        }
    }

    public static string LauncherVersion
    {
        get
        {
            Version v = typeof(Updater).Assembly.GetName().Version;
            return $"{v.Major}.{v.Minor}.{v.Build}";
        }
    }

    public static string? InstalledModVersion(string? game)
    {
        if (game == null) { return null; }
        string dll = Full(game, ModPath);
        if (!File.Exists(dll)) { return null; }
        string? v = FileVersionInfo.GetVersionInfo(dll).FileVersion;
        if (string.IsNullOrEmpty(v)) { return "?"; }
        string[] parts = v!.Split('.');
        return string.Join(".", parts.Take(3));
    }

    public static string Megabytes(long bytes) => bytes < 1024 * 1024 ? $"{Math.Max(1, bytes / 1024)} Ko" : $"{bytes / 1024.0 / 1024.0:0.#} Mo";

    // ---------- state ----------

    public static State LoadState()
    {
        try
        {
            if (File.Exists(StatePath)) { return Json.Read<State>(File.ReadAllBytes(StatePath)).Fix(); }
        }
        catch
        {
            // A damaged state only means the launcher re-checks everything.
        }
        return new State();
    }

    public static void SaveState(State state)
    {
        Directory.CreateDirectory(Home);
        File.WriteAllText(StatePath, Json.Write(state));
    }

    // ---------- feed ----------

    static WebClient NewClient()
    {
        WebClient client = new();
        client.Headers[HttpRequestHeader.UserAgent] = "PeakVersus-Launcher/" + LauncherVersion;
        return client;
    }

    public static async Task<Manifest> FetchManifest()
    {
        string url = FeedUrl;
        Uri uri = new(url.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? url + "?t=" + DateTime.UtcNow.Ticks : url);
        using WebClient client = NewClient();
        Task<byte[]> download = client.DownloadDataTaskAsync(uri);
        if (await Task.WhenAny(download, Task.Delay(TimeSpan.FromSeconds(20))) != download)
        {
            client.CancelAsync();
            throw new TimeoutException("Le serveur de mises à jour ne répond pas.");
        }
        return Json.Read<Manifest>(await download).Fix();
    }

    // ---------- plan ----------

    public static bool Wanted(State state, PackageEntry package, string game)
    {
        if (state.Wanted.TryGetValue(package.Id, out bool wanted)) { return wanted; }
        // Installed by hand before the launcher knew about it: keep it.
        if (package.Detect.Length > 0 && File.Exists(Full(game, package.Detect))) { return true; }
        return package.Default;
    }

    public static Plan MakePlan(Manifest manifest, string game, State state)
    {
        Plan plan = new() { BepInEx = !File.Exists(Path.Combine(game, "BepInEx", "core", "BepInEx.dll")) };
        foreach (FileEntry file in manifest.Files)
        {
            string full = Full(game, file.Path);
            if (!File.Exists(full) || !Sha256(full).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                plan.Downloads.Add(file);
                plan.Bytes += file.Size;
            }
        }
        HashSet<string> keep = new(manifest.Files.Select(f => Normal(f.Path)), StringComparer.OrdinalIgnoreCase);
        plan.Removals.AddRange(state.Files.Where(old => !keep.Contains(Normal(old)) && File.Exists(Full(game, old))));
        foreach (PackageEntry package in manifest.Packages)
        {
            bool wanted = Wanted(state, package, game);
            state.Packages.TryGetValue(package.Id, out InstalledPackage? have);
            bool missing = have != null && have.Files.Any(f => !File.Exists(Full(game, f)));
            if (wanted && (have == null || have.Version != package.Version || missing))
            {
                plan.Installs.Add(package);
                plan.Bytes += package.Size;
            }
            if (!wanted && have != null) { plan.Uninstalls.Add(package.Id); }
        }
        plan.Uninstalls.AddRange(state.Packages.Keys.Where(id => manifest.Packages.All(p => p.Id != id)));
        return plan;
    }

    // ---------- apply ----------

    public static async Task Apply(Manifest manifest, Plan plan, string game, State state, IProgress<Step> progress)
    {
        if (GameLocator.GameRunning()) { throw new InvalidOperationException("PEAK est lancé : ferme le jeu, la mise à jour reprendra au prochain lancement."); }
        long total = Math.Max(1, plan.Bytes), done = 0;
        void Report(string text, long current) => progress.Report(new Step(text, Math.Min(1.0, (done + current) / (double)total)));

        if (plan.BepInEx)
        {
            string zip = await Download(manifest.BepInEx?.Url ?? BepInExFallback, null, b => Report("Téléchargement de BepInEx (chargeur de mods)…", 0));
            ExtractPrefix(zip, "BepInExPack_PEAK/", game);
            GameLocator.SetModsEnabled(game, true);
        }
        foreach (string old in plan.Removals) { DeleteFile(game, old); }
        foreach (FileEntry file in plan.Downloads)
        {
            string name = Path.GetFileName(file.Path);
            string cached = await Download(file.Url, file.Sha256, b => Report($"Téléchargement de {name}…", b));
            string target = Full(game, file.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(cached, target, overwrite: true);
            done += file.Size;
        }
        state.Files = manifest.Files.Select(f => f.Path).ToList();
        state.Game = game;
        SaveState(state);

        foreach (string id in plan.Uninstalls)
        {
            progress.Report(new Step("Retrait d'un module…", done / (double)total));
            RemovePackage(game, state, id);
            SaveState(state);
        }
        foreach (PackageEntry package in plan.Installs)
        {
            RemovePackage(game, state, package.Id);
            List<string> files = new();
            long partStart = done;
            foreach (PackagePart part in package.Parts)
            {
                string zip = await Download(part.Url, null, b => Report($"Téléchargement de {part.Name}…", done - partStart + b));
                files.AddRange(ExtractMapped(zip, part.Map, game));
                done += new FileInfo(zip).Length;
            }
            done = partStart + package.Size;
            state.Packages[package.Id] = new InstalledPackage { Version = package.Version, Files = files };
            SaveState(state);
        }
        progress.Report(new Step("PEAK Versus est à jour.", 1));
    }

    // The bundled DLL, for a first install without internet.
    public static void InstallEmbedded(string game, State state)
    {
        using Stream? dll = typeof(Updater).Assembly.GetManifestResourceStream("PeakVersus.dll");
        if (dll == null) { throw new InvalidOperationException("Pas d'internet, et ce lanceur n'embarque pas le mod."); }
        string target = Full(game, ModPath);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        using (FileStream file = File.Create(target)) { dll.CopyTo(file); }
        if (!state.Files.Contains(ModPath)) { state.Files.Add(ModPath); }
        state.Game = game;
        SaveState(state);
    }

    public static void Uninstall(string game, State state)
    {
        if (GameLocator.GameRunning()) { throw new InvalidOperationException("Ferme PEAK avant de désinstaller."); }
        foreach (string file in state.Files) { DeleteFile(game, file); }
        DeleteFile(game, ModPath);
        foreach (string id in state.Packages.Keys.ToList()) { RemovePackage(game, state, id); }
        state.Files.Clear();
        SaveState(state);
    }

    static void RemovePackage(string game, State state, string id)
    {
        if (!state.Packages.TryGetValue(id, out InstalledPackage? have)) { return; }
        foreach (string file in have.Files) { DeleteFile(game, file); }
        state.Packages.Remove(id);
    }

    // Deletes a file of ours, then its folders while they are empty (never above BepInEx).
    static void DeleteFile(string game, string relative)
    {
        string full = Full(game, relative);
        if (File.Exists(full)) { File.Delete(full); }
        string stop = Path.GetFullPath(Path.Combine(game, "BepInEx"));
        string? dir = Path.GetDirectoryName(full);
        while (dir != null && dir.Length > stop.Length && dir.StartsWith(stop, StringComparison.OrdinalIgnoreCase)
               && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
        {
            Directory.Delete(dir);
            dir = Path.GetDirectoryName(dir);
        }
    }

    // ---------- downloads ----------

    // Downloads into the cache (kept, so a reinstall needs no download), checking the SHA-256 when known.
    static async Task<string> Download(string url, string? sha256, Action<long> onBytes)
    {
        Directory.CreateDirectory(CacheDir);
        string name = sha256 != null && sha256.Length > 0 ? sha256.ToLowerInvariant() : HashText(url);
        string path = Path.Combine(CacheDir, name);
        if (File.Exists(path) && (sha256 == null || sha256.Length == 0 || Sha256(path).Equals(sha256, StringComparison.OrdinalIgnoreCase)))
        {
            return path;
        }
        string part = path + ".part";
        using (WebClient client = NewClient())
        {
            client.DownloadProgressChanged += (_, e) => onBytes(e.BytesReceived);
            await client.DownloadFileTaskAsync(new Uri(url), part);
        }
        if (sha256 != null && sha256.Length > 0 && !Sha256(part).Equals(sha256, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(part);
            throw new InvalidDataException($"Fichier abîmé pendant le téléchargement ({Path.GetFileName(url)}) : réessaie.");
        }
        if (File.Exists(path)) { File.Delete(path); }
        File.Move(part, path);
        return path;
    }

    static void ExtractPrefix(string zipPath, string prefix, string destination)
    {
        using ZipArchive archive = ZipFile.OpenRead(zipPath);
        foreach (ZipArchiveEntry entry in archive.Entries.Where(e => e.FullName.StartsWith(prefix) && !e.FullName.EndsWith("/")))
        {
            string relative = entry.FullName.Substring(prefix.Length);
            string path = Full(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            entry.ExtractToFile(path, overwrite: true);
        }
    }

    static List<string> ExtractMapped(string zipPath, List<Mapping> map, string game)
    {
        List<string> written = new();
        using ZipArchive archive = ZipFile.OpenRead(zipPath);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            string name = entry.FullName.Replace('\\', '/');
            if (name.EndsWith("/")) { continue; }
            foreach (Mapping m in map)
            {
                string? relative = null;
                if (m.From.EndsWith("/") && name.StartsWith(m.From, StringComparison.OrdinalIgnoreCase)) { relative = m.To + name.Substring(m.From.Length); }
                else if (name.Equals(m.From, StringComparison.OrdinalIgnoreCase)) { relative = m.To; }
                if (relative == null) { continue; }
                string target = Full(game, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, overwrite: true);
                written.Add(relative);
                break;
            }
        }
        return written;
    }

    // A path of the manifest inside the game folder; anything trying to leave it is refused.
    static string Full(string game, string relative)
    {
        string root = Path.GetFullPath(game).TrimEnd('\\') + "\\";
        string full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', '\\')));
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) { throw new InvalidDataException($"Chemin refusé : {relative}"); }
        return full;
    }

    static string Normal(string path) => path.Replace('\\', '/').TrimStart('/');

    public static string Sha256(string path)
    {
        using SHA256 sha = SHA256.Create();
        using FileStream stream = File.OpenRead(path);
        return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
    }

    static string HashText(string text)
    {
        using SHA256 sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(text))).Replace("-", "").ToLowerInvariant().Substring(0, 32);
    }

    // ---------- the launcher itself ----------

    // Puts the launcher in %LOCALAPPDATA%\PeakVersus with a desktop shortcut, so friends keep one icon to click.
    public static void InstallSelf()
    {
        Directory.CreateDirectory(Home);
        string me = Assembly.GetExecutingAssembly().Location;
        string old = LauncherPath + ".old";
        try { if (File.Exists(old)) { File.Delete(old); } } catch { /* still running: next time */ }
        if (!SamePath(me, LauncherPath))
        {
            string? installed = File.Exists(LauncherPath) ? FileVersionInfo.GetVersionInfo(LauncherPath).FileVersion : null;
            if (installed == null || Versions.Compare(installed, LauncherVersion) < 0) { File.Copy(me, LauncherPath, overwrite: true); }
        }
        string shortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "PEAK Versus.lnk");
        if (!File.Exists(shortcut))
        {
            try
            {
                Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType != null)
                {
                    dynamic shell = Activator.CreateInstance(shellType)!;
                    dynamic link = shell.CreateShortcut(shortcut);
                    link.TargetPath = LauncherPath;
                    link.WorkingDirectory = Home;
                    link.IconLocation = LauncherPath + ",0";
                    link.Description = "PEAK Versus : mises à jour et lancement";
                    link.Save();
                }
            }
            catch
            {
                // No shortcut is no big deal: the launcher still works from where it is.
            }
        }
    }

    // Replaces the installed launcher by the feed's newer one and starts it. True: this copy must now close.
    public static async Task<bool> SelfUpdate(Manifest manifest, IProgress<Step> progress)
    {
        FileEntry? launcher = manifest.Launcher;
        if (launcher == null || launcher.Url.Length == 0 || Versions.Compare(launcher.Version, LauncherVersion) <= 0) { return false; }
        string cached = await Download(launcher.Url, launcher.Sha256,
            b => progress.Report(new Step($"Nouvelle version du lanceur ({launcher.Version})…", launcher.Size > 0 ? b / (double)launcher.Size : 0)));
        string me = Assembly.GetExecutingAssembly().Location;
        if (SamePath(me, LauncherPath))
        {
            string old = LauncherPath + ".old";
            if (File.Exists(old)) { File.Delete(old); }
            File.Move(LauncherPath, old); // a running exe can be renamed, not overwritten
        }
        File.Copy(cached, LauncherPath, overwrite: true);
        Process.Start(new ProcessStartInfo(LauncherPath, "--updated") { UseShellExecute = true, WorkingDirectory = Home });
        return true;
    }

    static bool SamePath(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
}
