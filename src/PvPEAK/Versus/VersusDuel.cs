using System.Collections.Generic;
using System.Linq;
using Photon.Pun;
using UnityEngine;
using Zorro.Core;

namespace PvPEAK.Versus;

// Duel arena, host side. One arena per biome (red halo); a player in it challenges an enemy, and if the enemy
// accepts, everyone is brought to the arena: the two duelists on pads in the circle, the others around it.
// First to 3 frags. Each frag ends the round: short ragdoll, back to the pads, 3-2-1, fight. Gauges and fog are
// frozen for everyone while it lasts, and everyone goes back where they were at the end.
public static partial class VersusGame
{
    public const int DuelFragsToWin = 3;
    const double InviteSeconds = 20;
    const double GatherSeconds = 4;
    const double CountdownSeconds = 3;
    const double NextRoundExtraSeconds = 1;   // time for the warp back to the pads
    const double DownSeconds = 2.5;
    const double ResultSeconds = 5;
    const double DuelMaxSeconds = 150;
    const float ShotCooldown = 0.4f;
    const float MaxShotRange = 60f;
    const float RewardDelay = 2f;

    static readonly string[] RewardCommon = { "Cure-All", "Amulet_Healing", "Amulet_InfiniteStamina", "Amulet_SuperJump", "RescueHook", "Parachute", "Glider", "FortifiedMilk", "Lantern_Faerie" };
    static readonly string[] RewardWacky = { "PandorasBox", "Bugle_Magic", "Amulet_Clone", "BalloonBunch", "BookOfBones" };
    static readonly string[] RewardJackpot = { "Jetpack", "Rocketpack" };
    static readonly string[] Snacks = { "Granola Bar", "TrailMix", "ScoutCookies", "Energy Drink" };
    static readonly string[] Candy = { "Lollipop" };

    static int duelCounter;
    static int arenaCounter;
    static readonly Dictionary<string, float> lastShotAt = new();
    static readonly List<(string user, ushort item, float at)> pendingGifts = new();
    static readonly List<(string user, VersusItemKind kind, float at)> pendingVersusGifts = new();
    public const float PathGuideChance = 0.03f;

    public static bool DuelRunning => State.duel.phase >= DuelPhase.Gather;
    public static bool IsDuelist(string user) => DuelRunning && (State.duel.a == user || State.duel.b == user);

    public static bool InArena(Vector3 position, float extra = 0f)
    {
        ArenaRecord? arena = State.arena;
        if (arena == null) { return false; }
        Vector3 offset = position - arena.Center();
        float vertical = offset.y;
        offset.y = 0f;
        return offset.magnitude <= arena.radius + extra && Mathf.Abs(vertical) < 8f + extra * 0.5f;
    }

    static bool StillThere(string user)
    {
        Character? character = CharacterOf(user);
        return character != null && !character.data.dead && PhotonNetwork.CurrentRoom != null
            && PhotonNetwork.CurrentRoom.Players.Values.Any(p => p.UserId == user);
    }

    static string Score(DuelRecord duel) => $"{State.NameOf(duel.a)} {duel.scoreA} – {duel.scoreB} {State.NameOf(duel.b)}";

    // ---------- arena placement ----------

    // No arena in the Kiln (rising lava) nor at the summit, which keeps "pact or brawl".
    static bool SegmentHasArena(int segment) => segment < (int)Segment.TheKiln;

    static void PlaceArenaBetween(int segment, Vector3 from, Vector3 to)
    {
        if (!IsMaster || !Active) { return; }
        State.arena = null;
        if (!SegmentHasArena(segment))
        {
            Broadcast();
            return;
        }
        ArenaRecord? arena = FindArenaSpot(from, to);
        if (arena == null)
        {
            Plugin.Logger.LogInfo($"No flat spot found for a duel arena in segment {segment}");
            Broadcast();
            return;
        }
        arena.segment = segment;
        State.arena = arena;
        Plugin.Logger.LogInfo($"Duel arena placed at {arena.Center()} (segment {segment})");
        Announce("Une arène de duel est apparue dans ce biome : cherchez le halo rouge", 6f);
        Broadcast();
    }

