using System.Collections.Generic;
using System.Linq;
using Photon.Pun;
using UnityEngine;
using Zorro.Core;

namespace PvPEAK.Versus;

// Plain IMGUI overlay: toasts, points HUD, shop, chronicle and the god menu used for solo testing.
public class VersusHud : MonoBehaviour
{
    static VersusHud? instance;

    readonly List<(string text, float until)> toasts = new();
    bool shopOpen;
    bool godOpen;
    bool chronicleOpen;
    bool optionsOpen;
    bool duelOpen;
    Rect duelRect = new(440, 160, 380, 260);
    Rect optionsRect = new(440, 80, 460, 380);
    int optionsTab;
    static readonly string[] OptionsTabs = { "Partie", "Fonctionnalités", "Mes touches" };
    bool infiniteStamina;
    string vanillaFilter = "";
    Vector2 godScroll;
    Vector2 chronicleScroll;
    Rect shopRect = new(40, 160, 380, 460);
    Rect godRect = new(440, 80, 460, 640);
    Rect chronicleRect = new(920, 80, 520, 600);
    GUIStyle? toastStyle;
    GUIStyle? boxStyle;
    GUIStyle? labelStyle;
    GUIStyle? headStyle;
    GUIStyle? versionStyle;
    GUIStyle? bannerStyle;

    void Awake() => instance = this;

    public static void Toast(string text, float duration)
    {
        if (instance == null) { return; }
        instance.toasts.RemoveAll(t => t.text == text);
        instance.toasts.Add((text, Time.time + duration));
        if (instance.toasts.Count > 6) { instance.toasts.RemoveAt(0); }
    }

    public static void ToggleShop()
    {
        if (instance == null) { return; }
        Character me = Character.localCharacter;
        if (instance.duelOpen)
        {
            instance.duelOpen = false;
            return;
        }
        if (!instance.shopOpen && VersusGame.DuelRunning)
        {
            Toast("Pas de boutique pendant un duel", 2f);
            return;
        }
        // In the duel arena the same key opens the challenge window.
        ArenaRecord? arena = VersusGame.State.arena;
        if (!instance.shopOpen && me != null && arena != null && VersusGame.InArena(me.Center))
        {
            if (arena.used) { Toast("Cette arène a déjà servi : rendez-vous à la prochaine", 2f); }
            else if (VersusGame.State.duel.phase != DuelPhase.None) { Toast("Un défi est déjà en cours", 2f); }
            else { instance.duelOpen = true; }
            return;
        }
        if (!instance.shopOpen && VersusLocal.Visiting)
        {
            Toast("La boutique est fermée aux touristes", 2f);
            return;
        }
        if (!instance.shopOpen && (me == null || !VersusLocal.NearCampfire(me.Center)))
        {
            Toast("La boutique n'est ouverte qu'aux feux de camp", 2f);
            return;
        }
        instance.shopOpen = !instance.shopOpen;
    }

    public static void ToggleGod()
    {
        if (instance == null || !Plugin.ConfigurationHandler.GodMenuEnabled) { return; }
        instance.godOpen = !instance.godOpen;
    }

    public static void ToggleOptions()
    {
        if (instance == null) { return; }
        instance.optionsOpen = !instance.optionsOpen;
        if (instance.optionsOpen) { VersusControls.ForgetClashes(); }
    }

    public static bool IsOptionsOpen => instance != null && instance.optionsOpen;

    static string KeyLabel(BepInEx.Configuration.ConfigEntry<string> entry) => VersusControls.Display(entry.Value);

    public static void ToggleChronicle()
    {
        if (instance == null) { return; }
        instance.chronicleOpen = !instance.chronicleOpen;
    }

    bool AnyWindowOpen => shopOpen || godOpen || chronicleOpen || optionsOpen || duelOpen;
    public static bool IsAnyWindowOpen => instance != null && instance.AnyWindowOpen;

    void Update()
    {
        toasts.RemoveAll(t => Time.time > t.until);
        Character me = Character.localCharacter;
        if (shopOpen && (me == null || !VersusLocal.NearCampfire(me.Center))) { shopOpen = false; }
        if (infiniteStamina && PhotonNetwork.IsMasterClient && me != null && !me.data.dead) { me.AddStamina(1f); }
        if (VersusGame.State.finished) { chronicleOpen = true; }
    }

    void EnsureStyles()
    {
        if (toastStyle != null) { return; }
        toastStyle = new GUIStyle(GUI.skin.label) { fontSize = 22, alignment = TextAnchor.MiddleCenter, richText = true, wordWrap = true };
        toastStyle.normal.textColor = new Color(1f, 0.95f, 0.8f);
        boxStyle = new GUIStyle(GUI.skin.box) { alignment = TextAnchor.UpperLeft, richText = true, fontSize = 15, wordWrap = true };
        boxStyle.normal.textColor = Color.white;
        labelStyle = new GUIStyle(GUI.skin.label) { richText = true, fontSize = 14, wordWrap = true };
        headStyle = new GUIStyle(GUI.skin.label) { fontSize = 18, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, richText = true };
        headStyle.normal.textColor = new Color(1f, 0.3f, 0.25f);
        versionStyle = new GUIStyle(GUI.skin.label) { fontSize = 13, alignment = TextAnchor.LowerRight };
        versionStyle.normal.textColor = new Color(1f, 1f, 1f, 0.6f);
        bannerStyle = new GUIStyle(GUI.skin.label) { fontSize = 30, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, richText = true };
        bannerStyle.normal.textColor = new Color(1f, 0.85f, 0.75f);
    }

