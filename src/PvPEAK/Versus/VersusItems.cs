using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Zorro.Core;

namespace PvPEAK.Versus;

public enum VersusItemKind
{
    None = 0,
    Scissors = 1,
    DefectivePiton = 2,
    Magnifier = 3,
    Incense = 4,
    CampfireTrap = 5,
    Relic = 6,
    Shortcut = 7,
    DuelGun = 8,
    PathGuide = 9,
    PrankGun = 10,
    Trapdoor = 11,
    Boulder = 12,
    Pickaxe = 13,
}

// Versus items are vanilla items tagged with a custom key in their instance data.
// The game serializes unknown keys as-is, so the tag travels with inventories, backpacks and drops.
public static class VersusItems
{
    public const DataEntryKey KindKey = (DataEntryKey)201;
    public const DataEntryKey UsesKey = (DataEntryKey)202;
    public const int ScissorsUses = 2;
    public const int PathGuideUses = 3;
    public const int PickaxeUses = 6;

    static readonly Dictionary<VersusItemKind, ushort> baseItems = new();

    public static string DisplayName(VersusItemKind kind) => kind switch
    {
        VersusItemKind.Scissors => "Ciseaux",
        VersusItemKind.DefectivePiton => "Piton défectueux",
        VersusItemKind.Magnifier => "Loupe",
        VersusItemKind.Incense => "Encens du retour",
        VersusItemKind.CampfireTrap => "Piège de feu",
        VersusItemKind.Relic => "Relique",
        VersusItemKind.Shortcut => "Raccourci",
        VersusItemKind.DuelGun => "Pistolet de duel",
        VersusItemKind.PathGuide => "Œil du guide",
        VersusItemKind.PrankGun => "Pistolet farceur",
        VersusItemKind.Trapdoor => "Trappe de branches",
        VersusItemKind.Boulder => "Rocher à poser",
        VersusItemKind.Pickaxe => "Pioche",
        _ => "",
    };

    public static string Description(VersusItemKind kind) => kind switch
    {
        VersusItemKind.Scissors => "Vise une corde ancrée : clic gauche maintenu = entailler (3 s, elle lâchera sous un adversaire), clic droit maintenu = couper (2 s).",
        VersusItemKind.DefectivePiton => "Se plante comme un piton. Craque puis casse sous le poids d'un adversaire.",
        VersusItemKind.Magnifier => "Tenue en main : révèle cordes sabotées, pitons défectueux et feux piégés. Dans l'inventaire : désamorce les pièges de feu.",
        VersusItemKind.Incense => "Maintenir [clic gauche] 10 s : ranime un joueur mort à l'endroit de sa mort.",
        VersusItemKind.CampfireTrap => "[Clic gauche] près d'un feu : le piège pour l'équipe adverse.",
        VersusItemKind.Relic => "Rapporte-la à un feu de camp : +2 pts. On peut te la voler.",
        // The way back stays a surprise: that's the joke.
        VersusItemKind.Shortcut => "[Clic gauche], les pieds sur terre : te téléporte au prochain feu de camp. Usage unique.",
        VersusItemKind.DuelGun => "[Clic gauche] : tirer. Ne sert que pendant un duel, et disparaît à la fin.",
        VersusItemKind.PrankGun => "[Clic gauche], les pieds au sol : 3 tirs, chacun bouchon (une poussée à distance) ou glu (5 s collé). Pas près des feux.",
        VersusItemKind.PathGuide => "Très rare. [Clic gauche] : montre 5 secondes le début du chemin le plus simple vers le prochain feu. 3 utilisations.",
        VersusItemKind.Trapdoor => "[Clic gauche] : pose devant toi un plancher de branches, au sol ou au-dessus d'un vide. Il tient pour ton équipe et cède sous un adversaire.",
        VersusItemKind.Boulder => "[Clic gauche] : fait tomber devant toi un gros rocher pour barrer le passage. Il s'effrite au bout de 4 minutes, ou saute à la dynamite.",
        VersusItemKind.Pickaxe => "[Clic gauche] face à une paroi : taille une marche où poser le pied. 6 marches.",
        _ => "",
    };

