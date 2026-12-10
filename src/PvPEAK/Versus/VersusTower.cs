using System.Collections.Generic;
using System.Linq;
using Photon.Pun;
using UnityEngine;
using Zorro.Core;

namespace PvPEAK.Versus;

// Biome events and the rock tower, host side. Each biome gets one event drawn at random: the duel arena or the
// rock tower (more can be added in PlaceBiomeEvent). The tower is built from rocks of the biome itself, with a
// line of real pitons to climb it fast and golden suitcases on top. Everything is placed by the host's mod.
public static partial class VersusGame
{
    const float TowerHeight = 26f;
    const float TowerWidth = 7f;
    const float PitonSpacing = 3.2f;
    const int RareItemsPerSuitcase = 2;
    static int towerCounter;
    // Every tower suitcase of the game, even after the next biome replaced the tower.
    static readonly HashSet<int> towerSuitcases = new();

    // What makes the climb worth the risk: rare items, with better odds of a jackpot than the duel prize.
    public static List<GameObject> TowerLoot(int spots)
    {
        List<GameObject> loot = new();
        for (int i = 0; i < spots; i++)
        {
            ushort? id = i < RareItemsPerSuitcase ? PickReward(jackpotChance: 0.10f) : null;
            loot.Add(id != null && SingletonAsset<ItemDatabase>.Instance.itemLookup.TryGetValue(id.Value, out Item item) && item != null ? item.gameObject : null!);
        }
        return loot;
    }

    public static bool IsTowerSuitcase(int viewID) => towerSuitcases.Contains(viewID);

    // No event in the Kiln (rising lava) nor at the summit, which keeps "pact or brawl".
    static bool SegmentHasEvent(int segment) => segment < (int)Segment.TheKiln;

    static void PlaceBiomeEvent(int segment, Vector3 from, Vector3 to)
    {
        if (!IsMaster || !Active) { return; }
        State.arena = null;
        State.tower = null;
        if (!SegmentHasEvent(segment))
        {
            Broadcast();
            return;
        }
        // One event per biome, drawn among those the host left on (F6). The arena also stands in when no
        // tower could be built here.
        bool arena = State.options.arena;
        bool tower = State.options.tower;
        if (tower && (!arena || Random.value < 0.5f) && PlaceTowerBetween(segment, from, to)) { return; }
        if (arena)
        {
            PlaceArenaBetween(segment, from, to);
            return;
        }
        Broadcast();
    }

    // ---------- placement ----------

    static bool PlaceTowerBetween(int segment, Vector3 from, Vector3 to)
    {
        List<MeshFilter> rocks = RockTemplates(segment);
        if (rocks.Count == 0)
        {
            Plugin.Logger.LogInfo($"No rock found to build a tower in segment {segment}");
            return false;
        }
        Vector3 path = to - from;
        Vector3 side = Vector3.Cross(new Vector3(path.x, 0f, path.z).normalized, Vector3.up);
        for (int attempt = 0; attempt < 60; attempt++)
        {
            Vector3 along = Vector3.Lerp(from, to, Random.Range(0.3f, 0.7f));
            float offset = Random.Range(18f, 40f) * (Random.value < 0.5f ? -1f : 1f);
            RaycastHit hit = HelperFunctions.GetGroundPosRaycast(along + side * offset + Vector3.up * 120f, HelperFunctions.LayerType.TerrainMap);
            if (hit.transform == null || Mathf.Abs(hit.point.y - along.y) > 60f || Vector3.Angle(hit.normal, Vector3.up) > 30f) { continue; }
            if (Plugin.CampfireList.Any(c => c != null && Vector3.Distance(c.transform.position, hit.point) < 50f)) { continue; }
            if (Physics.Raycast(hit.point + Vector3.up * 2f, Vector3.up, TowerHeight + 20f, HelperFunctions.terrainMapMask, QueryTriggerInteraction.Ignore)) { continue; }
            if (BuildTower(segment, hit.point, rocks, along)) { return true; }
        }
        Plugin.Logger.LogInfo($"No spot found for a rock tower in segment {segment}");
        return false;
    }

    public static void MasterPlaceTowerAt(Vector3 position, Vector3 forward)
    {
        if (!IsMaster) { return; }
        int segment = Singleton<MapHandler>.Instance != null ? Singleton<MapHandler>.Instance.currentSegment : 0;
        List<MeshFilter> rocks = RockTemplates(segment);
        Vector3 spot = position + new Vector3(forward.x, 0f, forward.z).normalized * 10f;
        RaycastHit hit = HelperFunctions.GetGroundPosRaycast(spot + Vector3.up * 20f, HelperFunctions.LayerType.TerrainMap);
        if (rocks.Count == 0 || !BuildTower(segment, hit.transform != null ? hit.point : spot, rocks, position))
        {
            Announce("Impossible de construire une tour ici (pas de rocher utilisable dans ce biome)", 4f);
        }
    }