    void OnGUI()
    {
        EnsureStyles();
        VersusPathGuide.DrawOverlay();
        DrawToasts();
        // Always on screen, menus included: everyone can check they run the same version.
        GUI.Label(new Rect(Screen.width - 310f, Screen.height - 28f, 300f, 22f), $"PEAK Versus {Plugin.Version}", versionStyle);
        if (godOpen) { godRect = GUILayout.Window(98401, godRect, DrawGod, "PEAK Versus — menu de test"); }
        if (optionsOpen) { optionsRect = GUILayout.Window(98404, optionsRect, DrawOptions, $"PEAK Versus {Plugin.Version} — options et touches"); }
        if (VersusGame.Active && (VersusLocal.InAirport || (VersusLocal.SecondsSinceRunStart >= 0f && VersusLocal.SecondsSinceRunStart < 40f)))
        {
            DrawTeamRoster();
        }

        Character me = Character.localCharacter;
        if (me == null || !VersusGame.Active) { return; }

        DrawHud(me);
        DrawWorldLabels(me);
        DrawArenaMarker(me);
        VersusPrank.DrawGlueLabels(me, headStyle!);
        DrawTowerMarker(me);
        DrawDuelBanner(me);
        if (duelOpen)
        {
            if (VersusGame.State.duel.phase != DuelPhase.None || !VersusGame.InArena(me.Center)) { duelOpen = false; }
            else { duelRect = GUILayout.Window(98405, duelRect, DrawDuelWindow, "Défier en duel"); }
        }
        if (shopOpen) { shopRect = GUILayout.Window(98402, shopRect, DrawShop, "Boutique du feu de camp"); }
        if (chronicleOpen) { chronicleRect = GUILayout.Window(98403, chronicleRect, DrawChronicle, "Scores et chronique"); }
    }

    void DrawToasts()
    {
        float y = 90f;
        foreach ((string text, float _) in toasts)
        {
            Rect rect = new(Screen.width / 2f - 450f, y, 900f, 34f);
            GUI.color = new Color(0f, 0f, 0f, 0.55f);
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.Label(rect, text, toastStyle);
            y += 38f;
        }
    }

