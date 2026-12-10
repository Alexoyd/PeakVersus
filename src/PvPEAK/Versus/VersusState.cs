using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace PvPEAK.Versus;

public enum TrapType
{
    Hiccups = 0,      // petits sauts réguliers
    ItchingPowder = 1, // l'endurance fond par à-coups
    SpringLog = 2,    // éjection immédiate, puis secousses
    Famine = 3,       // la faim monte doucement
    TellTaleSmoke = 4, // la position de l'équipe est révélée aux adversaires
    FrozenFire = 5,   // les feux ne réchauffent ni ne soignent plus l'équipe
}

public enum BiomeModifier
{
    None = 0,
    Storm = 1,      // les voix adverses portent plus loin
    Silence = 2,    // plus de voix entre équipes
    Fog = 3,        // noms des adversaires masqués
    SoftGravity = 4, // dégâts de chute réduits
    GoldFever = 5,  // points des feux doublés
    TrapSale = 6,   // pièges de feu à moitié prix
}

public enum HazardMode
{
    Vanilla = 0,
    Rising = 1,
    Paused = 2,
}

// Host settings, kept across games in the same lobby.
public class VersusOptions
{
    public bool spawnSeparated = false;
    public int biomes = 0;              // 0 = all the way to the peak, otherwise stop after N biomes
    public bool carryScores = false;
    public int startTruceSeconds = 90;  // same-spawn mode only
    public bool pickaxe = false;        // the step-cutting pickaxe, off until the group wants it

    // Recent features the host can switch off (F6, "Fonctionnalités" tab). A field missing from an older JSON
    // keeps its default here, so everything new starts switched on.
    public bool arena = true;           // biome event: duel arena
    public bool tower = true;           // biome event: rock tower with golden suitcases
    public bool shortcut = true;        // shop: teleport to the next fire
    public bool prankGun = true;        // shop and tower suitcases
    public bool trapdoor = true;        // shop
    public bool trapdoorOverGap = true; // a trapdoor may bridge a drop of up to TrapdoorMaxDrop
    public bool boulder = true;         // shop
    public bool dynamite = true;        // shop
    public bool dynamiteBreaksDecor = true;
    public bool tether = true;          // rope tether between teammates
    public bool pathGuide = true;       // very rare loot (tower suitcases, duel prize)
    public bool wipeRespawn = true;     // everyone down: back to the last fire instead of game over
    public bool teamSpectate = true;    // the dead only watch their teammates while one is standing

    public VersusOptions Clone() => Newtonsoft.Json.JsonConvert.DeserializeObject<VersusOptions>(Newtonsoft.Json.JsonConvert.SerializeObject(this)) ?? new VersusOptions();

    public bool SameAs(VersusOptions other) => Newtonsoft.Json.JsonConvert.SerializeObject(this) == Newtonsoft.Json.JsonConvert.SerializeObject(other);

    // The host's choices are kept in its config file from one session to the next.
    public static VersusOptions Saved()
    {
        string json = Plugin.ConfigurationHandler?.ConfigHostOptions?.Value ?? "";
        if (json.Trim() == "") { return new VersusOptions(); }
        try
        {
            return Newtonsoft.Json.JsonConvert.DeserializeObject<VersusOptions>(json) ?? new VersusOptions();
        }
        catch (System.Exception e)
        {
            Plugin.Logger.LogWarning($"Saved game options unreadable, defaults used: {e.Message}");
            return new VersusOptions();
        }
    }

    public void Save()
    {
        if (Plugin.ConfigurationHandler?.ConfigHostOptions == null) { return; }
        Plugin.ConfigurationHandler.ConfigHostOptions.Value = Newtonsoft.Json.JsonConvert.SerializeObject(this);
    }
}

public class DebtRecord
{
    public string debtor = "";
    public string creditor = "";
}

public class TrapRecord
{
    public int campfire;
    public string team = "";
    public TrapType type;
}

public class EffectRecord
{
    public string team = "";
    public TrapType type;
    public double start;
}

public enum DuelPhase
{
    None = 0,
    Invite = 1,     // waiting for the challenged player's answer
    Gather = 2,     // everyone is being brought to the arena
    Countdown = 3,  // 3-2-1, guns locked
    Fight = 4,
    Down = 5,       // someone was hit: short ragdoll, then a new round
    Result = 6,     // final score on screen, then everyone goes back
}

// One duel arena per biome. Positions are stored as plain floats: Vector3 does not survive the JSON state.
public class ArenaRecord
{
    public int id;
    public int segment;
    public float x, y, z;
    public float radius = 8f;
    public float[] pads = new float[6];
    public List<float> spectatorSpots = new();
    public bool used;
    public List<string> visited = new();
    public List<string> declined = new();

    public Vector3 Center() => new(x, y, z);
    public Vector3 Pad(int index) => new(pads[index * 3], pads[index * 3 + 1], pads[index * 3 + 2]);

    public Vector3 SpectatorSpot(int index)
    {
        int count = spectatorSpots.Count / 3;
        if (count == 0) { return Center() + Vector3.right * (radius + 3f) + Vector3.up; }
        index = Mathf.Abs(index) % count;
        return new Vector3(spectatorSpots[index * 3], spectatorSpots[index * 3 + 1], spectatorSpots[index * 3 + 2]);
    }
}

