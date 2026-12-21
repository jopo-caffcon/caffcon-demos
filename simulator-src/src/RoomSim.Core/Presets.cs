namespace RoomSim.Core;

/// <summary>Built-in placeholder clinic and what-if scenarios. Ported from the earlier prototype's config.json and scenarios/.</summary>
public static class Presets
{
    /// <summary>A named setup. Watch = what to look for when demoing it; Focus = minute of day the time-lapse jumps to.</summary>
    public sealed record Scenario(string Key, string Name, string Description, Action<SimConfig> Apply,
        string Group = "What-if", string Watch = "", int Focus = 600, int Number = 0);

    public static IEnumerable<Scenario> Situations => Scenarios.Where(s => s.Group == "Situation");

    public static SimConfig Baseline()
    {
        var cfg = new SimConfig();
        string[][] equip =
        {
            new[] { "proc_chair" }, new[] { "proc_chair" }, Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(),
            new[] { "scope" }, new[] { "scope" }, Array.Empty<string>(), Array.Empty<string>(), new[] { "large" },
            new[] { "large" }, Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(),
            Array.Empty<string>(), Array.Empty<string>(), new[] { "large" }, Array.Empty<string>(), Array.Empty<string>(),
        };
        for (int i = 0; i < 20; i++)
            cfg.Rooms.Add(new RoomDef { Id = $"R{i + 1}", Pos = i + 1, Equipment = equip[i].ToList() });

        cfg.Teams.Add(new TeamDef
        {
            Name = "A", Providers = 3, WorkstationPos = 3, SlotMinutes = 20, OwnRooms = R(1, 2, 3, 4),
            SessionProbAm = 0.9, SessionProbPm = 0.7, SlotFillMin = 0.75, SlotFillMax = 1.0, WalkinsPerHour = 0.15,
            VisitTypes =
            {
                V("follow_up", 0.7, 8, 10, 0.45, 4),
                V("procedure", 0.3, 10, 18, 0.5, 6, "proc_chair"),
            },
        });
        cfg.Teams.Add(new TeamDef
        {
            Name = "B", Providers = 3, WorkstationPos = 7, SlotMinutes = 20, OwnRooms = R(5, 6, 7, 8, 9),
            SessionProbAm = 0.85, SessionProbPm = 0.6, SlotFillMin = 0.7, SlotFillMax = 1.0, WalkinsPerHour = 0.1,
            VisitTypes =
            {
                V("follow_up", 0.7, 8, 12, 0.45, 4),
                V("scope_exam", 0.3, 10, 17, 0.5, 6, "scope"),
            },
        });
        cfg.Teams.Add(new TeamDef
        {
            Name = "C", Providers = 2, WorkstationPos = 12, SlotMinutes = 30, OwnRooms = R(10, 11, 12, 13),
            SessionProbAm = 0.8, SessionProbPm = 0.5, SlotFillMin = 0.6, SlotFillMax = 0.95, WalkinsPerHour = 0.05,
            VisitTypes =
            {
                V("new_patient", 0.4, 12, 24, 0.4, 6),
                V("follow_up", 0.6, 8, 15, 0.4, 4),
            },
        });
        cfg.Teams.Add(new TeamDef
        {
            Name = "D", Providers = 2, WorkstationPos = 15, SlotMinutes = 40, OwnRooms = R(14, 15, 16, 17),
            SessionProbAm = 0.6, SessionProbPm = 0.6, SlotFillMin = 0.6, SlotFillMax = 0.95, WalkinsPerHour = 0,
            VisitTypes = { V("long_consult", 1.0, 12, 28, 0.35, 8) },
        });
        cfg.Teams.Add(new TeamDef
        {
            Name = "E", Providers = 2, WorkstationPos = 19, SlotMinutes = 20, OwnRooms = R(18, 19, 20),
            SessionProbAm = 0.8, SessionProbPm = 0.8, SlotFillMin = 0.75, SlotFillMax = 1.0, WalkinsPerHour = 0.1,
            VisitTypes =
            {
                V("follow_up", 0.85, 8, 10, 0.45, 4),
                V("procedure", 0.15, 10, 16, 0.5, 6, "proc_chair"),
            },
        });
        return cfg;
    }

    static List<string> R(params int[] n) => n.Select(i => $"R{i}").ToList();

