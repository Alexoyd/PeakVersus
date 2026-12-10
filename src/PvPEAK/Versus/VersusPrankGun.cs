using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using HarmonyLib;
using Photon.Pun;
using UnityEngine;
using Zorro.Core;
using Object = UnityEngine.Object;
using Random = UnityEngine.Random;

namespace PvPEAK.Versus;

public enum PrankEffect
{
    Cork = 0,   // a push at range
    Glue = 1,   // stuck for a few seconds
}

// Pistolet farceur, host side: every shot is a coin toss between a cork (a push, at range) and glue (stuck 5 s).
// Shots are counted per gun by the host, so a charge never comes back through an inventory resync.
public static partial class VersusGame
{
    public const int PrankGunShots = 3;
    public const float PrankRange = 30f;
    public const float GlueSeconds = 5f;
    const float PrankImmunity = 8f;
    const float PrankCampfireRadius = 25f;   // wider than the push truce: the gun reaches further
    public const float PrankGunChanceInSuitcase = 0.06f;

    static readonly Dictionary<string, int> prankShotsFired = new();
    static readonly Dictionary<string, float> prankHitAt = new();

    // The final countdown is fought bare-handed, at the summit as in short games.
    public static bool FinalCountdownRunning =>
        (State.finalCampfire >= 0 && !State.finished) || (Singleton<PeakHandler>.Instance != null && Singleton<PeakHandler>.Instance.summonedHelicopter);

    public static bool PrankForbiddenAt(Vector3 position) =>
        VersusLocal.StartTruceLeft > 0f || Utility.DistanceToCampfire(position, out Campfire _) <= PrankCampfireRadius || InArena(position, 14f);

    public static void MasterPrankShot(string shooter, string gun, int targetViewID, Vector3 origin, Vector3 hit)
    {
        if (!IsMaster || FinalCountdownRunning || DuelRunning) { return; }
        Character? me = CharacterOf(shooter);
        if (me == null || me.data.dead || Vector3.Distance(me.Center, origin) > 4f) { return; }

        int fired = prankShotsFired.TryGetValue(gun, out int count) ? count : 0;
        if (fired >= PrankGunShots)
        {
            ForUser(shooter)?.view.RPC(nameof(VersusNet.RPC_PrankGunEmpty), me.photonView.Owner, gun);
            return;
        }
        prankShotsFired[gun] = fired + 1;
        if (fired + 1 >= PrankGunShots) { ForUser(shooter)?.view.RPC(nameof(VersusNet.RPC_PrankGunEmpty), me.photonView.Owner, gun); }

        PhotonView view = targetViewID >= 0 ? PhotonView.Find(targetViewID) : null!;
        Character? target = view != null ? view.GetComponent<Character>() : null;
        if (target == null || target == me || target.isBot || target.data.dead) { return; }
        string victim = UserOf(target);
        if (!IsEnemyUser(shooter, victim)) { return; }
        if (Vector3.Distance(target.Center, hit) > 3.5f || Vector3.Distance(origin, hit) > PrankRange + 2f) { return; }
        if (PrankForbiddenAt(me.Center) || PrankForbiddenAt(target.Center))
        {
            Announce("Trêve : le bouchon rebondit sans effet", 2f, shooter);
            return;
        }
        if (prankHitAt.TryGetValue(victim, out float last) && Time.time - last < PrankImmunity)
        {
            Announce($"{State.NameOf(victim)} vient d'être touché : ça ne compte pas", 2f, shooter);
            return;
        }
        if (State.gluedUntil.TryGetValue(victim, out double until) && Now < until) { return; }

        prankHitAt[victim] = Time.time;
        PrankEffect effect = Random.value < 0.5f ? PrankEffect.Cork : PrankEffect.Glue;
        if (effect == PrankEffect.Glue)
        {
            State.gluedUntil[victim] = Now + GlueSeconds;
            Broadcast();
        }
        Vector3 direction = (hit - origin).normalized;
        ForUser(victim)?.view.RPC(nameof(VersusNet.RPC_PrankHit), target.photonView.Owner, (int)effect, direction, shooter);
        Announce(effect == PrankEffect.Glue ? $"Glu ! {State.NameOf(victim)} est englué" : $"Bouchon ! {State.NameOf(victim)} est touché", 2f, shooter);
        // Shooting someone you just helped, or owe a favour to, is a betrayal like a push.
        MasterAttack(shooter, victim, 2);
    }

    static void ResetPrankGun()
    {
        prankShotsFired.Clear();
        prankHitAt.Clear();
    }
}

