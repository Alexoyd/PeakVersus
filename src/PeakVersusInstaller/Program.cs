using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PeakVersusInstaller;

// Installs BepInEx and PEAK Versus straight into the game folder, so friends only double-click one exe.
internal static class Program
{
    const string BepInExPackUrl = "https://thunderstore.io/package/download/BepInEx/BepInExPack_PEAK/5.4.2403/";
    const string ModFolder = "PeakVersus";
    const string ModFile = "com.github.Alexoyd.PeakVersus.dll";

    static int Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Console.Title = "PEAK Versus — installation";
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        Console.WriteLine("=== PEAK Versus ===");
        Console.WriteLine();
        try
        {
            string? game = FindGame(out GameStatus status);
            if (game == null)
            {
                game = AskForGameFolder(status);
                if (game == null)
                {
                    // Nothing to install into: the player read the message and pressed Enter to leave.
                    return 1;
                }
                if (!File.Exists(Path.Combine(game, "PEAK.exe")))
                {
                    return Fail("PEAK.exe introuvable dans ce dossier.");
                }
            }
            Console.WriteLine($"PEAK est installé : {game}");
            Console.WriteLine();
            Console.WriteLine("  1. Installer ou mettre à jour PEAK Versus");
            Console.WriteLine("  2. Jouer sans mods (désactiver)");
            Console.WriteLine("  3. Réactiver les mods");
            Console.WriteLine("  4. Désinstaller PEAK Versus");
            Console.Write("Choix [1] : ");
            string choice = Console.ReadLine()?.Trim() ?? "";
            switch (choice)
            {
                case "2": Toggle(game, enable: false); break;
                case "3": Toggle(game, enable: true); break;
                case "4": Uninstall(game); break;
                default: Install(game); break;
            }
            return Done();
        }
        catch (Exception e)
        {
            return Fail(e.Message);
        }
    }

    static void Install(string game)
    {
        if (System.Diagnostics.Process.GetProcessesByName("PEAK").Length > 0)
        {
            throw new InvalidOperationException("PEAK est lancé : ferme le jeu puis relance l'installation.");
        }
        string bepinex = Path.Combine(game, "BepInEx");
        if (!File.Exists(Path.Combine(bepinex, "core", "BepInEx.dll")))
        {
            Console.WriteLine("Téléchargement de BepInEx (chargeur de mods)…");
            string zip = Path.Combine(Path.GetTempPath(), "BepInExPack_PEAK.zip");
            using (WebClient client = new WebClient())
            {
                client.DownloadFile(BepInExPackUrl, zip);
            }
            ExtractFolder(zip, "BepInExPack_PEAK/", game);
            File.Delete(zip);
            Console.WriteLine("BepInEx installé.");
        }
        else
        {
            Console.WriteLine("BepInEx déjà présent.");
        }
        Toggle(game, enable: true, quiet: true);

        string target = Path.Combine(bepinex, "plugins", ModFolder);
        Directory.CreateDirectory(target);
        using (Stream? dll = typeof(Program).Assembly.GetManifestResourceStream("PeakVersus.dll"))
        {
            if (dll == null) { throw new InvalidOperationException("Le mod n'est pas inclus dans cet installeur."); }
            using FileStream file = File.Create(Path.Combine(target, ModFile));
            dll.CopyTo(file);
        }
        Console.WriteLine("PEAK Versus installé.");
        Console.WriteLine();
        Console.WriteLine("Lance PEAK depuis Steam, puis clique sur « Host PEAK Versus » (l'hôte) ou rejoins la partie d'un ami.");
    }

    static void ExtractFolder(string zipPath, string prefix, string destination)
    {
        using ZipArchive archive = ZipFile.OpenRead(zipPath);
        string root = Path.GetFullPath(destination);
        foreach (ZipArchiveEntry entry in archive.Entries.Where(e => e.FullName.StartsWith(prefix)))
        {
            string relative = entry.FullName.Substring(prefix.Length);
            if (relative == "") { continue; }
            string path = Path.GetFullPath(Path.Combine(root, relative));
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) { continue; }
            if (entry.FullName.EndsWith("/"))
            {
                Directory.CreateDirectory(path);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            entry.ExtractToFile(path, overwrite: true);
        }
    }

    // BepInEx loads through winhttp.dll: renaming it switches every mod off without deleting anything.
    static void Toggle(string game, bool enable, bool quiet = false)
    {
        string on = Path.Combine(game, "winhttp.dll");
        string off = Path.Combine(game, "winhttp.dll.off");
        if (enable && File.Exists(off) && !File.Exists(on)) { File.Move(off, on); }
        if (!enable && File.Exists(on)) { File.Move(on, off); }
        if (!quiet) { Console.WriteLine(enable ? "Mods réactivés." : "Mods désactivés : PEAK se lance normalement."); }
    }

    static void Uninstall(string game)
    {
        string target = Path.Combine(game, "BepInEx", "plugins", ModFolder);
        if (Directory.Exists(target)) { Directory.Delete(target, recursive: true); }
        Console.WriteLine("PEAK Versus désinstallé. BepInEx reste en place (option 2 pour jouer sans mods).");
    }

    const string PeakAppId = "3527290";
    const string DefaultSteam = @"C:\Program Files (x86)\Steam";

    enum GameStatus { Found, SteamListsIt, NotInstalled, NoSteam }

    // Looks for PEAK in every Steam library. When it isn't there, tells apart "not installed" from
    // "Steam says it's installed but the folder is elsewhere", using Steam's own records of the game.
    static string? FindGame(out GameStatus status)
    {
        List<string> steamRoots = new();
        string?[] candidates =
        {
            Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string,
            Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string,
            DefaultSteam,
        };
        foreach (string? root in candidates)
        {
            if (root != null && File.Exists(Path.Combine(root, "steam.exe"))) { steamRoots.Add(root.Replace('/', '\\')); }
        }

        List<string> libraries = new(steamRoots) { DefaultSteam };
        foreach (string root in steamRoots)
        {
            string vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdf)) { continue; }
            foreach (Match match in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
            {
                libraries.Add(match.Groups[1].Value.Replace("\\\\", "\\"));
            }
        }

        bool listedBySteam = Registry.GetValue($@"HKEY_CURRENT_USER\Software\Valve\Steam\Apps\{PeakAppId}", "Installed", 0) is int installed && installed == 1;
        foreach (string library in libraries.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string steamapps = Path.Combine(library, "steamapps");
            string folder = "PEAK";
            string manifest = Path.Combine(steamapps, $"appmanifest_{PeakAppId}.acf");
            if (File.Exists(manifest))
            {
                listedBySteam = true;
                Match installDir = Regex.Match(File.ReadAllText(manifest), "\"installdir\"\\s+\"([^\"]+)\"");
                if (installDir.Success) { folder = installDir.Groups[1].Value; }
            }
            string game = Path.Combine(steamapps, "common", folder);
            if (File.Exists(Path.Combine(game, "PEAK.exe")))
            {
                status = GameStatus.Found;
                return game;
            }
        }
        status = listedBySteam ? GameStatus.SteamListsIt : steamRoots.Count == 0 ? GameStatus.NoSteam : GameStatus.NotInstalled;
        return null;
    }

    static readonly string[] NotInstalledJokes =
    {
        "Tu comptais grimper quoi, ton armoire ?",
        "Même Bing Bong est parti sans toi.",
        "Sans montagne, le Versus se résume à vous pousser dans le salon.",
        "Tes coéquipiers t'attendent au feu de camp. Ça risque d'être long.",
        "Impossible de couper la corde d'une montagne qui n'existe pas.",
    };

    // Returns the folder the player typed, or null if they just pressed Enter.
    static string? AskForGameFolder(GameStatus status)
    {
        if (status == GameStatus.SteamListsIt)
        {
            Console.WriteLine("Steam dit que PEAK est installé, mais je ne trouve pas son dossier.");
        }
        else
        {
            if (status == GameStatus.NoSteam)
            {
                Console.WriteLine("PEAK n'est pas installé sur ce PC. Steam non plus, d'ailleurs.");
                Console.WriteLine("On reprend depuis le camp de base : installe Steam, puis PEAK, puis relance-moi.");
            }
            else
            {
                Console.WriteLine("PEAK n'est pas installé sur ce PC.");
                Console.WriteLine(NotInstalledJokes[new Random().Next(NotInstalledJokes.Length)]);
                Console.WriteLine("Installe PEAK depuis Steam, puis relance-moi.");
            }
            Console.WriteLine();
            Console.WriteLine("PEAK est quand même installé ailleurs ? Colle le chemin de son dossier. Sinon, appuie sur Entrée pour fermer.");
        }
        Console.Write("Dossier de PEAK (celui qui contient PEAK.exe) : ");
        string? folder = Console.ReadLine()?.Trim().Trim('"');
        return string.IsNullOrEmpty(folder) ? null : folder;
    }

    static int Done()
    {
        Console.WriteLine();
        Console.WriteLine("Terminé. Appuie sur Entrée pour fermer.");
        Console.ReadLine();
        return 0;
    }

    static int Fail(string message)
    {
        Console.WriteLine();
        Console.WriteLine($"Erreur : {message}");
        Console.WriteLine("Appuie sur Entrée pour fermer.");
        Console.ReadLine();
        return 1;
    }
}
