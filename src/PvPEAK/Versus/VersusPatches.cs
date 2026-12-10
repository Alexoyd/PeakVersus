using System.Linq;
using HarmonyLib;
using Photon.Pun;
using UnityEngine;
using Zorro.Core;

namespace PvPEAK.Versus;

public class VersusPatches
{
    // ---------- setup ----------

    [HarmonyPatch(typeof(Player), nameof(Player.Awake))]
    [HarmonyPostfix]
    static void PlayerAwakePostfix(Player __instance)
    {
        if (__instance.GetComponent<VersusNet>() == null)
        {
            __instance.gameObject.AddComponent<VersusNet>();
            __instance.view.RefreshRpcMonoBehaviourCache();
        }
    }

    [HarmonyPatch(typeof(AirportCheckInKiosk), nameof(AirportCheckInKiosk.Awake))]
    [HarmonyPostfix]
    static void AirportAwakePostfix()
    {
        VersusGame.Reset();
        VersusLocal.ResetLocal();
    }

    // Our IMGUI windows behave like the game's own menus: free cursor, no character input.
    [HarmonyPatch(typeof(GUIManager), nameof(GUIManager.UpdateWindowStatus))]
    [HarmonyPostfix]
    static void UpdateWindowStatusPostfix(GUIManager __instance)
    {
        if (!VersusHud.IsAnyWindowOpen) { return; }
        __instance.windowShowingCursor = true;
        __instance.windowBlockingInput = true;
    }

    // ---------- frozen fire trap ----------

    // The fire no longer keeps hunger away for the trapped team; the fog still waits for everyone resting.
    [HarmonyPatch(typeof(Campfire), "ApplyCampfireProtection")]
    [HarmonyPrefix]
    static bool CampfireProtectionPrefix(Campfire __instance)
    {
        if (!VersusLocal.LocalFireFrozen) { return true; }
        if (Singleton<OrbFogHandler>.Instance) { Singleton<OrbFogHandler>.Instance.PlayersAreResting = __instance.EveryoneInRange(); }
        return false;
    }

    // Lighting a fire heals a bit of injury: undo it for the trapped team.
    [HarmonyPatch(typeof(Campfire), "Update")]
    [HarmonyPrefix]
    static void CampfireUpdatePrefix(Campfire __instance, out float[]? __state)
    {
        __state = null;
        Character me = Character.localCharacter;
        if (me == null || __instance.fireHasStarted || !__instance.Lit || !VersusLocal.LocalFireFrozen) { return; }
        CharacterAfflictions afflictions = me.refs.afflictions;
        __state = new[] { afflictions.GetCurrentStatus(CharacterAfflictions.STATUSTYPE.Injury), afflictions.GetCurrentStatus(CharacterAfflictions.STATUSTYPE.Petrify) };
    }

    [HarmonyPatch(typeof(Campfire), "Update")]
    [HarmonyPostfix]
    static void CampfireUpdatePostfix(float[]? __state)
    {
        Character me = Character.localCharacter;
        if (__state == null || me == null) { return; }
        CharacterAfflictions afflictions = me.refs.afflictions;
        afflictions.SetStatus(CharacterAfflictions.STATUSTYPE.Injury, __state[0]);
        afflictions.SetStatus(CharacterAfflictions.STATUSTYPE.Petrify, __state[1]);
    }

    // ---------- Versus items ----------

    [HarmonyPatch(typeof(Item), nameof(Item.GetItemName))]
    [HarmonyPostfix]
    static void GetItemNamePostfix(Item __instance, ItemInstanceData data, ref string __result)
    {
        ItemInstanceData source = data ?? __instance.data;
        VersusItemKind kind = VersusItems.GetKind(source);
        if (kind == VersusItemKind.None) { return; }
        __result = VersusItems.DisplayName(kind);
        if (kind == VersusItemKind.Scissors && source.TryGetDataEntry<IntItemData>(VersusItems.UsesKey, out var uses))
        {
            __result += $" ({uses.Value})";
        }
    }