    void DrawHud(Character me)
    {
        VersusState state = VersusGame.State;
        string user = VersusGame.LocalUser;
        string team = VersusGame.TeamKey(me);
        List<string> lines = new()
        {
            $"<b>PEAK Versus</b>  {VersusGame.TeamName(team)}",
            $"Tes points : <b>{state.Wallet(user)}</b>   Cagnotte d'équipe : <b>{state.Pot(team)}</b>",
            $"Biome : {VersusGame.ModifierName(state.modifier)}",
        };
        if (state.hazardMode != HazardMode.Vanilla) { lines.Add(state.hazardMode == HazardMode.Rising ? "<color=#ff7744>Danger : il monte (accéléré)</color>" : "<color=#88ccff>Danger : figé</color>"); }
        if (state.voteCampfire >= 0)
        {
            string myVote = state.votes.TryGetValue(user, out bool yes) ? (yes ? "tu as voté OUI" : "tu as voté NON") : $"vote à la boutique [{KeyLabel(Plugin.ConfigurationHandler.ConfigShopKey)}]";
            lines.Add($"<color=#ffee55>VOTE en cours ({System.Math.Max(0, state.voteDeadline - VersusGame.Now):0} s) : {myVote}</color>");
        }
        float truce = VersusLocal.StartTruceLeft;
        if (truce > 0f) { lines.Add($"<color=#88ff88>Trêve de départ : {truce:0} s</color>"); }
        if (VersusLocal.WaitingAtFire)
        {
            lines.Add($"<color=#88ff88>Feu éteint : il s'allume quand tous les joueurs vivants sont là.{(VersusLocal.LocalFireFrozen ? "" : " Pas de faim en attendant.")}</color>");
        }
        if (state.finalCampfire >= 0 && !state.finished)
        {
            lines.Add($"<color=#ff5555><b>FIN DANS {System.Math.Max(0, state.finalCountdownEnd - VersusGame.Now):0} s</b> : reste près du dernier feu !</color>");
        }
        foreach (DebtRecord debt in state.debts.Where(d => d.debtor == user)) { lines.Add($"<color=#ffcc66>Tu dois une faveur à {state.NameOf(debt.creditor)}</color>"); }
        foreach (DebtRecord debt in state.debts.Where(d => d.creditor == user)) { lines.Add($"{state.NameOf(debt.debtor)} te doit une faveur"); }
        foreach (TrapRecord trap in state.traps.Where(t => t.team == team))
        {
            Campfire? campfire = Plugin.CampfireList.FirstOrDefault(c => c != null && VersusLocal.CampfireID(c) == trap.campfire);
            string where = campfire != null ? $" à {Vector3.Distance(campfire.transform.position, me.Center) * CharacterStats.unitsToMeters:0} m" : "";
            lines.Add($"<color=#ffaa55>Ton équipe a piégé un feu{where} : « {VersusGame.TrapName(trap.type)} »</color>");
        }
        foreach (EffectRecord effect in state.effects.Where(e => e.team == team)) { lines.Add($"<color=#ff8866>Piège subi : {VersusGame.TrapName(effect.type)}</color>"); }
        if (state.IsPerjured(user)) { lines.Add("<color=#ff4444><b>PARJURE</b> jusqu'au prochain feu</color>"); }
        DuelRecord duel = state.duel;
        if (duel.phase == DuelPhase.Invite)
        {
            int left = System.Math.Max(0, (int)System.Math.Ceiling(duel.phaseEnd - VersusGame.Now));
            lines.Add(duel.b == user
                ? $"<color=#ff6655><b>{state.NameOf(duel.a)} te défie en duel !</b> [{KeyLabel(Plugin.ConfigurationHandler.ConfigDuelAcceptKey)}] accepter · [{KeyLabel(Plugin.ConfigurationHandler.ConfigDuelDeclineKey)}] refuser ({left} s)</color>"
                : $"<color=#ff9988>{state.NameOf(duel.a)} défie {state.NameOf(duel.b)} en duel… ({left} s)</color>");
        }
        else if (duel.phase == DuelPhase.None && state.arena != null && !state.arena.used && VersusGame.InArena(me.Center))
        {
            lines.Add($"<color=#ff6655>Arène de duel : [{KeyLabel(Plugin.ConfigurationHandler.ConfigShopKey)}] défier un adversaire</color>");
        }
        if (me.data.dead)
        {
            bool teammateUp = Character.AllCharacters.Any(c => c != null && c != me && !c.isBot && !c.data.dead && VersusGame.TeamKey(c) == team);
            string wipe = state.options.wipeRespawn
                ? $"si tout le monde tombe, retour au dernier feu (−{VersusGame.WipePenalty} pts chacun)"
                : "si tout le monde tombe, la partie s'arrête";
            lines.Add(teammateUp
                ? $"<color=#bbbbbb>Tu es tombé : tu {(state.options.teamSpectate ? "suis ton coéquipier" : "regardes la partie")}. Tu reviendras quand un feu s'allumera.</color>"
                : $"<color=#bbbbbb>Ton équipe est hors-jeu : tu regardes les adversaires. Tu reviendras au prochain feu allumé ; {wipe}.</color>");
        }
        TetherRecord? tether = state.TetherOf(user);
        if (tether != null)
        {
            lines.Add($"<color=#d9b38c>Encordé à {state.NameOf(tether.Partner(user))} · [{KeyLabel(Plugin.ConfigurationHandler.ConfigTetherKey)}] te détacher</color>");
        }
        else if (me.data.currentItem != null && me.data.currentItem.GetComponent<RopeSpool>() != null && VersusItems.HeldKind(me) == VersusItemKind.None)
        {
            lines.Add($"<color=#d9b38c>Corde en main : [{KeyLabel(Plugin.ConfigurationHandler.ConfigTetherKey)}] t'encorder à un coéquipier proche</color>");
        }
        if (VersusLocal.Instance?.mission is MissionType mission)
        {
            // Ticked once done, until the next biome brings a new one.
            lines.Add(VersusLocal.Instance.MissionDone
                ? $"<color=#7be07b><b>[X]</b> Mission secrète réussie : {VersusLocal.MissionText(mission)} (+2 pts)</color>"
                : $"<color=#aaddff>[  ] Mission secrète : {VersusLocal.MissionText(mission)}</color>");
        }
        VersusItemKind held = VersusItems.HeldKind(me);
        if (held != VersusItemKind.None) { lines.Add($"<color=#ccffcc>{VersusItems.DisplayName(held)} : {VersusItems.Description(held)}</color>"); }
        foreach (string line in VersusLocal.magnifierLines) { lines.Add($"<color=#ffee88>{line}</color>"); }
        if (VersusLocal.Instance != null && VersusLocal.Instance.scissorsProgress > 0f)
        {
            lines.Add($"{(VersusLocal.Instance.scissorsSabotage ? "Sabotage" : "Coupe")} : {VersusLocal.Instance.scissorsProgress:0.0} / {(VersusLocal.Instance.scissorsSabotage ? 3 : 2)} s");
        }
        if (VersusLocal.Instance != null && VersusLocal.Instance.incenseProgress > 0f) { lines.Add($"Incantation : {VersusLocal.Instance.incenseProgress:0.0} / 10 s"); }
        ConfigurationHandler config = Plugin.ConfigurationHandler;
        lines.Add($"<size=12>[{KeyLabel(config.ConfigPushKey)}] pousser  [{KeyLabel(config.ConfigAnkleKey)}] cheville  [{KeyLabel(config.ConfigShopKey)}] boutique  [{KeyLabel(config.ConfigChronicleKey)}] scores  [{KeyLabel(config.ConfigOptionsKey)}] options et touches</size>");
        string text = string.Join("\n", lines);
        float height = boxStyle!.CalcHeight(new GUIContent(text), 420f) + 8f;
        GUI.Box(new Rect(12f, 12f, 420f, height), text, boxStyle);
    }