// Pistolet farceur, local side: firing, being hit, being glued, and the custom pistol model on every machine.
public class VersusPrank : MonoBehaviour
{
    const float Cooldown = 5f;
    const float Charge = 0.4f;
    const float ShotStamina = 0.2f;

    static float cooldownUntil;
    static float chargeUntil = -1f;
    static Item? chargingGun;
    static float gluedUntil = -1f;
    static float gluedStamina;

    public static bool LocalGlued => Time.time < gluedUntil;

    readonly HashSet<int> skinned = new();
    float nextSkinCheck;

    static string Me => VersusGame.LocalUser;

    // ---------- firing ----------

    public static void Fire(Character me, Item gun)
    {
        if (chargeUntil > 0f) { return; }
        if (Time.time < cooldownUntil)
        {
            VersusHud.Toast($"Rechargement… ({cooldownUntil - Time.time:0.0} s)", 1f);
            return;
        }
        if (VersusGame.FinalCountdownRunning)
        {
            VersusHud.Toast("Pendant le compte à rebours final, on se bat à mains nues", 2f);
            return;
        }
        if (!me.data.isGrounded || me.data.isClimbingAnything)
        {
            VersusHud.Toast("Les pieds au sol pour tirer", 1.5f);
            return;
        }
        if (me.data.currentStamina < ShotStamina)
        {
            VersusHud.Toast("Trop essoufflé pour tirer", 1.5f);
            return;
        }
        chargeUntil = Time.time + Charge;
        chargingGun = gun;
    }

    void UpdateCharge(Character me)
    {
        if (chargeUntil < 0f || Time.time < chargeUntil) { return; }
        chargeUntil = -1f;
        Item? gun = chargingGun;
        chargingGun = null;
        if (gun == null || me.data.dead || me.data.currentItem != gun) { return; }
        cooldownUntil = Time.time + Cooldown;
        me.UseStamina(ShotStamina, true, true);
        Camera cam = Camera.main;
        if (cam == null) { return; }
        Vector3 origin = cam.transform.position;
        Vector3 direction = cam.transform.forward;
        float range = VersusGame.PrankRange;
        if (Physics.Raycast(origin, direction, out RaycastHit wall, range, HelperFunctions.terrainMapMask, QueryTriggerInteraction.Ignore)) { range = wall.distance; }
        Vector3 end = origin + direction * range;
        Character? target = null;
        string myTeam = VersusGame.TeamKey(me);
        foreach (RaycastHit hit in Physics.SphereCastAll(origin, 0.3f, direction, range, LayerMask.GetMask("Character"), QueryTriggerInteraction.Ignore).OrderBy(h => h.distance))
        {
            if (!CharacterRagdoll.TryGetCharacterFromCollider(hit.collider, out Character character) || character == null || character == me) { continue; }
            // Shots go through teammates.
            if (VersusGame.TeamKey(character) == myTeam && !VersusGame.State.soloTest) { continue; }
            target = character;
            end = hit.point == Vector3.zero ? character.Center : hit.point;
            break;
        }
        Vector3 muzzle = PrankModel.Muzzle(gun);
        VersusNet.ToAll(nameof(VersusNet.RPC_DuelShotFx), muzzle, end);
        Action_RaycastDart dart = gun.GetComponentInChildren<Action_RaycastDart>(true);
        if (dart != null && dart.shotSFX != null) { dart.shotSFX.Play(muzzle); }
        string id = gun.data != null ? gun.data.guid.ToString() : "";
        VersusNet.ToMaster(nameof(VersusNet.RPC_PrankShot), id, target != null ? target.photonView.ViewID : -1, origin, end);
    }

    // The host says this gun is spent: it falls apart in the hand.
    public static void OnGunEmpty(string gun)
    {
        Character me = Character.localCharacter;
        if (me == null || me.player == null) { return; }
        Optionable<byte> selected = me.refs.items.currentSelectedSlot;
        foreach (ItemSlot slot in me.player.itemSlots.Append(me.player.tempFullSlot))
        {
            if (slot.IsEmpty() || slot.data == null || slot.data.guid.ToString() != gun) { continue; }
            me.player.EmptySlot(Optionable<byte>.Some(slot.itemSlotID));
            if (selected.IsSome && selected.Value == slot.itemSlotID) { me.refs.items.EquipSlot(Optionable<byte>.None); }
            VersusHud.Toast("Plus de munitions : le pistolet farceur part en morceaux", 3f);
            return;
        }
    }