    static VisitType V(string name, double prob, double intake, double exam, double sigma, double wrap, params string[] equip) =>
        new() { Name = name, Prob = prob, Intake = intake, ExamMedian = exam, ExamSigma = sigma, Wrap = wrap, Equipment = equip.ToList() };

    // The six demo situations come first. Their names match the clickable prototype so the team sees one story.
    public static readonly Scenario[] Scenarios =
    {
        new("typical", "Typical morning", "An ordinary day: 20 rooms, 5 teams, 12 providers, normal lateness and no-shows.", _ => { },
            "Situation", "Most rooms turn over smoothly. Watch team A's procedure patients wait for rooms 1 and 2 on the magnet board, while recommender v2 keeps those rooms free for them.", 570, 1),
        new("walkin_surge", "Walk-in surge", "Walk-ins arrive 6 times faster than usual between 9 and 11 am.", c =>
        {
            c.DayVariation.WalkinSurgeMultiplier = 6;
            c.DayVariation.WalkinSurgeStart = new(9, 0); c.DayVariation.WalkinSurgeEnd = new(11, 0);
        }, "Situation", "The lobby fills from 9 am. Compare how quickly each policy rooms walk-ins without delaying booked patients, and how long the backlog lasts after 11.", 615, 2),
        new("provider_late", "Provider running late", "Team A's first provider (A1) starts 45 minutes late.", c =>
        {
            c.DayVariation.LateProviderTeam = "A"; c.DayVariation.LateProviderMinutes = 45;
        }, "Situation", "A1's patients are roomed, then sit in rooms marked Waiting with no provider. Watch team A's rooms tied up before 9 am and the knock-on waits for the rest of team A.", 515, 3),
        new("room_out", "Room out of service", "Room 6, one of the two scope rooms, is closed all day.", c =>
        {
            c.Rooms.First(r => r.Id == "R6").OutOfService = true;
        }, "Situation", "Every scope exam now needs room 7. Watch the magnet board fill room 7 with routine visits while scope patients wait; recommender v2 holds it for them.", 600, 4),
        new("no_show", "High no-show day", "No-shows rise from 10% to 25% of booked patients.", c =>
        {
            c.DayVariation.NoShowProb = 0.25;
        }, "Situation", "Rooms sit empty and utilization drops. No room policy can fix this: it is a scheduling problem (overbooking or same-day slots), not a room problem.", 600, 5),
        new("proc_full", "Procedure rooms full", "More procedures: team A 40% of visits (usually 30%), team E 25% (usually 15%). Only rooms 1 and 2 have procedure chairs.", c =>
        {
            c.Team("A").VisitTypes.First(v => v.Name == "procedure").Prob = 0.40; c.Team("A").VisitTypes.First(v => v.Name == "follow_up").Prob = 0.60;
            c.Team("E").VisitTypes.First(v => v.Name == "procedure").Prob = 0.25; c.Team("E").VisitTypes.First(v => v.Name == "follow_up").Prob = 0.75;
        }, "Situation", "Procedure patients queue for rooms 1 and 2 while other rooms sit free. No policy fixes a true equipment shortage: try Bang for buck, where converting a standard room is the cheap fix.", 630, 6),
        new("rough_day", "Rough days", "More late patients, longer visits, more providers pulled away.", c =>
        {
            c.DayVariation.LateProb = 0.35; c.DayVariation.LateMean = 18;
            c.DayVariation.OverrunMin = 1.0; c.DayVariation.OverrunMax = 1.4;
            c.DayVariation.PulledAwayProb = 0.6; c.DayVariation.PulledAwayMinMinutes = 20; c.DayVariation.PulledAwayMaxMinutes = 60;
        }),
        new("hire_two", "Hire one more provider each on teams A and B", "Adds 2 providers with no new rooms.", c =>
        {
            c.Team("A").Providers += 1; c.Team("B").Providers += 1;
        }),
        new("equip_r9", "Add procedure chair and scope to R9", "Makes one standard room usable for procedures and scope exams.", c =>
        {
            var r = c.Rooms.First(x => x.Id == "R9");
            foreach (var e in new[] { "proc_chair", "scope" }) if (!r.Equipment.Contains(e)) r.Equipment.Add(e);
        }),
        new("c_standard_first", "Team C checks standard rooms before large rooms", "Changes team C's magnet board order.", c =>
        {
            c.Team("C").PriorityList = new() { "R12", "R13", "R9", "R14", "R10", "R11" };
        }),
    };
}