    // Scissors, incense and traps have no vanilla use: Versus handles their input itself.
    [HarmonyPatch(typeof(Item), nameof(Item.CanUsePrimary))]
    [HarmonyPrefix]
    [HarmonyPriority(Priority.First)]
    static bool CanUsePrimaryPrefix(Item __instance, ref bool __result)
    {
        VersusItemKind kind = VersusItems.GetKind(__instance);
        if (VersusItems.HasNoVanillaUse(kind) || VersusDuelLocal.BlocksItemUse(__instance) || GluedHolder(__instance))
        {
            __result = false;
            return false;
        }
        return true;
    }

    static bool GluedHolder(Item item) => VersusPrank.LocalGlued && item.holderCharacter != null && item.holderCharacter.IsLocal;

    [HarmonyPatch(typeof(Item), nameof(Item.CanUseSecondary))]
    [HarmonyPrefix]
    static bool CanUseSecondaryPrefix(Item __instance, ref bool __result)
    {
        VersusItemKind kind = VersusItems.GetKind(__instance);
        if (VersusItems.HasNoVanillaUse(kind) || VersusDuelLocal.BlocksItemUse(__instance) || GluedHolder(__instance))
        {
            __result = false;
            return false;
        }
        return true;
    }

    // ---------- defective piton ----------

    static bool pendingDefective;
    static string pendingTeam = "";

    [HarmonyPatch(typeof(CharacterItems), "HammerClimbingSpike")]
    [HarmonyPrefix]
    static void HammerPrefix(CharacterItems __instance)
    {
        ItemSlot slot = __instance.currentClimbingSpikeItemSlot;
        pendingDefective = slot != null && VersusItems.GetKind(slot.data) == VersusItemKind.DefectivePiton;
        Plugin.Logger.LogInfo($"Hammering piton, defective: {pendingDefective}");
        pendingTeam = pendingDefective ? VersusGame.TeamKey(__instance.character) : "";
    }

    [HarmonyPatch(typeof(CharacterItems), "HammerClimbingSpike")]
    [HarmonyPostfix]
    static void HammerPostfix()
    {
        pendingDefective = false;
    }

    // The hammered piton is spawned inside HammerClimbingSpike: catch the exact object it creates.
    [HarmonyPatch(typeof(PhotonNetwork), nameof(PhotonNetwork.InstantiateItemRoom))]
    [HarmonyPostfix]
    static void InstantiateItemRoomPostfix(GameObject __result)
    {
        if (!pendingDefective || __result == null) { return; }
        pendingDefective = false;
        PhotonView view = __result.GetComponent<PhotonView>() ?? __result.GetComponentInChildren<PhotonView>();
        if (view == null)
        {
            Plugin.Logger.LogWarning($"Defective piton {__result.name} has no PhotonView");
            return;
        }
        Plugin.Logger.LogInfo($"Defective piton placed: {__result.name} view {view.ViewID} team {pendingTeam}");
        VersusNet.ToMaster(nameof(VersusNet.RPC_MarkPiton), view.ViewID, pendingTeam);
        VersusHud.Toast("Piton défectueux posé : il cassera sous un adversaire", 3f);
    }

    // ---------- falls from Versus traps ----------

    [HarmonyPatch(typeof(CharacterClimbing), "TryToStartWallClimb")]
    [HarmonyPrefix]
    static bool TryToStartWallClimbPrefix(CharacterClimbing __instance, bool forceAttempt)
    {
        if (!__instance.character.IsLocal) { return true; }
        if (Time.time < VersusLocal.noGrabUntil) { return false; }
        if (VersusLocal.voluntaryGrabOnly && (forceAttempt || __instance.character.data.sincePressClimb >= 0.1f)) { return false; }
        return true;
    }

    // ---------- help detection (vanilla helping hand) ----------