    public static void MasterPlaceArenaAt(Vector3 position)
    {
        if (!IsMaster) { return; }
        RaycastHit hit = HelperFunctions.GetGroundPosRaycast(position + Vector3.up * 3f, HelperFunctions.LayerType.TerrainMap);
        Vector3 center = hit.transform != null ? hit.point : position;
        State.arena = BuildArena(center, Random.insideUnitCircle.normalized);
        State.duel = new DuelRecord();
        Announce("Arène de test placée ici", 3f);
        Broadcast();
    }

    static ArenaRecord? FindArenaSpot(Vector3 a, Vector3 b)
    {
        Vector3 path = b - a;
        Vector3 flatPath = new Vector3(path.x, 0f, path.z).normalized;
        Vector3 side = Vector3.Cross(flatPath, Vector3.up);
        for (int attempt = 0; attempt < 90; attempt++)
        {
            bool relaxed = attempt >= 60;
            Vector3 along = Vector3.Lerp(a, b, Random.Range(0.3f, 0.7f));
            float offset = Random.Range(18f, 45f) * (Random.value < 0.5f ? -1f : 1f);
            RaycastHit hit = HelperFunctions.GetGroundPosRaycast(along + side * offset + Vector3.up * 120f, HelperFunctions.LayerType.TerrainMap);
            if (hit.transform == null || Mathf.Abs(hit.point.y - along.y) > 60f) { continue; }
            if (Vector3.Angle(hit.normal, Vector3.up) > (relaxed ? 30f : 20f)) { continue; }
            if (Plugin.CampfireList.Any(c => c != null && Vector3.Distance(c.transform.position, hit.point) < 50f)) { continue; }
            if (!IsFlatAround(hit.point, relaxed)) { continue; }
            // Under an overhang the halo would be hidden: keep open sky above the arena.
            if (Physics.Raycast(hit.point + Vector3.up * 2f, Vector3.up, 60f, HelperFunctions.terrainMapMask, QueryTriggerInteraction.Ignore)) { continue; }
            return BuildArena(hit.point, new Vector2(flatPath.x, flatPath.z));
        }
        return null;
    }

    static bool IsFlatAround(Vector3 center, bool relaxed)
    {
        int ok = 0;
        int total = 0;
        foreach (float radius in new[] { 4f, 8f, 11f })
        {
            float tolerance = (radius < 5f ? 1.5f : radius < 9f ? 2.5f : 3.5f) * (relaxed ? 1.5f : 1f);
            for (int i = 0; i < 12; i++)
            {
                total++;
                Vector3 direction = Quaternion.Euler(0f, i * 30f, 0f) * Vector3.forward;
                if (GroundNear(center + direction * radius, center.y, out Vector3 ground) && Mathf.Abs(ground.y - center.y) < tolerance) { ok++; }
            }
        }
        return ok >= total * (relaxed ? 0.75f : 0.85f);
    }

    static bool GroundNear(Vector3 point, float referenceY, out Vector3 ground)
    {
        RaycastHit hit = HelperFunctions.GetGroundPosRaycast(new Vector3(point.x, referenceY + 10f, point.z), HelperFunctions.LayerType.TerrainMap);
        ground = hit.point;
        return hit.transform != null;
    }

    static ArenaRecord BuildArena(Vector3 center, Vector2 axis)
    {
        if (axis.sqrMagnitude < 0.01f) { axis = Vector2.right; }
        Vector3 across = new Vector3(axis.x, 0f, axis.y).normalized;
        ArenaRecord arena = new() { id = ++arenaCounter, x = center.x, y = center.y, z = center.z };
        for (int i = 0; i < 2; i++)
        {
            Vector3 pad = center + across * (i == 0 ? -5f : 5f);
            if (GroundNear(pad, center.y, out Vector3 ground) && Mathf.Abs(ground.y - center.y) < 3f) { pad = ground; }
            pad += Vector3.up * 1.2f;
            arena.pads[i * 3] = pad.x;
            arena.pads[i * 3 + 1] = pad.y;
            arena.pads[i * 3 + 2] = pad.z;
        }
        for (int i = 0; i < 8; i++)
        {
            Vector3 direction = Quaternion.Euler(0f, 22.5f + i * 45f, 0f) * across;
            Vector3 spot = center + direction * (arena.radius + 3f);
            if (!GroundNear(spot, center.y, out Vector3 ground) || Mathf.Abs(ground.y - center.y) > 3.5f) { continue; }
            spot = ground + Vector3.up * 1.2f;
            arena.spectatorSpots.Add(spot.x);
            arena.spectatorSpots.Add(spot.y);
            arena.spectatorSpots.Add(spot.z);
        }
        return arena;
    }