    // Defective pitons keep the vanilla look on purpose: only the magnifier gives them away.
    public static Color? Tint(VersusItemKind kind) => kind switch
    {
        VersusItemKind.Scissors => new Color(0.95f, 0.2f, 0.2f),
        VersusItemKind.Magnifier => new Color(1f, 0.85f, 0.2f),
        VersusItemKind.Incense => new Color(0.65f, 0.3f, 1f),
        VersusItemKind.CampfireTrap => new Color(1f, 0.5f, 0.1f),
        VersusItemKind.Relic => new Color(0.2f, 1f, 0.9f),
        VersusItemKind.Shortcut => new Color(1f, 0.4f, 0.8f),
        VersusItemKind.DuelGun => new Color(0.9f, 0.1f, 0.1f),
        VersusItemKind.PathGuide => new Color(0.55f, 0.95f, 1f),
        VersusItemKind.Boulder => new Color(0.55f, 0.5f, 0.45f),
        VersusItemKind.Pickaxe => new Color(0.75f, 0.75f, 0.8f),
        _ => null,
    };

    static bool loggedItemNames;

    public static void LogItemNamesOnce()
    {
        if (loggedItemNames) { return; }
        loggedItemNames = true;
        string names = string.Join(", ", SingletonAsset<ItemDatabase>.Instance.itemLookup.OrderBy(e => e.Key).Where(e => e.Value != null).Select(e => $"{e.Key}:{e.Value.name}"));
        Plugin.Logger.LogInfo($"PEAK Versus item list: {names}");
    }

    public static VersusItemKind GetKind(ItemInstanceData? data)
    {
        if (data != null && data.TryGetDataEntry<IntItemData>(KindKey, out var value))
        {
            return (VersusItemKind)value.Value;
        }
        return VersusItemKind.None;
    }

    public static VersusItemKind GetKind(Item? item) => item == null ? VersusItemKind.None : GetKind(item.data);

    public static VersusItemKind HeldKind(Character character)
    {
        return character != null && character.data != null ? GetKind(character.data.currentItem) : VersusItemKind.None;
    }

    public static bool HasInInventory(Character character, VersusItemKind kind)
    {
        Player player = character.player;
        if (player == null) { return false; }
        foreach (ItemSlot slot in player.itemSlots)
        {
            if (!slot.IsEmpty() && GetKind(slot.data) == kind) { return true; }
        }
        return HeldKind(character) == kind;
    }

    public static bool HasNoVanillaUse(VersusItemKind kind)
    {
        return kind == VersusItemKind.Scissors || kind == VersusItemKind.Incense || kind == VersusItemKind.CampfireTrap || kind == VersusItemKind.Relic || kind == VersusItemKind.Shortcut || kind == VersusItemKind.DuelGun || kind == VersusItemKind.PathGuide || kind == VersusItemKind.PrankGun
            || kind == VersusItemKind.Trapdoor || kind == VersusItemKind.Boulder || kind == VersusItemKind.Pickaxe;
    }

    public static bool HasBingBong(Character character)
    {
        Player player = character.player;
        if (player == null) { return false; }
        foreach (ItemSlot slot in player.itemSlots)
        {
            if (!slot.IsEmpty() && slot.prefab != null && slot.prefab.itemTags.HasFlag(Item.ItemTags.BingBong)) { return true; }
        }
        Item held = character.data.currentItem;
        return held != null && held.itemTags.HasFlag(Item.ItemTags.BingBong);
    }

    public static ItemInstanceData CreateData(VersusItemKind kind)
    {
        ItemInstanceData data = new ItemInstanceData(Guid.NewGuid());
        ItemInstanceDataHandler.AddInstanceData(data);
        data.RegisterNewEntry<IntItemData>(KindKey).Value = (int)kind;
        if (kind == VersusItemKind.Scissors)
        {
            data.RegisterNewEntry<IntItemData>(UsesKey).Value = ScissorsUses;
        }
        if (kind == VersusItemKind.PrankGun)
        {
            data.RegisterNewEntry<IntItemData>(UsesKey).Value = VersusGame.PrankGunShots;
        }
        if (kind == VersusItemKind.PathGuide)
        {
            data.RegisterNewEntry<IntItemData>(UsesKey).Value = PathGuideUses;
        }
        if (kind == VersusItemKind.Pickaxe)
        {
            data.RegisterNewEntry<IntItemData>(UsesKey).Value = PickaxeUses;
        }
        return data;
    }

