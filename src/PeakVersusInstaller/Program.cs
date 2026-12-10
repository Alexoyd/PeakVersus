using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PeakVersusInstaller;

// PEAK Versus launcher: finds PEAK, installs BepInEx and the mod, keeps them up to date from the feed
// (only the files that changed), adds optional modules (Thunderfen) and starts the game.
//
//   PeakVersus-Launcher.exe                    the window: checks the feed at every start; the big button reads
//                                              "METTRE À JOUR" while something is new, then "JOUER"
//   --update-now                               same, after asking for admin rights
//   --screenshot <file.png>                    renders the window without changing anything (for previews)
//   --check <game folder> [log file]           no window: brings that folder up to date and writes a log (tests)
internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        int check = Array.IndexOf(args, "--check");
        if (check >= 0 && check + 1 < args.Length)
        {
            string log = check + 2 < args.Length ? args[check + 2] : Path.Combine(Updater.Home, "check.log");
            return Check(args[check + 1], log).GetAwaiter().GetResult();
        }

        // One window at a time; a freshly self-updated launcher waits for the old one to close.
        using Mutex single = new(false, "PeakVersusLauncher");
        bool updated = args.Contains("--updated");
        if (!single.WaitOne(updated ? TimeSpan.FromSeconds(8) : TimeSpan.Zero)) { return 0; }
        try
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Theme.PreferDarkMode();
            int shot = Array.IndexOf(args, "--screenshot");
            string? screenshot = shot >= 0 && shot + 1 < args.Length ? args[shot + 1] : null;
            // Updates wait for a click on "Mettre à jour", except right after asking for admin rights to finish one.
            Application.Run(new LauncherForm(autoApply: args.Contains("--update-now"), screenshotPath: screenshot));
            return 0;
        }
        finally
        {
            single.ReleaseMutex();
        }
    }

    static async Task<int> Check(string game, string logPath)
    {
        using StreamWriter log = new(logPath, append: false) { AutoFlush = true };
        try
        {
            log.WriteLine($"feed: {Updater.FeedUrl}");
            State state = Updater.LoadState();
            Manifest manifest = await Updater.FetchManifest();
            log.WriteLine($"manifest {manifest.Version}, launcher {manifest.Launcher?.Version}, {manifest.Files.Count} files, {manifest.Packages.Count} packages");
            Plan plan = Updater.MakePlan(manifest, game, state);
            log.WriteLine("plan: " + (plan.Empty ? "nothing to do" : plan.Summary()));
            foreach (FileEntry f in plan.Downloads) { log.WriteLine($"  download {f.Path} ({f.Size} B)"); }
            foreach (string r in plan.Removals) { log.WriteLine($"  remove {r}"); }
            foreach (PackageEntry p in plan.Installs) { log.WriteLine($"  install {p.Id} {p.Version}"); }
            foreach (string u in plan.Uninstalls) { log.WriteLine($"  uninstall {u}"); }
            int last = -1;
            await Updater.Apply(manifest, plan, game, state, new SyncProgress(s =>
            {
                int pct = (int)(s.Fraction * 100);
                if (pct / 10 != last / 10) { log.WriteLine($"  {pct}% {s.Text}"); last = pct; }
            }));
            Plan after = Updater.MakePlan(manifest, game, state);
            log.WriteLine("after: " + (after.Empty ? "up to date" : after.Summary()));
            return after.Empty ? 0 : 2;
        }
        catch (Exception e)
        {
            log.WriteLine("ERROR " + e);
            return 1;
        }
    }

    // Progress<T> posts to a UI thread that does not exist here.
    sealed class SyncProgress : IProgress<Step>
    {
        readonly Action<Step> action;
        public SyncProgress(Action<Step> action) { this.action = action; }
        public void Report(Step value) => action(value);
    }
}