    // ---------- being hit ----------

    public static void OnHit(PrankEffect effect, Vector3 direction, string shooter)
    {
        Character me = Character.localCharacter;
        if (me == null || me.data.dead) { return; }
        string name = VersusGame.State.NameOf(shooter);
        if (effect == PrankEffect.Glue)
        {
            gluedUntil = Time.time + VersusGame.GlueSeconds;
            gluedStamina = me.data.currentStamina;
            VersusHud.Toast($"{name} t'a englué ! Tu es collé {VersusGame.GlueSeconds:0} s", 3f);
            return;
        }
        float max = Mathf.Max(0.01f, me.GetMaxStamina());
        if (me.data.isClimbingAnything)
        {
            if (me.data.currentStamina / max < 0.3f)
            {
                // Already exhausted: the cork is enough to make you let go, like a push.
                me.refs.climbing.StopAnyClimbing();
                me.Fall(1.2f);
                me.AddForce(direction * Plugin.ConfigurationHandler.PushForce * 0.6f);
                VersusHud.Toast($"Le bouchon de {name} te fait lâcher prise !", 2.5f);
                return;
            }
            // A cork on a wall shakes you, but never drains you under 20 %.
            float drain = Mathf.Min(0.15f * max, me.data.currentStamina - 0.2f * max);
            if (drain > 0f) { me.UseStamina(drain, true, true); }
            GamefeelHandler.instance.AddPerlinShakeProximity(me.Center, 2f);
            VersusHud.Toast($"Bouchon de {name} ! Tu tiens bon", 2f);
            return;
        }
        me.Fall(1.2f);
        me.AddForce(direction * Plugin.ConfigurationHandler.PushForce);
        VersusHud.Toast($"{name} t'a eu au bouchon !", 2f);
    }

    // ---------- glue ----------

    void FixedUpdate()
    {
        Character me = Character.localCharacter;
        if (me == null || !LocalGlued) { return; }
        // Stuck: no sliding, no falling off a wall, no stamina lost while hanging there.
        foreach (Bodypart part in me.refs.ragdoll.partList)
        {
            Rigidbody rig = part.Rig;
            if (rig == null || rig.isKinematic) { continue; }
            Vector3 v = rig.linearVelocity;
            rig.linearVelocity = me.data.isClimbingAnything ? Vector3.zero : new Vector3(0f, Mathf.Min(v.y, 0f), 0f);
        }
        if (me.data.isClimbingAnything) { me.data.currentStamina = Mathf.Max(me.data.currentStamina, gluedStamina); }
    }

    // ---------- every frame ----------

    void Update()
    {
        Character me = Character.localCharacter;
        if (me != null && VersusGame.Active) { UpdateCharge(me); }
        if (Time.time > nextSkinCheck)
        {
            nextSkinCheck = Time.time + 0.5f;
            SkinGuns();
        }
    }

    // Every Pistolet farceur shows the custom pistol instead of the blowgun it is built on.
    void SkinGuns()
    {
        foreach (Item item in Object.FindObjectsByType<Item>(FindObjectsSortMode.None))
        {
            if (item == null || VersusItems.GetKind(item) != VersusItemKind.PrankGun) { continue; }
            PrankModel.Apply(item, skinned.Add(item.GetInstanceID()));
        }
    }

    // Seen by everyone: who is glued, and for how long.
    public static void DrawGlueLabels(Character me, GUIStyle style)
    {
        Camera cam = Camera.main;
        if (cam == null) { return; }
        foreach (KeyValuePair<string, double> glued in VersusGame.State.gluedUntil)
        {
            double left = glued.Value - VersusGame.Now;
            if (left <= 0) { continue; }
            if (!Plugin.player_mapping.TryGetValue(glued.Key, out Player player) || player == null || player.character == null) { continue; }
            Vector3 screen = cam.WorldToScreenPoint(player.character.Center + Vector3.up * 1.4f);
            if (screen.z < 0f) { continue; }
            GUI.Label(new Rect(screen.x - 100f, Screen.height - screen.y - 20f, 200f, 40f), $"<color=#7dff4a>ENGLUÉ {left:0.0} s</color>", style);
        }
        if (LocalGlued)
        {
            Color previous = GUI.color;
            GUI.color = new Color(0.45f, 0.95f, 0.25f, 0.22f);
            GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), Texture2D.whiteTexture);
            GUI.color = previous;
        }
    }
}

