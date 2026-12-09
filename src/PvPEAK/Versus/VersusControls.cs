using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;

namespace PvPEAK.Versus;

// The mod's own keys, rebindable in game from the options window (click a key, then press the new one).
// Each is stored in the BepInEx config as an Input System key name, which is a physical position
// (QWERTY names: on AZERTY, "Q" is the key labelled A), or as one of the extra mouse buttons.
public static class VersusControls
{
    public const string MouseMiddle = "MouseMiddle";
    public const string MouseBack = "MouseBack";
    public const string MouseForward = "MouseForward";

    // The key being rebound, or null.
    public static ConfigEntry<string>? Capturing { get; private set; }
    static int captureEndedFrame = -1;
    static readonly Dictionary<string, string> clashCache = new();

    public static IEnumerable<(string label, ConfigEntry<string> entry)> All
    {
        get
        {
            ConfigurationHandler config = Plugin.ConfigurationHandler;
            yield return ("Pousser", config.ConfigPushKey);
            yield return ("Attraper une cheville", config.ConfigAnkleKey);
            yield return ("Boutique et vote", config.ConfigShopKey);
            yield return ("Scores et chronique", config.ConfigChronicleKey);
            yield return ("Options", config.ConfigOptionsKey);
            yield return ("Accepter un duel", config.ConfigDuelAcceptKey);
            yield return ("Refuser un duel", config.ConfigDuelDeclineKey);
            yield return ("S'encorder / se détacher", config.ConfigTetherKey);
            if (config.GodMenuEnabled) { yield return ("Menu de test (hôte)", config.ConfigGodMenuKey); }
        }
    }

