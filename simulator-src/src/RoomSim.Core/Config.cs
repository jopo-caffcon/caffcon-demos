using System.Text.Json;
using System.Text.Json.Serialization;

namespace RoomSim.Core;

// Every default value in this file is a PLACEHOLDER invented for testing.
// Team names (A to E), room equipment, provider counts, visit lengths, rates, costs and
// dollar values must be replaced with Nemours data before drawing any conclusion.

public sealed class SimConfig
{
    /// <summary>Equipment that makes a room a "procedure room" for the exam-rooms-only view (placeholder list).</summary>
    public static readonly string[] ProcedureEquipment = { "proc_chair", "scope" };
    public string Note { get; set; } = "PLACEHOLDER VALUES. Replace with Nemours data before drawing any conclusion.";
    public ClinicSettings Clinic { get; set; } = new();
    public List<RoomDef> Rooms { get; set; } = new();
    public List<TeamDef> Teams { get; set; } = new();
    public DayVariation DayVariation { get; set; } = new();
    public PolicyParams PolicyParams { get; set; } = new();
    public InvestmentSettings Investment { get; set; } = new();

    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);
    public static SimConfig FromJson(string json) =>
        JsonSerializer.Deserialize<SimConfig>(json, Json) ?? throw new InvalidDataException("Empty config");
    public SimConfig Clone() => FromJson(ToJson());

    public TeamDef Team(string name) => Teams.First(t => t.Name == name);

    /// <summary>All equipment names known to the config (rooms, visit types, plus "large").</summary>
    public List<string> EquipmentTypes() =>
        Rooms.SelectMany(r => r.Equipment)
            .Concat(Teams.SelectMany(t => t.VisitTypes.SelectMany(v => v.Equipment)))
            .Concat(Investment.EquipmentCost.Keys)
            .Append("large")
            .Distinct().OrderBy(e => e).ToList();

    /// <summary>Returns a list of problems that would stop a run. Empty means OK.</summary>
    public List<string> Validate()
    {
        var errs = new List<string>();
        var c = Clinic;
        if (c.Close <= c.Open) errs.Add("Clinic close must be after open.");
        if (c.LunchEnd < c.LunchStart) errs.Add("Lunch end must be after lunch start.");
        if (c.SimEnd <= c.Close) errs.Add("Simulation end must be after close.");
        if (c.LunchStart < c.Open || c.LunchEnd > c.Close) errs.Add("Lunch must sit inside clinic hours.");
        if (Rooms.Count(r => !r.OutOfService) == 0) errs.Add("Add at least one room in service.");
        if (Rooms.Select(r => r.Id).Distinct().Count() != Rooms.Count) errs.Add("Room ids must be unique.");
        if (Teams.Count == 0) errs.Add("Add at least one team.");
        foreach (var t in Teams)
        {
            if (t.SlotMinutes < 5) errs.Add($"Team {t.Name}: slot length must be at least 5 minutes.");
            if (t.VisitTypes.Count == 0) errs.Add($"Team {t.Name}: needs at least one visit type.");
            else if (t.VisitTypes.Sum(v => v.Prob) <= 0) errs.Add($"Team {t.Name}: visit type shares must add up to more than 0.");
            foreach (var v in t.VisitTypes)
            {
                var need = v.Equipment.ToHashSet();
                if (!Rooms.Any(r => !r.OutOfService && need.IsSubsetOf(r.Equipment)))
                    errs.Add($"Team {t.Name}, visit '{v.Name}': no room has all of {string.Join(", ", v.Equipment)}.");
            }
        }
        if (!Rooms.Any(r => !r.OutOfService && r.Equipment.Contains("large")) && c.LargeRoomProb > 0)
            errs.Add("Some patients need a large room, but no room is marked large.");
        return errs;
    }
}

