using RoomSim.Core;
using Xunit;

public class SimulatorTests
{
    [Fact]
    public void SameSeedGivesSameResults()
    {
        var a = Runner.RunMany(Presets.Baseline(), 5, 7, PolicyInfo.All);
        var b = Runner.RunMany(Presets.Baseline(), 5, 7, PolicyInfo.All);
        foreach (var p in PolicyInfo.All)
        {
            Assert.Equal(a.ByPolicy[p].Visits, b.ByPolicy[p].Visits);
            Assert.Equal(a.ByPolicy[p].WaitRoomP90, b.ByPolicy[p].WaitRoomP90);
        }
    }

    [Theory]
    [InlineData("typical")]
    [InlineData("walkin_surge")]
    [InlineData("provider_late")]
    [InlineData("room_out")]
    [InlineData("no_show")]
    [InlineData("proc_full")]
    [InlineData("rough_day")]
    [InlineData("hire_two")]
    [InlineData("equip_r9")]
    [InlineData("c_standard_first")]
    public void SafetyInvariantsHold(string scenario)
    {
        var cfg = Presets.Baseline();
        Presets.Scenarios.First(s => s.Key == scenario).Apply(cfg);
        Assert.Empty(cfg.Validate());
        var r = Runner.RunMany(cfg, 10, 3, PolicyInfo.All);
        foreach (var s in r.ByPolicy.Values)
        {
            Assert.Equal(0, s.EquipmentMismatch);       // never a room without the needed equipment
            Assert.Equal(0, s.Overlaps);                // never two patients in one room
            Assert.True(s.Unfinished < 0.01 * s.Visits); // nearly everyone who arrived is seen before the simulation stops
            Assert.All(s.RoomUtil, u => Assert.InRange(u, 0, 1));
        }
        // only the team-owned policy can leave a room idle while a patient waits
        Assert.Equal(0, r.ByPolicy[Policy.StaticPriority].IdleWhileWaitingMin);
        Assert.Equal(0, r.ByPolicy[Policy.Lookahead].IdleWhileWaitingMin);
    }

    [Fact]
    public void UtilizationUsesScheduledHoursExcludingLunch()
    {
        var cfg = Presets.Baseline();
        Assert.Equal(8 * 60, cfg.Clinic.ScheduledMinutes);   // 08:00-17:00 minus 1 hour lunch
        var ctx = new SimContext(cfg);
        var day = Runner.MakeDay(cfg, ctx, 1, 0);
        var res = Simulator.Run(ctx, day, Policy.StaticPriority, 1);
        int pm = 0;
        for (int r = 0; r < ctx.RoomCount; r++) for (int h = 0; h < res.RoomHourMinutes.GetLength(1); h++) pm += res.RoomHourMinutes[r, h];
        Assert.Equal(pm / (double)(ctx.RoomCount * 480), res.RoomUtilMean, 6);
    }

    [Fact]
    public void AddingAProviderLeavesOtherTeamsDaysUnchanged()
    {
        var a = Presets.Baseline();
        var b = Presets.Baseline(); b.Team("B").Providers++;
        var da = Runner.MakeDay(a, new SimContext(a), 1, 4);
        var db = Runner.MakeDay(b, new SimContext(b), 1, 4);
        string Key(Day d, int team) => string.Join(";", d.Patients.Where(p => p.Team == team)
            .Select(p => $"{d.Providers[p.Provider].Name}/{p.Sched}/{p.Arrival}/{p.Exam}"));
        Assert.Equal(Key(da, 0), Key(db, 0));
        Assert.Equal(Key(da, 2), Key(db, 2));
        Assert.True(db.Patients.Count(p => p.Team == 1) >= da.Patients.Count(p => p.Team == 1));
    }

    [Fact]
    public void ConfigRoundTripsThroughJson()
    {
        var cfg = Presets.Baseline();
        var back = SimConfig.FromJson(cfg.ToJson());
        Assert.Equal(cfg.ToJson(), back.ToJson());
    }