    // Picks the vanilla item each Versus item is built on, by component so it survives item ID changes.
    public static bool TryGetBaseItem(VersusItemKind kind, out ushort itemID)
    {
        if (baseItems.TryGetValue(kind, out itemID)) { return true; }
        LogItemNamesOnce();
        Dictionary<ushort, Item> lookup = SingletonAsset<ItemDatabase>.Instance.itemLookup;
        Func<Item, bool>[] matchers = kind switch
        {
            VersusItemKind.Scissors => [i => i.GetComponentInChildren<CompassPointer>(true) != null, i => i.GetComponent<Action_Guidebook>() != null],
            VersusItemKind.DefectivePiton => [i => i.GetComponent<ClimbingSpikeComponent>() != null],
            VersusItemKind.Magnifier => [i => i.GetComponent<Actions_Binoculars>() != null, i => i.GetComponent<Action_ShowBinocularOverlay>() != null],
            VersusItemKind.Incense => [i => i.GetComponent<Action_LightCandle>() != null, i => i.GetComponent<Action_LightLantern>() != null],
            VersusItemKind.CampfireTrap => [i => i.GetComponent<Action_Guidebook>() != null, i => i.GetComponent<Action_Passport>() != null, i => i.GetComponentInChildren<CompassPointer>(true) != null],
            VersusItemKind.Relic => [i => i.GetComponent<Action_StrangeGem>() != null, i => i.GetComponentInChildren<CompassPointer>(true) != null],
            VersusItemKind.Shortcut => [i => i.GetComponent<Action_WarpToRandomPlayer>() != null, i => i.GetComponentInChildren<CompassPointer>(true) != null],
            // The game's dart blowgun: it already looks like a gun and carries a shot sound.
            // A golden pirate compass: it looks like a treasure.
            VersusItemKind.PathGuide => [i => i.name == "Pirate Compass", i => i.GetComponentInChildren<CompassPointer>(true) != null],
            VersusItemKind.PrankGun => [i => i.GetComponentInChildren<Action_RaycastDart>(true) != null, i => i.GetComponent<Actions_Binoculars>() != null],
            VersusItemKind.DuelGun => [i => i.GetComponentInChildren<Action_RaycastDart>(true) != null, i => i.GetComponent<Actions_Binoculars>() != null],
            // A bundle of firewood, a stone, a rescue hook: what each one is made of.
            VersusItemKind.Trapdoor => [i => i.name == "FireWood", i => i.name.Contains("Wood")],
            VersusItemKind.Boulder => [i => i.name == "Stone", i => i.name.Contains("Stone") || i.name.Contains("Rock")],
            VersusItemKind.Pickaxe => [i => i.name == "RescueHook", i => i.GetComponent<ClimbingSpikeComponent>() != null],
            _ => [],
        };
        foreach (Func<Item, bool> matcher in matchers)
        {
            foreach (KeyValuePair<ushort, Item> entry in lookup.OrderBy(e => e.Key))
            {
                if (entry.Value != null && !(entry.Value is Backpack) && matcher(entry.Value))
                {
                    baseItems[kind] = entry.Key;
                    itemID = entry.Key;
                    Plugin.Logger.LogInfo($"Versus item {kind} uses base item {entry.Value.name} ({entry.Key})");
                    return true;
                }
            }
        }
        Plugin.Logger.LogError($"No base item found for Versus item {kind}");
        itemID = 0;
        return false;
    }

    // Removes one use of the held item, emptying its slot when it runs out. Must run on the holder's client.
    public static void ConsumeHeld(Character character, bool useCharges)
    {
        Item item = character.data.currentItem;
        if (item == null) { return; }
        if (useCharges && item.data.TryGetDataEntry<IntItemData>(UsesKey, out var uses) && uses.Value > 1)
        {
            uses.Value--;
            return;
        }
        Optionable<byte> slot = character.refs.items.currentSelectedSlot;
        if (slot.IsSome)
        {
            character.player.EmptySlot(slot);
            character.refs.items.EquipSlot(Optionable<byte>.None);
        }
    }
}