public sealed class ClinicSettings
{
    public TimeOnly Open { get; set; } = new(8, 0);
    public TimeOnly Close { get; set; } = new(17, 0);
    public TimeOnly LunchStart { get; set; } = new(12, 0);
    public TimeOnly LunchEnd { get; set; } = new(13, 0);
    /// <summary>Latest time the simulation keeps running to let the last patients finish.</summary>
    public TimeOnly SimEnd { get; set; } = new(23, 59);
    /// <summary>Patients roomed ahead of a provider (waiting for that provider in a room).</summary>
    public int RoomedPerProviderCap { get; set; } = 2;
    public int TurnoverMin { get; set; } = 4;
    public int TurnoverMax { get; set; } = 8;
    public double LargeRoomProb { get; set; } = 0.05;

    [JsonIgnore] public int OpenMin => Open.Hour * 60 + Open.Minute;
    [JsonIgnore] public int CloseMin => Close.Hour * 60 + Close.Minute;
    [JsonIgnore] public int LunchStartMin => LunchStart.Hour * 60 + LunchStart.Minute;
    [JsonIgnore] public int LunchEndMin => LunchEnd.Hour * 60 + LunchEnd.Minute;
    [JsonIgnore] public int SimEndMin => SimEnd.Hour * 60 + SimEnd.Minute;
    /// <summary>Scheduled clinic minutes: open to close, lunch excluded. The utilization denominator.</summary>
    [JsonIgnore] public int ScheduledMinutes => CloseMin - OpenMin - (LunchEndMin - LunchStartMin);
    public bool IsScheduled(int t) => t >= OpenMin && t < CloseMin && !(t >= LunchStartMin && t < LunchEndMin);
}

public sealed class RoomDef
{
    public string Id { get; set; } = "";
    /// <summary>Position along the hallway (1 = first room). Used for walking distance and the floor map.</summary>
    public int Pos { get; set; }
    public List<string> Equipment { get; set; } = new();
    /// <summary>Closed for the whole day (repair, cleaning, storage). Never offered and left out of utilization.</summary>
    public bool OutOfService { get; set; }
}

public sealed class TeamDef
{
    public string Name { get; set; } = "";
    public int Providers { get; set; }
    public int WorkstationPos { get; set; }
    public int SlotMinutes { get; set; } = 20;
    public List<string> OwnRooms { get; set; } = new();
    /// <summary>Optional fixed magnet-board order. Empty = own rooms first, then nearest to the team desk.</summary>
    public List<string> PriorityList { get; set; } = new();
    public double SessionProbAm { get; set; } = 0.8;
    public double SessionProbPm { get; set; } = 0.7;
    public double SlotFillMin { get; set; } = 0.7;
    public double SlotFillMax { get; set; } = 1.0;
    public double WalkinsPerHour { get; set; }
    public List<VisitType> VisitTypes { get; set; } = new();
}

public sealed class VisitType
{
    public string Name { get; set; } = "";
    /// <summary>Share of this team's visits (relative weight).</summary>
    public double Prob { get; set; }
    public List<string> Equipment { get; set; } = new();
    /// <summary>Median minutes of intake (vitals, history) by the medical assistant.</summary>
    public double Intake { get; set; }
    /// <summary>Median minutes with the provider.</summary>
    public double ExamMedian { get; set; }
    /// <summary>Spread of exam length (lognormal sigma). 0.4 means quite variable.</summary>
    public double ExamSigma { get; set; } = 0.45;
    /// <summary>Median minutes of wrap-up in the room after the provider leaves.</summary>
    public double Wrap { get; set; }
}

