using System.Collections;
using HarmonyLib;
using Peak.Network;
using Photon.Pun;
using PvPEAK.GameObjects;
using UnityEngine;
using Zorro.UI.Modal;

namespace PvPEAK.Versus;

// Everyone in a PEAK Versus game must run the same mod version. The host turns away any other version
// (older versions included: the game's own "kicked" RPC works on every client), and a player who joins a
// host with another version leaves on their own. Both see a message saying which versions are involved.
public static class VersusVersionGate
{
    const string RoomProperty = "PeakVersusVersion";
    // A player without the mod never reports a version: give slow PCs time to load the level first.
    const float NoVersionTimeout = 45f;

    static string? pendingTitle;
    static string? pendingBody;
    static bool checkingHost;

    // ---------- host ----------

    // Lets joining players compare versions as soon as they enter the room.
    public static void PublishHostVersion()
    {
        if (!PhotonNetwork.IsMasterClient || PhotonNetwork.CurrentRoom == null || !Plugin.ItsPvPEAK) { return; }
        PhotonNetwork.CurrentRoom.SetCustomProperties(new ExitGames.Client.Photon.Hashtable { { RoomProperty, Plugin.Version } });
    }

    public static IEnumerator CheckJoiningPlayer(Photon.Realtime.Player joining, PlayerConnectionLog log)
    {
        float waited = 0f;
        string? version = null;
        Player? player = null;
        while (waited < NoVersionTimeout)
        {
            if (!InRoom(joining)) { yield break; }
            player = PlayerHandler.GetPlayer(joining.ActorNumber);
            Networking? networking = player != null ? player.GetComponent<Networking>() : null;
            version = networking != null ? networking.PvPEAKVersion : null;
            if (version != null) { break; }
            yield return new WaitForSeconds(0.5f);
            waited += 0.5f;
        }
        if (version == Plugin.Version || !InRoom(joining)) { yield break; }

        string text = version == null
            ? $"{joining.NickName} n'a pas PEAK Versus : refusé."
            : $"{joining.NickName} a PEAK Versus {version}, toi la {Plugin.Version} : refusé. Il doit installer la même version.";
        Plugin.Logger.LogInfo($"Version gate: {text}");
        VersusHud.Toast(text, 10f);
        log.AddMessage($"{log.GetColorTag(log.leftColor)}{text}");

        if (player != null)
        {
            // Players with this version or a newer one show the exact versions instead of the game's generic message.
            VersusNet? net = player.GetComponent<VersusNet>();
            if (net != null) { net.view.RPC(nameof(VersusNet.RPC_VersionRejected), joining, Plugin.Version); }
            yield return new WaitForSeconds(0.25f);
            // The game's own kick, without the session ban it adds: once updated, the player can come back.
            player.photonView.RPC("RPC_GetKicked", joining);
        }
        yield return new WaitForSeconds(3f);
        if (InRoom(joining)) { NetCode.Session.Kick(joining.UserId); }
    }

    static bool InRoom(Photon.Realtime.Player player)
    {
        return PhotonNetwork.CurrentRoom != null && PhotonNetwork.CurrentRoom.Players.ContainsKey(player.ActorNumber);
    }

    // ---------- joining player ----------

    // Called when the host says this is a PEAK Versus game.
    public static void CheckHostVersion()
    {
        Photon.Realtime.Room room = PhotonNetwork.CurrentRoom;
        if (PhotonNetwork.IsMasterClient || room == null || checkingHost || VersusLocal.Instance == null) { return; }
        checkingHost = true;
        VersusLocal.Instance.StartCoroutine(WaitForHostVersion());
    }

    static IEnumerator WaitForHostVersion()
    {
        // The host publishes its version when it opens the room; allow a moment for it to arrive.
        for (float waited = 0f; waited < 5f; waited += 0.5f)
        {
            if (HostVersion() != null) { break; }
            yield return new WaitForSeconds(0.5f);
        }
        checkingHost = false;
        if (PhotonNetwork.CurrentRoom == null || PhotonNetwork.IsMasterClient) { yield break; }
        string? host = HostVersion();
        if (host == Plugin.Version) { yield break; }
        Plugin.Logger.LogInfo($"Version gate: host runs {host ?? "an older version"}, leaving");
        SetRejected(host);
        NetworkConnector.ChangeConnectionState<KickedState>();
    }

    static string? HostVersion()
    {
        Photon.Realtime.Room room = PhotonNetwork.CurrentRoom;
        return room != null && room.CustomProperties.TryGetValue(RoomProperty, out object value) ? value as string : null;
    }

    // hostVersion null: the host runs a version from before this check existed (0.1.4 or older).
    public static void SetRejected(string? hostVersion)
    {
        string versions = hostVersion != null
            ? $"L'hôte a PEAK Versus {hostVersion}, et toi la {Plugin.Version}."
            : $"L'hôte a une ancienne version de PEAK Versus (0.1.4 ou avant), et toi la {Plugin.Version}.";
        pendingTitle = "Version de PEAK Versus différente";
        pendingBody = versions + "\n\nTout le monde doit avoir la même version : téléchargez PeakVersus-Setup.exe sur la page GitHub de PEAK Versus et relancez-le.";
    }

    public static bool TakeRejection(out string title, out string body)
    {
        title = pendingTitle ?? "";
        body = pendingBody ?? "";
        if (pendingTitle == null) { return false; }
        pendingTitle = null;
        pendingBody = null;
        return true;
    }
}

public class VersusVersionGatePatches
{
    // Back on the title screen after a rejection: say why, instead of the game's generic "you were kicked".
    [HarmonyPatch(typeof(KickedState), nameof(KickedState.DisplayModal))]
    [HarmonyPrefix]
    static bool DisplayModalPrefix()
    {
        if (!VersusVersionGate.TakeRejection(out string title, out string body)) { return true; }
        LoadingScreenHandler.KillCurrentLoadingScreen();
        Modal.OpenModal(new DefaultHeaderModalOption(title, body), new ModalButtonsOption(new ModalButtonsOption.Option[]
        {
            new ModalButtonsOption.Option(LocalizedText.GetText("OK"), delegate { }),
        }));
        return false;
    }
}