    void DrawWorldLabels(Character me)
    {
        Camera cam = Camera.main;
        if (cam == null) { return; }
        VersusState state = VersusGame.State;
        string myTeam = VersusGame.TeamKey(me);
        foreach (Character c in Character.AllCharacters)
        {
            if (c == null || c == me || c.isBot || c.data.dead) { continue; }
            string user = VersusGame.UserOf(c);
            string team = VersusGame.TeamKey(c);
            bool smoked = team != myTeam && state.effects.Any(e => e.team == team && e.type == TrapType.TellTaleSmoke);
            bool perjured = state.IsPerjured(user);
            if (!smoked && !perjured) { continue; }
            Vector3 screen = cam.WorldToScreenPoint(c.Center + Vector3.up * 1.6f);
            if (screen.z < 0f) { continue; }
            float distance = Vector3.Distance(me.Center, c.Center) * CharacterStats.unitsToMeters;
            string label = perjured ? "PARJURE" : "";
            if (smoked) { label += (label == "" ? "" : "\n") + $"<color=#c080ff>FUMÉE {distance:0} m</color>"; }
            GUI.Label(new Rect(screen.x - 100f, Screen.height - screen.y - 30f, 200f, 50f), label, headStyle);
        }
    }

    void DrawShop(int id)
    {
        VersusState state = VersusGame.State;
        string user = VersusGame.LocalUser;
        Character me = Character.localCharacter;
        string team = me != null ? VersusGame.TeamKey(me) : "";
        GUILayout.Label($"Tes points : <b>{state.Wallet(user)}</b>   Cagnotte d'équipe : <b>{state.Pot(team)}</b>", labelStyle);
        if (state.voteCampfire >= 0)
        {
            GUILayout.Label(state.hazardMode == HazardMode.Rising ? "<b>VOTE : le danger continue de monter ?</b>" : "<b>VOTE : le danger (brume ou lave) doit-il monter ?</b>", labelStyle);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Oui, qu'il monte")) { VersusNet.ToMaster(nameof(VersusNet.RPC_Vote), user, true); }
            if (GUILayout.Button("Non, figé")) { VersusNet.ToMaster(nameof(VersusNet.RPC_Vote), user, false); }
            GUILayout.EndHorizontal();
            GUILayout.Label($"{state.votes.Count} vote(s) sur {state.playerTeams.Count}", labelStyle);
            GUILayout.Space(6);
        }
        foreach (VersusProduct product in System.Enum.GetValues(typeof(VersusProduct)))
        {
            if (product == VersusProduct.Incense && state.incenseSold) { continue; }
            if (product == VersusProduct.ExtraVote && state.voteCampfire < 0) { continue; }
            if (!VersusGame.ProductAvailable(product)) { continue; }
            string source = VersusGame.PaidByTeam(product) ? " (équipe)" : "";
            if (GUILayout.Button($"{VersusGame.ProductName(product)} — {VersusGame.Price(product)} pts{source}"))
            {
                VersusNet.ToMaster(nameof(VersusNet.RPC_RequestPurchase), user, (int)product);
            }
        }
        GUILayout.Space(8);
        GUILayout.Label("Donner 1 point à :", labelStyle);
        foreach (KeyValuePair<string, string> player in state.playerNames.Where(p => p.Key != user))
        {
            if (GUILayout.Button($"{player.Value} ({VersusGame.TeamName(state.TeamOf(player.Key))})"))
            {
                VersusNet.ToMaster(nameof(VersusNet.RPC_RequestGivePoints), user, player.Key, 1);
            }
        }
        if (GUILayout.Button("Fermer")) { shopOpen = false; }
        GUI.DragWindow();
    }

    void DrawChronicle(int id)
    {
        VersusState state = VersusGame.State;
        chronicleScroll = GUILayout.BeginScrollView(chronicleScroll);
        foreach (string team in state.playerTeams.Values.Distinct())
        {
            GUILayout.Label($"<b>{VersusGame.TeamName(team)}</b> — total {state.TeamTotal(team)} pts (cagnotte {state.Pot(team)})", labelStyle);
            foreach (KeyValuePair<string, string> member in state.playerTeams.Where(p => p.Value == team))
            {
                GUILayout.Label($"   {state.NameOf(member.Key)} : {state.Wallet(member.Key)} pts{(state.IsPerjured(member.Key) ? " — PARJURE" : "")}", labelStyle);
            }
        }
        GUILayout.Space(6);
        if (state.highestFallBy != "") { GUILayout.Label($"Plus grosse chute : {state.NameOf(state.highestFallBy)} ({state.highestFall:0} m)", labelStyle); }
        foreach (DebtRecord debt in state.debts) { GUILayout.Label($"Dette non rendue : {state.NameOf(debt.debtor)} → {state.NameOf(debt.creditor)}", labelStyle); }
        GUILayout.Space(6);
        GUILayout.Label("<b>Chronique</b>", labelStyle);
        foreach (string entry in state.chronicle) { GUILayout.Label("• " + entry, labelStyle); }
        GUILayout.EndScrollView();
        if (GUILayout.Button("Fermer")) { chronicleOpen = false; }
        GUI.DragWindow();
    }

    // The host knows every player's mod version: show it next to their name in the lobby roster.
    static string VersionTag(Character character)
    {
        if (!PhotonNetwork.IsMasterClient) { return ""; }
        if (character.IsLocal) { return $" ({Plugin.Version})"; }
        GameObjects.Networking? networking = character.player != null ? character.player.GetComponent<GameObjects.Networking>() : null;
        string? version = networking != null ? networking.PvPEAKVersion : null;
        return version == null ? " (?)" : version == Plugin.Version ? $" ({version})" : $" <color=#ff5555>({version})</color>";
    }

