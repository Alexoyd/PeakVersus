using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Photon.Pun;
using UnityEngine;
using Zorro.Core;
using Object = UnityEngine.Object;
using Random = UnityEngine.Random;

namespace PvPEAK.Versus;

// Traps, blocks and blasts on the terrain:
// - Trappe de branches: a floor of branches placed on the ground or over a short drop. It holds for its own team
//   and gives way under an opponent (short tumble, never a deadly drop).
// - Rocher à poser: a boulder of the biome dropped in front of you to bar a passage; it crumbles after 4 minutes.
// - Dynamite (the game's own): its blast breaks placed boulders and trapdoors, and the small pieces of the map
//   around it (rocks, trees, props): those are hidden on every machine and burst into debris.
// - Pioche (off unless the host switches it on in F6): cuts a step into a wall.
// The host decides everything and keeps it in VersusState; every machine rebuilds it the same way (VersusTerrain).
public static partial class VersusGame
{
    public const int TrapdoorsPerTeam = 2;
    public const int BouldersPerTeam = 2;
    public const double BoulderSeconds = 240;
    public const float TrapdoorLength = 2.6f;
    public const float TrapdoorWidth = 1.7f;
    public const float TrapdoorMaxDrop = 4f;     // over a gap: deep enough to hurt your pride, never your life
    public const float BlastRadius = 6.5f;
    const float BreakMaxWidth = 7f;
    const float BreakMaxHeight = 14f;
    const int BreakMaxPieces = 12;
    const int MaxSteps = 60;
    static int terrainCounter;
    static ushort? dynamiteItem;

    static bool MasterGiveDynamite(string user)
    {
        dynamiteItem ??= SingletonAsset<ItemDatabase>.Instance.itemLookup
            .Where(e => e.Value != null && e.Value.GetComponent<Dynamite>() != null)
            .Select(e => (ushort?)e.Key).FirstOrDefault();
        if (dynamiteItem == null) { return false; }
        if (!Plugin.player_mapping.TryGetValue(user, out Player player) || player == null || !player.itemSlots.Any(slot => slot.IsEmpty())) { return false; }
        return player.AddItem(dynamiteItem.Value, null!, out ItemSlot _);
    }

    // The client spent the item before asking: a refused placement gives it back.
    static void GiveBack(string user, VersusItemKind kind, string why)
    {
        Announce(why, 3f, user);
        MasterGiveVersusItem(user, kind, refund: 0, allowHandSlot: true);
    }

    public static void MasterPlaceTrapdoor(string user, Vector3 position, float yaw)
    {
        if (!IsMaster || !Active) { return; }
        RefreshRoster();
        Character? me = CharacterOf(user);
        if (me == null || me.data.dead || Vector3.Distance(me.Center, position) > 7f) { return; }
        if (PrankForbiddenAt(position))
        {
            GiveBack(user, VersusItemKind.Trapdoor, "Pas de trappe près d'un feu ou de l'arène");
            return;
        }
        if (!State.options.trapdoorOverGap && !Physics.Raycast(position + Vector3.up * 0.5f, Vector3.down, 1.2f, HelperFunctions.terrainMapMask, QueryTriggerInteraction.Ignore))
        {
            GiveBack(user, VersusItemKind.Trapdoor, "Trappe au-dessus du vide désactivée par l'hôte : pose-la sur le sol");
            return;
        }
        string team = State.TeamOf(user);
        List<TrapdoorRecord> mine = State.trapdoors.Where(t => t.team == team && !t.fallen).OrderBy(t => t.id).ToList();
        while (mine.Count >= TrapdoorsPerTeam)
        {
            State.trapdoors.Remove(mine[0]);
            mine.RemoveAt(0);
        }
        State.trapdoors.Add(new TrapdoorRecord
        {
            id = ++terrainCounter, team = team, owner = user,
            x = position.x, y = position.y, z = position.z, yaw = yaw, armedAt = Now + 2,
        });
        Announce($"Trappe posée : elle tient pour ton équipe et cède sous un adversaire ({TrapdoorsPerTeam} max par équipe)", 3f, user);
        Broadcast();
    }

    public static void MasterTrapdoorStep(string user, int id)
    {
        if (!IsMaster || !Active) { return; }
        TrapdoorRecord? trap = State.trapdoors.FirstOrDefault(t => t.id == id);
        Character? victim = CharacterOf(user);
        if (trap == null || trap.fallen || Now < trap.armedAt || victim == null || victim.data.dead) { return; }
        // In solo test (F8), your own trap catches you: the only way to try it alone.
        if ((State.TeamOf(user) == trap.team && !State.soloTest) || Vector3.Distance(victim.Center, new Vector3(trap.x, trap.y, trap.z)) > 4f) { return; }
        trap.fallen = true;
        trap.fallenAt = Now;
        ForUser(user)?.view.RPC(nameof(VersusNet.RPC_TrapdoorVictim), victim.photonView.Owner, trap.owner);
        Announce($"{State.NameOf(user)} est tombé dans ta trappe !", 3f, trap.owner);
        State.chronicle.Add($"{State.NameOf(user)} est tombé dans la trappe de {State.NameOf(trap.owner)}");
        Broadcast();
    }

