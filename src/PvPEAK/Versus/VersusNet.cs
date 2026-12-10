using Newtonsoft.Json;
using Photon.Pun;
using UnityEngine;

namespace PvPEAK.Versus;

// Lives on every Player object next to its PhotonView, like PvPEAK's Networking component.
// Requests go to the master client, which owns VersusState and broadcasts it back.
public class VersusNet : MonoBehaviourPun
{
    public PhotonView view = null!;

    public static VersusNet? Local
    {
        get
        {
            Player player = Player.localPlayer;
            return player != null ? player.GetComponent<VersusNet>() : null;
        }
    }

    public static VersusNet? ForUser(string userId)
    {
        return Plugin.player_mapping.TryGetValue(userId, out Player player) && player != null ? player.GetComponent<VersusNet>() : null;
    }

    public void Awake()
    {
        view = GetComponent<PhotonView>();
    }

    public static void ToMaster(string method, params object[] args)
    {
        VersusNet? local = Local;
        if (local == null) { return; }
        local.view.RPC(method, RpcTarget.MasterClient, args);
    }

    public static void ToAll(string method, params object[] args)
    {
        VersusNet? local = Local;
        if (local == null) { return; }
        local.view.RPC(method, RpcTarget.All, args);
    }

    // ---------- Master -> everyone ----------

    [PunRPC]
    public void RPC_SyncState(string json)
    {
        VersusGame.State = JsonConvert.DeserializeObject<VersusState>(json) ?? new VersusState();
        VersusGame.Synced = true;
    }

    [PunRPC]
    public void RPC_Announce(string text, float duration, string onlyUser)
    {
        if (onlyUser != "" && onlyUser != VersusGame.LocalUser) { return; }
        VersusHud.Toast(text, duration);
    }

    [PunRPC]
    public void RPC_BreakPiton(int viewID)
    {
        PhotonView pitonView = PhotonView.Find(viewID);
        if (pitonView == null) { return; }
        ClimbHandle handle = pitonView.GetComponent<ClimbHandle>();
        if (handle == null) { return; }
        GamefeelHandler.instance.AddPerlinShakeProximity(handle.transform.position, 4f);
        handle.Break();
    }

    [PunRPC]
    public void RPC_TrapBurst(string team, int type)
    {
        VersusLocal.OnTrapBurst(team, (TrapType)type);
    }

    [PunRPC]
    public void RPC_ApplyHeal(string user)
    {
        if (user != VersusGame.LocalUser) { return; }
        Character me = Character.localCharacter;
        if (me == null) { return; }
        me.refs.afflictions.SubtractStatus(CharacterAfflictions.STATUSTYPE.Injury, 0.3f);
        me.refs.afflictions.SubtractStatus(CharacterAfflictions.STATUSTYPE.Hunger, 0.3f);
        me.AddStamina(0.5f);
    }

    // ---------- Attacker -> target's own client ----------

    [PunRPC]
    public void RPC_Pushed(Vector3 force, string attacker)
    {
        VersusLocal.OnPushed(force, attacker);
    }

    [PunRPC]
    public void RPC_AnkleGrabbed(Vector3 direction, string attacker)
    {
        VersusLocal.OnAnkleGrabbed(direction, attacker);
    }

    [PunRPC]
    public void RPC_Zip()
    {
        VersusHud.Toast("Bruit de fermeture éclair dans ton dos…", 3f);
    }

    // ---------- Anyone -> master ----------