    void DrawTeamRoster()
    {
        List<IGrouping<string, Character>> teams = PlayerHandler.GetAllPlayerCharacters()
            .Where(c => c != null && !c.isBot)
            .GroupBy(c => ColorUtility.ToHtmlStringRGB(c.refs.customization.PlayerColor))
            .ToList();
        List<string> lines = new() { "<b>Équipes détectées</b> (même couleur de scout = même équipe)" };
        foreach (IGrouping<string, Character> team in teams)
        {
            string names = string.Join(", ", team.Select(c => c.photonView.Owner.NickName + VersionTag(c)));
            string warning = team.Count() > 2 ? "  <color=#ff5555>trop de joueurs !</color>" : "";
            lines.Add($"<color=#{team.Key}>Équipe {VersusGame.ColorName(team.Key)}</color> : {names}{warning}");
        }
        if (teams.Count < 2) { lines.Add("<color=#ffaa55>Il faut au moins 2 couleurs de scout différentes pour un versus.</color>"); }
        string text = string.Join("\n", lines);
        float height = boxStyle!.CalcHeight(new GUIContent(text), 420f) + 8f;
        GUI.Box(new Rect(Screen.width - 432f, 12f, 420f, height), text, boxStyle);
    }

    void DrawOptions(int id)
    {
        int tab = GUILayout.Toolbar(optionsTab, OptionsTabs);
        if (tab != optionsTab)
        {
            optionsTab = tab;
            optionsRect.height = 120f;   // let the window shrink to the new tab
        }
        GUILayout.Space(6);
        bool host = PhotonNetwork.IsMasterClient;
        VersusOptions current = VersusGame.State.options;
        VersusOptions next = current.Clone();
        if (optionsTab == 0) { DrawGameOptions(next, host); }
        else if (optionsTab == 1) { DrawFeatureOptions(next, host); }
        else
        {
            bool teamVoice = GUILayout.Toggle(Plugin.ConfigurationHandler.TeamVoiceInGame, "Entendre mon coéquipier en jeu (décoche si vous êtes sur Discord)");
            if (teamVoice != Plugin.ConfigurationHandler.TeamVoiceInGame) { Plugin.ConfigurationHandler.ConfigTeamVoiceInGame.Value = teamVoice; }
            DrawKeyBindings();
        }
        GUI.enabled = true;
        if (host && optionsTab < 2 && !next.SameAs(current))
        {
            VersusGame.State.options = next;
            VersusNet.ToMaster(nameof(VersusNet.RPC_SetOptions), Newtonsoft.Json.JsonConvert.SerializeObject(next));
        }
        GUILayout.Space(4);
        if (GUILayout.Button("Fermer")) { optionsOpen = false; }
        GUI.DragWindow();
    }