    [Fact]
    public void TimelineRecordsEveryMinute()
    {
        var cfg = Presets.Baseline();
        var ctx = new SimContext(cfg);
        var res = Simulator.Run(ctx, Runner.MakeDay(cfg, ctx, 1, 0), Policy.Lookahead, 1, record: true);
        Assert.NotNull(res.Timeline);
        Assert.True(res.Timeline!.End >= cfg.Clinic.CloseMin);
        Assert.Equal(res.Visits, res.Timeline.VisitsDone[^1]);
    }

    [Fact]
    public async Task InvestmentRankingRunsAndIsSorted()
    {
        var r = await Investments.RankAsync(Presets.Baseline(), 3, 1, Policy.Lookahead);
        Assert.NotEmpty(r.Rows);
        Assert.True(r.Rows.Zip(r.Rows.Skip(1)).All(x => x.First.YearlyNet >= x.Second.YearlyNet));
    }
}

public class ScenarioTests
{
    static RunResult Run(string key, int days = 20)
    {
        var cfg = Presets.Baseline();
        Presets.Scenarios.First(s => s.Key == key).Apply(cfg);
        return Runner.RunMany(cfg, days, 1, new[] { Policy.StaticPriority, Policy.Lookahead });
    }

    [Fact]
    public void ClosedRoomIsNeverUsedAndLeftOutOfUtilization()
    {
        var r = Run("room_out", 10);
        int r6 = Array.IndexOf(r.RoomIds, "R6");
        foreach (var s in r.ByPolicy.Values)
        {
            Assert.Equal(0, s.RoomUtil[r6]);
            Assert.True(s.RoomUtilMin > 0);   // the closed room does not drag the minimum to 0
        }
    }

    [Fact]
    public void LateProviderStartsNoExamBeforeTheyArrive()
    {
        var cfg = Presets.Baseline();
        Presets.Scenarios.First(s => s.Key == "provider_late").Apply(cfg);
        var ctx = new SimContext(cfg);
        for (int d = 0; d < 10; d++)
        {
            var day = Runner.MakeDay(cfg, ctx, 1, d);
            int a1 = day.Providers.FindIndex(p => p.Name == "A1");
            if (a1 < 0) continue;
            int arrive = day.Providers[a1].Sessions[0].Start + 45;
            var res = Simulator.Run(ctx, day, Policy.StaticPriority, 1);
            for (int i = 0; i < day.Patients.Count; i++)
                if (day.Patients[i].Provider == a1 && res.Outcomes[i].ExamStart >= 0)
                    Assert.True(res.Outcomes[i].ExamStart >= arrive);
        }
    }

    [Fact]
    public void SurgeAddsWalkInsAndNoShowsCutUtilization()
    {
        var typical = Run("typical");
        var surge = Run("walkin_surge");
        var noshow = Run("no_show");
        Assert.True(surge.ByPolicy[Policy.Lookahead].DayResults.Average(d => d.WalkIns) > typical.ByPolicy[Policy.Lookahead].DayResults.Average(d => d.WalkIns) + 3);
        Assert.True(noshow.ByPolicy[Policy.Lookahead].RoomUtilMean < typical.ByPolicy[Policy.Lookahead].RoomUtilMean);
    }
}