    [PunRPC] public void RPC_ReportArrival(string user, int campfire, int weight, bool alive, bool hasMagnifier, bool hasBingBong) => VersusGame.MasterArrival(user, campfire, weight, alive, hasMagnifier, hasBingBong);
    [PunRPC] public void RPC_ReportHelp(string helper, string target, bool inDanger) => VersusGame.MasterHelp(helper, target, inDanger);
    [PunRPC] public void RPC_ReportAttack(string attacker, string target, int kind) => VersusGame.MasterAttack(attacker, target, kind);
    [PunRPC] public void RPC_ReportMission(string user, string mission) => VersusGame.MasterMission(user, mission);
    [PunRPC] public void RPC_ReportFall(string user, float meters) => VersusGame.MasterFall(user, meters);
    [PunRPC] public void RPC_ReportPickpocket(string thief, string victim) => VersusGame.MasterNote($"{VersusGame.State.NameOf(thief)} a fouillé le sac de {VersusGame.State.NameOf(victim)}");
    [PunRPC] public void RPC_Note(string text) => VersusGame.MasterNote(text);
    [PunRPC] public void RPC_ReportDeath(string user) => VersusGame.MasterNote($"{VersusGame.State.NameOf(user)} est mort");
    [PunRPC] public void RPC_RequestPurchase(string user, int product) => VersusGame.MasterPurchase(user, (VersusProduct)product);
    [PunRPC] public void RPC_RequestGivePoints(string from, string to, int amount) => VersusGame.MasterGivePoints(from, to, amount);
    [PunRPC] public void RPC_ArmTrap(string user, int campfire) => VersusGame.MasterArmTrap(user, campfire);
    [PunRPC] public void RPC_MarkSabotage(int ropeView, string team) => VersusGame.MasterMarkSabotage(ropeView, team);
    [PunRPC] public void RPC_ClearSabotage(int ropeView) => VersusGame.MasterClearSabotage(ropeView);
    [PunRPC] public void RPC_MarkPiton(int pitonView, string team) => VersusGame.MasterMarkPiton(pitonView, team);
    [PunRPC] public void RPC_ClearPiton(int pitonView) => VersusGame.MasterClearPiton(pitonView);
    // Test menu and host options: only the host's own requests are accepted.
    [PunRPC] public void RPC_GodGive(string user, int kind, PhotonMessageInfo info) { if (FromHost(info)) { VersusGame.MasterGiveVersusItem(user, (VersusItemKind)kind, refund: 0); } }
    [PunRPC] public void RPC_GodGiveVanilla(string user, int itemID, PhotonMessageInfo info) { if (FromHost(info)) { VersusGame.MasterGiveVanilla(user, (ushort)itemID); } }
    [PunRPC] public void RPC_GodPoints(string user, int amount, PhotonMessageInfo info) { if (FromHost(info)) { VersusGame.MasterGodPoints(user, amount); } }
    [PunRPC] public void RPC_GodSoloTest(bool on, PhotonMessageInfo info) { if (FromHost(info)) { VersusGame.MasterSoloTest(on); } }
    [PunRPC] public void RPC_GodModifier(int modifier, PhotonMessageInfo info) { if (FromHost(info)) { VersusGame.MasterSetModifier((BiomeModifier)modifier); } }
    [PunRPC] public void RPC_RequestSync() => VersusGame.Broadcast();
    [PunRPC] public void RPC_Vote(string user, bool yes) => VersusGame.MasterVote(user, yes);
    [PunRPC] public void RPC_DepositRelics(string user, int count) => VersusGame.MasterDepositRelics(user, count);
    [PunRPC] public void RPC_SpawnFirstRelics(Vector3 spawn) { if (VersusGame.IsMaster) { VersusGame.SpawnRelicsForFirstBiome(spawn); } }
    [PunRPC] public void RPC_SetOptions(string json, PhotonMessageInfo info) { if (FromHost(info)) { VersusGame.MasterSetOptions(JsonConvert.DeserializeObject<VersusOptions>(json) ?? new VersusOptions()); } }

    // ---------- pistolet farceur ----------

    [PunRPC] public void RPC_PrankShot(string gun, int targetViewID, Vector3 origin, Vector3 hit, PhotonMessageInfo info) { if (info.Sender != null) { VersusGame.MasterPrankShot(info.Sender.UserId, gun, targetViewID, origin, hit); } }
    [PunRPC] public void RPC_PrankHit(int effect, Vector3 direction, string shooter, PhotonMessageInfo info) { if (FromHost(info)) { VersusPrank.OnHit((PrankEffect)effect, direction, shooter); } }
    [PunRPC] public void RPC_PrankGunEmpty(string gun, PhotonMessageInfo info) { if (FromHost(info)) { VersusPrank.OnGunEmpty(gun); } }