    void DrawGameOptions(VersusOptions o, bool host)
    {
        GUILayout.Label(host ? "Tu es l'hôte : ces réglages comptent à partir de la prochaine partie, et restent enregistrés." : "Seul l'hôte peut modifier les réglages de partie.", labelStyle);
        GUI.enabled = host;
        o.spawnSeparated = GUILayout.Toggle(o.spawnSeparated, "Spawns séparés (sinon : même zone avec trêve de départ)");
        GUILayout.Label($"Trêve de départ (même zone) : {o.startTruceSeconds} s", labelStyle);
        o.startTruceSeconds = Mathf.RoundToInt(GUILayout.HorizontalSlider(o.startTruceSeconds, 0, 300) / 15f) * 15;
        GUILayout.Label(o.biomes <= 0 ? "Durée : jusqu'au sommet (partie complète)" : $"Durée : {o.biomes} biome(s), le dernier feu fait office de sommet", labelStyle);
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("1")) { o.biomes = 1; }
        if (GUILayout.Button("2")) { o.biomes = 2; }
        if (GUILayout.Button("3")) { o.biomes = 3; }
        if (GUILayout.Button("4")) { o.biomes = 4; }
        if (GUILayout.Button("Sommet")) { o.biomes = 0; }
        GUILayout.EndHorizontal();
        o.carryScores = GUILayout.Toggle(o.carryScores, "Garder les scores d'une partie à l'autre");
    }

    // The newer features, each one switchable by the host. Objects and rules change at once; a biome event is
    // drawn when the biome starts.
    void DrawFeatureOptions(VersusOptions o, bool host)
    {
        GUILayout.Label(host
            ? "Tu es l'hôte : décoche ce que vous ne voulez pas. Objets et règles changent tout de suite, les événements au prochain biome. Tes choix restent enregistrés. (Le menu de test F8 donne tout, coché ou non.)"
            : "Choix de l'hôte (seul l'hôte peut les changer).", labelStyle);
        GUI.enabled = host;
        GUILayout.Label("<b>Événement de biome</b> (un par biome, tiré parmi ceux cochés)", labelStyle);
        o.arena = GUILayout.Toggle(o.arena, "Arène de duel (halo rouge)");
        o.tower = GUILayout.Toggle(o.tower, "Tour rocheuse (pitons et valises dorées)");
        GUILayout.Label("<b>Boutique</b>", labelStyle);
        o.shortcut = GUILayout.Toggle(o.shortcut, "Raccourci (téléporte au prochain feu)");
        o.prankGun = GUILayout.Toggle(o.prankGun, "Pistolet farceur (aussi dans les valises de la tour)");
        o.trapdoor = GUILayout.Toggle(o.trapdoor, "Trappe de branches");
        GUI.enabled = host && o.trapdoor;
        o.trapdoorOverGap = GUILayout.Toggle(o.trapdoorOverGap, $"      … aussi au-dessus d'un vide ({VersusGame.TrapdoorMaxDrop:0} m de chute au plus)");
        GUI.enabled = host;
        o.boulder = GUILayout.Toggle(o.boulder, "Rocher à poser");
        o.dynamite = GUILayout.Toggle(o.dynamite, "Dynamite");
        o.pickaxe = GUILayout.Toggle(o.pickaxe, "Pioche (taille des marches dans les parois)");
        GUILayout.Label("<b>Règles</b>", labelStyle);
        o.dynamiteBreaksDecor = GUILayout.Toggle(o.dynamiteBreaksDecor, "La dynamite casse le décor (rochers, arbres)");
        o.tether = GUILayout.Toggle(o.tether, "Corde d'encordement entre coéquipiers");
        o.pathGuide = GUILayout.Toggle(o.pathGuide, "Œil du guide (objet très rare : valises de la tour, duels)");
        o.wipeRespawn = GUILayout.Toggle(o.wipeRespawn, $"Tout le monde tombe : retour au dernier feu, −{VersusGame.WipePenalty} pts (sinon fin de partie)");
        o.teamSpectate = GUILayout.Toggle(o.teamSpectate, "Un mort ne regarde que ses coéquipiers");
        if (!o.arena && !o.tower) { GUILayout.Label("<color=#ffaa55>Aucun événement coché : pas d'arène ni de tour.</color>", labelStyle); }
        if (GUILayout.Button("Tout remettre par défaut"))
        {
            VersusOptions defaults = new();
            defaults.spawnSeparated = o.spawnSeparated;
            defaults.startTruceSeconds = o.startTruceSeconds;
            defaults.biomes = o.biomes;
            defaults.carryScores = o.carryScores;
            o.arena = defaults.arena; o.tower = defaults.tower; o.shortcut = defaults.shortcut; o.prankGun = defaults.prankGun;
            o.trapdoor = defaults.trapdoor; o.trapdoorOverGap = defaults.trapdoorOverGap; o.boulder = defaults.boulder; o.dynamite = defaults.dynamite;
            o.pickaxe = defaults.pickaxe; o.dynamiteBreaksDecor = defaults.dynamiteBreaksDecor; o.tether = defaults.tether; o.pathGuide = defaults.pathGuide;
            o.wipeRespawn = defaults.wipeRespawn; o.teamSpectate = defaults.teamSpectate;
        }
    }

    // Each player's own keys, saved on their machine only.
    void DrawKeyBindings()
    {
        GUILayout.Space(8);
        GUILayout.Label("<b>Mes touches</b> (chacun règle les siennes)", labelStyle);
        foreach ((string label, BepInEx.Configuration.ConfigEntry<string> entry) in VersusControls.All)
        {
            bool capturing = VersusControls.Capturing == entry;
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, labelStyle, GUILayout.Width(180));
            if (GUILayout.Button(capturing ? "> Appuie sur une touche… <" : KeyLabel(entry), GUILayout.Width(200)))
            {
                VersusControls.ToggleCapture(entry);
            }
            GUILayout.EndHorizontal();
            string clash = capturing ? "" : VersusControls.ClashText(entry.Value);
            if (clash != "") { GUILayout.Label($"<size=12><color=#ffaa55>   aussi dans PEAK : {clash}</color></size>", labelStyle); }
        }
        GUILayout.Label(VersusControls.Capturing != null
            ? "<size=12>Échap ou nouveau clic : annuler. Clic molette et boutons latéraux de la souris acceptés.</size>"
            : "<size=12>Clique sur une touche pour la changer. Si elle est déjà prise par une autre action Versus, les deux s'échangent.</size>", labelStyle);
        if (GUILayout.Button("Touches par défaut")) { VersusControls.ResetDefaults(); }
    }

    // ---------- duel arena ----------

    // Visible from anywhere while the arena is open, in case the red halo is hidden by the terrain.
    void DrawArenaMarker(Character me)
    {
        ArenaRecord? arena = VersusGame.State.arena;
        Camera cam = Camera.main;
        if (arena == null || arena.used || cam == null || VersusGame.DuelRunning) { return; }
        float distance = Vector3.Distance(me.Center, arena.Center());
        if (distance < arena.radius + 2f) { return; }
        Vector3 screen = cam.WorldToScreenPoint(arena.Center() + Vector3.up * 4f);
        if (screen.z < 0f) { return; }
        GUI.Label(new Rect(screen.x - 150f, Screen.height - screen.y - 20f, 300f, 40f), $"<color=#ff5544>ARÈNE DE DUEL · {distance * CharacterStats.unitsToMeters:0} m</color>", headStyle);
    }

    void DrawTowerMarker(Character me)
    {
        TowerRecord? tower = VersusGame.State.tower;
        Camera cam = Camera.main;
        if (tower == null || tower.emptied || cam == null || VersusGame.DuelRunning) { return; }
        float distance = Vector3.Distance(me.Center, tower.Base());
        if (distance < 12f) { return; }
        Vector3 screen = cam.WorldToScreenPoint(tower.Top() + Vector3.up * 3f);
        if (screen.z < 0f) { return; }
        GUI.Label(new Rect(screen.x - 150f, Screen.height - screen.y - 20f, 300f, 40f), $"<color=#ffcc33>TOUR · {distance * CharacterStats.unitsToMeters:0} m</color>", headStyle);
    }

    void DrawDuelBanner(Character me)
    {
        DuelRecord duel = VersusGame.State.duel;
        if (duel.phase < DuelPhase.Gather) { return; }
        VersusState state = VersusGame.State;
        string score = $"{state.NameOf(duel.a)}  {duel.scoreA} – {duel.scoreB}  {state.NameOf(duel.b)}";
        double left = duel.phaseEnd - VersusGame.Now;
        string text = duel.phase switch
        {
            DuelPhase.Gather => $"DUEL : {state.NameOf(duel.a)} contre {state.NameOf(duel.b)}\n<size=20>Tout le monde à l'arène !</size>",
            DuelPhase.Countdown => $"{score}\n<size=40>{System.Math.Max(1, (int)System.Math.Ceiling(left))}</size>",
            DuelPhase.Fight => $"{score}\n<size=20>TIREZ !   {TimeLeft(duel.deadline)}</size>",
            DuelPhase.Down => score,
            DuelPhase.Result => duel.winner == ""
                ? $"Match nul\n<size=20>{score}</size>"
                : $"{state.NameOf(duel.winner)} gagne le duel !\n<size=20>{score}{(duel.reward == "" ? "" : $" · gain : {duel.reward}")}</size>",
            _ => "",
        };
        GUI.Label(new Rect(Screen.width / 2f - 400f, Screen.height * 0.18f, 800f, 110f), text, bannerStyle);
        // Crosshair for the duelists while they can shoot.
        if (duel.phase == DuelPhase.Fight && VersusDuelLocal.AmDuelist && VersusItems.HeldKind(me) == VersusItemKind.DuelGun)
        {
            GUI.Label(new Rect(Screen.width / 2f - 20f, Screen.height / 2f - 20f, 40f, 40f), "<color=#ff4433>+</color>", bannerStyle);
        }
    }

    static string TimeLeft(double deadline)
    {
        int seconds = System.Math.Max(0, (int)(deadline - VersusGame.Now));
        return $"{seconds / 60}:{seconds % 60:00}";
    }

    void DrawDuelWindow(int id)
    {
        VersusState state = VersusGame.State;
        string user = VersusGame.LocalUser;
        GUILayout.Label($"Premier à {VersusGame.DuelFragsToWin} frags. Le gagnant repart avec un objet rare. Pendant le duel, tout le monde est amené à l'arène, puis revient à sa place : la course est en pause.", labelStyle);
        GUILayout.Space(4);
        List<KeyValuePair<string, string>> enemies = state.playerNames.Where(p => VersusGame.IsEnemyUser(user, p.Key)).ToList();
        if (enemies.Count == 0) { GUILayout.Label("Aucun adversaire à défier.", labelStyle); }
        foreach (KeyValuePair<string, string> enemy in enemies)
        {
            if (GUILayout.Button($"Défier {enemy.Value}"))
            {
                VersusNet.ToMaster(nameof(VersusNet.RPC_DuelChallenge), enemy.Key);
                duelOpen = false;
            }
        }
        if (GUILayout.Button("Fermer")) { duelOpen = false; }
        GUI.DragWindow();
    }

    void GiveVanillaButton(string label, System.Func<Item, bool> match)
    {
        if (!GUILayout.Button(label)) { return; }
        KeyValuePair<ushort, Item> entry = SingletonAsset<ItemDatabase>.Instance.itemLookup.OrderBy(e => e.Key).FirstOrDefault(e => e.Value != null && match(e.Value));
        if (entry.Value == null)
        {
            Toast($"Objet introuvable : {label}", 2f);
            return;
        }
        VersusNet.ToMaster(nameof(VersusNet.RPC_GodGiveVanilla), VersusGame.LocalUser, (int)entry.Key);
    }

    void DrawGod(int id)
    {
        string user = VersusGame.LocalUser;
        if (!PhotonNetwork.InRoom)
        {
            GUILayout.Label("Lance d'abord une partie (bouton « Host PEAK Versus »).", labelStyle);
            if (GUILayout.Button("Fermer")) { godOpen = false; }
            GUI.DragWindow();
            return;
        }
        if (!PhotonNetwork.IsMasterClient)
        {
            GUILayout.Label("Le menu de test est réservé à l'hôte de la partie.", labelStyle);
            if (GUILayout.Button("Fermer")) { godOpen = false; }
            GUI.DragWindow();
            return;
        }
        if (!VersusGame.Active)
        {
            GUILayout.Label("<color=#ffaa55>Cette partie n'est pas en mode Versus : les objets Versus seront donnés mais leurs effets ne marcheront pas.</color>", labelStyle);
        }
        GUILayout.Label("<b>Objets Versus</b>", labelStyle);
        GUILayout.BeginHorizontal();
        foreach (VersusItemKind kind in new[] { VersusItemKind.Scissors, VersusItemKind.DefectivePiton, VersusItemKind.Magnifier, VersusItemKind.DuelGun, VersusItemKind.PrankGun })
        {
            if (GUILayout.Button(VersusItems.DisplayName(kind))) { VersusNet.ToMaster(nameof(VersusNet.RPC_GodGive), user, (int)kind); }
        }
        GUILayout.EndHorizontal();
        GUILayout.BeginHorizontal();
        foreach (VersusItemKind kind in new[] { VersusItemKind.Incense, VersusItemKind.CampfireTrap, VersusItemKind.Relic, VersusItemKind.Shortcut, VersusItemKind.PathGuide })
        {
            if (GUILayout.Button(VersusItems.DisplayName(kind))) { VersusNet.ToMaster(nameof(VersusNet.RPC_GodGive), user, (int)kind); }
        }
        GUILayout.EndHorizontal();
        GUILayout.BeginHorizontal();
        foreach (VersusItemKind kind in new[] { VersusItemKind.Trapdoor, VersusItemKind.Boulder, VersusItemKind.Pickaxe })
        {
            if (GUILayout.Button(VersusItems.DisplayName(kind))) { VersusNet.ToMaster(nameof(VersusNet.RPC_GodGive), user, (int)kind); }
        }
        GiveVanillaButton("Dynamite", i => i.GetComponent<Dynamite>() != null);
        if (GUILayout.Button("Bing Bong"))
        {
            ushort bingBong = SingletonAsset<ItemDatabase>.Instance.itemLookup.FirstOrDefault(e => e.Value != null && e.Value.itemTags.HasFlag(Item.ItemTags.BingBong)).Key;
            VersusNet.ToMaster(nameof(VersusNet.RPC_GodGiveVanilla), user, (int)bingBong);
        }
        GUILayout.EndHorizontal();

        GUILayout.Label("<b>Objets du jeu utiles aux tests</b>", labelStyle);
        GUILayout.BeginHorizontal();
        GiveVanillaButton("Piton normal", i => i.GetComponent<ClimbingSpikeComponent>() != null);
        GiveVanillaButton("Corde", i => i.GetComponent<RopeSpool>() != null);
        GiveVanillaButton("Lance-corde", i => i.GetComponent<RopeShooter>() != null);
        GiveVanillaButton("Effigie de scout", i => i.GetComponent<ScoutEffigy>() != null);
        GUILayout.EndHorizontal();

        GUILayout.Label("<b>Triche</b>", labelStyle);
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("+5 points")) { VersusNet.ToMaster(nameof(VersusNet.RPC_GodPoints), user, 5); }
        infiniteStamina = GUILayout.Toggle(infiniteStamina, "Endurance infinie");
        GUILayout.EndHorizontal();
        bool solo = GUILayout.Toggle(VersusGame.State.soloTest, "Test solo : mes pièges, cordes et pitons me ciblent");
        if (solo != VersusGame.State.soloTest) { VersusNet.ToMaster(nameof(VersusNet.RPC_GodSoloTest), solo); }
        GUILayout.BeginHorizontal();
        foreach (BiomeModifier modifier in System.Enum.GetValues(typeof(BiomeModifier)))
        {
            if (GUILayout.Button(modifier.ToString())) { VersusNet.ToMaster(nameof(VersusNet.RPC_GodModifier), (int)modifier); }
        }
        GUILayout.EndHorizontal();
        Character me = Character.localCharacter;
        GUILayout.Label("<b>Événements de biome</b> (arène : avec « Test solo », on peut se défier soi-même)", labelStyle);
        GUILayout.BeginHorizontal();
        if (me != null && GUILayout.Button("Placer l'arène ici")) { VersusNet.ToMaster(nameof(VersusNet.RPC_GodPlaceArena), me.Center); }
        if (me != null && GUILayout.Button("Tour devant moi")) { VersusNet.ToMaster(nameof(VersusNet.RPC_GodPlaceTower), me.Center, me.data.lookDirection); }
        if (GUILayout.Button("Finir le duel : je gagne")) { VersusNet.ToMaster(nameof(VersusNet.RPC_GodEndDuel), user); }
        if (GUILayout.Button("Analyser le halo des amulettes")) { VersusArenaFx.DumpAmuletShrine(); }
        GUILayout.EndHorizontal();
        if (me != null && GUILayout.Button("Simuler mon arrivée au feu le plus proche (+ déclenche son piège)"))
        {
            Campfire? nearest = Plugin.CampfireList.Where(c => c != null).OrderBy(c => Vector3.Distance(c.transform.position, me.Center)).FirstOrDefault();
            if (nearest != null)
            {
                VersusNet.ToMaster(nameof(VersusNet.RPC_ReportArrival), user, VersusLocal.CampfireID(nearest), (int)nearest.advanceToSegment, !me.data.dead,
                    VersusItems.HasInInventory(me, VersusItemKind.Magnifier), VersusItems.HasBingBong(me));
            }
        }

        GUILayout.Label("<b>Objets du jeu</b> (filtre)", labelStyle);
        vanillaFilter = GUILayout.TextField(vanillaFilter);
        godScroll = GUILayout.BeginScrollView(godScroll, GUILayout.Height(260));
        foreach (KeyValuePair<ushort, Item> entry in SingletonAsset<ItemDatabase>.Instance.itemLookup.OrderBy(e => e.Value != null ? e.Value.name : ""))
        {
            if (entry.Value == null) { continue; }
            string name = entry.Value.name;
            if (vanillaFilter != "" && !name.ToLower().Contains(vanillaFilter.ToLower())) { continue; }
            if (GUILayout.Button($"{name} ({entry.Key})")) { VersusNet.ToMaster(nameof(VersusNet.RPC_GodGiveVanilla), user, (int)entry.Key); }
        }
        GUILayout.EndScrollView();
        if (GUILayout.Button("Fermer")) { godOpen = false; }
        GUI.DragWindow();
    }
}
