using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace PeakVersusInstaller;

// Fields filled by the JSON reader, never by code.
#pragma warning disable CS0649

// What the update feed publishes (manifest.json, written by tools/publish_update.py) and what this PC has installed.
// DataContract members are left null when absent from the JSON: Fix() puts empty lists back.

[DataContract]
internal sealed class Manifest
{
    [DataMember(Name = "version")] public string Version = "";
    [DataMember(Name = "published")] public string Published = "";
    [DataMember(Name = "launcher")] public FileEntry? Launcher;
    [DataMember(Name = "bepinex")] public PackagePart? BepInEx;
    [DataMember(Name = "files")] public List<FileEntry> Files = new();
    [DataMember(Name = "packages")] public List<PackageEntry> Packages = new();
    [DataMember(Name = "changelog")] public List<ChangelogEntry> Changelog = new();

    public Manifest Fix()
    {
        Files ??= new();
        Packages ??= new();
        Changelog ??= new();
        foreach (PackageEntry package in Packages) { package.Parts ??= new(); }
        return this;
    }
}

// A file of the mod: where it goes in the game folder, where to get it, and its SHA-256 to know if it changed.
[DataContract]
internal sealed class FileEntry
{
    [DataMember(Name = "path")] public string Path = "";
    [DataMember(Name = "url")] public string Url = "";
    [DataMember(Name = "sha256")] public string Sha256 = "";
    [DataMember(Name = "size")] public long Size;
    [DataMember(Name = "version")] public string Version = "";
}

// Another author's mod, downloaded from its own page (Thunderstore) and unpacked into the game folder.
[DataContract]
internal sealed class PackageEntry
{
    [DataMember(Name = "id")] public string Id = "";
    [DataMember(Name = "name")] public string Name = "";
    [DataMember(Name = "description")] public string Description = "";
    [DataMember(Name = "note")] public string Note = "";
    [DataMember(Name = "version")] public string Version = "";
    [DataMember(Name = "default")] public bool Default;
    [DataMember(Name = "detect")] public string Detect = "";
    [DataMember(Name = "size")] public long Size;
    [DataMember(Name = "parts")] public List<PackagePart> Parts = new();
}

[DataContract]
internal sealed class PackagePart
{
    [DataMember(Name = "name")] public string Name = "";
    [DataMember(Name = "url")] public string Url = "";
    // "from" ending with "/" maps a whole folder of the archive, otherwise a single file.
    [DataMember(Name = "map")] public List<Mapping> Map = new();
}

[DataContract]
internal sealed class Mapping
{
    [DataMember(Name = "from")] public string From = "";
    [DataMember(Name = "to")] public string To = "";
}

[DataContract]
internal sealed class ChangelogEntry
{
    [DataMember(Name = "version")] public string Version = "";
    [DataMember(Name = "intro")] public string Intro = "";
    [DataMember(Name = "notes")] public List<string> Notes = new();
}

// %LOCALAPPDATA%\PeakVersus\state.json: what the launcher put into the game, to update or remove it cleanly.
[DataContract]
internal sealed class State
{
    [DataMember(Name = "game")] public string Game = "";
    [DataMember(Name = "files")] public List<string> Files = new();
    [DataMember(Name = "packages")] public Dictionary<string, InstalledPackage> Packages = new();
    [DataMember(Name = "wanted")] public Dictionary<string, bool> Wanted = new();

    public State Fix()
    {
        Files ??= new();
        Packages ??= new();
        Wanted ??= new();
        foreach (InstalledPackage package in Packages.Values) { package.Files ??= new(); }
        return this;
    }
}

[DataContract]
internal sealed class InstalledPackage
{
    [DataMember(Name = "version")] public string Version = "";
    [DataMember(Name = "files")] public List<string> Files = new();
}

internal static class Json
{
    static readonly DataContractJsonSerializerSettings Settings = new() { UseSimpleDictionaryFormat = true };

    public static T Read<T>(byte[] data)
    {
        DataContractJsonSerializer serializer = new(typeof(T), Settings);
        int start = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF ? 3 : 0; // a file saved by Notepad starts with a BOM
        using MemoryStream stream = new(data, start, data.Length - start);
        return (T)serializer.ReadObject(stream);
    }

    public static string Write<T>(T value)
    {
        DataContractJsonSerializer serializer = new(typeof(T), Settings);
        using MemoryStream stream = new();
        serializer.WriteObject(stream, value);
        return Encoding.UTF8.GetString(stream.ToArray());
    }
}

internal static class Versions
{
    // "0.2.0", "2.0.1" or "1.0.7+pll5.9.10": compares the numeric part only.
    public static int Compare(string a, string b)
    {
        Version? va = Parse(a), vb = Parse(b);
        if (va == null || vb == null) { return string.CompareOrdinal(a, b); }
        return va.CompareTo(vb);
    }

    // Major.minor.patch only, so "2.0.0" and the file version "2.0.0.0" are equal.
    static Version? Parse(string text)
    {
        string[] parts = text.Split('+', '-', ' ')[0].Split('.');
        int[] n = new int[3];
        for (int i = 0; i < 3; i++)
        {
            if (i < parts.Length && !int.TryParse(parts[i], out n[i])) { return null; }
        }
        return new Version(n[0], n[1], n[2]);
    }
}