    // ---------- detour bonus ----------

    public static void MasterArenaReached(string user)
    {
        if (!IsMaster) { return; }
        ArenaRecord? arena = State.arena;
        if (arena == null || DuelRunning || arena.visited.Contains(user)) { return; }
        arena.visited.Add(user);
        ushort? snack = PickItem(Snacks);
        if (snack != null) { MasterGiveVanilla(user, snack.Value); }
        Announce(arena.used ? "Prime de détour : un en-cas pour la route" : "Prime de détour : un en-cas pour la route. [B] pour défier un adversaire en duel", 5f, user);
        Broadcast();
    }

    // ---------- challenge ----------

    public static void MasterChallenge(string challenger, string target)
    {
        if (!IsMaster) { return; }
        RefreshRoster();
        ArenaRecord? arena = State.arena;
        if (arena == null || arena.used)
        {
            Announce("Pas d'arène ouverte dans ce biome", 3f, challenger);
            return;
        }
        if (State.duel.phase != DuelPhase.None)
        {
            Announce("Un duel est déjà en cours ou en attente de réponse", 3f, challenger);
            return;
        }
        if (!IsEnemyUser(challenger, target))
        {
            Announce("On ne défie qu'un adversaire", 3f, challenger);
            return;
        }
        Character? me = CharacterOf(challenger);
        if (me == null || me.data.dead || !InArena(me.Center))
        {
            Announce("Entre dans l'arène pour lancer un défi", 3f, challenger);
            return;
        }
        if (!StillThere(target))
        {
            Announce($"{State.NameOf(target)} ne peut pas répondre (mort ou absent)", 3f, challenger);
            return;
        }
        if (arena.declined.Contains(challenger + "|" + target))
        {
            Announce($"{State.NameOf(target)} a déjà refusé ton défi", 3f, challenger);
            return;
        }
        State.duel = new DuelRecord { id = ++duelCounter, phase = DuelPhase.Invite, a = challenger, b = target, phaseEnd = Now + InviteSeconds };
        Announce($"{State.NameOf(challenger)} défie {State.NameOf(target)} en duel !", 5f);
        Broadcast();
    }

    public static void MasterDuelAnswer(string user, bool accept)
    {
        if (!IsMaster) { return; }
        DuelRecord duel = State.duel;
        if (duel.phase != DuelPhase.Invite || duel.b != user) { return; }
        if (!accept)
        {
            DeclineInvite(duel, $"{State.NameOf(user)} refuse le duel");
            return;
        }
        if (!StillThere(duel.a))
        {
            CancelDuel(duel, "Duel annulé : le challenger n'est plus là");
            return;
        }
        duel.phase = DuelPhase.Gather;
        duel.round = 0;
        duel.phaseEnd = Now + GatherSeconds;
        duel.deadline = Now + GatherSeconds + DuelMaxSeconds;
        duel.spectators = State.playerNames.Keys.Where(u => u != duel.a && u != duel.b && StillThere(u)).ToList();
        lastShotAt.Clear();
        MasterGiveVersusItem(duel.a, VersusItemKind.DuelGun, refund: 0, allowHandSlot: true);
        if (duel.b != duel.a) { MasterGiveVersusItem(duel.b, VersusItemKind.DuelGun, refund: 0, allowHandSlot: true); }
        Announce($"Duel accepté : {State.NameOf(duel.a)} contre {State.NameOf(duel.b)}. Tout le monde à l'arène !", 5f);
        Broadcast();
    }

    static void DeclineInvite(DuelRecord duel, string message)
    {
        State.arena?.declined.Add(duel.a + "|" + duel.b);
        State.duel = new DuelRecord();
        Announce(message, 4f);
        Broadcast();
    }

    // ---------- the fight ----------

