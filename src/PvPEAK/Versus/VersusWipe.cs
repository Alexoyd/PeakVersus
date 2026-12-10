using System.Collections;
using System.Linq;
using HarmonyLib;
using Photon.Pun;
using UnityEngine;
using Zorro.Core;

namespace PvPEAK.Versus;

// No game over in Versus. When the last living player dies, everyone gets back up at the last lit campfire and
// the biome starts again (fog back at its start), for a points penalty. A second wipe right after the first
// means something kills at that fire (lava, fog): then the game is allowed to end, rather than looping.
public static partial class VersusGame
{
    public const int WipePenalty = 2;
    const float WipeDelay = 3f;
    const float WipeLoopGuard = 30f;

    static bool wipePending;
    static float lastWipeAt = -100f;

    // True when the wipe is handled here and the game must not end.
    public static bool MasterTeamWipe()
    {
        if (!IsMaster) { return false; }
        if (wipePending) { return true; }
        if (Time.time - lastWipeAt < WipeLoopGuard || VersusLocal.Instance == null) { return false; }
        Vector3? fire = WipeRespawnPoint();
        if (fire == null) { return false; }
        wipePending = true;
        lastWipeAt = Time.time;
        RefreshRoster();
        foreach (string user in State.playerNames.Keys.ToList())
        {
            AddPoints(user, -System.Math.Min(WipePenalty, State.Wallet(user)));
        }
        Announce($"Tout le monde est tombé ! Retour au dernier feu, on recommence le biome (−{WipePenalty} pts chacun)", 7f);
        State.chronicle.Add("Hécatombe : les quatre grimpeurs sont tombés, retour au dernier feu");
        Broadcast();
        VersusLocal.Instance.StartCoroutine(ReviveEveryone(fire.Value));
        return true;
    }

    // The last campfire lit (start of the current biome), or the crash site on the beach.
    static Vector3? WipeRespawnPoint()
    {
        Campfire? lit = Plugin.CampfireList
            .Where(c => c != null && c.state != Campfire.FireState.Off && (c.transform.parent == null || !c.transform.parent.name.ToLower().Contains("wings")))
            .OrderByDescending(c => (int)c.advanceToSegment)
            .FirstOrDefault();
        if (lit != null) { return lit.transform.position; }
        Campfire? beach = Plugin.CampfireList.FirstOrDefault(c => c != null && c.transform.parent != null && c.transform.parent.name.ToLower().Contains("wings"));
        return beach != null ? beach.transform.position : null;
    }

    static IEnumerator ReviveEveryone(Vector3 fire)
    {
        // Let the last death play out before everyone stands up again.
        yield return new WaitForSeconds(WipeDelay);
        try
        {
            ResetFogToBiomeStart();
            int index = 0;
            foreach (Character character in PlayerHandler.GetAllPlayerCharacters().Where(c => c != null && !c.isBot))
            {
                Vector3 spot = fire + Quaternion.Euler(0f, index++ * 90f, 0f) * Vector3.forward * 2.5f + Vector3.up * 1.5f;
                character.photonView.RPC("RPCA_ReviveAtPosition", RpcTarget.All, spot, true, -1);
            }
        }
        finally
        {
            wipePending = false;
        }
    }

    // The fog goes back to where it started for this biome, still, for everyone.
    static void ResetFogToBiomeStart()
    {
        OrbFogHandler fog = Singleton<OrbFogHandler>.Instance;
        if (fog == null || fog.origins == null || fog.currentID >= fog.origins.Length) { return; }
        fog.photonView.RPC("RPC_InitFog", RpcTarget.All, fog.currentID, fog.origins[fog.currentID].size, false, false);
    }
}

public class VersusWipePatches
{
    // The game ends when every character is dead: in Versus, the host turns that into a wipe instead.
    [HarmonyPatch(typeof(Character), nameof(Character.CheckEndGame))]
    [HarmonyPrefix]
    static bool CheckEndGamePrefix()
    {
        if (!VersusGame.Active || !PhotonNetwork.IsMasterClient || !VersusGame.State.options.wipeRespawn) { return true; }
        if (Character.AllCharacters.Any(c => c != null && !c.isBot && !c.data.dead)) { return true; }
        return !VersusGame.MasterTeamWipe();
    }

    // Dead players follow their own team: watching the enemies was a free scouting report. Once the whole team is
    // down there is nothing left to report to, and staring at a frozen camera is no fun: the enemies can be watched.
    [HarmonyPatch(typeof(CharacterData), nameof(CharacterData.canBeSpectated), MethodType.Getter)]
    [HarmonyPostfix]
    static void CanBeSpectatedPostfix(CharacterData __instance, ref bool __result)
    {
        if (!__result || !VersusGame.Active || !VersusGame.State.options.teamSpectate) { return; }
        Character me = Character.localCharacter;
        if (me == null || me.data == __instance) { return; }
        Character other = __instance.GetComponent<Character>();
        if (other == null || other.isBot) { return; }
        string team = VersusGame.TeamKey(me);
        if (VersusGame.TeamKey(other) == team) { return; }
        bool teammateStanding = Character.AllCharacters.Any(c => c != null && c != me && !c.isBot && !c.data.dead && VersusGame.TeamKey(c) == team);
        if (teammateStanding) { __result = false; }
    }
}
