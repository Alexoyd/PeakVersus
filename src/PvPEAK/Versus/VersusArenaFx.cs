using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Peak;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PvPEAK.Versus;

// The arena's look, built on every machine from the shared state. The halo is a copy of the amulet shrines'
// blue halo, tinted red; when no shrine halo can be found, a home-made beam stands in. A ring on the ground
// marks the circle, a red light helps at night, and shots leave a short tracer.
public class VersusArenaFx : MonoBehaviour
{
    // Specific words only: "ray" or "column" would also catch grey rocks ("gray") and the shrine's stone columns.
    static readonly string[] HaloWords = { "beam", "halo", "glow", "aura", "shine", "beacon", "godray", "lightray", "lightshaft", "volumetric" };

    static VersusArenaFx? instance;
    static Material? lineMaterial;
    static bool lineMaterialSearched;
    static GameObject? haloTemplate;
    static float haloHeight;
    static bool haloSearched;

    GameObject? root;
    string builtKey = "";
    GameObject? towerRoot;
    string towerKey = "";
    readonly HashSet<int> goldenSuitcases = new();
    float nextSuitcaseCheck;

    void Awake() => instance = this;

    void Update()
    {
        UpdateTower();
        UpdateArena();
    }

    void UpdateArena()
    {
        ArenaRecord? arena = VersusGame.Active ? VersusGame.State.arena : null;
        string key = arena == null ? "" : $"{arena.id}:{arena.used}:{arena.x:0.0}:{arena.z:0.0}";
        if (key == builtKey) { return; }
        builtKey = key;
        if (root != null) { Destroy(root); }
        root = null;
        if (arena == null) { return; }
        try
        {
            root = Build(arena);
        }
        catch (Exception e)
        {
            Plugin.Logger.LogWarning($"Arena FX: could not build the arena visuals: {e}");
        }
    }

    // ---------- rock tower ----------

    static readonly Color Gold = new(1f, 0.78f, 0.2f);

    void UpdateTower()
    {
        TowerRecord? tower = VersusGame.Active ? VersusGame.State.tower : null;
        string key = tower == null ? "" : $"{tower.id}:{tower.emptied}:{tower.x:0.0}:{tower.z:0.0}";
        if (key != towerKey)
        {
            towerKey = key;
            if (towerRoot != null) { Destroy(towerRoot); }
            towerRoot = null;
            goldenSuitcases.Clear();
            if (tower != null)
            {
                try
                {
                    towerRoot = BuildTower(tower);
                }
                catch (Exception e)
                {
                    Plugin.Logger.LogWarning($"Tower FX: could not build the tower: {e}");
                }
            }
        }
        // Suitcases arrive over the network a moment after the state: tint each one once it exists here.
        if (tower == null || Time.time < nextSuitcaseCheck) { return; }
        nextSuitcaseCheck = Time.time + 1f;
        foreach (int id in tower.luggage)
        {
            if (goldenSuitcases.Contains(id)) { continue; }
            Photon.Pun.PhotonView view = Photon.Pun.PhotonView.Find(id);
            if (view == null) { continue; }
            goldenSuitcases.Add(id);
            foreach (Renderer renderer in view.GetComponentsInChildren<Renderer>(true))
            {
                foreach (Material material in renderer.materials)
                {
                    foreach (string property in new[] { "_BaseColor", "_Color", "_MainColor", "_Tint" })
                    {
                        if (material.HasProperty(property)) { material.SetColor(property, Color.Lerp(material.GetColor(property), Gold, 0.65f)); }
                    }
                }
            }
        }
    }

    static GameObject? BuildTower(TowerRecord tower)
    {
        GameObject? root = VersusTowerBuilder.Build(tower, "PeakVersus tower");
        if (root == null) { return null; }
        GameObject anchor = new("Tower halo");
        anchor.transform.SetParent(root.transform, false);
        anchor.transform.position = tower.Top();
        Color color = tower.emptied ? new Color(0.55f, 0.55f, 0.55f) : Gold;
        if (!TryCopyAmuletHalo(anchor.transform, color, tower.emptied)) { BuildBeam(anchor.transform, color, tower.emptied); }
        if (!tower.emptied)
        {
            Light light = anchor.AddComponent<Light>();
            light.type = LightType.Point;
            light.color = Gold;
            light.range = 25f;
            light.intensity = 5f;
        }
        return root;
    }