// The custom pistol model (tools/pistol_model.py), loaded from the DLL and set on the blowgun base item.
public static class PrankModel
{
    static Mesh? mesh;
    static Texture2D? texture;
    static List<Color> colors = new();
    static bool loaded;
    static readonly Dictionary<Material, Material[]> materialsFor = new();

    // Points of the model (tools/pistol_paint.py label, info.json): the front of the cork, and the middle of the grip.
    static readonly Vector3 ModelMuzzle = new(0f, 0.052f, 0.234f);
    static readonly Vector3 ModelGrip = new(0f, -0.054f, -0.163f);
    const float PistolLength = 0.34f;   // metres, in the world

    // Where shots leave from: the cork of the model, or the blowgun's dart spawn point before the model is on.
    public static Vector3 Muzzle(Item gun)
    {
        Transform model = gun.transform.Find("Pistolet farceur");
        if (model != null) { return model.TransformPoint(ModelMuzzle); }
        return DartMuzzle(gun);
    }

    static Vector3 DartMuzzle(Item gun)
    {
        Action_RaycastDart dart = gun.GetComponentInChildren<Action_RaycastDart>(true);
        return dart != null && dart.spawnTransform != null ? dart.spawnTransform.position : gun.transform.position;
    }

    public static void Apply(Item item, bool firstTime)
    {
        // This item's own copy of the UI data (not the blowgun prefab's): held-item displays show the pistol.
        if (Icon() is Texture2D pistolIcon && item.UIData != null && item.UIData.icon != pistolIcon)
        {
            item.UIData.icon = pistolIcon;
            item.UIData.altIcon = pistolIcon;
        }
        Transform? existing = item.transform.Find("Pistolet farceur");
        Renderer[] originals = item.GetComponentsInChildren<Renderer>(true)
            .Where(r => (r is MeshRenderer || r is SkinnedMeshRenderer) && (existing == null || !r.transform.IsChildOf(existing)))
            .ToArray();
        // The item may switch its own renderers back on: keep the blowgun hidden.
        if (existing != null)
        {
            foreach (Renderer original in originals) { original.enabled = false; }
            return;
        }
        if (!firstTime || !Load() || originals.Length == 0) { return; }
        try
        {
            Build(item, originals);
        }
        catch (Exception e)
        {
            Plugin.Logger.LogWarning($"Prank pistol model: could not set it on {item.name}: {e.Message}");
        }
    }

    static void Build(Item item, Renderer[] originals)
    {
        Transform root = item.transform;
        // Size and place of the blowgun, in the item's own space.
        Bounds local = new(root.InverseTransformPoint(originals[0].bounds.center), Vector3.zero);
        foreach (Renderer original in originals)
        {
            Bounds b = original.bounds;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                local.Encapsulate(root.InverseTransformPoint(corner));
            }
        }
        // The barrel points where the blowgun points; the grip sits on the item's pivot, where the hand holds it.
        Vector3 forward = root.InverseTransformPoint(DartMuzzle(item));
        if (forward.sqrMagnitude < 1e-6f) { forward = Vector3.forward; }
        float length = Mathf.Max(local.size.x, Mathf.Max(local.size.y, local.size.z));

