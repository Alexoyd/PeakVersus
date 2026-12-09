using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PeakVersusInstaller;

internal enum GameStatus { Found, SteamListsIt, NotInstalled, NoSteam }

internal static class GameLocator
{
    public const string PeakAppId = "3527290";
    const string DefaultSteam = @"C:\Program Files (x86)\Steam";

    // Looks for PEAK in every Steam library. When it isn't there, tells apart "not installed" from
    // "Steam says it's installed but the folder is elsewhere", using Steam's own records of the game.
    public static string? FindGame(out GameStatus status)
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
            if (IsGameFolder(game))
            {
                status = GameStatus.Found;
                return game;
            }
        }
        status = listedBySteam ? GameStatus.SteamListsIt : steamRoots.Count == 0 ? GameStatus.NoSteam : GameStatus.NotInstalled;
        return null;
    }

    public static bool IsGameFolder(string? folder) => folder != null && File.Exists(Path.Combine(folder, "PEAK.exe"));

    static readonly string[] NotInstalledJokes =
    {
        "Tu comptais grimper quoi, ton armoire ?",
        "Même Bing Bong est parti sans toi.",
        "Sans montagne, le Versus se résume à vous pousser dans le salon.",
        "Tes coéquipiers t'attendent au feu de camp. Ça risque d'être long.",
        "Impossible de couper la corde d'une montagne qui n'existe pas.",
    };

    public static string Explain(GameStatus status) => status switch
    {
        GameStatus.SteamListsIt => "Steam dit que PEAK est installé, mais je ne trouve pas son dossier. Indique-le avec « Choisir le dossier ».",
        GameStatus.NoSteam => "PEAK n'est pas installé sur ce PC. Steam non plus, d'ailleurs. On reprend depuis le camp de base : Steam, puis PEAK, puis relance-moi.",
        GameStatus.NotInstalled => "PEAK n'est pas installé sur ce PC. " + NotInstalledJokes[new Random().Next(NotInstalledJokes.Length)] + " Installe-le depuis Steam, puis relance-moi.",
        _ => "",
    };

    // BepInEx loads through winhttp.dll: renaming it switches every mod off without deleting anything.
    public static bool ModsEnabled(string game) => File.Exists(Path.Combine(game, "winhttp.dll"));

    public static void SetModsEnabled(string game, bool enable)
    {
        string on = Path.Combine(game, "winhttp.dll");
        string off = Path.Combine(game, "winhttp.dll.off");
        if (enable && File.Exists(off) && !File.Exists(on)) { File.Move(off, on); }
        if (!enable && File.Exists(on)) { File.Move(on, off); }
    }

    public static bool GameRunning() => System.Diagnostics.Process.GetProcessesByName("PEAK").Length > 0;
}