    // ---------- terrain: trapdoors, boulders, steps (VersusTerrain.cs) ----------
    [PunRPC] public void RPC_PlaceTrapdoor(Vector3 position, float yaw, PhotonMessageInfo info) { if (info.Sender != null) { VersusGame.MasterPlaceTrapdoor(info.Sender.UserId, position, yaw); } }
    [PunRPC] public void RPC_TrapdoorStep(int id, PhotonMessageInfo info) { if (info.Sender != null) { VersusGame.MasterTrapdoorStep(info.Sender.UserId, id); } }
    [PunRPC] public void RPC_TrapdoorVictim(string owner, PhotonMessageInfo info) { if (FromHost(info)) { VersusTerrain.OnFellInTrap(owner); } }
    [PunRPC] public void RPC_PlaceBoulder(Vector3 spot, Vector3 forward, PhotonMessageInfo info) { if (info.Sender != null) { VersusGame.MasterPlaceBoulder(info.Sender.UserId, spot, forward); } }
    [PunRPC] public void RPC_CarveStep(Vector3 point, Vector3 normal, PhotonMessageInfo info) { if (info.Sender != null) { VersusGame.MasterCarveStep(info.Sender.UserId, point, normal); } }

    // ---------- rope tether ----------

    [PunRPC] public void RPC_TieRope(string partner, PhotonMessageInfo info) { if (info.Sender != null) { VersusGame.MasterTie(info.Sender.UserId, partner); } }
    [PunRPC] public void RPC_UntieRope(PhotonMessageInfo info) { if (info.Sender != null) { VersusGame.MasterUntie(info.Sender.UserId); } }

    // ---------- duel arena ----------

    // The sender is always taken from Photon, never from an argument.
    [PunRPC] public void RPC_ArenaReached(PhotonMessageInfo info) { if (info.Sender != null) { VersusGame.MasterArenaReached(info.Sender.UserId); } }
    [PunRPC] public void RPC_DuelChallenge(string target, PhotonMessageInfo info) { if (info.Sender != null) { VersusGame.MasterChallenge(info.Sender.UserId, target); } }
    [PunRPC] public void RPC_DuelAnswer(bool accept, PhotonMessageInfo info) { if (info.Sender != null) { VersusGame.MasterDuelAnswer(info.Sender.UserId, accept); } }
    [PunRPC] public void RPC_DuelShot(int targetViewID, Vector3 origin, Vector3 hit, PhotonMessageInfo info) { if (info.Sender != null) { VersusGame.MasterDuelShot(info.Sender.UserId, targetViewID, origin, hit); } }
    // Visual only: the tracer of a shot, drawn on every machine.
    [PunRPC] public void RPC_DuelShotFx(Vector3 origin, Vector3 end) => VersusArenaFx.Tracer(origin, end);
    [PunRPC] public void RPC_DuelKnockdown(Vector3 direction, PhotonMessageInfo info) { if (FromHost(info)) { VersusDuelLocal.OnKnockdown(direction); } }
    [PunRPC] public void RPC_GodPlaceArena(Vector3 position, PhotonMessageInfo info) { if (FromHost(info)) { VersusGame.MasterPlaceArenaAt(position); } }
    [PunRPC] public void RPC_GodPlaceTower(Vector3 position, Vector3 forward, PhotonMessageInfo info) { if (FromHost(info)) { VersusGame.MasterPlaceTowerAt(position, forward); } }
    [PunRPC] public void RPC_GodEndDuel(string winner, PhotonMessageInfo info) { if (FromHost(info)) { VersusGame.MasterGodEndDuel(winner); } }

    // Sent by the host just before kicking a player with another mod version.
    [PunRPC] public void RPC_VersionRejected(string hostVersion, PhotonMessageInfo info) { if (FromHost(info)) { VersusVersionGate.SetRejected(hostVersion); } }

    static bool FromHost(PhotonMessageInfo info) => info.Sender != null && info.Sender.IsMasterClient;

    // Only the host may send WarpPlayerRPC (PEAK 3.1+). A player may only ask to warp their own character.
    [PunRPC]
    public void RPC_RequestWarp(int characterViewID, Vector3 position, PhotonMessageInfo info)
    {
        if (!VersusGame.IsMaster) { return; }
        PhotonView characterView = PhotonView.Find(characterViewID);
        if (characterView == null || info.Sender == null || characterView.OwnerActorNr != info.Sender.ActorNumber || characterView.GetComponent<Character>() == null) { return; }
        characterView.RPC("WarpPlayerRPC", RpcTarget.All, position, true);
    }
}
