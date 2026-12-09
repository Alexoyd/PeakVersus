using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Zorro.Core;

namespace PvPEAK.Versus;

// Duel arena, local player side: answering a challenge, going to the arena and back, the gun, the knockdown and
// the detour bonus. Everything follows the host's state, so a lost message only costs a frame or two.
public static class VersusDuelLocal
{
    const float ShotCooldown = 0.5f;
    const float MaxRange = 60f;

    static int gatheredDuel = -1;
    static Vector3 homePosition;
    static int placedRound = -1;
    static float placedAt;
    static float nextWarpRequest;
    static float nextGunCheck;
    static float shotCooldownUntil;
    static float wentHomeAt = -100f;
    static int reachedArena = -1;

    static string Me => VersusGame.LocalUser;
    static DuelRecord Duel => VersusGame.State.duel;
    public static bool AmDuelist => VersusGame.IsDuelist(Me);
    public static bool InvitePending => Duel.phase == DuelPhase.Invite && Duel.b == Me;

    public static void Reset()
    {
        gatheredDuel = -1;
        placedRound = -1;
        reachedArena = -1;
    }

    // Called every frame by VersusLocal, dead or alive.
    public static void Update(Character me)
    {
        UpdateInvite(me);
        if (VersusGame.DuelRunning) { UpdateGathered(me); }
        else if (gatheredDuel >= 0) { GoHome(me); }
        if (Time.time > nextGunCheck)
        {
            nextGunCheck = Time.time + 0.5f;
            if (AmDuelist) { EquipGun(me); } else { RemoveGuns(me); }
        }
        UpdateDetourBonus(me);
    }

    static void UpdateInvite(Character me)
    {
        if (!InvitePending) { return; }
        ConfigurationHandler config = Plugin.ConfigurationHandler;
        if (VersusLocal.KeyPressed(config.ConfigDuelDeclineKey.Value))
        {
            VersusNet.ToMaster(nameof(VersusNet.RPC_DuelAnswer), false);
            return;
        }
        if (!VersusLocal.KeyPressed(config.ConfigDuelAcceptKey.Value)) { return; }
        // We come back here after the duel: it must be a safe place to land.
        if (me.data.dead || me.data.isCarried || !me.data.isGrounded)
        {
            VersusHud.Toast("Pose les pieds sur terre pour accepter le duel", 2f);
            return;
        }
        VersusNet.ToMaster(nameof(VersusNet.RPC_DuelAnswer), true);
    }

    // ---------- going to the arena, and back ----------

    static void UpdateGathered(Character me)
    {
        DuelRecord duel = Duel;
        ArenaRecord? arena = VersusGame.State.arena;
        if (arena == null || me.data.dead) { return; }
        if (gatheredDuel != duel.id)
        {
            gatheredDuel = duel.id;
            homePosition = VersusLocal.SafeReturnPosition(me);
            placedRound = -1;
        }
        if (duel.phase == DuelPhase.Result) { return; }

        bool duelist = duel.a == Me || duel.b == Me;
        Vector3 spot = duelist ? arena.Pad(duel.a == Me ? 0 : 1) : arena.SpectatorSpot(duel.spectators.IndexOf(Me));
        bool newRound = duelist && duel.phase == DuelPhase.Countdown && placedRound != duel.round;
        if (newRound && Vector3.Distance(me.Center, spot) < 2f)
        {
            // Already on the pad: nothing to do for this round.
            placedRound = duel.round;
            newRound = false;
        }
        bool needPlace = placedRound < 0 || newRound;
        bool settled = Time.time - placedAt > 2.5f;
        bool misplaced = settled && (duelist
            ? !VersusGame.InArena(me.Center, 1f)
            : VersusGame.InArena(me.Center, 1f) || !VersusGame.InArena(me.Center, 25f));
        if ((!needPlace && !misplaced) || Time.time < nextWarpRequest) { return; }
        nextWarpRequest = Time.time + 1.5f;
        placedAt = Time.time;
        if (needPlace) { placedRound = duelist ? duel.round : 0; }
        else { VersusHud.Toast(duelist ? "Reste dans l'arène !" : "Pas touche, c'est leur duel !", 2f); }
        VersusNet.ToMaster(nameof(VersusNet.RPC_RequestWarp), me.photonView.ViewID, spot);
    }

    static void GoHome(Character me)
    {
        gatheredDuel = -1;
        placedRound = -1;
        wentHomeAt = Time.time;
        if (me.data.dead) { return; }
        VersusNet.ToMaster(nameof(VersusNet.RPC_RequestWarp), me.photonView.ViewID, homePosition);
        VersusHud.Toast("Fin du duel : retour à ta position", 3f);
    }

    // ---------- the gun ----------

    static byte? GunSlot(Player player)
    {
        foreach (ItemSlot slot in player.itemSlots)
        {
            if (!slot.IsEmpty() && VersusItems.GetKind(slot.data) == VersusItemKind.DuelGun) { return slot.itemSlotID; }
        }
        if (!player.tempFullSlot.IsEmpty() && VersusItems.GetKind(player.tempFullSlot.data) == VersusItemKind.DuelGun) { return TemporaryItemSlot.SLOT_INDEX; }
        return null;
    }