    public static void MasterDuelShot(string shooter, int targetViewID, Vector3 origin, Vector3 hit)
    {
        if (!IsMaster) { return; }
        DuelRecord duel = State.duel;
        if (duel.phase != DuelPhase.Fight || !IsDuelist(shooter)) { return; }
        if (lastShotAt.TryGetValue(shooter, out float last) && Time.time - last < ShotCooldown) { return; }
        lastShotAt[shooter] = Time.time;
        string opponent = shooter == duel.a ? duel.b : duel.a;
        PhotonView view = PhotonView.Find(targetViewID);
        Character? target = view != null ? view.GetComponent<Character>() : null;
        Character? me = CharacterOf(shooter);
        if (target == null || me == null || target == me || target.data.dead || UserOf(target) != opponent) { return; }
        // Sanity checks with room for latency: the shot starts at the shooter and ends on the target.
        if (Vector3.Distance(me.Center, origin) > 4f || Vector3.Distance(target.Center, hit) > 3.5f || Vector3.Distance(origin, hit) > MaxShotRange + 2f) { return; }
        if (!InArena(me.Center, 2f) || !InArena(target.Center, 2f)) { return; }

        if (shooter == duel.a) { duel.scoreA++; } else { duel.scoreB++; }
        duel.phase = DuelPhase.Down;
        duel.phaseEnd = Now + DownSeconds;
        Announce($"{State.NameOf(shooter)} touche {State.NameOf(opponent)} ! {Score(duel)}", 3f);
        Vector3 push = (hit - origin).normalized;
        ForUser(opponent)?.view.RPC(nameof(VersusNet.RPC_DuelKnockdown), target.photonView.Owner, push);
        Broadcast();
    }

    static VersusNet? ForUser(string user) => VersusNet.ForUser(user);

    // Called every frame on the host: phases are short, the one-second MasterTick would be too coarse.
    public static void MasterDuelUpdate()
    {
        if (!IsMaster) { return; }
        GiveDueGifts();
        DuelRecord duel = State.duel;
        if (duel.phase == DuelPhase.None) { return; }

        if (duel.phase == DuelPhase.Invite)
        {
            if (Now >= duel.phaseEnd) { DeclineInvite(duel, $"{State.NameOf(duel.b)} n'a pas répondu au défi"); }
            else if (!StillThere(duel.a) || !StillThere(duel.b)) { CancelDuel(duel, "Défi annulé : l'un des deux n'est plus là"); }
            return;
        }

        if (duel.phase < DuelPhase.Result)
        {
            bool aThere = StillThere(duel.a);
            bool bThere = StillThere(duel.b);
            if (!aThere || !bThere)
            {
                // Gone or dead: a forfeit once the fight has started, otherwise nothing happened.
                if (duel.round > 0 && (aThere || bThere)) { FinishDuel(duel, aThere ? duel.a : duel.b, "forfait"); }
                else { CancelDuel(duel, "Duel annulé"); }
                return;
            }
            if (Now >= duel.deadline)
            {
                FinishDuel(duel, duel.scoreA > duel.scoreB ? duel.a : duel.scoreB > duel.scoreA ? duel.b : "", "temps écoulé");
                return;
            }
        }

        if (Now < duel.phaseEnd) { return; }
        switch (duel.phase)
        {
            case DuelPhase.Gather:
                StartRound(duel);
                break;
            case DuelPhase.Countdown:
                duel.phase = DuelPhase.Fight;
                duel.phaseEnd = duel.deadline;
                Broadcast();
                break;
            case DuelPhase.Down:
                if (duel.scoreA >= DuelFragsToWin || duel.scoreB >= DuelFragsToWin) { FinishDuel(duel, duel.scoreA > duel.scoreB ? duel.a : duel.b, ""); }
                else { StartRound(duel); }
                break;
            case DuelPhase.Result:
                CancelDuel(duel, "");
                break;
        }
    }

    static void StartRound(DuelRecord duel)
    {
        duel.round++;
        duel.phase = DuelPhase.Countdown;
        duel.phaseEnd = Now + CountdownSeconds + (duel.round > 1 ? NextRoundExtraSeconds : 0);
        Broadcast();
    }

