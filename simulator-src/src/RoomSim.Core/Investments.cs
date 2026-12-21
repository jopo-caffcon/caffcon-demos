namespace RoomSim.Core;

public sealed record Candidate(string Name, string Kind, Action<SimConfig> Apply, double Upfront, double YearlyCost);

public sealed class InvestmentRow
{
    public string Name = "", Kind = "";
    public double Upfront, YearlyCost;
    public double VisitsPerDayChange, P90WaitChange, WaitHoursSavedPerDay, LastOutChange, SpecialBlockedChange, UtilChange;
    public double YearlyValue, YearlyNet;
    public double? NetPerDollar;
}

public sealed class InvestmentResult
{
    public Policy Policy;
    public int Days;
    public PolicySummary Baseline = null!;
    public List<InvestmentRow> Rows = new();
}

public sealed class FrontierPoint
{
    public int Providers;
    public string Added = "";
    public Policy Policy;
    public double WaitRoomP90, Visits, RoomUtil, LastOutAfterClose;
}

/// <summary>"Bang for buck": test small changes one at a time against the same simulated days and rank by yearly net value.
/// All costs and values come from config.Investment and are PLACEHOLDERS until Nemours finance supplies real ones.</summary>
public static class Investments
{
    public static List<Candidate> Candidates(SimConfig cfg)
    {
        var inv = cfg.Investment;
        var rooms = cfg.Rooms;
        var standard = rooms.Where(r => r.Equipment.Count == 0 && !r.OutOfService).ToList();
        var outList = new List<Candidate>();
        var equipTypes = rooms.SelectMany(r => r.Equipment).Distinct().OrderBy(e => e).ToList();
        foreach (var e in equipTypes)
        {
            // convert the standard room(s) nearest the rooms that already have this equipment
            var have = rooms.Where(r => r.Equipment.Contains(e)).Select(r => r.Pos).ToList();
            var near = standard.OrderBy(r => have.Min(p => Math.Abs(r.Pos - p))).ThenBy(r => r.Pos).ToList();
            foreach (var n in new[] { 1, 2 })
            {
                var pick = near.Take(n).Select(r => r.Id).ToList();
                if (pick.Count < n) continue;
                double cost = n * inv.CostOf(e);
                outList.Add(new($"Convert {n} standard room{(n > 1 ? "s" : "")} to {Pretty(e)} ({string.Join(", ", pick)})", "Equip a room",
                    c => { foreach (var id in pick) { var r = c.Rooms.First(x => x.Id == id); if (!r.Equipment.Contains(e)) r.Equipment.Add(e); } },
                    cost, cost / Math.Max(1, inv.EquipmentYears)));
            }
        }
        int next = rooms.Count == 0 ? 1 : rooms.Max(r => r.Pos) + 1;
        string newId = NewRoomId(cfg);
        outList.Add(new("Add 1 standard room", "Add a room",
            c => c.Rooms.Add(new RoomDef { Id = newId, Pos = next }), inv.NewRoomCost, inv.NewRoomCost / Math.Max(1, inv.RoomYears)));
        foreach (var e in equipTypes)
        {
            double up = inv.NewRoomCost + inv.CostOf(e);
            outList.Add(new($"Add 1 room with {Pretty(e)}", "Add a room",
                c => c.Rooms.Add(new RoomDef { Id = newId, Pos = next, Equipment = { e } }),
                up, inv.NewRoomCost / Math.Max(1, inv.RoomYears) + inv.CostOf(e) / Math.Max(1, inv.EquipmentYears)));
        }
        foreach (var t in cfg.Teams)
        {
            var name = t.Name;
            outList.Add(new($"Add 1 provider to team {name}", "Add a provider", c => c.Team(name).Providers += 1, 0, inv.ProviderPerYear));
        }
        return outList;
    }

    public static string Pretty(string equipment) => equipment switch
    {
        "proc_chair" => "procedure chair",
        "scope" => "scope",
        "large" => "large room",
        _ => equipment.Replace('_', ' '),
    };