    static ButtonControl? Control(string name)
    {
        Mouse mouse = Mouse.current;
        switch (name)
        {
            case MouseMiddle: return mouse?.middleButton;
            case MouseBack: return mouse?.backButton;
            case MouseForward: return mouse?.forwardButton;
        }
        Keyboard keyboard = Keyboard.current;
        if (keyboard == null || !System.Enum.TryParse(name, true, out Key key) || key == Key.None) { return null; }
        try
        {
            return keyboard[key];
        }
        catch (System.ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    public static bool Pressed(string name) => Control(name)?.wasPressedThisFrame ?? false;

    // What the player sees: the label printed on their own keyboard (layout aware).
    public static string Display(string name)
    {
        switch (name)
        {
            case MouseMiddle: return "Clic molette";
            case MouseBack: return "Bouton latéral arrière";
            case MouseForward: return "Bouton latéral avant";
        }
        string label = Control(name)?.displayName ?? "";
        return label == "" ? name : label.ToUpperInvariant();
    }

    static bool Same(string a, string b) => string.Equals(a, b, System.StringComparison.OrdinalIgnoreCase);

    public static void ToggleCapture(ConfigEntry<string> entry) => Capturing = Capturing == entry ? null : entry;

    // Escape pressed to cancel a capture must not also open the pause menu.
    public static bool SwallowPause => Capturing != null || captureEndedFrame == Time.frameCount;

    // Called first thing every frame by VersusLocal. True while a capture runs and on the frame it ends,
    // so the key just pressed does not also trigger its old action.
    public static bool UpdateCapture()
    {
        if (Capturing == null) { return captureEndedFrame == Time.frameCount; }
        ConfigEntry<string> entry = Capturing;
        if (!VersusHud.IsOptionsOpen || (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame))
        {
            EndCapture();
            return true;
        }
        string? pressed = PressedNow();
        if (pressed != null)
        {
            EndCapture();
            Assign(entry, pressed);
        }
        return true;
    }

    static void EndCapture()
    {
        Capturing = null;
        captureEndedFrame = Time.frameCount;
    }

    // Left and right clicks are left out: they click the menu and use items.
    static string? PressedNow()
    {
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null)
        {
            foreach (KeyControl key in keyboard.allKeys)
            {
                if (key != null && key.wasPressedThisFrame && key.keyCode != Key.Escape) { return key.keyCode.ToString(); }
            }
        }
        Mouse mouse = Mouse.current;
        if (mouse != null)
        {
            if (mouse.middleButton.wasPressedThisFrame) { return MouseMiddle; }
            if (mouse.backButton.wasPressedThisFrame) { return MouseBack; }
            if (mouse.forwardButton.wasPressedThisFrame) { return MouseForward; }
        }
        return null;
    }

    static void Assign(ConfigEntry<string> entry, string key)
    {
        string previous = entry.Value;
        if (Same(previous, key)) { return; }
        string label = "";
        foreach ((string otherLabel, ConfigEntry<string> other) in All)
        {
            if (other == entry)
            {
                label = otherLabel;
            }
            else if (Same(other.Value, key))
            {
                // Two Versus actions never share a key: the other one takes the old key.
                other.Value = previous;
                VersusHud.Toast($"« {otherLabel} » passe sur [{Display(previous)}]", 4f);
            }
        }
        entry.Value = key;
        string clash = ClashText(key);
        VersusHud.Toast(clash == ""
            ? $"« {label} » : [{Display(key)}]"
            : $"« {label} » : [{Display(key)}]. Attention, cette touche sert aussi dans PEAK : {clash}", clash == "" ? 3f : 6f);
    }

    public static void ResetDefaults()
    {
        Capturing = null;
        foreach ((string _, ConfigEntry<string> entry) in All) { entry.Value = (string)entry.DefaultValue; }
        VersusHud.Toast("Touches Versus remises par défaut", 3f);
    }

    // The game's actions bound to that key (with the player's own PEAK rebinds), or "".
    public static string ClashText(string name)
    {
        if (clashCache.TryGetValue(name, out string cached)) { return cached; }
        string text = "";
        try
        {
            text = string.Join(", ", GameActionsUsing(name));
        }
        catch (System.Exception e)
        {
            Plugin.Logger.LogWarning($"Could not read the game's key bindings: {e.Message}");
        }
        clashCache[name] = text;
        return text;
    }

    // The player may have changed PEAK's own keys in the pause menu since the last look.
    public static void ForgetClashes() => clashCache.Clear();

    static List<string> GameActionsUsing(string name)
    {
        List<string> result = new();
        ButtonControl? control = Control(name);
        InputActionAsset? actions = InputSystem.actions;
        if (control == null || actions == null) { return result; }
        foreach (InputAction action in actions)
        {
            // Menu navigation (confirm, tabs…) doesn't fire while playing: not a real clash.
            if ((action.actionMap != null && Same(action.actionMap.name, "UI")) || action.name.StartsWith("UI")) { continue; }
            foreach (InputBinding binding in action.bindings)
            {
                string path = binding.effectivePath;
                if (binding.isComposite || string.IsNullOrEmpty(path) || !InputControlPath.Matches(path, control)) { continue; }
                string actionName = GameActionName(action.name);
                if (!result.Contains(actionName)) { result.Add(actionName); }
                break;
            }
        }
        return result;
    }

    static string GameActionName(string action) => action switch
    {
        "Move" or "MoveForward" or "MoveBackward" or "MoveLeft" or "MoveRight" => "se déplacer",
        "Jump" => "sauter",
        "Sprint" or "SprintToggle" => "sprinter",
        "Crouch" or "CrouchToggle" => "s'accroupir",
        "Interact" => "interagir",
        "Drop" => "lâcher l'objet",
        "UsePrimary" => "utiliser",
        "UseSecondary" => "utilisation secondaire",
        "Emote" => "emotes",
        "Ping" => "ping",
        "PushToTalk" => "push-to-talk",
        "Pause" => "pause",
        "Scroll" => "molette",
        "ScrollBackward" or "ScrollForward" => "défiler (jumelles, guide…)",
        "SpectateLeft" or "SpectateRight" => "changer de joueur en spectateur",
        "SelectBackpack" => "sac à dos",
        "UnselectSlot" => "ranger l'objet",
        _ when action.StartsWith("Hotbar") => $"emplacement {action.Substring(6)}",
        _ => action,
    };
}

public class VersusControlsPatches
{
    [HarmonyPatch(typeof(GUIManager), nameof(GUIManager.UpdatePaused))]
    [HarmonyPrefix]
    static void UpdatePausedPrefix()
    {
        if (VersusControls.SwallowPause && Character.localCharacter != null) { Character.localCharacter.input.pauseWasPressed = false; }
    }
}