    public static void MasterPlaceBoulder(string user, Vector3 spot, Vector3 forward)
    {
        if (!IsMaster || !Active) { return; }
        RefreshRoster();
        Character? me = CharacterOf(user);
        if (me == null || me.data.dead || Vector3.Distance(me.Center, spot) > 8f) { return; }
        if (PrankForbiddenAt(spot))
        {
            GiveBack(user, VersusItemKind.Boulder, "Pas de rocher près d'un feu ou de l'arène");
            return;
        }
        if (!Physics.Raycast(spot + Vector3.up * 4f, Vector3.down, out RaycastHit ground, 10f, HelperFunctions.terrainMapMask, QueryTriggerInteraction.Ignore))
        {
            GiveBack(user, VersusItemKind.Boulder, "Pas de sol pour poser le rocher ici");
            return;
        }
        if (Character.AllCharacters.Any(c => c != null && !c.data.dead && Vector3.Distance(c.Center, ground.point) < 2.2f))
        {
            GiveBack(user, VersusItemKind.Boulder, "Quelqu'un est juste là : pas de rocher sur la tête");
            return;
        }
        int segment = Singleton<MapHandler>.Instance != null ? Singleton<MapHandler>.Instance.currentSegment : 0;
        List<MeshFilter> rocks = RockTemplates(segment);
        if (rocks.Count == 0)
        {
            GiveBack(user, VersusItemKind.Boulder, "Aucun rocher utilisable dans ce biome");
            return;
        }
        MeshFilter rock = rocks[Random.Range(0, rocks.Count)];
        MeshCollider collider = rock.GetComponent<MeshCollider>();
        Bounds bounds = rock.sharedMesh.bounds;
        float scale = Mathf.Clamp(2.8f / Mathf.Max(0.1f, Mathf.Max(bounds.size.x, bounds.size.z)), 0.15f, 6f);
        if (bounds.size.y * scale < 1.8f) { scale = Mathf.Min(6f, 1.8f / Mathf.Max(0.1f, bounds.size.y)); }
        float yaw = Quaternion.LookRotation(new Vector3(forward.x, 0f, forward.z).normalized).eulerAngles.y + Random.Range(-25f, 25f);
        Vector3 centerOffset = Quaternion.Euler(0f, yaw, 0f) * new Vector3(bounds.center.x, 0f, bounds.center.z) * scale;
        Vector3 position = new Vector3(ground.point.x, ground.point.y - 0.4f - bounds.min.y * scale, ground.point.z) - centerOffset;

        string team = State.TeamOf(user);
        List<BoulderRecord> mine = State.boulders.Where(b => b.team == team && !b.broken).OrderBy(b => b.id).ToList();
        while (mine.Count >= BouldersPerTeam)
        {
            mine[0].broken = true;
            mine[0].brokenAt = Now;
            mine.RemoveAt(0);
        }
        State.boulders.Add(new BoulderRecord
        {
            id = ++terrainCounter, team = team, owner = user, expires = Now + BoulderSeconds,
            piece = new TowerPiece
            {
                mesh = rock.sharedMesh.name, vertices = rock.sharedMesh.vertexCount,
                collider = collider.sharedMesh.name, colliderVertices = collider.sharedMesh.vertexCount,
                px = position.x, py = position.y, pz = position.z, yaw = yaw, scale = scale,
            },
        });
        Announce($"Rocher posé : il barre le passage {BoulderSeconds / 60:0} minutes (la dynamite le fait sauter)", 3f, user);
        Broadcast();
    }

    public static void MasterCarveStep(string user, Vector3 point, Vector3 outward)
    {
        if (!IsMaster || !Active || !State.options.pickaxe) { return; }
        Character? me = CharacterOf(user);
        if (me == null || me.data.dead || Vector3.Distance(me.Center, point) > 4.5f) { return; }
        Vector3 n = new Vector3(outward.x, 0f, outward.z).normalized;
        if (n == Vector3.zero) { return; }
        State.steps.Add(new StepRecord { id = ++terrainCounter, x = point.x, y = point.y, z = point.z, nx = n.x, nz = n.z });
        while (State.steps.Count > MaxSteps) { State.steps.RemoveAt(0); }
        Broadcast();
    }