// One block of the rock tower: a rock mesh of the biome, found by name on every machine, placed and scaled the
// same way everywhere so the climbing surfaces match.
public class TowerPiece
{
    public string mesh = "";
    public int vertices;
    public string collider = "";
    public int colliderVertices;
    public float px, py, pz;
    public float yaw;
    public float scale = 1f;
}

public class TowerRecord
{
    public int id;
    public int segment;
    public float x, y, z;
    public float top;
    public List<TowerPiece> pieces = new();
    public List<int> luggage = new();
    public bool emptied;

    public Vector3 Base() => new(x, y, z);
    public Vector3 Top() => new(x, top, z);
}

// A trapdoor of branches: it holds for its own team and gives way under an opponent.
public class TrapdoorRecord
{
    public int id;
    public string team = "";
    public string owner = "";
    public float x, y, z, yaw;
    public double armedAt;
    public bool fallen;
    public double fallenAt;
}

// A boulder placed to block the other team, built from a rock of the biome. Dynamite or time breaks it.
public class BoulderRecord
{
    public int id;
    public string team = "";
    public string owner = "";
    public TowerPiece piece = new();
    public double expires;
    public bool broken;
    public double brokenAt;
}

// A step cut into a wall with the pickaxe.
public class StepRecord
{
    public int id;
    public float x, y, z;
    public float nx, nz;    // horizontal direction out of the wall
}

// A piece of the map blown up by dynamite, found again on every machine by its name and position.
public class BrokenDecor
{
    public string name = "";
    public float x, y, z;
    public double at;
}

// Two teammates tied together with a rope.
public class TetherRecord
{
    public string a = "";
    public string b = "";
    public float length = 8f;

    public string Partner(string user) => user == a ? b : a;
}

public class DuelRecord
{
    public int id;
    public DuelPhase phase = DuelPhase.None;
    public string a = "";   // challenger
    public string b = "";   // challenged
    public int scoreA;
    public int scoreB;
    public int round;
    public double phaseEnd;
    public double deadline;
    public string winner = "";
    public string reward = "";
    public List<string> spectators = new();
}

// Whole-game state. The master client owns it and broadcasts it as JSON after every change.
public class VersusState
{
    public Dictionary<string, int> wallets = new();
    public Dictionary<string, int> teamPots = new();
    public Dictionary<string, string> playerTeams = new();
    public Dictionary<string, string> playerNames = new();
    public Dictionary<string, int> fairPlayThisBiome = new();
    public Dictionary<string, List<int>> arrivals = new();
    public Dictionary<int, List<string>> campfireTeamsComplete = new();
    public Dictionary<string, double> perjuredUntilArrival = new();
    public List<DebtRecord> debts = new();
    public List<TrapRecord> traps = new();
    public List<EffectRecord> effects = new();
    public Dictionary<int, string> sabotagedRopes = new();
    public Dictionary<int, string> defectivePitons = new();
    public List<string> chronicle = new();
    public BiomeModifier modifier = BiomeModifier.None;
    public bool incenseSold = false;
    public bool soloTest = false;
    public bool finished = false;
    public VersusOptions options = new();

    // Rising hazard vote, opened at each new campfire
    public HazardMode hazardMode = HazardMode.Vanilla;
    public int voteCampfire = -1;
    public double voteDeadline;
    public Dictionary<string, bool> votes = new();
    public Dictionary<string, int> extraVotes = new();

    // Early finish when the run is shorter than the whole mountain
    public int finalCampfire = -1;
    public double finalCountdownEnd;
    public float highestFall = 0f;
    public string highestFallBy = "";

    // Duel arena of the current biome, and the duel in progress
    public ArenaRecord? arena;
    public DuelRecord duel = new();
    // The other biome event: a rock tower with pitons and golden suitcases on top
    public TowerRecord? tower;
    public List<TetherRecord> tethers = new();
    // Pistolet farceur: who is glued, until when (network time)
    public Dictionary<string, double> gluedUntil = new();
    // Traps, blocks and blasts on the terrain (VersusTerrain.cs)
    public List<TrapdoorRecord> trapdoors = new();
    public List<BoulderRecord> boulders = new();
    public List<StepRecord> steps = new();
    public List<BrokenDecor> brokenDecor = new();

    public TetherRecord? TetherOf(string user) => tethers.FirstOrDefault(t => t.a == user || t.b == user);

    public int Wallet(string user) => wallets.TryGetValue(user, out int v) ? v : 0;
    public int Pot(string team) => teamPots.TryGetValue(team, out int v) ? v : 0;
    public string TeamOf(string user) => playerTeams.TryGetValue(user, out string t) ? t : "";
    public string NameOf(string user) => playerNames.TryGetValue(user, out string n) ? n : "?";
    public bool IsPerjured(string user) => perjuredUntilArrival.ContainsKey(user);

    public int TeamTotal(string team)
    {
        return Pot(team) + playerTeams.Where(p => p.Value == team).Sum(p => Wallet(p.Key));
    }

    public DebtRecord? FindDebt(string debtor, string creditor)
    {
        return debts.FirstOrDefault(d => d.debtor == debtor && d.creditor == creditor);
    }

    public bool HasDebtBetween(string a, string b)
    {
        return debts.Any(d => (d.debtor == a && d.creditor == b) || (d.debtor == b && d.creditor == a));
    }
}