    static void EquipGun(Character me)
    {
        if (me.player == null || me.data.dead || Duel.phase == DuelPhase.Result) { return; }
        byte? gun = GunSlot(me.player);
        Optionable<byte> selected = me.refs.items.currentSelectedSlot;
        // The temporary hand slot is equipped by VersusLocal.UpdateTempSlot.
        if (gun == null || gun.Value == TemporaryItemSlot.SLOT_INDEX || (selected.IsSome && selected.Value == gun.Value)) { return; }
        me.refs.items.EquipSlot(Optionable<byte>.Some(gun.Value));
    }

    // Outside a duel nobody keeps a duel gun, wherever it came from.
    static void RemoveGuns(Character me)
    {
        Player player = me.player;
        if (player == null) { return; }
        Optionable<byte> selected = me.refs.items.currentSelectedSlot;
        foreach (ItemSlot slot in player.itemSlots.Append(player.tempFullSlot))
        {
            if (slot.IsEmpty() || VersusItems.GetKind(slot.data) != VersusItemKind.DuelGun) { continue; }
            // Empty first: switching away from a full temporary slot would drop the gun on the ground.
            player.EmptySlot(Optionable<byte>.Some(slot.itemSlotID));
            if (selected.IsSome && selected.Value == slot.itemSlotID) { me.refs.items.EquipSlot(Optionable<byte>.None); }
        }
    }

    // During a duel the duelists only hold the gun.
    public static bool BlocksEquip(Character character, Optionable<byte> slot)
    {
        if (character == null || !character.IsLocal || !AmDuelist || Duel.phase == DuelPhase.Result || character.player == null) { return false; }
        byte? gun = GunSlot(character.player);
        return gun != null && (slot.IsNone || slot.Value != gun.Value);
    }

    public static bool BlocksItemUse(Item item)
    {
        Character holder = item.holderCharacter;
        return holder != null && holder.IsLocal && AmDuelist && VersusItems.GetKind(item) != VersusItemKind.DuelGun;
    }

    public static void Fire(Character me, Item gun)
    {
        if (Time.time < shotCooldownUntil) { return; }
        bool live = Duel.phase == DuelPhase.Fight && AmDuelist;
        if (!live && !VersusGame.State.soloTest)
        {
            VersusHud.Toast(AmDuelist ? "Attends le « TIREZ ! »" : "Le pistolet ne tire que pendant un duel", 1.5f);
            return;
        }
        shotCooldownUntil = Time.time + ShotCooldown;
        Camera cam = Camera.main;
        if (cam == null) { return; }
        Vector3 origin = cam.transform.position;
        Vector3 direction = cam.transform.forward;
        float range = MaxRange;
        if (Physics.Raycast(origin, direction, out RaycastHit wall, MaxRange, HelperFunctions.terrainMapMask, QueryTriggerInteraction.Ignore)) { range = wall.distance; }
        Vector3 end = origin + direction * range;
        Character? target = null;
        foreach (RaycastHit hit in Physics.SphereCastAll(origin, 0.3f, direction, range, LayerMask.GetMask("Character"), QueryTriggerInteraction.Ignore).OrderBy(h => h.distance))
        {
            if (!CharacterRagdoll.TryGetCharacterFromCollider(hit.collider, out Character character) || character == null || character == me) { continue; }
            // Shots go through spectators.
            if (!VersusGame.IsDuelist(VersusGame.UserOf(character))) { continue; }
            target = character;
            end = hit.point == Vector3.zero ? character.Center : hit.point;
            break;
        }
        VersusNet.ToAll(nameof(VersusNet.RPC_DuelShotFx), gun.transform.position, end);
        PlayShotSound(gun);
        if (live && target != null)
        {
            VersusNet.ToMaster(nameof(VersusNet.RPC_DuelShot), target.photonView.ViewID, origin, end);
        }
    }

    static void PlayShotSound(Item gun)
    {
        Action_RaycastDart dart = gun.GetComponentInChildren<Action_RaycastDart>(true);
        if (dart != null && dart.shotSFX != null) { dart.shotSFX.Play(gun.transform.position); }
    }

    public static void OnKnockdown(Vector3 direction)
    {
        Character me = Character.localCharacter;
        if (me == null || me.data.dead) { return; }
        if (me.data.isClimbingAnything) { me.refs.climbing.StopAnyClimbing(); }
        me.Fall(2f);
        me.AddForce(direction * 350f + Vector3.up * 200f);
        VersusHud.Toast("Touché ! Tu te relèves pour la manche suivante", 2.5f);
    }

    // ---------- detour bonus ----------

    static void UpdateDetourBonus(Character me)
    {
        ArenaRecord? arena = VersusGame.State.arena;
        if (arena == null || VersusGame.DuelRunning || me.data.dead || reachedArena == arena.id || arena.visited.Contains(Me)) { return; }
        // Right after a duel everyone is still standing at the arena, waiting for the warp home.
        if (Time.time - wentHomeAt < 5f || !VersusGame.InArena(me.Center)) { return; }
        reachedArena = arena.id;
        VersusNet.ToMaster(nameof(VersusNet.RPC_ArenaReached));
    }
}