    // A dynamite went off (the game's RPC_Explode, seen on the host).
    public static void MasterBlast(Vector3 center)
    {
        if (!IsMaster || !Active) { return; }
        bool changed = false;
        foreach (BoulderRecord boulder in State.boulders.Where(b => !b.broken))
        {
            if (Vector3.Distance(new Vector3(boulder.piece.px, boulder.piece.py, boulder.piece.pz), center) < BlastRadius + 2f)
            {
                boulder.broken = true;
                boulder.brokenAt = Now;
                changed = true;
            }
        }
        foreach (TrapdoorRecord trap in State.trapdoors.Where(t => !t.fallen))
        {
            if (Vector3.Distance(new Vector3(trap.x, trap.y, trap.z), center) < BlastRadius)
            {
                trap.fallen = true;
                trap.fallenAt = Now;
                changed = true;
            }
        }
        changed |= State.steps.RemoveAll(s => Vector3.Distance(new Vector3(s.x, s.y, s.z), center) < BlastRadius * 0.6f) > 0;
        if (!State.options.dynamiteBreaksDecor)
        {
            if (changed) { Broadcast(); }
            return;
        }

        int broken = 0;
        HashSet<GameObject> seen = new();
        foreach (Collider collider in Physics.OverlapSphere(center, BlastRadius, ~0, QueryTriggerInteraction.Ignore).OrderBy(c => c.bounds.SqrDistance(center)))
        {
            if (broken >= BreakMaxPieces) { break; }
            GameObject? target = BreakableDecor(collider);
            if (target == null || !seen.Add(target)) { continue; }
            Vector3 p = target.transform.position;
            if (State.brokenDecor.Any(d => d.name == target.name && (new Vector3(d.x, d.y, d.z) - p).sqrMagnitude < 0.0025f)) { continue; }
            State.brokenDecor.Add(new BrokenDecor { name = target.name, x = p.x, y = p.y, z = p.z, at = Now });
            broken++;
        }
        if (broken > 0)
        {
            Plugin.Logger.LogInfo($"Dynamite at {center}: {broken} piece(s) of the map blown up");
            changed = true;
        }
        if (changed) { Broadcast(); }
    }

    // A loose piece of the map: rock, tree, prop. Never the mountain itself (too big), nothing networked
    // (characters, items, luggage, fires, bridges), nothing invisible, nothing of ours.
    public static GameObject? BreakableDecor(Collider collider)
    {
        if (collider == null || collider.isTrigger || !collider.enabled) { return null; }
        GameObject go = collider.gameObject;
        if (go.GetComponent<Renderer>() == null && go.transform.parent != null && go.transform.parent.GetComponent<Renderer>() != null)
        {
            go = go.transform.parent.gameObject;   // collider on a child of the visible object
        }
        if (Near<Character>(go) || Near<Item>(go) || Near<PhotonView>(go) || Near<Campfire>(go) || Near<Luggage>(go) || Near<BreakableBridge>(go)) { return null; }
        if (go.GetComponentInParent<VersusTerrainPiece>() != null || go.transform.root.name.StartsWith("PeakVersus")) { return null; }
        Renderer? renderer = go.GetComponent<Renderer>() ?? go.GetComponentInChildren<Renderer>();
        if (renderer == null) { return null; }
        Bounds b = collider.bounds;
        b.Encapsulate(renderer.bounds);
        float width = Mathf.Max(b.size.x, b.size.z);
        if (width < 0.4f || width > BreakMaxWidth || b.size.y > BreakMaxHeight) { return null; }
        return go;
    }

    // On the object or one of its close parents only: a whole map segment may hang under a networked object.
    static bool Near<T>(GameObject go) where T : Component
    {
        Transform? t = go.transform;
        for (int i = 0; i < 4 && t != null; i++, t = t.parent)
        {
            if (t.GetComponent<T>() != null) { return true; }
        }
        return false;
    }

    static void TickTerrain()
    {
        bool changed = false;
        foreach (BoulderRecord boulder in State.boulders)
        {
            if (!boulder.broken && Now > boulder.expires)
            {
                boulder.broken = true;
                boulder.brokenAt = Now;
                changed = true;
            }
        }
        changed |= State.boulders.RemoveAll(b => b.broken && Now - b.brokenAt > 8) > 0;
        changed |= State.trapdoors.RemoveAll(t => t.fallen && Now - t.fallenAt > 8) > 0;
        if (changed) { Broadcast(); }
    }
}

// Marks what VersusTerrain builds, so dynamite never "breaks the map" on our own pieces.
public class VersusTerrainPiece : MonoBehaviour { }