    static void FinishDuel(DuelRecord duel, string winner, string reason)
    {
        duel.phase = DuelPhase.Result;
        duel.phaseEnd = Now + ResultSeconds;
        duel.winner = winner;
        if (State.arena != null) { State.arena.used = true; }
        string suffix = reason == "" ? "" : $" ({reason})";
        if (winner == "")
        {
            Announce($"Match nul{suffix} : {Score(duel)}", 6f);
            State.chronicle.Add($"Duel nul entre {State.NameOf(duel.a)} et {State.NameOf(duel.b)} ({duel.scoreA}–{duel.scoreB})");
        }
        else
        {
            string loser = winner == duel.a ? duel.b : duel.a;
            float giveAt = Time.time + (float)ResultSeconds + RewardDelay;
            if (State.options.pathGuide && Random.value < PathGuideChance)
            {
                duel.reward = VersusItems.DisplayName(VersusItemKind.PathGuide) + " (très rare !)";
                pendingVersusGifts.Add((winner, VersusItemKind.PathGuide, giveAt));
            }
            else
            {
                ushort? prize = PickReward();
                duel.reward = prize != null ? ItemName(prize.Value) : "";
                if (prize != null) { pendingGifts.Add((winner, prize.Value, giveAt)); }
            }
            ushort? candy = PickItem(Candy);
            if (candy != null && loser != winner) { pendingGifts.Add((loser, candy.Value, Time.time + (float)ResultSeconds + RewardDelay)); }
            string what = duel.reward == "" ? "" : $" et repart avec : {duel.reward}";
            Announce($"{State.NameOf(winner)} remporte le duel{suffix} {Score(duel)}{what}", 8f);
            State.chronicle.Add($"{State.NameOf(winner)} a battu {State.NameOf(loser)} en duel ({Score(duel)}){(duel.reward == "" ? "" : $", gain : {duel.reward}")}");
        }
        Broadcast();
    }

    static void CancelDuel(DuelRecord duel, string message)
    {
        int id = duel.id;
        State.duel = new DuelRecord { id = id };
        if (message != "") { Announce(message, 4f); }
        DestroyLooseDuelGuns();
        Broadcast();
    }

    public static void MasterGodEndDuel(string winner)
    {
        if (!IsMaster || !DuelRunning || State.duel.phase == DuelPhase.Result) { return; }
        FinishDuel(State.duel, winner, "menu de test");
    }

    static void GiveDueGifts()
    {
        for (int i = pendingGifts.Count - 1; i >= 0; i--)
        {
            if (Time.time < pendingGifts[i].at) { continue; }
            MasterGiveVanilla(pendingGifts[i].user, pendingGifts[i].item);
            pendingGifts.RemoveAt(i);
        }
        for (int i = pendingVersusGifts.Count - 1; i >= 0; i--)
        {
            if (Time.time < pendingVersusGifts[i].at) { continue; }
            MasterGiveVersusItem(pendingVersusGifts[i].user, pendingVersusGifts[i].kind, refund: 0, allowHandSlot: true);
            pendingVersusGifts.RemoveAt(i);
        }
    }

    // Guns dropped on the ground during a duel: nobody keeps one.
    static void DestroyLooseDuelGuns()
    {
        foreach (Item item in Object.FindObjectsByType<Item>(FindObjectsSortMode.None))
        {
            if (item == null || item.itemState != ItemState.Ground || VersusItems.GetKind(item) != VersusItemKind.DuelGun) { continue; }
            try
            {
                PhotonNetwork.Destroy(item.gameObject);
            }
            catch (System.Exception e)
            {
                Plugin.Logger.LogWarning($"Could not remove a dropped duel gun: {e.Message}");
            }
        }
    }

    // ---------- rewards ----------

    static ushort? PickReward(float jackpotChance = 0.05f)
    {
        float roll = Random.value;
        string[] tier = roll < jackpotChance ? RewardJackpot : roll < jackpotChance + 0.25f ? RewardWacky : RewardCommon;
        return PickItem(tier) ?? PickItem(RewardCommon) ?? PickItem(new[] { "FirstAidKit" });
    }

    static ushort? PickItem(string[] names)
    {
        List<ushort> found = SingletonAsset<ItemDatabase>.Instance.itemLookup
            .Where(e => e.Value != null && names.Contains(e.Value.name))
            .Select(e => e.Key)
            .ToList();
        return found.Count == 0 ? null : found[Random.Range(0, found.Count)];
    }

    static string ItemName(ushort id)
    {
        if (!SingletonAsset<ItemDatabase>.Instance.itemLookup.TryGetValue(id, out Item item) || item == null) { return "?"; }
        try
        {
            string name = item.GetItemName();
            return string.IsNullOrEmpty(name) ? item.name : name;
        }
        catch
        {
            return item.name;
        }
    }
}