    static string NewRoomId(SimConfig cfg)
    {
        int n = cfg.Rooms.Count + 1;
        while (cfg.Rooms.Any(r => r.Id == $"R{n}")) n++;
        return $"R{n}";
    }

    public static async Task<InvestmentResult> RankAsync(SimConfig baseCfg, int days, int seed, Policy policy,
        Func<double, string, Task>? progress = null, CancellationToken ct = default)
    {
        var inv = baseCfg.Investment;
        var cands = Candidates(baseCfg);
        int steps = cands.Count + 1, done = 0;
        async Task<PolicySummary> Measure(SimConfig cfg, string label)
        {
            var r = await Runner.RunManyAsync(cfg, days, seed, new[] { policy },
                progress == null ? null : f => progress((done + f) / steps, label), ct);
            done++;
            return r.ByPolicy[policy];
        }
        var b = await Measure(baseCfg, "Baseline");
        var res = new InvestmentResult { Policy = policy, Days = days, Baseline = b };
        foreach (var cand in cands)
        {
            var cfg = baseCfg.Clone();
            cand.Apply(cfg);
            var s = await Measure(cfg, cand.Name);
            double dVisits = s.Visits - b.Visits;
            double dWaitH = b.WaitHoursPerDay - s.WaitHoursPerDay;
            double dOverH = (b.LastOutAfterClose - s.LastOutAfterClose) / 60.0;
            double value = inv.ClinicDaysPerYear * (dVisits * inv.ValuePerVisit + dWaitH * inv.ValuePerPatientWaitHour
                                                    + dOverH * inv.ValuePerOvertimeStaffHour * inv.StaffKeptLate);
            double net = value - cand.YearlyCost;
            res.Rows.Add(new InvestmentRow
            {
                Name = cand.Name, Kind = cand.Kind, Upfront = cand.Upfront, YearlyCost = cand.YearlyCost,
                VisitsPerDayChange = dVisits, P90WaitChange = s.WaitRoomP90 - b.WaitRoomP90, WaitHoursSavedPerDay = dWaitH,
                LastOutChange = s.LastOutAfterClose - b.LastOutAfterClose, SpecialBlockedChange = s.SpecialRoomBlockedMin - b.SpecialRoomBlockedMin,
                UtilChange = s.RoomUtilMean - b.RoomUtilMean,
                YearlyValue = value, YearlyNet = net, NetPerDollar = cand.YearlyCost > 0 ? net / cand.YearlyCost : null,
            });
        }
        res.Rows = res.Rows.OrderByDescending(r => r.YearlyNet).ToList();
        return res;
    }

    /// <summary>Add providers one at a time (round-robin across teams) and record wait, throughput and utilization.</summary>
    public static async Task<List<FrontierPoint>> FrontierAsync(SimConfig baseCfg, int days, int seed, int maxExtra,
        IReadOnlyList<Policy> policies, Func<double, Task>? progress = null, CancellationToken ct = default)
    {
        var pts = new List<FrontierPoint>();
        for (int extra = 0; extra <= maxExtra; extra++)
        {
            var cfg = baseCfg.Clone();
            var added = new List<string>();
            for (int i = 0; i < extra; i++) { var t = cfg.Teams[i % cfg.Teams.Count]; t.Providers++; added.Add(t.Name); }
            int e = extra;
            var r = await Runner.RunManyAsync(cfg, days, seed, policies,
                progress == null ? null : f => progress((e + f) / (maxExtra + 1)), ct);
            int total = cfg.Teams.Sum(t => t.Providers);
            foreach (var pol in policies)
            {
                var s = r.ByPolicy[pol];
                pts.Add(new FrontierPoint
                {
                    Providers = total, Added = added.Count == 0 ? "today" : "+" + string.Join(" ", added), Policy = pol,
                    WaitRoomP90 = s.WaitRoomP90, Visits = s.Visits, RoomUtil = s.RoomUtilMean, LastOutAfterClose = s.LastOutAfterClose,
                });
            }
        }
        return pts;
    }
}