    // Big rocks of the biome that are part of the climbable map.
    static List<MeshFilter> RockTemplates(int segment)
    {
        MapHandler map = Singleton<MapHandler>.Instance;
        if (map == null || segment < 0 || segment >= map.segments.Length || map.segments[segment].segmentParent == null) { return new List<MeshFilter>(); }
        string[] rockWords = { "rock", "stone", "boulder", "cliff", "cube" };
        string[] notRock = { "tree", "palm", "plant", "bush", "mushroom", "shroom", "wood", "log", "coral", "flower", "grass", "vine", "luggage", "statue", "campfire" };
        List<MeshFilter> candidates = new();
        foreach (MeshFilter filter in map.segments[segment].segmentParent.GetComponentsInChildren<MeshFilter>())
        {
            if (filter.sharedMesh == null || ((1 << filter.gameObject.layer) & HelperFunctions.terrainMapMask) == 0) { continue; }
            MeshCollider collider = filter.GetComponent<MeshCollider>();
            if (collider == null || collider.isTrigger || collider.sharedMesh == null || filter.GetComponent<MeshRenderer>() == null) { continue; }
            string name = (filter.name + " " + filter.sharedMesh.name).ToLowerInvariant();
            if (notRock.Any(word => name.Contains(word))) { continue; }
            Vector3 size = Vector3.Scale(filter.sharedMesh.bounds.size, filter.transform.lossyScale);
            if (size.y < 2.5f || size.y > 30f || Mathf.Max(size.x, size.z) < 2.5f || Mathf.Max(size.x, size.z) > 30f) { continue; }
            candidates.Add(filter);
        }
        List<MeshFilter> named = candidates.Where(f => rockWords.Any(w => (f.name + " " + f.sharedMesh.name).ToLowerInvariant().Contains(w))).ToList();
        List<MeshFilter> chosen = named.Count > 0 ? named : candidates;
        // One of each mesh: the same rock placed a hundred times would dominate the draw.
        return chosen.GroupBy(f => f.sharedMesh.name + "|" + f.sharedMesh.vertexCount).Select(g => g.First()).ToList();
    }

    static bool BuildTower(int segment, Vector3 ground, List<MeshFilter> rocks, Vector3 pathPoint)
    {
        TowerRecord tower = new() { id = ++towerCounter, segment = segment, x = ground.x, y = ground.y, z = ground.z };
        float top = ground.y;
        for (int i = 0; i < 6 && top - ground.y < TowerHeight; i++)
        {
            MeshFilter rock = rocks[Random.Range(0, rocks.Count)];
            MeshCollider collider = rock.GetComponent<MeshCollider>();
            Bounds bounds = rock.sharedMesh.bounds;
            float scale = Mathf.Clamp(TowerWidth / Mathf.Max(0.1f, Mathf.Max(bounds.size.x, bounds.size.z)), 0.2f, 6f);
            if (bounds.size.y * scale < 1.5f) { continue; }
            float yaw = Random.Range(0f, 360f);
            Vector3 centerOffset = Quaternion.Euler(0f, yaw, 0f) * new Vector3(bounds.center.x, 0f, bounds.center.z) * scale;
            Vector3 jitter = new(Random.Range(-0.4f, 0.4f), 0f, Random.Range(-0.4f, 0.4f));
            // Each block sits a little into the one below, so there is no gap to fall through.
            float y = top - (i == 0 ? 1f : 0.6f) - bounds.min.y * scale;
            Vector3 position = new Vector3(ground.x, y, ground.z) - centerOffset + jitter;
            tower.pieces.Add(new TowerPiece
            {
                mesh = rock.sharedMesh.name, vertices = rock.sharedMesh.vertexCount,
                collider = collider.sharedMesh.name, colliderVertices = collider.sharedMesh.vertexCount,
                px = position.x, py = position.y, pz = position.z, yaw = yaw, scale = scale,
            });
            top = position.y + bounds.max.y * scale;
        }
        if (tower.pieces.Count == 0 || top - ground.y < 8f) { return false; }
        tower.top = top;

        // Build it here too, right now: the pitons and suitcases are placed by aiming at the real surfaces.
        GameObject? built = VersusTowerBuilder.Build(tower, "PeakVersus tower (host layout)");
        if (built == null) { return false; }
        // New colliders must be in the physics scene before we aim at them.
        Physics.SyncTransforms();
        try
        {
            PlantPitons(tower, built, pathPoint);
            PlaceSuitcases(tower, built);
        }
        finally
        {
            Object.Destroy(built);
        }
        State.arena = null;
        State.tower = tower;
        Plugin.Logger.LogInfo($"Rock tower built at {ground} ({tower.pieces.Count} rocks, {top - ground.y:0} high, {tower.luggage.Count} suitcases)");
        Announce("Une tour rocheuse est apparue dans ce biome : cherchez le halo doré. Des valises vous attendent au sommet !", 7f);
        Broadcast();
        return true;
    }