// Every machine: builds trapdoors, boulders and steps from the state, hides blown-up map pieces, notices when the
// local player steps on an enemy trapdoor, and uses the held terrain items.
public class VersusTerrain : MonoBehaviour
{
    static VersusTerrain? instance;
    readonly Dictionary<int, GameObject> trapdoors = new();
    readonly HashSet<int> fallenTrapdoors = new();
    readonly Dictionary<int, GameObject> boulders = new();
    readonly HashSet<int> brokenBoulders = new();
    readonly Dictionary<int, GameObject> steps = new();
    readonly HashSet<string> appliedDecor = new();
    int lastDecorCount;
    float nextDecorTry;
    int reportedTrap = -1;
    float reportedAt;
    static float lastUse;
    static Mesh? cylinder;
    static Mesh? cube;
    static Material? woodMaterial;
    static Material? stoneMaterial;

    void Awake() => instance = this;

    void Update()
    {
        if (!VersusGame.Active)
        {
            if (trapdoors.Count + boulders.Count + steps.Count > 0) { ClearAll(); }
            return;
        }
        VersusState state = VersusGame.State;
        try
        {
            SyncTrapdoors(state);
            SyncBoulders(state);
            SyncSteps(state);
            SyncDecor(state);
            CheckLocalTrapdoor(state);
        }
        catch (System.Exception e)
        {
            Plugin.Logger.LogWarning($"Terrain: {e.Message}");
        }
    }

    void ClearAll()
    {
        foreach (GameObject go in trapdoors.Values.Concat(boulders.Values).Concat(steps.Values)) { if (go != null) { Destroy(go); } }
        trapdoors.Clear();
        boulders.Clear();
        steps.Clear();
        fallenTrapdoors.Clear();
        brokenBoulders.Clear();
        appliedDecor.Clear();
        lastDecorCount = 0;
    }

    static int MapLayer
    {
        get
        {
            int map = LayerMask.NameToLayer("Map");
            return map >= 0 ? map : Mathf.Max(0, LayerMask.NameToLayer("Terrain"));
        }
    }

    // ---------- trapdoors ----------

    void SyncTrapdoors(VersusState state)
    {
        HashSet<int> live = new(state.trapdoors.Select(t => t.id));
        foreach (int id in trapdoors.Keys.Where(id => !live.Contains(id)).ToList())
        {
            if (trapdoors[id] != null) { Destroy(trapdoors[id]); }
            trapdoors.Remove(id);
            fallenTrapdoors.Remove(id);
        }
        string myTeam = Character.localCharacter != null ? VersusGame.TeamKey(Character.localCharacter) : "";
        foreach (TrapdoorRecord trap in state.trapdoors)
        {
            if (!trapdoors.TryGetValue(trap.id, out GameObject go) || go == null)
            {
                if (trap.fallen) { continue; }
                trapdoors[trap.id] = BuildTrapdoor(trap, trap.team == myTeam);
            }
            else if (trap.fallen && !fallenTrapdoors.Contains(trap.id))
            {
                Collapse(trap.id);
            }
        }
    }

    GameObject BuildTrapdoor(TrapdoorRecord trap, bool ours)
    {
        GameObject root = new($"PeakVersus trapdoor {trap.id}") { layer = MapLayer };
        root.AddComponent<VersusTerrainPiece>();
        root.transform.SetPositionAndRotation(new Vector3(trap.x, trap.y, trap.z), Quaternion.Euler(0f, trap.yaw, 0f));
        BoxCollider box = root.AddComponent<BoxCollider>();
        box.size = new Vector3(VersusGame.TrapdoorWidth, 0.2f, VersusGame.TrapdoorLength);
        box.center = new Vector3(0f, -0.1f, 0f);
        Material material = WoodMaterial();
        // Teammates see their trap a little greener; the other team sees plain branches.
        Color tint = ours ? new Color(0.75f, 1f, 0.6f) : Color.white;
        const int count = 8;
        for (int i = 0; i < count; i++)
        {
            float x = -VersusGame.TrapdoorWidth / 2f + (i + 0.5f) * VersusGame.TrapdoorWidth / count + Random.Range(-0.03f, 0.03f);
            float length = VersusGame.TrapdoorLength * Random.Range(0.9f, 1.08f);
            // Spun on its own axis, laid along the length, then a little askew.
            Quaternion lay = Quaternion.Euler(0f, Random.Range(-6f, 6f), 0f) * Quaternion.Euler(90f, 0f, 0f) * Quaternion.Euler(0f, Random.Range(0f, 360f), 0f);
            AddBranch(root.transform, material, tint, new Vector3(x, -0.06f, Random.Range(-0.08f, 0.08f)), lay, Random.Range(0.09f, 0.14f), length);
        }
        foreach (float z in new[] { -VersusGame.TrapdoorLength * 0.32f, VersusGame.TrapdoorLength * 0.32f })
        {
            AddBranch(root.transform, material, tint, new Vector3(0f, -0.15f, z), Quaternion.Euler(0f, 0f, 90f + Random.Range(-5f, 5f)), 0.12f, VersusGame.TrapdoorWidth * 1.15f);
        }
        // Leaves on top hide the pit, as in any good cartoon.
        for (int i = 0; i < 5; i++)
        {
            AddBranch(root.transform, material, tint * new Color(0.55f, 0.85f, 0.45f),
                new Vector3(Random.Range(-0.6f, 0.6f), 0.02f, Random.Range(-1f, 1f)),
                Quaternion.Euler(0f, Random.Range(0f, 360f), 0f), Random.Range(0.25f, 0.4f), 0.05f);
        }
        return root;
    }