    [HarmonyPatch(typeof(CharacterGrabbing), "Reach")]
    [HarmonyPostfix]
    static void ReachPostfix(CharacterGrabbing __instance)
    {
        if (!VersusGame.Active || VersusLocal.Instance == null) { return; }
        Character helper = __instance.character;
        Character me = Character.localCharacter;
        if (helper == null || me == null || helper == me) { return; }
        float distance = Vector3.Distance(helper.Center, me.Center);
        if (distance > 4f || Vector3.Angle(helper.data.lookDirection, me.Center - helper.Center) > 60f) { return; }
        if (!CharacterGrabbing.TargetCanBeHelped(me, helper)) { return; }
        VersusLocal.Instance.NoteHelpedBy(helper);
    }

    // ---------- backpacks: pickpocketing enemies is allowed, but it makes noise ----------

    [HarmonyPatch(typeof(BackpackOnBackVisuals), nameof(BackpackOnBackVisuals.Interact_CastFinished))]
    [HarmonyPostfix]
    static void BackpackOpenedPostfix(BackpackOnBackVisuals __instance, Character interactor)
    {
        if (!VersusGame.Active || interactor == null || !interactor.IsLocal) { return; }
        Character owner = __instance.character;
        if (owner == null || owner == interactor) { return; }
        if (!VersusGame.IsEnemy(VersusGame.TeamKey(interactor), VersusGame.TeamKey(owner))) { return; }
        string ownerUser = VersusGame.UserOf(owner);
        VersusNet.ForUser(ownerUser)?.view.RPC(nameof(VersusNet.RPC_Zip), owner.photonView.Owner);
        VersusNet.ToMaster(nameof(VersusNet.RPC_ReportPickpocket), VersusGame.LocalUser, ownerUser);
        VersusLocal.CompleteMission(MissionType.Pickpocket);
    }

    // ---------- death ----------

    [HarmonyPatch(typeof(Character), nameof(Character.RPCA_Die))]
    [HarmonyPostfix]
    static void DiePostfix(Character __instance)
    {
        VersusLocal.deathPosition[__instance] = __instance.Center;
        if (VersusGame.Active && __instance.IsLocal)
        {
            VersusNet.ToMaster(nameof(VersusNet.RPC_ReportDeath), VersusGame.LocalUser);
        }
    }

    // ---------- voice ----------

    [HarmonyPatch(typeof(CharacterVoiceHandler), "Update")]
    [HarmonyPostfix]
    static void VoiceUpdatePostfix(CharacterVoiceHandler __instance)
    {
        if (!VersusGame.Active) { return; }
        Character speaker = __instance.m_character;
        Character me = Character.localCharacter;
        AudioSource source = __instance.m_source;
        if (speaker == null || me == null || speaker == me || source == null) { return; }
        string speakerTeam = VersusGame.TeamKey(speaker);
        bool teammate = speakerTeam != "" && speakerTeam == VersusGame.TeamKey(me);
        if (teammate)
        {
            if (Plugin.ConfigurationHandler.TeamVoiceInGame) { source.spatialBlend = 0f; }
            else { source.volume = 0f; }
            return;
        }
        switch (VersusGame.State.modifier)
        {
            case BiomeModifier.Silence:
                source.volume = 0f;
                break;
            case BiomeModifier.Storm:
                source.spatialBlend = 0.5f;
                break;
        }
    }

    // ---------- fog modifier hides enemy names ----------

    [HarmonyPatch(typeof(UIPlayerNames), nameof(UIPlayerNames.UpdateName))]
    [HarmonyPrefix]
    static void UpdateNamePrefix(UIPlayerNames __instance, int index, ref bool visible)
    {
        if (!VersusGame.Active || VersusGame.State.modifier != BiomeModifier.Fog || !visible) { return; }
        if (index >= __instance.playerNameText.Length) { return; }
        Character? other = __instance.playerNameText[index]?.characterInteractable?.character;
        Character me = Character.localCharacter;
        if (other != null && me != null && VersusGame.TeamKey(other) != VersusGame.TeamKey(me))
        {
            visible = false;
        }
    }