        GameObject model = new("Pistolet farceur") { layer = originals[0].gameObject.layer };
        model.transform.SetParent(root, false);
        model.transform.localRotation = Quaternion.LookRotation(forward.normalized, Vector3.up);
        // A pistol-sized pistol, whatever the size of the blowgun it stands in for.
        float scale = PistolLength * Plugin.ConfigurationHandler.PrankPistolScale
            / Mathf.Max(0.01f, mesh!.bounds.size.z) / Mathf.Max(0.0001f, root.lossyScale.x);
        model.transform.localScale = Vector3.one * scale;
        model.transform.localPosition = -(model.transform.localRotation * (ModelGrip * scale));
        PrankAim aim = model.AddComponent<PrankAim>();
        aim.item = item;
        aim.grip = ModelGrip;
        model.AddComponent<MeshFilter>().sharedMesh = mesh;
        MeshRenderer renderer = model.AddComponent<MeshRenderer>();
        renderer.sharedMaterials = MaterialsLike(originals[0].sharedMaterial);
        foreach (Renderer original in originals) { original.enabled = false; }
    }

    // The game's own item material, recoloured for each part, so the pistol is lit like every other item.
    static Material[] MaterialsLike(Material template)
    {
        if (template != null && materialsFor.TryGetValue(template, out Material[] cached)) { return cached; }
        Material[] materials = new Material[colors.Count];
        for (int i = 0; i < colors.Count; i++)
        {
            Material material = template != null ? new Material(template) : new Material(Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard"));
            foreach (string property in new[] { "_BaseColor", "_Color", "_MainColor", "_Tint" })
            {
                if (material.HasProperty(property)) { material.SetColor(property, colors[i]); }
            }
            // The pistol's own texture (wood, rope, cork), or a plain colour: never the blowgun's texture.
            foreach (string property in new[] { "_BaseMap", "_MainTex" })
            {
                if (material.HasProperty(property)) { material.SetTexture(property, texture != null ? texture : Texture2D.whiteTexture); }
            }
            materials[i] = material;
        }
        if (template != null) { materialsFor[template] = materials; }
        return materials;
    }

    // ---------- OBJ loading ----------

    static bool Load()
    {
        if (loaded) { return mesh != null; }
        loaded = true;
        try
        {
            string obj = ReadResource("PeakVersus.pistol.obj");
            string mtl = ReadResource("PeakVersus.pistol.mtl");
            Dictionary<string, Color> palette = new();
            string current = "";
            foreach (string raw in mtl.Split('\n'))
            {
                string[] parts = raw.Trim().Split(' ');
                if (parts[0] == "newmtl" && parts.Length > 1) { current = parts[1]; }
                if (parts[0] == "Kd" && parts.Length > 3) { palette[current] = new Color(F(parts[1]), F(parts[2]), F(parts[3])); }
            }
            List<Vector3> positions = new();
            List<Vector3> normals = new();
            List<Vector2> texcoords = new();
            List<Vector3> vertices = new();
            List<Vector3> vertexNormals = new();
            List<Vector2> vertexUvs = new();
            Dictionary<string, int> corners = new();
            List<List<int>> submeshes = new();
            colors = new List<Color>();
            foreach (string raw in obj.Split('\n'))
            {
                string[] parts = raw.Trim().Split(' ');
                switch (parts[0])
                {
                    case "v": positions.Add(new Vector3(F(parts[1]), F(parts[2]), F(parts[3]))); break;
                    case "vn": normals.Add(new Vector3(F(parts[1]), F(parts[2]), F(parts[3]))); break;
                    case "vt": texcoords.Add(new Vector2(F(parts[1]), F(parts[2]))); break;
                    case "usemtl":
                        submeshes.Add(new List<int>());
                        colors.Add(palette.TryGetValue(parts[1], out Color color) ? color : Color.gray);
                        break;
                    case "f":
                        if (submeshes.Count == 0)
                        {
                            submeshes.Add(new List<int>());
                            colors.Add(Color.gray);
                        }
                        for (int i = 1; i <= 3; i++)
                        {
                            if (!corners.TryGetValue(parts[i], out int index))
                            {
                                string[] ids = parts[i].Split('/');
                                index = vertices.Count;
                                vertices.Add(positions[int.Parse(ids[0]) - 1]);
                                vertexNormals.Add(ids.Length > 2 && ids[2] != "" ? normals[int.Parse(ids[2]) - 1] : Vector3.up);
                                vertexUvs.Add(ids.Length > 1 && ids[1] != "" ? texcoords[int.Parse(ids[1]) - 1] : Vector2.zero);
                                corners[parts[i]] = index;
                            }
                            submeshes[submeshes.Count - 1].Add(index);
                        }
                        break;
                }
            }
            mesh = new Mesh { name = "Pistolet farceur" };
            if (vertices.Count > 65000) { mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32; }
            mesh.SetVertices(vertices);
            mesh.SetNormals(vertexNormals);
            if (texcoords.Count > 0)
            {
                mesh.SetUVs(0, vertexUvs);
                texture = LoadTexture("PeakVersus.pistol.png");
            }
            mesh.subMeshCount = submeshes.Count;
            for (int i = 0; i < submeshes.Count; i++) { mesh.SetTriangles(submeshes[i], i); }
            mesh.RecalculateBounds();
            Plugin.Logger.LogInfo($"Prank pistol model loaded: {vertices.Count} vertices, {submeshes.Count} materials, texture {(texture != null ? "yes" : "no")}");
        }
        catch (Exception e)
        {
            Plugin.Logger.LogWarning($"Prank pistol model could not be loaded, the blowgun look stays: {e.Message}");
            mesh = null;
        }
        return mesh != null;
    }

    static float F(string text) => float.Parse(text, CultureInfo.InvariantCulture);

    // The pistol's own inventory icon, instead of the blowgun's.
    static Texture2D? icon;
    static bool iconTried;

    public static Texture2D? Icon()
    {
        if (!iconTried)
        {
            iconTried = true;
            try { icon = LoadTexture("PeakVersus.pistol_icon.png"); }
            catch (Exception e) { Plugin.Logger.LogWarning($"Prank pistol icon: {e.Message}"); }
            if (icon != null) { icon.name = "Pistolet farceur (icône)"; }
        }
        return icon;
    }

    public static bool IsIcon(Texture? texture) => texture != null && icon != null && texture == icon;

    static Texture2D? LoadTexture(string name)
    {
        using Stream? stream = typeof(PrankModel).Assembly.GetManifestResourceStream(name);
        if (stream == null) { return null; }
        using MemoryStream bytes = new();
        stream.CopyTo(bytes);
        Texture2D image = new(2, 2, TextureFormat.RGBA32, true) { name = "Pistolet farceur" };
        if (!image.LoadImage(bytes.ToArray(), true)) { return null; }
        image.wrapMode = TextureWrapMode.Clamp;
        image.filterMode = FilterMode.Trilinear;
        image.anisoLevel = 4;
        return image;
    }

    static string ReadResource(string name)
    {
        using Stream? stream = typeof(PrankModel).Assembly.GetManifestResourceStream(name);
        if (stream == null) { throw new FileNotFoundException(name); }
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }
}