    // One line of pitons on the side facing the path.
    static void PlantPitons(TowerRecord tower, GameObject built, Vector3 pathPoint)
    {
        string? piton = SingletonAsset<ItemDatabase>.Instance.itemLookup.Values
            .Select(i => i != null ? i.GetComponent<ClimbingSpikeComponent>() : null)
            .Where(c => c != null && c.hammeredVersionPrefab != null)
            .Select(c => c!.hammeredVersionPrefab.gameObject.name)
            .FirstOrDefault();
        if (piton == null)
        {
            Plugin.Logger.LogWarning("Rock tower: no hammered piton prefab found");
            return;
        }
        Vector3 toPath = pathPoint - tower.Base();
        toPath.y = 0f;
        Vector3 facing = toPath.sqrMagnitude > 0.01f ? toPath.normalized : Vector3.forward;
        int planted = 0;
        for (float height = 2f; height < tower.top - tower.y - 1.5f; height += PitonSpacing)
        {
            Vector3 axis = new(tower.x, tower.y + height, tower.z);
            Vector3 outside = axis + facing * 20f;
            RaycastHit[] hits = Physics.RaycastAll(outside, -facing, 25f, HelperFunctions.terrainMapMask, QueryTriggerInteraction.Ignore);
            RaycastHit? wall = hits.Where(h => h.collider != null && h.collider.transform.IsChildOf(built.transform)).OrderBy(h => h.distance).Cast<RaycastHit?>().FirstOrDefault();
            if (wall == null) { continue; }
            GameObject spike = PhotonNetwork.InstantiateItemRoom(piton, wall.Value.point, Quaternion.LookRotation(-wall.Value.normal, Vector3.up));
            if (spike != null) { planted++; }
        }
        Plugin.Logger.LogInfo($"Rock tower: {planted} pitons planted");
    }

    static void PlaceSuitcases(TowerRecord tower, GameObject built)
    {
        int count = Random.Range(3, 5);
        string? luggage = LuggagePrefab();
        List<Vector3> spots = new();
        for (int i = 0; i < count * 3 && spots.Count < count; i++)
        {
            Vector3 probe = tower.Top() + Vector3.up * 6f + Quaternion.Euler(0f, i * 97f, 0f) * Vector3.forward * Random.Range(0.3f, 2.2f);
            RaycastHit[] hits = Physics.RaycastAll(probe, Vector3.down, 15f, HelperFunctions.terrainMapMask, QueryTriggerInteraction.Ignore);
            RaycastHit? surface = hits.Where(h => h.collider != null && h.collider.transform.IsChildOf(built.transform)).OrderBy(h => h.distance).Cast<RaycastHit?>().FirstOrDefault();
            if (surface == null || spots.Any(s => Vector3.Distance(s, surface.Value.point) < 1.2f)) { continue; }
            spots.Add(surface.Value.point);
        }
        if (spots.Count == 0) { spots.Add(tower.Top() + Vector3.up * 0.5f); }

        foreach (Vector3 spot in spots)
        {
            Quaternion facing = Quaternion.Euler(0f, Random.Range(0f, 360f), 0f);
            if (luggage != null)
            {
                GameObject suitcase = PhotonNetwork.InstantiateRoomObject(luggage, spot + Vector3.up * 0.1f, facing);
                PhotonView view = suitcase != null ? suitcase.GetComponent<PhotonView>() : null!;
                if (view != null)
                {
                    tower.luggage.Add(view.ViewID);
                    towerSuitcases.Add(view.ViewID);
                }
                continue;
            }
            // The game would not spawn suitcases: the rare items themselves wait on top.
            ushort? prize = PickReward(jackpotChance: 0.10f);
            if (prize != null && SingletonAsset<ItemDatabase>.Instance.itemLookup.TryGetValue(prize.Value, out Item item))
            {
                PhotonNetwork.InstantiateItemRoom(item.name, spot + Vector3.up * 0.5f, facing);
            }
        }
    }