    // ---------- rising hazard vote ----------

    [HarmonyPatch(typeof(OrbFogHandler), "Move")]
    [HarmonyPrefix]
    static bool FogMovePrefix() => !(VersusGame.Active && (VersusGame.State.hazardMode == HazardMode.Paused || VersusGame.DuelRunning));

    [HarmonyPatch(typeof(OrbFogHandler), "Move")]
    [HarmonyPostfix]
    static void FogMovePostfix(OrbFogHandler __instance)
    {
        if (VersusGame.Active && VersusGame.State.hazardMode == HazardMode.Rising)
        {
            __instance.currentSize -= __instance.speed * Time.deltaTime * 0.5f;
        }
    }

    [HarmonyPatch(typeof(OrbFogHandler), "WaitToMove")]
    [HarmonyPrefix]
    static bool FogWaitPrefix() => !(VersusGame.Active && (VersusGame.State.hazardMode == HazardMode.Paused || VersusGame.DuelRunning));

    [HarmonyPatch(typeof(LavaRising), "Update")]
    [HarmonyPrefix]
    static bool LavaUpdatePrefix() => !(VersusGame.Active && VersusGame.State.hazardMode == HazardMode.Paused);

    // ---------- shorter runs: the last campfire acts as the summit ----------

    [HarmonyPatch(typeof(Character), nameof(Character.CheckWinCondition))]
    [HarmonyPrefix]
    [HarmonyPriority(Priority.First)]
    static bool CheckWinConditionPrefix(Character c, ref bool __result)
    {
        if (!VersusGame.Active || VersusGame.State.finalCampfire < 0) { return true; }
        __result = !c.data.dead && VersusGame.NearFinalCampfire(c);
        return false;
    }

    // ---------- end of game ----------

    [HarmonyPatch(typeof(Character), nameof(Character.EndGame))]
    [HarmonyPrefix]
    static void EndGamePrefix()
    {
        if (VersusGame.Active && VersusGame.IsMaster && !VersusGame.State.finished)
        {
            VersusGame.MasterEndGame();
        }
    }
}

public class VersusRelicPatches
{
    [HarmonyPatch(typeof(MapHandler), "ActivateCurrentSegment")]
    [HarmonyPostfix]
    static void ActivateCurrentSegmentPostfix(MapHandler __instance) => VersusGame.OnSegmentActivated(__instance.currentSegment);
}

// A duel pauses the race: gauges frozen for everyone, the duelists only hold their gun.
public class VersusDuelPatches
{
    [HarmonyPatch(typeof(CharacterAfflictions), nameof(CharacterAfflictions.AddStatus))]
    [HarmonyPrefix]
    [HarmonyPriority(Priority.First)]
    static bool AddStatusPrefix(ref bool __result)
    {
        if (!VersusGame.Active || !VersusGame.DuelRunning) { return true; }
        __result = false;
        return false;
    }

    [HarmonyPatch(typeof(CharacterItems), nameof(CharacterItems.EquipSlot))]
    [HarmonyPrefix]
    static bool EquipSlotPrefix(CharacterItems __instance, Optionable<byte> slotID)
    {
        return !VersusDuelLocal.BlocksEquip(__instance.character, slotID);
    }
}

// Tower suitcases hold rare items, whatever the game would normally put in them. Runs on the host, which
// spawns the content when a suitcase is opened.
public class VersusTowerPatches
{
    [HarmonyPatch(typeof(Spawner), "GetObjectsToSpawn")]
    [HarmonyPostfix]
    static void GetObjectsToSpawnPostfix(Spawner __instance, int spawnCount, ref System.Collections.Generic.List<GameObject> __result)
    {
        if (!VersusGame.Active || !VersusGame.IsMaster || !(__instance is Luggage)) { return; }
        PhotonView view = __instance.GetComponent<PhotonView>();
        if (view == null || !VersusGame.IsTowerSuitcase(view.ViewID)) { return; }
        __result = VersusGame.TowerLoot(spawnCount);
        Plugin.Logger.LogInfo($"Tower suitcase opened: {string.Join(", ", __result.Where(o => o != null).Select(o => o.name))}");
    }