    // ---------- duel arena ----------

    static GameObject Build(ArenaRecord arena)
    {
        Color color = arena.used ? new Color(0.55f, 0.55f, 0.55f) : new Color(1f, 0.12f, 0.08f);
        GameObject root = new("PeakVersus Arena");
        root.transform.position = arena.Center();
        if (!TryCopyAmuletHalo(root.transform, color, arena.used)) { BuildBeam(root.transform, color, arena.used); }
        BuildRing(root.transform, arena, color);
        if (!arena.used)
        {
            GameObject lightObject = new("Arena light");
            lightObject.transform.SetParent(root.transform, false);
            lightObject.transform.localPosition = Vector3.up * 3f;
            Light light = lightObject.AddComponent<Light>();
            light.type = LightType.Point;
            light.color = color;
            light.range = 30f;
            light.intensity = 6f;
        }
        return root;
    }

    // ---------- halo copied from the amulet shrines ----------

    static GameObject? AmuletHalo()
    {
        if (haloSearched) { return haloTemplate; }
        haloSearched = true;
        foreach (ScoutStatue statue in Object.FindObjectsByType<ScoutStatue>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            Transform shrine = statue.transform.parent != null ? statue.transform.parent : statue.transform;
            foreach (Transform part in shrine.GetComponentsInChildren<Transform>(true))
            {
                Renderer renderer = part.GetComponent<Renderer>();
                if (part.GetComponent<ParticleSystem>() == null && renderer == null) { continue; }
                string names = part.name;
                if (renderer != null && renderer.sharedMaterial != null)
                {
                    names += " " + renderer.sharedMaterial.name + " " + (renderer.sharedMaterial.shader != null ? renderer.sharedMaterial.shader.name : "");
                }
                names = names.ToLowerInvariant();
                if (!HaloWords.Any(word => names.Contains(word))) { continue; }
                haloTemplate = part.gameObject;
                haloHeight = Mathf.Max(0f, part.position.y - statue.transform.position.y);
                Plugin.Logger.LogInfo($"Arena FX: red halo copied from the amulet shrine part '{PathOf(part)}'");
                return haloTemplate;
            }
        }
        Plugin.Logger.LogInfo("Arena FX: no amulet shrine halo found, using the built-in red beam");
        return null;
    }

    static bool TryCopyAmuletHalo(Transform parent, Color color, bool grey)
    {
        GameObject? template = AmuletHalo();
        if (template == null) { return false; }
        GameObject copy;
        bool wasActive = template.activeSelf;
        // Copied while inactive, so none of the shrine's scripts (or its network view) wake up in the copy.
        template.SetActive(false);
        try
        {
            copy = Object.Instantiate(template);
        }
        finally
        {
            template.SetActive(wasActive);
        }
        copy.name = "Arena halo";
        foreach (MonoBehaviour behaviour in copy.GetComponentsInChildren<MonoBehaviour>(true)) { TryDestroy(behaviour); }
        foreach (Collider collider in copy.GetComponentsInChildren<Collider>(true)) { TryDestroy(collider); }
        foreach (Rigidbody body in copy.GetComponentsInChildren<Rigidbody>(true)) { TryDestroy(body); }
        copy.transform.SetParent(parent, false);
        copy.transform.localPosition = Vector3.up * haloHeight;
        copy.transform.rotation = template.transform.rotation;
        copy.transform.localScale = template.transform.lossyScale;
        Recolor(copy, color, grey);
        copy.SetActive(true);
        return true;
    }

    static void TryDestroy(Object component)
    {
        try
        {
            Object.DestroyImmediate(component);
        }
        catch (Exception)
        {
            // Another component depends on it: leave it, it is inactive and harmless.
        }
    }