    static void AddBranch(Transform parent, Material material, Color tint, Vector3 position, Quaternion rotation, float thickness, float length)
    {
        GameObject branch = new("branch") { layer = parent.gameObject.layer };
        branch.transform.SetParent(parent, false);
        branch.transform.localPosition = position;
        branch.transform.localRotation = rotation;
        branch.transform.localScale = new Vector3(thickness, length / 2f, thickness);
        branch.AddComponent<MeshFilter>().sharedMesh = Cylinder();
        MeshRenderer renderer = branch.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        if (tint != Color.white)
        {
            MaterialPropertyBlock block = new();
            renderer.GetPropertyBlock(block);
            foreach (string property in new[] { "_BaseColor", "_Color", "_Tint" })
            {
                if (material.HasProperty(property)) { block.SetColor(property, material.GetColor(property) * tint); }
            }
            renderer.SetPropertyBlock(block);
        }
    }

    // The branches drop (and whoever stood on them, if there was a drop below).
    void Collapse(int id)
    {
        fallenTrapdoors.Add(id);
        if (!trapdoors.TryGetValue(id, out GameObject root) || root == null) { return; }
        foreach (Collider collider in root.GetComponents<Collider>()) { collider.enabled = false; }
        foreach (Transform branch in root.transform)
        {
            BoxCollider box = branch.gameObject.AddComponent<BoxCollider>();
            box.size = new Vector3(1f, 2f, 1f);   // the cylinder mesh is 2 units long
            Rigidbody body = branch.gameObject.AddComponent<Rigidbody>();
            body.mass = 2f;
            body.linearVelocity = Vector3.down * Random.Range(0.5f, 2f) + Random.insideUnitSphere * 0.8f;
            body.angularVelocity = Random.insideUnitSphere * 4f;
        }
        GamefeelHandler.instance?.AddPerlinShakeProximity(root.transform.position, 1.5f);
        Destroy(root, 7f);
    }

    void CheckLocalTrapdoor(VersusState state)
    {
        Character me = Character.localCharacter;
        if (me == null || me.data.dead) { return; }
        string team = VersusGame.TeamKey(me);
        foreach (TrapdoorRecord trap in state.trapdoors)
        {
            if (trap.fallen || (trap.team == team && !state.soloTest) || VersusGame.Now < trap.armedAt || fallenTrapdoors.Contains(trap.id)) { continue; }
            Vector3 local = Quaternion.Euler(0f, -trap.yaw, 0f) * (me.Center - new Vector3(trap.x, trap.y, trap.z));
            bool over = Mathf.Abs(local.x) <= VersusGame.TrapdoorWidth / 2f + 0.15f && Mathf.Abs(local.z) <= VersusGame.TrapdoorLength / 2f + 0.15f;
            if (!over || local.y < -0.4f || local.y > 1.9f) { continue; }
            if (reportedTrap == trap.id && Time.time - reportedAt < 2f) { return; }
            reportedTrap = trap.id;
            reportedAt = Time.time;
            VersusNet.ToMaster(nameof(VersusNet.RPC_TrapdoorStep), trap.id);
            Collapse(trap.id);   // right away here, so the fall doesn't wait for the host
            return;
        }
    }

    public static void OnFellInTrap(string owner)
    {
        Character me = Character.localCharacter;
        if (me == null || me.data.dead) { return; }
        me.Fall(1.6f);
        me.AddForce(Vector3.down * 250f + Random.insideUnitSphere * 120f);
        GamefeelHandler.instance?.AddPerlinShakeProximity(me.Center, 3f);
        VersusHud.Toast($"Une trappe ! Merci {VersusGame.State.NameOf(owner)}…", 3f);
    }

    // ---------- boulders ----------

