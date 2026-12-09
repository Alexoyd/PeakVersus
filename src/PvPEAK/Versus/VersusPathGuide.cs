using System.Collections.Generic;
using UnityEngine;

namespace PvPEAK.Versus;

// "Œil du guide": for a few seconds the world goes dark and the start of the easiest route to the next campfire
// lights up. PEAK has no stored main path (its maps are generated), so the route is worked out on the spot:
// the terrain ahead is sampled on a grid, every step is priced by how hard it is (gentle slopes are cheap,
// walls and big drops are expensive), and the route shown is the one that gets closest to the fire for a
// reasonable effort. Only the first ~110 m: it points the way, it does not climb the mountain for you.
public static class VersusPathGuide
{
    const float ShowSeconds = 5f;
    const float Cell = 2.5f;
    const int Forward = 28;      // cells towards the fire: 70 units, about 110 m
    const int Backward = 4;
    const int Side = 14;         // cells on each side
    const float EffortWeight = 0.4f;

    static readonly List<Vector3> route = new();
    static float shownAt = -100f;

    public static bool Showing => Time.time - shownAt < ShowSeconds;

    public static void Use(Character me)
    {
        if (Showing) { return; }
        Campfire? fire = VersusLocal.NextCampfire();
        if (fire == null)
        {
            VersusHud.Toast("Plus de feu à rejoindre : le sommet est droit devant !", 3f);
            return;
        }
        List<Vector3>? found = FindRoute(me.Center, fire.transform.position);
        if (found == null || found.Count < 2)
        {
            VersusHud.Toast("L'Œil du guide ne voit aucun chemin d'ici : avance un peu", 3f);
            return;
        }
        route.Clear();
        route.AddRange(found);
        shownAt = Time.time;
        Item? held = me.data.currentItem;
        int left = held != null && held.data.TryGetDataEntry<IntItemData>(VersusItems.UsesKey, out IntItemData uses) ? uses.Value - 1 : 0;
        VersusItems.ConsumeHeld(me, useCharges: true);
        VersusHud.Toast(left > 0 ? $"Le chemin s'éclaire… ({left} utilisation{(left > 1 ? "s" : "")} restante{(left > 1 ? "s" : "")})" : "Le chemin s'éclaire une dernière fois…", 3f);
    }

    // ---------- route ----------