    static void Recolor(GameObject target, Color color, bool grey)
    {
        Color.RGBToHSV(color, out float hue, out _, out _);
        foreach (ParticleSystem particles in target.GetComponentsInChildren<ParticleSystem>(true))
        {
            ParticleSystem.MainModule main = particles.main;
            main.startColor = Shift(main.startColor, hue, grey);
            ParticleSystem.ColorOverLifetimeModule overLifetime = particles.colorOverLifetime;
            if (overLifetime.enabled) { overLifetime.color = Shift(overLifetime.color, hue, grey); }
        }
        foreach (Renderer renderer in target.GetComponentsInChildren<Renderer>(true))
        {
            foreach (Material material in renderer.materials)
            {
                foreach (string property in new[] { "_BaseColor", "_Color", "_TintColor", "_EmissionColor", "_MainColor", "_Tint" })
                {
                    if (material.HasProperty(property)) { material.SetColor(property, ShiftColor(material.GetColor(property), hue, grey)); }
                }
            }
        }
        foreach (Light light in target.GetComponentsInChildren<Light>(true)) { light.color = ShiftColor(light.color, hue, grey); }
    }

    // Same brightness and transparency, new hue: blue becomes red with the same glow.
    static Color ShiftColor(Color original, float hue, bool grey)
    {
        Color.RGBToHSV(original, out _, out float saturation, out float value);
        Color shifted = Color.HSVToRGB(hue, grey ? 0f : Mathf.Max(saturation, 0.6f), value, true);
        shifted.a = original.a;
        return shifted;
    }

    static Gradient ShiftGradient(Gradient gradient, float hue, bool grey)
    {
        Gradient shifted = new() { mode = gradient.mode };
        shifted.SetKeys(gradient.colorKeys.Select(k => new GradientColorKey(ShiftColor(k.color, hue, grey), k.time)).ToArray(), gradient.alphaKeys);
        return shifted;
    }

    static ParticleSystem.MinMaxGradient Shift(ParticleSystem.MinMaxGradient gradient, float hue, bool grey)
    {
        switch (gradient.mode)
        {
            case ParticleSystemGradientMode.Color:
                return new ParticleSystem.MinMaxGradient(ShiftColor(gradient.color, hue, grey));
            case ParticleSystemGradientMode.TwoColors:
                return new ParticleSystem.MinMaxGradient(ShiftColor(gradient.colorMin, hue, grey), ShiftColor(gradient.colorMax, hue, grey));
            case ParticleSystemGradientMode.Gradient:
                return new ParticleSystem.MinMaxGradient(ShiftGradient(gradient.gradient, hue, grey));
            case ParticleSystemGradientMode.TwoGradients:
                return new ParticleSystem.MinMaxGradient(ShiftGradient(gradient.gradientMin, hue, grey), ShiftGradient(gradient.gradientMax, hue, grey));
            default:
                return gradient;
        }
    }

    // ---------- home-made beam, ring and tracer ----------

    internal static Material? LineMaterial()
    {
        if (lineMaterialSearched) { return lineMaterial; }
        lineMaterialSearched = true;
        foreach (string name in new[] { "Sprites/Default", "Universal Render Pipeline/Particles/Unlit", "Legacy Shaders/Particles/Alpha Blended", "Hidden/Internal-Colored" })
        {
            Shader shader = Shader.Find(name);
            if (shader == null || !shader.isSupported) { continue; }
            lineMaterial = new Material(shader);
            Plugin.Logger.LogInfo($"Arena FX: lines drawn with shader {name}");
            return lineMaterial;
        }
        Plugin.Logger.LogWarning("Arena FX: no usable shader for lines");
        return null;
    }

    static LineRenderer NewLine(Transform? parent, string name, Color start, Color end, float startWidth, float endWidth)
    {
        GameObject lineObject = new(name);
        if (parent != null) { lineObject.transform.SetParent(parent, false); }
        LineRenderer line = lineObject.AddComponent<LineRenderer>();
        line.useWorldSpace = true;
        Material? material = LineMaterial();
        if (material != null) { line.sharedMaterial = material; }
        line.startColor = start;
        line.endColor = end;
        line.startWidth = startWidth;
        line.endWidth = endWidth;
        line.numCapVertices = 2;
        line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        line.receiveShadows = false;
        return line;
    }