    void SyncBoulders(VersusState state)
    {
        HashSet<int> live = new(state.boulders.Select(b => b.id));
        foreach (int id in boulders.Keys.Where(id => !live.Contains(id)).ToList())
        {
            if (boulders[id] != null) { Destroy(boulders[id]); }
            boulders.Remove(id);
            brokenBoulders.Remove(id);
        }
        foreach (BoulderRecord boulder in state.boulders)
        {
            if (!boulders.TryGetValue(boulder.id, out GameObject go) || go == null)
            {
                if (boulder.broken) { continue; }
                GameObject? built = VersusTowerBuilder.Build(new TowerRecord { pieces = { boulder.piece } }, $"PeakVersus boulder {boulder.id}");
                if (built == null) { continue; }
                built.AddComponent<VersusTerrainPiece>();
                boulders[boulder.id] = built;
                GamefeelHandler.instance?.AddPerlinShakeProximity(built.transform.GetChild(0).position, 2f);   // it lands with a thud
            }
            else if (boulder.broken && !brokenBoulders.Contains(boulder.id))
            {
                brokenBoulders.Add(boulder.id);
                Shatter(go, VersusGame.Now - boulder.brokenAt < 5);
                Destroy(go, 0.1f);
            }
        }
    }

    // ---------- steps (pickaxe) ----------

    void SyncSteps(VersusState state)
    {
        HashSet<int> live = new(state.steps.Select(s => s.id));
        foreach (int id in steps.Keys.Where(id => !live.Contains(id)).ToList())
        {
            if (steps[id] != null) { Destroy(steps[id]); }
            steps.Remove(id);
        }
        foreach (StepRecord step in state.steps)
        {
            if (steps.TryGetValue(step.id, out GameObject go) && go != null) { continue; }
            steps[step.id] = BuildStep(step);
        }
    }

    static GameObject BuildStep(StepRecord step)
    {
        Vector3 point = new(step.x, step.y, step.z);
        Vector3 outward = new Vector3(step.nx, 0f, step.nz).normalized;
        GameObject go = new($"PeakVersus step {step.id}") { layer = MapLayer };
        go.AddComponent<VersusTerrainPiece>();
        go.transform.SetPositionAndRotation(point + outward * 0.2f - Vector3.up * 0.1f, Quaternion.LookRotation(-outward, Vector3.up));
        go.transform.localScale = new Vector3(0.75f, 0.22f, 0.6f);
        go.AddComponent<MeshFilter>().sharedMesh = Cube();
        MeshRenderer renderer = go.AddComponent<MeshRenderer>();
        // The wall's own material, so the step looks cut from it.
        Material? wall = null;
        if (Physics.Raycast(point + outward * 0.5f, -outward, out RaycastHit hit, 1.5f, HelperFunctions.terrainMapMask, QueryTriggerInteraction.Ignore))
        {
            Renderer? r = hit.collider.GetComponent<Renderer>() ?? hit.collider.GetComponentInParent<Renderer>();
            if (r != null) { wall = r.sharedMaterial; }
        }
        renderer.sharedMaterial = wall ?? StoneMaterial();
        go.AddComponent<BoxCollider>();
        return go;
    }

    // ---------- blown-up map pieces ----------

    void SyncDecor(VersusState state)
    {
        if (state.brokenDecor.Count < lastDecorCount) { appliedDecor.Clear(); }
        lastDecorCount = state.brokenDecor.Count;
        List<BrokenDecor> todo = state.brokenDecor.Where(d => !appliedDecor.Contains(Key(d))).ToList();
        if (todo.Count == 0 || Time.time < nextDecorTry) { return; }
        nextDecorTry = Time.time + 1f;
        List<GameObject> candidates = Object.FindObjectsByType<Collider>(FindObjectsInactive.Include, FindObjectsSortMode.None).Select(c => c.gameObject)
            .Concat(Object.FindObjectsByType<Renderer>(FindObjectsInactive.Include, FindObjectsSortMode.None).Select(r => r.gameObject))
            .ToList();
        foreach (BrokenDecor decor in todo)
        {
            Vector3 p = new(decor.x, decor.y, decor.z);
            GameObject? target = candidates.FirstOrDefault(g => g != null && g.name == decor.name && (g.transform.position - p).sqrMagnitude < 0.0025f);
            appliedDecor.Add(Key(decor));
            if (target == null)
            {
                Plugin.Logger.LogWarning($"Dynamite: '{decor.name}' not found here");
                continue;
            }
            Shatter(target, VersusGame.Now - decor.at < 5);
            foreach (Renderer r in target.GetComponentsInChildren<Renderer>(true)) { r.enabled = false; }
            foreach (Collider c in target.GetComponentsInChildren<Collider>(true)) { c.enabled = false; }
        }
    }

    static string Key(BrokenDecor d) => $"{d.name}|{d.x:0.00}|{d.y:0.00}|{d.z:0.00}";