public class VersusPrankPatches
{
    // Inventory slots draw the prefab's icon, and the Pistolet farceur's prefab is the blowgun: show the pistol.
    [HarmonyPatch(typeof(InventoryItemUI), nameof(InventoryItemUI.SetItem))]
    [HarmonyPostfix]
    static void SlotIconPostfix(InventoryItemUI __instance, ItemSlot slot)
    {
        try
        {
            if (__instance == null || __instance.icon == null || slot == null || slot.IsEmpty() || slot.prefab == null) { return; }
            if (VersusItems.GetKind(slot.data) == VersusItemKind.PrankGun)
            {
                if (PrankModel.Icon() is Texture2D icon) { __instance.icon.texture = icon; }
            }
            else if (PrankModel.IsIcon(__instance.icon.texture))
            {
                // Same blowgun prefab, but a real blowgun now: its own icon back.
                __instance.icon.texture = slot.prefab.UIData.GetIcon();
            }
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"Prank pistol slot icon: {e.Message}"); }
    }

    // Same in the backpack wheel.
    [HarmonyPatch(typeof(BackpackWheelSlice), "SetItemIcon")]
    [HarmonyPostfix]
    static void WheelIconPostfix(BackpackWheelSlice __instance, Item iconHolder, ItemInstanceData itemInstanceData)
    {
        try
        {
            if (__instance == null || __instance.image == null || iconHolder == null) { return; }
            if (VersusItems.GetKind(itemInstanceData) == VersusItemKind.PrankGun && PrankModel.Icon() is Texture2D icon) { __instance.image.texture = icon; }
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"Prank pistol wheel icon: {e.Message}"); }
    }

    // Glued: the game reads no movement input at all, as with a menu open. Looking around and talking still work.
    [HarmonyPatch(typeof(CharacterInput), "Sample")]
    [HarmonyPrefix]
    static void SamplePrefix(CharacterInput __instance, ref bool playerMovementActive)
    {
        if (!VersusPrank.LocalGlued || Character.localCharacter == null || Character.localCharacter.input != __instance) { return; }
        playerMovementActive = false;
    }
}

// The blowgun it replaces is held upright at rest and its dart leaves from the mouth end, so the pistol pointed at
// its holder. In hand, it now follows where the holder looks, grip on the item's pivot (between the hands).
public class PrankAim : MonoBehaviour
{
    public Item? item;
    public Vector3 grip;
    Quaternion restRotation;
    Vector3 restPosition;

    void Start()
    {
        restRotation = transform.localRotation;
        restPosition = transform.localPosition;
    }

    void LateUpdate()
    {
        if (item == null) { return; }
        Character? holder = item.holderCharacter;
        if (holder == null || holder.data == null)
        {
            transform.localRotation = restRotation;
            transform.localPosition = restPosition;
            return;
        }
        Vector3 look = holder.data.lookDirection;
        if (look.sqrMagnitude < 0.0001f) { return; }
        Quaternion rotation = Quaternion.LookRotation(look.normalized, Vector3.up);
        transform.rotation = rotation;
        transform.position = item.transform.position - rotation * (grip * transform.lossyScale.x);
    }
}