    // The fanciest suitcase the map uses, if the game can spawn it by name.
    static string? LuggagePrefab()
    {
        string Clean(string name) => System.Text.RegularExpressions.Regex.Replace(name.Replace("(Clone)", ""), @"\s*\(\d+\)$", "").Trim();
        int Rank(string name)
        {
            string lower = name.ToLowerInvariant();
            return lower.Contains("ancient") ? 0 : lower.Contains("epic") ? 1 : lower.Contains("big") ? 2 : 3;
        }
        IEnumerable<string> names = Luggage.ALL_LUGGAGE
            // Cursed suitcases would be a nasty surprise for a reward.
            .Where(l => l != null && !(l is LuggageCursed))
            .Select(l => Clean(l.gameObject.name))
            .Distinct()
            .OrderBy(Rank);
        foreach (string name in names)
        {
            if (Resources.Load<GameObject>(name) != null)
            {
                Plugin.Logger.LogInfo($"Rock tower: suitcases are '{name}'");
                return name;
            }
        }
        Plugin.Logger.LogInfo($"Rock tower: no suitcase can be spawned by name ({string.Join(", ", names)}), rare items instead");
        return null;
    }

    // The halo goes grey once every suitcase on top has been opened.
    static void CheckTowerEmptied()
    {
        TowerRecord? tower = State.tower;
        if (tower == null || tower.emptied || tower.luggage.Count == 0) { return; }
        foreach (int id in tower.luggage)
        {
            PhotonView view = PhotonView.Find(id);
            Luggage? suitcase = view != null ? view.GetComponent<Luggage>() : null;
            if (suitcase != null && !suitcase.IsOpen) { return; }
        }
        tower.emptied = true;
        Announce("Toutes les valises de la tour ont été ouvertes", 4f);
        Broadcast();
    }
}

// Builds the tower's rocks from their mesh names. Used by the host to aim pitons and suitcases, and by every
// machine (VersusArenaFx) to show and collide with the tower.
public static class VersusTowerBuilder
{
    static readonly Dictionary<string, MeshFilter?> templates = new();

    public static GameObject? Build(TowerRecord tower, string name)
    {
        GameObject root = new(name);
        int built = 0;
        foreach (TowerPiece piece in tower.pieces)
        {
            MeshFilter? template = FindTemplate(piece);
            MeshCollider? templateCollider = template != null ? template.GetComponent<MeshCollider>() : null;
            if (template == null || templateCollider == null)
            {
                Plugin.Logger.LogWarning($"Rock tower: rock '{piece.mesh}' not found on this machine");
                continue;
            }
            GameObject rock = new($"Tower rock {built}") { layer = template.gameObject.layer };
            rock.transform.SetParent(root.transform, false);
            rock.transform.SetPositionAndRotation(new Vector3(piece.px, piece.py, piece.pz), Quaternion.Euler(0f, piece.yaw, 0f));
            rock.transform.localScale = Vector3.one * piece.scale;
            rock.AddComponent<MeshFilter>().sharedMesh = template.sharedMesh;
            MeshRenderer renderer = rock.AddComponent<MeshRenderer>();
            MeshRenderer templateRenderer = template.GetComponent<MeshRenderer>();
            if (templateRenderer != null) { renderer.sharedMaterials = templateRenderer.sharedMaterials; }
            MeshCollider collider = rock.AddComponent<MeshCollider>();
            collider.sharedMesh = templateCollider.sharedMesh;
            collider.sharedMaterial = templateCollider.sharedMaterial;
            built++;
        }
        if (built == 0)
        {
            Object.Destroy(root);
            return null;
        }
        return root;
    }

    static MeshFilter? FindTemplate(TowerPiece piece)
    {
        string key = $"{piece.mesh}|{piece.vertices}|{piece.collider}|{piece.colliderVertices}";
        if (templates.TryGetValue(key, out MeshFilter? cached) && cached != null) { return cached; }
        MeshFilter? found = Object.FindObjectsByType<MeshFilter>(FindObjectsInactive.Include, FindObjectsSortMode.None)
            .FirstOrDefault(f => f.sharedMesh != null && f.sharedMesh.name == piece.mesh && f.sharedMesh.vertexCount == piece.vertices
                && f.GetComponent<MeshCollider>() is MeshCollider c && c.sharedMesh != null && c.sharedMesh.name == piece.collider && c.sharedMesh.vertexCount == piece.colliderVertices);
        templates[key] = found;
        return found;
    }

    public static void ForgetTemplates() => templates.Clear();
}
