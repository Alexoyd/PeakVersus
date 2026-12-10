using System.Linq;
using UnityEngine;

namespace PvPEAK.Versus;

// Rope tether, host side: two teammates tied with a real rope from the game. The rope is used up by the knot
// and given back to whoever unties it.
public static partial class VersusGame
{
    public const float TetherLength = 8f;   // about 13 m

    static ushort? RopeItem() => PickItem(new[] { "RopeSpool" });

    static void GiveRopeBack(string user)
    {
        ushort? rope = RopeItem();
        if (rope != null && StillThere(user)) { MasterGiveVanilla(user, rope.Value); }
    }

    public static void MasterTie(string user, string partner)
    {
        if (!IsMaster) { return; }
        RefreshRoster();
        string team = State.TeamOf(user);
        string problem =
            !State.options.tether ? "L'encordement est désactivé par l'hôte (F6)"
            : user == partner || team == "" || State.TeamOf(partner) != team ? "On ne s'encorde qu'avec un coéquipier"
            : !StillThere(user) || !StillThere(partner) ? "Ton coéquipier n'est pas en état de s'encorder"
            : State.TetherOf(user) != null || State.TetherOf(partner) != null ? "L'un de vous est déjà encordé"
            : "";
        if (problem != "")
        {
            GiveRopeBack(user);
            Announce(problem, 3f, user);
            return;
        }
        State.tethers.Add(new TetherRecord { a = user, b = partner, length = TetherLength });
        Announce($"{State.NameOf(user)} et {State.NameOf(partner)} sont encordés", 4f);
        Broadcast();
    }

    public static void MasterUntie(string user)
    {
        if (!IsMaster) { return; }
        TetherRecord? tether = State.TetherOf(user);
        if (tether == null) { return; }
        State.tethers.Remove(tether);
        GiveRopeBack(user);
        Announce($"{State.NameOf(tether.a)} et {State.NameOf(tether.b)} ne sont plus encordés", 3f);
        Broadcast();
    }

    // A tied player died or left: the rope comes off and goes back to whoever is still there.
    static void CheckTethers()
    {
        bool changed = false;
        foreach (TetherRecord tether in State.tethers.ToList())
        {
            bool aThere = StillThere(tether.a);
            bool bThere = StillThere(tether.b);
            if (aThere && bThere) { continue; }
            State.tethers.Remove(tether);
            if (aThere) { GiveRopeBack(tether.a); } else if (bThere) { GiveRopeBack(tether.b); }
            changed = true;
        }
        if (changed) { Broadcast(); }
    }
}

// Rope tether, local side. Each machine only moves its own character, as PEAK 3.1 requires.
// - The rope never stretches: whoever moves away from the partner beyond the rope length loses that motion,
//   except the one holding a hanging partner, who can climb on and haul them up.
// - The one hanging below is caught and pulled back to rope length, and gets no stamina back while dangling:
//   being carried must not be a free rest.
// - The one above is a human piton, never for free: the partner's weight is added to theirs (the game's own
//   +8 load for carrying a player), and holding costs stamina, little on a ledge, a lot on a wall, where a full
//   bar lasts about 5 seconds. Out of stamina, they lose their grip and get dragged down.
public class VersusTether : MonoBehaviour
{
    const float TieRange = 4f;
    const float PullAcceleration = 40f;
    const float MaxPull = 60f;

    // The game's own load for carrying a player on one's back: 8 points, 0.025 of the bar each.
    public const float PartnerWeight = 8 * 0.025f;

    LineRenderer[] lines = new LineRenderer[0];
    float nextDragWarning;

    // Read by the weight patch: while true, the partner's weight is added to ours.
    public static bool LocalBelaying { get; private set; }

    static string Me => VersusGame.LocalUser;

    static Character? CharacterOf(string user)
    {
        return Plugin.player_mapping.TryGetValue(user, out Player player) && player != null ? player.character : null;
    }

    static bool Supported(Character character) => character.data.isGrounded || character.data.isClimbing || character.data.isRopeClimbing;

    static bool OutOfStamina(Character character) => character.data.currentStamina + character.data.extraStamina <= 0.01f;

    static bool HoldsRope(Character me) => me.data.currentItem != null && me.data.currentItem.GetComponent<RopeSpool>() != null && VersusItems.HeldKind(me) == VersusItemKind.None;