public sealed class DayVariation
{
    public double NoShowProb { get; set; } = 0.10;
    public double ProviderAbsentProb { get; set; } = 0.05;
    public double EarlyProb { get; set; } = 0.25;
    public int EarlyMax { get; set; } = 15;
    public double LateProb { get; set; } = 0.20;
    public double LateMean { get; set; } = 12;
    public double OntimeSd { get; set; } = 4;
    /// <summary>Each day draws one multiplier on exam length from this range (some days everything runs long).</summary>
    public double OverrunMin { get; set; } = 0.9;
    public double OverrunMax { get; set; } = 1.15;
    public double PulledAwayProb { get; set; } = 0.3;
    public int PulledAwayMinMinutes { get; set; } = 15;
    public int PulledAwayMaxMinutes { get; set; } = 45;
    /// <summary>Walk-ins arrive this many times faster between the surge start and end (1 = no surge).</summary>
    public double WalkinSurgeMultiplier { get; set; } = 1;
    public TimeOnly WalkinSurgeStart { get; set; } = new(9, 0);
    public TimeOnly WalkinSurgeEnd { get; set; } = new(11, 0);
    /// <summary>Team whose first provider starts late every day (empty = nobody).</summary>
    public string LateProviderTeam { get; set; } = "";
    public int LateProviderMinutes { get; set; } = 45;
}

public sealed class PolicyParams
{
    public double WeightPref { get; set; } = 35;
    public double WeightProx { get; set; } = 25;
    public double WeightCluster { get; set; } = 10;
    public double WeightScarcity { get; set; } = 20;
    public double WeightHoard { get; set; } = 15;
    public int HoardCap { get; set; } = 3;
    public int LookaheadMinutes { get; set; } = 60;
    public double LookaheadLambda { get; set; } = 30;
    public double DurationQuantile { get; set; } = 0.8;
}

public sealed class InvestmentSettings
{
    public string Note { get; set; } = "PLACEHOLDER costs and values. Replace with Nemours finance figures.";
    public int ClinicDaysPerYear { get; set; } = 250;
    public Policy Policy { get; set; } = Policy.Lookahead;
    public Dictionary<string, double> EquipmentCost { get; set; } = new() { ["proc_chair"] = 15000, ["scope"] = 40000, ["large"] = 20000 };
    public double NewRoomCost { get; set; } = 250000;
    public int RoomYears { get; set; } = 20;
    public int EquipmentYears { get; set; } = 7;
    public double ProviderPerYear { get; set; } = 300000;
    public double ValuePerVisit { get; set; } = 200;
    public double ValuePerPatientWaitHour { get; set; } = 50;
    public double ValuePerOvertimeStaffHour { get; set; } = 80;
    public int StaffKeptLate { get; set; } = 4;
    public double CostOf(string equipment) => EquipmentCost.TryGetValue(equipment, out var c) ? c : 0;
}

public enum Policy { Dedicated, StaticPriority, Scored, Lookahead }

public static class PolicyInfo
{
    public static readonly Policy[] All = { Policy.Dedicated, Policy.StaticPriority, Policy.Scored, Policy.Lookahead };
    public static string Label(Policy p) => p switch
    {
        Policy.Dedicated => "Team-owned rooms only",
        Policy.StaticPriority => "Magnet board today (fixed order)",
        Policy.Scored => "Recommender v1 (scored)",
        Policy.Lookahead => "Recommender v2 (scored + holds)",
        _ => p.ToString(),
    };
    public static string Short(Policy p) => p switch
    {
        Policy.Dedicated => "Team-owned",
        Policy.StaticPriority => "Magnet board",
        Policy.Scored => "Recommender v1",
        Policy.Lookahead => "Recommender v2",
        _ => p.ToString(),
    };
    public static string Describe(Policy p) => p switch
    {
        Policy.Dedicated => "Each team uses only its own rooms. A team may borrow only when it owns no room with the needed equipment.",
        Policy.StaticPriority => "First free room on the team's fixed list: own rooms, then nearest to the team desk. Models today's magnet board.",
        Policy.Scored => "Scores every free room: team preference, distance to the desk, next to the provider's other rooms, minus penalties for using scarce equipment and for one provider holding too many rooms.",
        Policy.Lookahead => "v1 plus a penalty for taking a special room that an upcoming scheduled visit will need before this visit is likely done.",
        _ => "",
    };
}