    // Debris: a few small copies of the object's own mesh, thrown out, gone after a few seconds.
    static void Shatter(GameObject target, bool animate)
    {
        if (!animate) { return; }
        MeshFilter? filter = target.GetComponentInChildren<MeshFilter>();
        MeshRenderer? source = filter != null ? filter.GetComponent<MeshRenderer>() : null;
        if (filter == null || filter.sharedMesh == null || source == null) { return; }
        Bounds bounds = source.bounds;
        float size = Mathf.Max(bounds.size.x, bounds.size.y, bounds.size.z);
        float meshSize = Mathf.Max(0.01f, filter.sharedMesh.bounds.size.magnitude);
        int pieces = Mathf.Clamp(Mathf.RoundToInt(size * 1.5f), 4, 9);
        for (int i = 0; i < pieces; i++)
        {
            GameObject chunk = new("PeakVersus debris");
            chunk.AddComponent<VersusTerrainPiece>();
            chunk.transform.position = bounds.center + Vector3.Scale(Random.insideUnitSphere, bounds.extents * 0.6f);
            chunk.transform.rotation = Random.rotation;
            float chunkSize = Mathf.Clamp(size * Random.Range(0.18f, 0.3f), 0.15f, 1.6f);
            chunk.transform.localScale = Vector3.one * (chunkSize / meshSize);
            chunk.AddComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
            chunk.AddComponent<MeshRenderer>().sharedMaterials = source.sharedMaterials;
            SphereCollider ball = chunk.AddComponent<SphereCollider>();
            ball.radius = meshSize * 0.3f;
            Rigidbody body = chunk.AddComponent<Rigidbody>();
            body.mass = 3f;
            Vector3 away = (chunk.transform.position - bounds.center).normalized;
            body.linearVelocity = (away + Vector3.up * 1.2f).normalized * Random.Range(4f, 9f);
            body.angularVelocity = Random.insideUnitSphere * 6f;
            Object.Destroy(chunk, Random.Range(4f, 6f));
        }
        GamefeelHandler.instance?.AddPerlinShakeProximity(bounds.center, 3f);
    }

    // ---------- held items ----------

    static bool Ready()
    {
        if (Time.time - lastUse < 0.6f) { return false; }
        lastUse = Time.time;
        return true;
    }

    static Vector3 FlatForward()
    {
        Camera cam = Camera.main;
        Vector3 f = cam != null ? cam.transform.forward : Vector3.forward;
        f.y = 0f;
        return f.sqrMagnitude < 0.001f ? Vector3.forward : f.normalized;
    }

    public static void UseTrapdoor(Character me)
    {
        if (!Ready()) { return; }
        if (!me.data.isGrounded)
        {
            VersusHud.Toast("Garde les pieds au sol pour poser la trappe", 2f);
            return;
        }
        if (!Physics.Raycast(me.Center, Vector3.down, out RaycastHit feet, 3f, HelperFunctions.terrainMapMask, QueryTriggerInteraction.Ignore))
        {
            VersusHud.Toast("Pas de sol sous tes pieds", 2f);
            return;
        }
        Vector3 forward = FlatForward();
        Vector3 center = feet.point + forward * (VersusGame.TrapdoorLength / 2f + 0.5f);
        Vector3 place;
        if (Physics.Raycast(center + Vector3.up * 1.5f, Vector3.down, out RaycastHit below, 1.5f + VersusGame.TrapdoorMaxDrop + 0.5f, HelperFunctions.terrainMapMask, QueryTriggerInteraction.Ignore))
        {
            if (below.point.y > feet.point.y + 0.7f)
            {
                VersusHud.Toast("Pas la place ici : un mur ou une butte gêne", 2f);
                return;
            }
            // Close to the ground: lay it on the ground. Further down: a fake bridge at foot level, over the drop.
            bool overGap = below.point.y <= feet.point.y - 0.6f;
            if (overGap && !VersusGame.State.options.trapdoorOverGap)
            {
                VersusHud.Toast("Trappe au-dessus du vide désactivée par l'hôte (F6) : pose-la sur le sol", 2.5f);
                return;
            }
            place = overGap ? new Vector3(center.x, feet.point.y + 0.02f, center.z) : below.point + Vector3.up * 0.04f;
        }
        else
        {
            VersusHud.Toast(VersusGame.State.options.trapdoorOverGap
                ? $"Trop haut : au-dessus d'un vide, {VersusGame.TrapdoorMaxDrop:0} m de chute au plus"
                : "Trappe au-dessus du vide désactivée par l'hôte (F6) : pose-la sur le sol", 2.5f);
            return;
        }
        if (VersusGame.PrankForbiddenAt(place))
        {
            VersusHud.Toast("Pas de trappe près d'un feu ou de l'arène", 2f);
            return;
        }
        float yaw = Quaternion.LookRotation(forward).eulerAngles.y;
        VersusNet.ToMaster(nameof(VersusNet.RPC_PlaceTrapdoor), place, yaw);
        VersusItems.ConsumeHeld(me, useCharges: false);
    }