    [HarmonyPatch(typeof(Spawner), nameof(Spawner.SpawnItems))]
    [HarmonyPostfix]
    static void SpawnItemsPostfix(Spawner __instance, System.Collections.Generic.List<Transform> spawnSpots)
    {
        if (!VersusGame.Active || !VersusGame.IsMaster || !(__instance is Luggage) || spawnSpots.Count == 0) { return; }
        PhotonView view = __instance.GetComponent<PhotonView>();
        if (view == null || !VersusGame.IsTowerSuitcase(view.ViewID)) { return; }
        VersusOptions options = VersusGame.State.options;
        if (options.pathGuide && Random.value < VersusGame.PathGuideChance && SpawnTagged(VersusItemKind.PathGuide, spawnSpots[0], 0.4f))
        {
            VersusGame.Announce("Une lueur étrange sort d'une valise de la tour…", 4f);
        }
        if (options.prankGun && Random.value < VersusGame.PrankGunChanceInSuitcase && SpawnTagged(VersusItemKind.PrankGun, spawnSpots[0], 0.7f))
        {
            VersusGame.Announce("Un pistolet farceur dans une valise de la tour !", 4f);
        }
    }

    // A Versus item spawned in the world like the game's own loot, then tagged.
    static bool SpawnTagged(VersusItemKind kind, Transform spot, float lift)
    {
        if (!VersusItems.TryGetBaseItem(kind, out ushort itemID)) { return false; }
        Item prefab = Zorro.Core.SingletonAsset<ItemDatabase>.Instance.itemLookup[itemID];
        GameObject spawned = PhotonNetwork.InstantiateItemRoom(prefab.name, spot.position + Vector3.up * lift, spot.rotation);
        Item? item = spawned != null ? spawned.GetComponent<Item>() : null;
        if (item == null) { return false; }
        item.photonView.RPC("SetItemInstanceDataRPC", RpcTarget.All, VersusItems.CreateData(kind));
        Plugin.Logger.LogInfo($"Tower suitcase: {kind} spawned");
        return true;
    }
}

// Holding a teammate at the end of a rope weighs what carrying them on one's back weighs.
public class VersusTetherPatches
{
    [HarmonyPatch(typeof(CharacterAfflictions), nameof(CharacterAfflictions.UpdateWeight))]
    [HarmonyPostfix]
    static void UpdateWeightPostfix(CharacterAfflictions __instance)
    {
        if (!VersusTether.LocalBelaying || __instance.character == null || !__instance.character.IsLocal) { return; }
        float weight = __instance.GetCurrentStatus(CharacterAfflictions.STATUSTYPE.Weight);
        __instance.SetStatus(CharacterAfflictions.STATUSTYPE.Weight, weight + VersusTether.PartnerWeight);
    }
}

// The Œil du guide is built on the pirate compass, whose needle hunts suitcases: on the guide it points to the
// next campfire instead.
public class VersusGuideCompassPatches
{
    [HarmonyPatch(typeof(CompassPointer), "UpdateHeadingPirate")]
    [HarmonyPrefix]
    static bool UpdateHeadingPiratePrefix(CompassPointer __instance)
    {
        Item item = __instance.GetComponentInParent<Item>();
        if (item == null || VersusItems.GetKind(item) != VersusItemKind.PathGuide) { return true; }
        Campfire? fire = VersusLocal.NextCampfire();
        if (fire == null) { return true; }
        Vector3 toFire = fire.transform.position - __instance.transform.position;
        toFire.y = 0f;
        if (toFire.sqrMagnitude > 0.01f) { __instance.heading = toFire.normalized; }
        return false;
    }
}
