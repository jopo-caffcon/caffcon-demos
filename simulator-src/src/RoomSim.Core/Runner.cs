namespace RoomSim.Core;

/// <summary>Averages over many simulated days for one policy.</summary>
public sealed class PolicySummary
{
    public Policy Policy;
    public int Days;
    public double Visits, Unfinished, WaitRoomMean, WaitRoomP50, WaitRoomP90, WaitProviderP90;
    public double RoomUtilMean, RoomUtilMin, RoomUtilMax;
    /// <summary>Exam rooms only: p90 room wait of patients needing no procedure equipment, and utilization of rooms without it.</summary>
    public double WaitRoomP90Exam, RoomUtilExam;
    public double IdleWhileWaitingMin, ProviderIdlePatientWaitingMin, SpecialRoomBlockedMin, LastOutAfterClose;
    public double EquipmentMismatch, Overlaps;
    /// <summary>Mean daily patient wait hours (wait for a room).</summary>
    public double WaitHoursPerDay;
    public double[] RoomUtil = Array.Empty<double>();
    public double[,] RoomHourUtil = new double[0, 0];  // [room, hour] share of the hour a patient was in the room
    public double[] BusyByMinute = Array.Empty<double>();
    public double[] WaitP90BySchedHour = Array.Empty<double>();  // index = hour - open hour
    public List<DayResult> DayResults = new();
}

public sealed class RunResult
{
    public string ScenarioName = "";
    public int Days, Seed;
    public int OpenHour, HourCount, OpenMinute;
    public string[] RoomIds = Array.Empty<string>();
    public Dictionary<Policy, PolicySummary> ByPolicy = new();
}

public static class Runner
{
    public static int DaySeed(int seed, int d) => unchecked(seed * 100003 + d);
    public static int TurnoverSeed(int seed, int d) => unchecked(seed * 7919 + d);

    public static Day MakeDay(SimConfig cfg, SimContext ctx, int seed, int d) => DayGenerator.Generate(cfg, ctx, new Rng(DaySeed(seed, d)));

    /// <summary>Runs every policy on the SAME generated days, so differences come from the policy, not luck.</summary>
    public static async Task<RunResult> RunManyAsync(SimConfig cfg, int days, int seed, IReadOnlyList<Policy> policies,
        Func<double, Task>? progress = null, CancellationToken ct = default, string scenarioName = "")
    {
        var ctx = new SimContext(cfg);
        var perPolicy = policies.ToDictionary(p => p, _ => new List<DayResult>());
        for (int d = 0; d < days; d++)
        {
            ct.ThrowIfCancellationRequested();
            var day = MakeDay(cfg, ctx, seed, d);
            foreach (var pol in policies)
                perPolicy[pol].Add(Simulator.Run(ctx, day, pol, TurnoverSeed(seed, d)));
            if (progress != null) await progress((d + 1.0) / days);
        }
        var c = cfg.Clinic;
        var rr = new RunResult
        {
            ScenarioName = scenarioName, Days = days, Seed = seed, RoomIds = ctx.RoomIds,
            OpenHour = c.OpenMin / 60, OpenMinute = c.OpenMin,
            HourCount = Math.Max(1, (c.CloseMin + 59) / 60 - c.OpenMin / 60),
        };
        foreach (var pol in policies) rr.ByPolicy[pol] = Summarize(cfg, pol, perPolicy[pol], rr);
        return rr;
    }

    public static RunResult RunMany(SimConfig cfg, int days, int seed, IReadOnlyList<Policy> policies, string scenarioName = "") =>
        RunManyAsync(cfg, days, seed, policies, null, default, scenarioName).GetAwaiter().GetResult();

    static PolicySummary Summarize(SimConfig cfg, Policy pol, List<DayResult> rs, RunResult rr)
    {
        var c = cfg.Clinic;
        int nR = rr.RoomIds.Length, nH = rr.HourCount;
        var s = new PolicySummary { Policy = pol, Days = rs.Count, DayResults = rs };
        double M(Func<DayResult, double> f) => rs.Count == 0 ? 0 : rs.Average(f);
        s.Visits = M(r => r.Visits); s.Unfinished = M(r => r.Unfinished);
        s.WaitRoomMean = M(r => r.WaitRoomMean);
        s.WaitProviderP90 = Stats.Pct(rs.SelectMany(r => r.WaitsProvider).ToList(), 90);   // pooled, like the room wait
        s.RoomUtilMean = M(r => r.RoomUtilMean); s.RoomUtilMin = M(r => r.RoomUtilMin); s.RoomUtilMax = M(r => r.RoomUtilMax);
        s.IdleWhileWaitingMin = M(r => r.IdleWhileWaitingMin);
        s.ProviderIdlePatientWaitingMin = M(r => r.ProviderIdlePatientWaitingMin);
        s.SpecialRoomBlockedMin = M(r => r.SpecialRoomBlockedMin);
        s.LastOutAfterClose = M(r => r.LastOutAfterClose);
        s.EquipmentMismatch = M(r => r.EquipmentMismatch); s.Overlaps = M(r => r.Overlaps);
        s.WaitHoursPerDay = M(r => r.Waits.Sum() / 60.0);
        var pooled = rs.SelectMany(r => r.Waits).ToList();
        s.WaitRoomP50 = Stats.Pct(pooled, 50); s.WaitRoomP90 = Stats.Pct(pooled, 90);
        s.WaitRoomP90Exam = Stats.Pct(rs.SelectMany(r => r.WaitsExam).ToList(), 90);
        s.RoomUtilExam = M(r => r.RoomUtilExam);
        s.RoomUtil = Enumerable.Range(0, nR).Select(r => M(d => d.RoomUtil[r])).ToArray();

        // utilization by room and hour: patient minutes / scheduled minutes in that hour
        s.RoomHourUtil = new double[nR, nH];
        for (int h = 0; h < nH; h++)
        {
            int schedMin = 0;
            for (int m = (rr.OpenHour + h) * 60; m < (rr.OpenHour + h + 1) * 60; m++) if (c.IsScheduled(m)) schedMin++;
            for (int r = 0; r < nR; r++)
                s.RoomHourUtil[r, h] = schedMin == 0 || rs.Count == 0 ? double.NaN : rs.Average(d => d.RoomHourMinutes[r, h]) / schedMin;
        }
        int len = rs.Count == 0 ? 0 : rs.Max(r => r.BusyByMinute.Length);
        s.BusyByMinute = Enumerable.Range(0, len).Select(m => rs.Average(r => m < r.BusyByMinute.Length ? r.BusyByMinute[m] : 0)).ToArray();
        s.WaitP90BySchedHour = Enumerable.Range(0, nH).Select(h =>
        {
            var w = rs.SelectMany(r => r.WaitBySchedHour.Where(x => x.Hour == rr.OpenHour + h).Select(x => x.Wait)).ToList();
            return w.Count == 0 ? double.NaN : Stats.Pct(w, 90);
        }).ToArray();
        return s;
    }
}