    static void BuildBeam(Transform parent, Color color, bool grey)
    {
        Vector3 bottom = parent.position;
        Color start = color;
        start.a = grey ? 0.25f : 0.55f;
        Color end = color;
        end.a = 0f;
        LineRenderer outer = NewLine(parent, "Arena beam", start, end, 3f, 1.2f);
        outer.positionCount = 2;
        outer.SetPositions(new[] { bottom, bottom + Vector3.up * 150f });
        Color core = Color.Lerp(color, Color.white, 0.4f);
        core.a = grey ? 0.3f : 0.8f;
        LineRenderer inner = NewLine(parent, "Arena beam core", core, end, 0.8f, 0.3f);
        inner.positionCount = 2;
        inner.SetPositions(new[] { bottom, bottom + Vector3.up * 120f });
    }

    static void BuildRing(Transform parent, ArenaRecord arena, Color color)
    {
        const int points = 48;
        Color ring = color;
        ring.a = 0.85f;
        LineRenderer line = NewLine(parent, "Arena ring", ring, ring, 0.3f, 0.3f);
        line.loop = true;
        line.positionCount = points;
        Vector3 center = arena.Center();
        for (int i = 0; i < points; i++)
        {
            Vector3 point = center + Quaternion.Euler(0f, i * 360f / points, 0f) * Vector3.forward * arena.radius;
            RaycastHit hit = HelperFunctions.GetGroundPosRaycast(point + Vector3.up * 6f, HelperFunctions.LayerType.TerrainMap);
            float y = hit.transform != null && Mathf.Abs(hit.point.y - center.y) < 4f ? hit.point.y : center.y;
            line.SetPosition(i, new Vector3(point.x, y + 0.15f, point.z));
        }
    }

    public static void Tracer(Vector3 from, Vector3 to)
    {
        if (instance == null) { return; }
        try
        {
            LineRenderer line = NewLine(null, "Duel tracer", new Color(1f, 0.95f, 0.6f, 0.9f), new Color(1f, 0.5f, 0.2f, 0.6f), 0.06f, 0.03f);
            line.positionCount = 2;
            line.SetPositions(new[] { from, to });
            Destroy(line.gameObject, 0.12f);
        }
        catch (Exception e)
        {
            Plugin.Logger.LogWarning($"Arena FX: tracer failed: {e.Message}");
        }
    }

    // ---------- test menu: what does an amulet shrine look like inside? ----------

    public static void DumpAmuletShrine()
    {
        ScoutStatue[] statues = Object.FindObjectsByType<ScoutStatue>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        if (statues.Length == 0)
        {
            Plugin.Logger.LogInfo("Amulet shrine dump: no ScoutStatue in this scene");
            VersusHud.Toast("Aucun sanctuaire d'amulettes dans cette carte", 3f);
            return;
        }
        Transform shrine = statues[0].transform.parent != null ? statues[0].transform.parent : statues[0].transform;
        StringBuilder text = new($"Amulet shrine dump ({statues.Length} shrines), first one: '{PathOf(shrine)}'\n");
        int lines = 0;
        foreach (Transform part in shrine.GetComponentsInChildren<Transform>(true))
        {
            if (++lines > 250) { text.AppendLine("  …"); break; }
            List<string> details = new();
            foreach (Component component in part.GetComponents<Component>())
            {
                if (component == null || component is Transform) { continue; }
                string detail = component.GetType().Name;
                if (component is Renderer renderer && renderer.sharedMaterial != null)
                {
                    detail += $"[{renderer.sharedMaterial.name} / {(renderer.sharedMaterial.shader != null ? renderer.sharedMaterial.shader.name : "?")}]";
                }
                if (component is ParticleSystem particles) { detail += $"[start {particles.main.startColor.color}]"; }
                if (component is Light light) { detail += $"[{light.type} {light.color}]"; }
                details.Add(detail);
            }
            text.AppendLine($"  {PathOf(part).Substring(Math.Min(PathOf(part).Length, PathOf(shrine).Length))} active={part.gameObject.activeSelf} : {string.Join(", ", details)}");
        }
        Plugin.Logger.LogInfo(text.ToString());
        VersusHud.Toast("Structure du sanctuaire écrite dans BepInEx/LogOutput.log", 4f);
    }

    static string PathOf(Transform transform)
    {
        string path = transform.name;
        for (Transform? parent = transform.parent; parent != null; parent = parent.parent) { path = parent.name + "/" + path; }
        return path;
    }
}