    // Rope taut, me holding a partner who hangs below: the situations where I am the human piton.
    static bool Belaying(Character me, Character partner, TetherRecord tether, float distance)
    {
        return distance > tether.length && partner.Center.y < me.Center.y - 1f && !Supported(partner) && Supported(me);
    }

    void Update()
    {
        Character me = Character.localCharacter;
        if (me == null || !VersusGame.Active)
        {
            DrawRopes();
            return;
        }
        if (VersusLocal.KeyPressed(Plugin.ConfigurationHandler.ConfigTetherKey.Value)) { ToggleTie(me); }
        UpdateBelay(me);
        DrawRopes();
    }

    void ToggleTie(Character me)
    {
        if (me.data.dead) { return; }
        if (VersusGame.State.TetherOf(Me) != null)
        {
            VersusNet.ToMaster(nameof(VersusNet.RPC_UntieRope));
            return;
        }
        if (!VersusGame.State.options.tether)
        {
            VersusHud.Toast("L'encordement est désactivé par l'hôte (F6)", 2.5f);
            return;
        }
        if (!HoldsRope(me))
        {
            VersusHud.Toast("Prends une corde en main pour t'encorder à un coéquipier", 2.5f);
            return;
        }
        string myTeam = VersusGame.TeamKey(me);
        Character? partner = Character.AllCharacters
            .Where(c => c != null && c != me && !c.isBot && !c.data.dead && VersusGame.TeamKey(c) == myTeam && Vector3.Distance(c.Center, me.Center) <= TieRange)
            .OrderBy(c => Vector3.Distance(c.Center, me.Center))
            .FirstOrDefault();
        if (partner == null)
        {
            VersusHud.Toast($"Approche-toi d'un coéquipier (moins de {TieRange * CharacterStats.unitsToMeters:0} m) pour t'encorder", 2.5f);
            return;
        }
        // The knot uses the rope; the host gives it back if the tie is refused.
        VersusItems.ConsumeHeld(me, useCharges: false);
        VersusNet.ToMaster(nameof(VersusNet.RPC_TieRope), VersusGame.UserOf(partner));
    }

    void SetBelaying(Character me, bool belaying)
    {
        if (belaying == LocalBelaying) { return; }
        LocalBelaying = belaying;
        me.refs.afflictions.UpdateWeight();
    }

    void UpdateBelay(Character me)
    {
        TetherRecord? tether = VersusGame.State.TetherOf(Me);
        Character? partner = tether != null ? CharacterOf(tether.Partner(Me)) : null;
        if (tether == null || partner == null || partner.data.dead || me.data.dead || VersusGame.DuelRunning)
        {
            SetBelaying(me, false);
            return;
        }
        float distance = Vector3.Distance(me.Center, partner.Center);
        // Dangling at the end of the rope is no rest: no stamina comes back.
        if (distance > tether.length && !Supported(me) && me.Center.y < partner.Center.y) { me.data.sinceUseStamina = 0f; }
        bool belaying = Belaying(me, partner, tether, distance);
        SetBelaying(me, belaying);
        if (!belaying) { return; }

        if (OutOfStamina(me))
        {
            // The human piton gives way.
            if (me.data.isClimbingAnything) { me.refs.climbing.StopAnyClimbing(); }
            me.Fall(1f);
            if (Time.time > nextDragWarning)
            {
                nextDragWarning = Time.time + 3f;
                VersusHud.Toast($"Plus de force : {VersusGame.State.NameOf(tether.Partner(Me))} t'entraîne !", 2.5f);
            }
            return;
        }
        // On top of what the game already charges for climbing (0.2 per second when moving): on a wall a full
        // bar lasts about 5 seconds, less with the shorter bar the extra weight leaves.
        float vertical = Mathf.Clamp01((me.Center.y - partner.Center.y) / Mathf.Max(0.1f, distance));
        float rate = me.data.isClimbing ? 0.20f * (0.7f + 0.3f * vertical)
            : me.data.isRopeClimbing ? 0.12f * (0.6f + 0.4f * vertical)
            : Vector3.Angle(me.data.groundNormal, Vector3.up) < 20f ? 0.03f * (0.6f + 0.4f * vertical)
            : 0.06f * (0.6f + 0.4f * vertical);
        me.UseStamina(rate * Time.deltaTime, true, true);
        if (Time.time > nextDragWarning)
        {
            nextDragWarning = Time.time + 3f;
            VersusHud.Toast($"Tu retiens {VersusGame.State.NameOf(tether.Partner(Me))} : ça te coûte de l'endurance", 2f);
        }
    }