    public static void UseBoulder(Character me)
    {
        if (!Ready()) { return; }
        if (!me.data.isGrounded)
        {
            VersusHud.Toast("Garde les pieds au sol pour poser le rocher", 2f);
            return;
        }
        Vector3 forward = FlatForward();
        Vector3 spot = me.Center + forward * 3.3f;
        if (VersusGame.PrankForbiddenAt(spot))
        {
            VersusHud.Toast("Pas de rocher près d'un feu ou de l'arène", 2f);
            return;
        }
        VersusNet.ToMaster(nameof(VersusNet.RPC_PlaceBoulder), spot, forward);
        VersusItems.ConsumeHeld(me, useCharges: false);
    }

    public static void UsePickaxe(Character me)
    {
        if (!Ready()) { return; }
        if (!VersusGame.State.options.pickaxe)
        {
            VersusHud.Toast("La pioche est désactivée par l'hôte (F6)", 2f);
            return;
        }
        Camera cam = Camera.main;
        if (cam == null || !Physics.Raycast(cam.transform.position, cam.transform.forward, out RaycastHit hit, 3.5f, HelperFunctions.terrainMapMask, QueryTriggerInteraction.Ignore)
            || Vector3.Angle(hit.normal, Vector3.up) < 50f)
        {
            VersusHud.Toast("Vise une paroi raide, à portée de main", 2f);
            return;
        }
        VersusNet.ToMaster(nameof(VersusNet.RPC_CarveStep), hit.point, hit.normal);
        VersusItems.ConsumeHeld(me, useCharges: true);
        GamefeelHandler.instance?.AddPerlinShakeProximity(hit.point, 0.8f);
    }

    // ---------- labels ----------

    void OnGUI()
    {
        if (!VersusGame.Active || Character.localCharacter == null || Camera.main == null) { return; }
        string team = VersusGame.TeamKey(Character.localCharacter);
        Camera cam = Camera.main;
        foreach (TrapdoorRecord trap in VersusGame.State.trapdoors)
        {
            if (trap.fallen || trap.team != team) { continue; }
            Vector3 p = new(trap.x, trap.y + 0.6f, trap.z);
            if (Vector3.Distance(cam.transform.position, p) > 30f) { continue; }
            Vector3 screen = cam.WorldToScreenPoint(p);
            if (screen.z <= 0f) { continue; }
            GUI.Label(new Rect(screen.x - 70f, Screen.height - screen.y - 10f, 140f, 22f), "<color=#9be27a>Trappe de ton équipe</color>",
                new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, richText = true, fontSize = 13 });
        }
    }

    // ---------- looks ----------

    static Mesh Cylinder()
    {
        if (cylinder == null)
        {
            GameObject temp = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            cylinder = temp.GetComponent<MeshFilter>().sharedMesh;
            Destroy(temp);
        }
        return cylinder;
    }

    static Mesh Cube()
    {
        if (cube == null)
        {
            GameObject temp = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube = temp.GetComponent<MeshFilter>().sharedMesh;
            Destroy(temp);
        }
        return cube;
    }

    // The game's firewood: its wood is the right colour and is lit like everything else.
    static Material WoodMaterial()
    {
        if (woodMaterial != null) { return woodMaterial; }
        woodMaterial = ItemMaterial(i => i.name == "FireWood") ?? ItemMaterial(i => i.name.Contains("Wood")) ?? Fallback(new Color(0.45f, 0.3f, 0.17f));
        return woodMaterial;
    }

    static Material StoneMaterial()
    {
        if (stoneMaterial != null) { return stoneMaterial; }
        stoneMaterial = ItemMaterial(i => i.name == "Stone") ?? Fallback(new Color(0.5f, 0.48f, 0.45f));
        return stoneMaterial;
    }

    static Material? ItemMaterial(System.Func<Item, bool> match)
    {
        Item? item = SingletonAsset<ItemDatabase>.Instance.itemLookup.Values.FirstOrDefault(i => i != null && match(i));
        MeshRenderer? renderer = item != null ? item.GetComponentInChildren<MeshRenderer>(true) : null;
        return renderer != null ? renderer.sharedMaterial : null;
    }

    static Material Fallback(Color color)
    {
        Shader? shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
        Material material = new(shader);
        if (material.HasProperty("_BaseColor")) { material.SetColor("_BaseColor", color); }
        material.color = color;
        return material;
    }
}

public class VersusTerrainPatches
{
    // The game's dynamite explodes on every machine; the host decides what the blast breaks.
    [HarmonyPatch(typeof(Dynamite), "RPC_Explode")]
    [HarmonyPostfix]
    static void ExplodePostfix(Dynamite __instance)
    {
        if (VersusGame.Active && VersusGame.IsMaster && __instance != null) { VersusGame.MasterBlast(__instance.transform.position); }
    }
}