public class HoldTests
{
    /// <summary>Team A's 9:00 procedure patient is still in the lobby at 9:10 because their provider already has one roomed patient waiting.
    /// Team B owns the only procedure room; its routine patient must go to the standard room so the procedure room stays free.</summary>
    [Fact]
    public void OverduePatientInLobbyStillHoldsTheirRoom()
    {
        var cfg = Presets.Baseline();
        cfg.Clinic.RoomedPerProviderCap = 1;
        cfg.PolicyParams.WeightScarcity = 0;     // leave only the hold to keep the room free
        cfg.Rooms = new()
        {
            new RoomDef { Id = "R1", Pos = 1 },
            new RoomDef { Id = "R2", Pos = 2, Equipment = { "proc_chair" } },
            new RoomDef { Id = "R3", Pos = 3 },
            new RoomDef { Id = "R4", Pos = 4 },
        };
        cfg.Teams = cfg.Teams.Take(2).ToList();
        cfg.Teams[0].OwnRooms = new() { "R1" }; cfg.Teams[1].OwnRooms = new() { "R2" };
        foreach (var t in cfg.Teams) t.PriorityList = new();
        var ctx = new SimContext(cfg);
        ulong chair = ctx.Mask("proc_chair");
        Patient P(int id, int team, int sched, ulong equip, int exam) => new()
        {
            Id = id, Team = team, Provider = team, VisitType = equip == 0 ? "follow_up" : "procedure", Sched = sched, Arrival = sched, Equip = equip, Intake = 5, Exam = exam, Wrap = 2,
        };
        var day = new Day { Overrun = 1 };
        foreach (var (name, team) in new[] { ("A1", 0), ("B1", 1) }) day.Providers.Add(new ProviderDay { Name = name, Team = team, Sessions = { (480, 720), (780, 1020) } });
        day.Patients.Add(P(0, 0, 510, 0, 60));       // with A1 until about 9:37
        day.Patients.Add(P(1, 0, 520, 0, 10));       // roomed and waiting for A1, which fills A1's limit of one
        day.Patients.Add(P(2, 0, 540, chair, 10));   // overdue in the lobby from 9:00
        day.Patients.Add(P(3, 1, 550, 0, 60));       // routine patient of the team that owns the procedure room
        var res = Simulator.Run(ctx, day, Policy.Lookahead, 1);
        Assert.NotEqual("R2", ctx.RoomIds[res.Outcomes[3].Room]);
        Assert.Equal("R2", ctx.RoomIds[res.Outcomes[2].Room]);
    }
}

public class RoomsNeededTests
{
    [Fact]
    public void CloseOrderKeepsEquipmentRooms()
    {
        var cfg = Presets.Baseline();
        var order = RoomsNeeded.CloseOrder(cfg);
        Assert.NotEmpty(order);
        Assert.Equal(order.Count, order.Distinct().Count());
        Assert.All(order, id => Assert.Empty(cfg.Rooms.First(r => r.Id == id).Equipment));
    }

    [Fact]
    public void FewerRoomsSamePatientsHigherUtilization()
    {
        var pts = RoomsNeeded.SweepAsync(Presets.Baseline(), 6, 3, 6, new[] { Policy.Lookahead }).GetAwaiter().GetResult();
        var all = pts.First(); var last = pts.Last();
        Assert.Equal(all.Visits, last.Visits);              // same patients
        Assert.True(last.RoomsOpen == all.RoomsOpen - 6);
        Assert.True(last.RoomUtil > all.RoomUtil + 0.10);   // 20 -> 14 rooms is +43% relative
        Assert.True(last.Unfinished < 1);
    }
}

public class SatisfactoryTests
{
    [Fact]
    public void WindowFloorFromWaitCeilingFromUtilization()
    {
        var pts = new List<RoomsPoint>();
        // rooms open 20..14: wait rises, utilization rises
        double[] wait = { 10, 12, 15, 20, 26, 31, 45 }, util = { .44, .47, .49, .52, .55, .59, .63 };
        for (int i = 0; i < wait.Length; i++) pts.Add(new RoomsPoint { RoomsOpen = 20 - i, Policy = Policy.Lookahead, WaitRoomP90 = wait[i], RoomUtil = util[i] });
        var w = Satisfactory.Window(pts, Policy.Lookahead, 30, 0.6);
        Assert.Equal(16, w.Floor);       // 15 rooms breaks the wait target
        Assert.Equal(14, w.Ceiling);     // only 14 rooms reaches 60%
        Assert.False(w.Satisfactory);
        var w2 = Satisfactory.Window(pts, Policy.Lookahead, 50, 0.55);
        Assert.Equal(14, w2.Floor);
        Assert.Equal(16, w2.Ceiling);
        Assert.True(w2.Satisfactory);
    }

    [Fact]
    public void SweepStopsOnceBothTargetsAreSettled()
    {
        var pts = Satisfactory.SweepAsync(Presets.Baseline(), 5, 2, new[] { Policy.StaticPriority, Policy.Lookahead }, 30, 0.6).GetAwaiter().GetResult();
        Assert.True(pts.Select(p => p.RoomsOpen).Distinct().Count() > 3);
        Assert.All(pts.GroupBy(p => p.RoomsOpen), g => Assert.Equal(2, g.Count()));
    }
}