    void FixedUpdate()
    {
        Character me = Character.localCharacter;
        if (me == null || me.data.dead || !VersusGame.Active || VersusGame.DuelRunning) { return; }
        TetherRecord? tether = VersusGame.State.TetherOf(Me);
        if (tether == null) { return; }
        Character? partner = CharacterOf(tether.Partner(Me));
        if (partner == null || partner.data.dead) { return; }
        Vector3 toPartner = partner.Center - me.Center;
        float distance = toPartner.magnitude;
        // Beyond three rope lengths someone was teleported (shortcut, respawn): the rope waits for them.
        if (distance <= tether.length || distance > tether.length * 3f) { return; }
        Vector3 direction = toPartner / distance;

        // Holding a hanging partner: free to climb on and haul them up (they follow on their side).
        if (Belaying(me, partner, tether, distance) && !OutOfStamina(me)) { return; }

        // The rope does not stretch: no more speed away from the partner.
        foreach (Bodypart part in me.refs.ragdoll.partList)
        {
            Rigidbody rig = part.Rig;
            if (rig == null || rig.isKinematic) { continue; }
            float away = Vector3.Dot(rig.linearVelocity, -direction);
            if (away > 0f) { rig.linearVelocity += direction * away; }
        }

        // Hanging (or dragged by a partner who gave way): pulled back to rope length.
        // Also when the rope is clearly over-stretched: the partner above is hauling us.
        bool anchored = Supported(me) && !OutOfStamina(me);
        bool hanging = !Supported(me) && me.Center.y < partner.Center.y;
        if (hanging || !anchored || distance > tether.length + 1.5f)
        {
            me.AddForce(direction * Mathf.Min((distance - tether.length) * PullAcceleration, MaxPull));
        }
    }

    // ---------- the visible rope ----------

    void DrawRopes()
    {
        var tethers = VersusGame.Active ? VersusGame.State.tethers : new System.Collections.Generic.List<TetherRecord>();
        if (lines.Length != tethers.Count)
        {
            foreach (LineRenderer old in lines) { if (old != null) { Destroy(old.gameObject); } }
            lines = tethers.Select(_ => NewRope()).ToArray();
        }
        for (int i = 0; i < tethers.Count; i++)
        {
            Character? a = CharacterOf(tethers[i].a);
            Character? b = CharacterOf(tethers[i].b);
            LineRenderer line = lines[i];
            if (line == null) { continue; }
            bool visible = a != null && b != null && !a.data.dead && !b.data.dead && Vector3.Distance(a.Center, b.Center) < tethers[i].length * 3f;
            line.enabled = visible;
            if (!visible) { continue; }
            Vector3 start = a!.Center;
            Vector3 end = b!.Center;
            // A slack rope sags; a taut one is straight.
            float slack = Mathf.Max(0f, tethers[i].length - Vector3.Distance(start, end));
            Vector3 middle = (start + end) * 0.5f + Vector3.down * slack * 0.5f;
            for (int p = 0; p < line.positionCount; p++)
            {
                float t = p / (float)(line.positionCount - 1);
                line.SetPosition(p, Vector3.Lerp(Vector3.Lerp(start, middle, t), Vector3.Lerp(middle, end, t), t));
            }
        }
    }

    LineRenderer NewRope()
    {
        GameObject rope = new("PeakVersus rope");
        rope.transform.SetParent(transform, false);
        LineRenderer line = rope.AddComponent<LineRenderer>();
        Material? material = VersusArenaFx.LineMaterial();
        if (material != null) { line.sharedMaterial = material; }
        Color brown = new(0.45f, 0.32f, 0.18f, 1f);
        line.startColor = brown;
        line.endColor = brown;
        line.startWidth = 0.06f;
        line.endWidth = 0.06f;
        line.positionCount = 12;
        line.useWorldSpace = true;
        line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        return line;
    }
}