    static List<Vector3>? FindRoute(Vector3 start, Vector3 goal)
    {
        Vector3 forward = goal - start;
        forward.y = 0f;
        if (forward.sqrMagnitude < 1f) { return null; }
        forward.Normalize();
        Vector3 right = Vector3.Cross(Vector3.up, forward);
        int columns = Side * 2 + 1;
        int rows = Forward + Backward + 1;
        Vector3?[,] ground = new Vector3?[rows, columns];
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < columns; c++)
            {
                Vector3 flat = start + forward * ((r - Backward) * Cell) + right * ((c - Side) * Cell);
                // Rays start above the expected slope towards the fire, so cells far up the mountain are not missed.
                float expected = Mathf.Lerp(start.y, goal.y, Mathf.Clamp01((r - Backward) * Cell / Mathf.Max(1f, Vector3.Distance(new Vector3(start.x, 0f, start.z), new Vector3(goal.x, 0f, goal.z)))));
                RaycastHit hit = HelperFunctions.GetGroundPosRaycast(new Vector3(flat.x, Mathf.Max(start.y, expected) + 60f, flat.z), HelperFunctions.LayerType.TerrainMap);
                if (hit.transform != null && hit.point.y > start.y - 80f) { ground[r, c] = hit.point; }
            }
        }
        int startRow = Backward;
        int startCol = Side;
        if (ground[startRow, startCol] == null) { ground[startRow, startCol] = start; }

        // Cheapest effort from the player to every cell (Dijkstra on a small grid).
        float[,] cost = new float[rows, columns];
        (int, int)?[,] previous = new (int, int)?[rows, columns];
        for (int r = 0; r < rows; r++) { for (int c = 0; c < columns; c++) { cost[r, c] = float.PositiveInfinity; } }
        cost[startRow, startCol] = 0f;
        SortedSet<(float cost, int r, int c)> open = new() { (0f, startRow, startCol) };
        while (open.Count > 0)
        {
            (float current, int r, int c) = open.Min;
            open.Remove(open.Min);
            if (current > cost[r, c]) { continue; }
            for (int dr = -1; dr <= 1; dr++)
            {
                for (int dc = -1; dc <= 1; dc++)
                {
                    if (dr == 0 && dc == 0) { continue; }
                    int nr = r + dr;
                    int nc = c + dc;
                    if (nr < 0 || nr >= rows || nc < 0 || nc >= columns || ground[nr, nc] == null) { continue; }
                    float next = current + StepCost(ground[r, c]!.Value, ground[nr, nc]!.Value);
                    if (next >= cost[nr, nc]) { continue; }
                    cost[nr, nc] = next;
                    previous[nr, nc] = (r, c);
                    open.Add((next, nr, nc));
                }
            }
        }

        // The cell that brings us closest to the fire for a reasonable effort.
        (int, int)? best = null;
        float bestScore = float.PositiveInfinity;
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < columns; c++)
            {
                if (ground[r, c] == null || float.IsInfinity(cost[r, c])) { continue; }
                float score = Vector3.Distance(ground[r, c]!.Value, goal) + EffortWeight * cost[r, c];
                if (score < bestScore)
                {
                    bestScore = score;
                    best = (r, c);
                }
            }
        }
        if (best == null) { return null; }
        List<Vector3> path = new();
        for ((int, int)? at = best; at != null; at = previous[at.Value.Item1, at.Value.Item2])
        {
            path.Add(ground[at.Value.Item1, at.Value.Item2]!.Value + Vector3.up * 0.6f);
        }
        path.Reverse();
        return path;
    }

    // Effort of one step: walking a gentle slope costs its length, a steep slope more, a wall or a big drop a lot.
    static float StepCost(Vector3 from, Vector3 to)
    {
        Vector3 flat = to - from;
        float rise = flat.y;
        flat.y = 0f;
        float run = Mathf.Max(0.01f, flat.magnitude);
        float length = Mathf.Sqrt(run * run + rise * rise);
        float slope = Mathf.Atan2(Mathf.Abs(rise), run) * Mathf.Rad2Deg;
        if (rise >= 0f)
        {
            if (slope < 40f) { return length; }
            if (slope < 65f) { return length * (1f + (slope - 40f) / 25f * 2f); }
            return length * 3f + rise * 1.5f;
        }
        if (slope < 45f) { return length; }
        if (-rise < 4f) { return length * 1.5f; }
        return length * 3f - rise * 2f;
    }

    // ---------- display ----------

    // Drawn by VersusHud before everything else: a dark veil over the world, the route in light on top of it.
    public static void DrawOverlay()
    {
        float age = Time.time - shownAt;
        if (age >= ShowSeconds || route.Count < 2) { return; }
        Camera cam = Camera.main;
        if (cam == null) { return; }
        float fade = Mathf.Clamp01(Mathf.Min(age / 0.4f, (ShowSeconds - age) / 0.8f));
        Color previous = GUI.color;
        GUI.color = new Color(0f, 0f, 0.03f, 0.62f * fade);
        GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), Texture2D.whiteTexture);
        for (int i = 0; i + 1 < route.Count; i++)
        {
            Vector3 a = cam.WorldToScreenPoint(route[i]);
            Vector3 b = cam.WorldToScreenPoint(route[i + 1]);
            if (a.z <= 0.1f || b.z <= 0.1f) { continue; }
            Vector2 from = new(a.x, Screen.height - a.y);
            Vector2 to = new(b.x, Screen.height - b.y);
            // Thicker when close, so the route reads as a path on the ground.
            float width = Mathf.Clamp(140f / Mathf.Max(1f, a.z), 3f, 26f);
            DrawSegment(from, to, width * 2.2f, new Color(1f, 0.85f, 0.35f, 0.35f * fade));
            DrawSegment(from, to, width, new Color(1f, 0.97f, 0.8f, 0.95f * fade));
        }
        GUI.color = previous;
    }

    static void DrawSegment(Vector2 from, Vector2 to, float width, Color color)
    {
        Matrix4x4 matrix = GUI.matrix;
        Color previous = GUI.color;
        float length = (to - from).magnitude;
        if (length < 0.5f) { return; }
        float angle = Mathf.Atan2(to.y - from.y, to.x - from.x) * Mathf.Rad2Deg;
        GUI.color = color;
        GUIUtility.RotateAroundPivot(angle, from);
        GUI.DrawTexture(new Rect(from.x, from.y - width / 2f, length, width), Texture2D.whiteTexture);
        GUI.matrix = matrix;
        GUI.color = previous;
    }
}
