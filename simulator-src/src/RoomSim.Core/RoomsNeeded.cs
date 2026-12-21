namespace RoomSim.Core;

public sealed class RoomsPoint
{
    public int RoomsOpen;
    public string Closed = "";
    public Policy Policy;
    public double WaitRoomP90, Visits, RoomUtil, LastOutAfterClose, Unfinished;
    public double WaitRoomP90Exam, RoomUtilExam;
    /// <summary>Rooms open that are not procedure rooms.</summary>
    public int ExamRoomsOpen;
}

/// <summary>"Same patients, fewer rooms": close standard rooms one at a time (same schedule, same patients)
/// and measure waits and utilization. Utilization = patient minutes / scheduled hours of rooms in service,
/// so closing an idle-heavy room raises it without changing a single visit.</summary>
public static class RoomsNeeded
{
    /// <summary>Order in which standard rooms (no special equipment) are closed. Each step takes a room from the team
    /// that still has the most rooms in service, and from that team the room farthest from its desk. Rooms with
    /// equipment are never closed, so every visit type keeps a room that fits.</summary>
    public static List<string> CloseOrder(SimConfig cfg)
    {
        var open = cfg.Rooms.Where(r => !r.OutOfService).ToDictionary(r => r.Id);
        var order = new List<string>();
        while (true)
        {
            var best = cfg.Teams
                .Select(t => (t, own: t.OwnRooms.Where(open.ContainsKey).ToList()))
                .Select(x => (x.t, x.own, plain: x.own.Select(id => open[id]).Where(r => r.Equipment.Count == 0)
                    .OrderByDescending(r => Math.Abs(r.Pos - x.t.WorkstationPos)).ThenByDescending(r => r.Pos).ToList()))
                .Where(x => x.plain.Count > 0)
                .OrderByDescending(x => x.own.Count).ThenBy(x => cfg.Teams.IndexOf(x.t))
                .FirstOrDefault();
            RoomDef? pick = best.plain?.FirstOrDefault();
            // standard rooms no team owns
            pick ??= open.Values.Where(r => r.Equipment.Count == 0 && !cfg.Teams.Any(t => t.OwnRooms.Contains(r.Id)))
                .OrderByDescending(r => r.Pos).FirstOrDefault();
            if (pick is null) break;
            order.Add(pick.Id);
            open.Remove(pick.Id);
        }
        return order;
    }

    public static async Task<List<RoomsPoint>> SweepAsync(SimConfig baseCfg, int days, int seed, int maxClose,
        IReadOnlyList<Policy> policies, Func<double, Task>? progress = null, CancellationToken ct = default)
    {
        var order = CloseOrder(baseCfg);
        int steps = Math.Min(maxClose, order.Count);
        var pts = new List<RoomsPoint>();
        for (int k = 0; k <= steps; k++)
        {
            var cfg = baseCfg.Clone();
            var closed = order.Take(k).ToList();
            foreach (var id in closed) cfg.Rooms.First(r => r.Id == id).OutOfService = true;
            int kk = k;
            var r = await Runner.RunManyAsync(cfg, days, seed, policies,
                progress == null ? null : f => progress((kk + f) / (steps + 1)), ct);
            int open = cfg.Rooms.Count(x => !x.OutOfService);
            int examOpen = cfg.Rooms.Count(x => !x.OutOfService && !x.Equipment.Intersect(SimConfig.ProcedureEquipment).Any());
            foreach (var pol in policies)
            {
                var s = r.ByPolicy[pol];
                pts.Add(new RoomsPoint
                {
                    RoomsOpen = open, Closed = closed.Count == 0 ? "none" : string.Join(", ", closed), Policy = pol,
                    WaitRoomP90 = s.WaitRoomP90, Visits = s.Visits, RoomUtil = s.RoomUtilMean,
                    LastOutAfterClose = s.LastOutAfterClose, Unfinished = s.Unfinished,
                    WaitRoomP90Exam = s.WaitRoomP90Exam, RoomUtilExam = s.RoomUtilExam, ExamRoomsOpen = examOpen,
                });
            }
        }
        return pts;
    }
}

public sealed class ThresholdPoint
{
    public int Providers;
    public string Added = "";
    /// <summary>Fewest rooms in service that keep the p90 wait within the limit; null if none tested did.</summary>
    public int? RoomsNeeded;
    public int RoomsToday;
    /// <summary>Rooms of a special kind added (or converted from standard rooms) to get there; empty if today's mix works.</summary>
    public List<string> RoomsAdded = new();
    /// <summary>Standard rooms closed. Adding a room and closing a standard one is the same as converting it.</summary>
    public int StandardClosed;
    /// <summary>True when every closable standard room was closed and the wait still held.</summary>
    public bool OrFewer;
    /// <summary>Fewest rooms with today's room mix (only closing standard rooms); null if even all of today's rooms go over the limit.</summary>
    public int? SameMixNeeded;
    public double SameMixUtil;
    public double RoomUtil, WaitRoomP90;
}

public static class ProviderRoomThreshold
{
    /// <summary>For each roster (today, then +1 provider at a time in team order), find the fewest rooms that keep the
    /// 90th percentile wait for a room within the limit. Two ways are tried and the one with fewer rooms is kept:
    /// (a) today's room mix, closing standard rooms (RoomsNeeded.CloseOrder) while the wait holds;
    /// (b) adding rooms one at a time, each the kind that cuts the wait most, until it holds, then closing standard rooms.</summary>
    public static async Task<List<ThresholdPoint>> SweepAsync(SimConfig baseCfg, int days, int seed, int maxExtra, int maxAddRooms,
        Policy policy, double limit, Func<double, Task>? progress = null, CancellationToken ct = default)
    {
        var order = RoomsNeeded.CloseOrder(baseCfg);
        int today = baseCfg.Rooms.Count(r => !r.OutOfService);
        var kinds = new List<string> { "" };
        kinds.AddRange(baseCfg.Rooms.SelectMany(r => r.Equipment).Distinct().OrderBy(x => x));
        var outp = new List<ThresholdPoint>();
        int hintA = 0, hintB = 0;
        for (int extra = 0; extra <= maxExtra; extra++)
        {
            var roster = baseCfg.Clone();
            var added = new List<string>();
            for (int i = 0; i < extra; i++) { var t = roster.Teams[i % roster.Teams.Count]; t.Providers++; added.Add(t.Name); }
            int runs = 0;
            async Task<PolicySummary> Measure(int closeN, List<string> adds)
            {
                var c = roster.Clone();
                foreach (var id in order.Take(closeN)) c.Rooms.First(r => r.Id == id).OutOfService = true;
                foreach (var kind in adds)
                {
                    int n = c.Rooms.Count + 1; while (c.Rooms.Any(r => r.Id == $"R{n}")) n++;
                    var room = new RoomDef { Id = $"R{n}", Pos = c.Rooms.Max(r => r.Pos) + 1 };
                    if (kind != "") room.Equipment.Add(kind);
                    c.Rooms.Add(room);
                }
                var r = await Runner.RunManyAsync(c, days, seed, new[] { policy }, null, ct);
                runs++;
                if (progress != null) await progress((extra + Math.Min(0.95, runs / 14.0)) / (maxExtra + 1));
                return r.ByPolicy[policy];
            }
            // close standard rooms while the wait holds; returns (closed, summary) for the last passing step
            // starts at the hint (the previous roster's answer: more providers rarely need fewer rooms) to save runs
            async Task<(int Closed, PolicySummary S)> CloseWhileOk(List<string> adds, PolicySummary start, int hint)
            {
                int c = Math.Clamp(hint, 0, order.Count);
                var at = c == 0 ? start : await Measure(c, adds);
                if (at.WaitRoomP90 > limit)
                {
                    while (c > 0) { c--; at = c == 0 ? start : await Measure(c, adds); if (at.WaitRoomP90 <= limit) break; }
                    return (c, at);
                }
                while (c < order.Count)
                {
                    var s = await Measure(c + 1, adds);
                    if (s.WaitRoomP90 > limit) break;
                    at = s; c++;
                }
                return (c, at);
            }

            var pt = new ThresholdPoint { Providers = roster.Teams.Sum(t => t.Providers), Added = added.Count == 0 ? "today" : "+" + string.Join(" ", added), RoomsToday = today };
            var none = new List<string>();
            var s0 = await Measure(0, none);
            if (s0.WaitRoomP90 <= limit)
            {
                var (closed, s) = await CloseWhileOk(none, s0, hintA); hintA = closed;
                pt.RoomsNeeded = pt.SameMixNeeded = today - closed; pt.SameMixUtil = s.RoomUtilMean; pt.StandardClosed = closed; pt.OrFewer = closed == order.Count;
                pt.RoomUtil = s.RoomUtilMean; pt.WaitRoomP90 = s.WaitRoomP90;
            }
            // (b) change the mix
            var adds = new List<string>();
            for (int d = 1; d <= maxAddRooms; d++)
            {
                PolicySummary? bestS = null; string bestK = "";
                foreach (var k in kinds)
                {
                    var s = await Measure(0, adds.Append(k).ToList());
                    if (bestS == null || s.WaitRoomP90 < bestS.WaitRoomP90) { bestS = s; bestK = k; }
                }
                adds.Add(bestK);
                if (bestS!.WaitRoomP90 > limit) continue;
                var (closed, s2) = await CloseWhileOk(adds, bestS, hintB); hintB = closed;
                int need = today + adds.Count - closed;
                if (pt.RoomsNeeded is null || need < pt.RoomsNeeded)
                {
                    pt.RoomsNeeded = need; pt.StandardClosed = closed; pt.OrFewer = closed == order.Count;
                    pt.RoomsAdded = adds.GroupBy(k => k).Select(g => $"{g.Count()} {(g.Key == "" ? "standard" : Investments.Pretty(g.Key))}").ToList();
                    pt.RoomUtil = s2.RoomUtilMean; pt.WaitRoomP90 = s2.WaitRoomP90;
                }
                break;
            }
            outp.Add(pt);
        }
        if (progress != null) await progress(1);
        return outp;
    }
}

/// <summary>A placement method's "satisfactory" window: room counts that meet both targets.</summary>
public sealed class RoomWindow
{
    public Policy Policy;
    /// <summary>Fewest rooms open that keep the p90 wait within the limit (closing down from all rooms, stopping at the
    /// first break). null = over the limit even with every room open.</summary>
    public int? Floor;
    /// <summary>Most rooms open at which utilization is at or above the target. null = target not reached in the rooms tested.</summary>
    public int? Ceiling;
    public bool Satisfactory => Floor is int f && Ceiling is int c && f <= c;
    /// <summary>Measured at Floor (the fewest rooms that keep waits acceptable).</summary>
    public double UtilAtFloor, WaitAtFloor;
}

public static class Satisfactory
{
    /// <summary>Close standard rooms one at a time (RoomsNeeded.CloseOrder) and measure every policy on the same days, until
    /// every policy is over the wait limit and utilization has reached the target, or no standard room is left.</summary>
    public static async Task<List<RoomsPoint>> SweepAsync(SimConfig cfg, int days, int seed, IReadOnlyList<Policy> policies,
        double waitLimit, double utilTarget, Func<double, Task>? progress = null, CancellationToken ct = default)
    {
        var order = RoomsNeeded.CloseOrder(cfg);
        var pts = new List<RoomsPoint>();
        for (int k = 0; k <= order.Count; k++)
        {
            var c = cfg.Clone();
            var closed = order.Take(k).ToList();
            foreach (var id in closed) c.Rooms.First(r => r.Id == id).OutOfService = true;
            int kk = k;
            var r = await Runner.RunManyAsync(c, days, seed, policies,
                progress == null ? null : f => progress(Math.Min(0.99, (kk + f) / (order.Count + 1))), ct);
            int open = c.Rooms.Count(x => !x.OutOfService);
            int examOpen = c.Rooms.Count(x => !x.OutOfService && !x.Equipment.Intersect(SimConfig.ProcedureEquipment).Any());
            foreach (var pol in policies)
            {
                var s = r.ByPolicy[pol];
                pts.Add(new RoomsPoint
                {
                    RoomsOpen = open, Closed = closed.Count == 0 ? "none" : string.Join(", ", closed), Policy = pol,
                    WaitRoomP90 = s.WaitRoomP90, Visits = s.Visits, RoomUtil = s.RoomUtilMean,
                    LastOutAfterClose = s.LastOutAfterClose, Unfinished = s.Unfinished,
                    WaitRoomP90Exam = s.WaitRoomP90Exam, RoomUtilExam = s.RoomUtilExam, ExamRoomsOpen = examOpen,
                });
            }
            var step = pts.Where(p => p.RoomsOpen == open).ToList();
            if (step.All(p => p.WaitRoomP90 > waitLimit && p.WaitRoomP90Exam > waitLimit) && step.All(p => p.RoomUtil >= utilTarget && p.RoomUtilExam >= utilTarget)) break;
        }
        if (progress != null) await progress(1);
        return pts;
    }

    public static RoomWindow Window(List<RoomsPoint> pts, Policy pol, double waitLimit, double utilTarget, bool examOnly = false)
    {
        double Wt(RoomsPoint p) => examOnly ? p.WaitRoomP90Exam : p.WaitRoomP90;
        double Ut(RoomsPoint p) => examOnly ? p.RoomUtilExam : p.RoomUtil;
        var ordered = pts.Where(p => p.Policy == pol).OrderByDescending(p => p.RoomsOpen).ToList();
        var w = new RoomWindow { Policy = pol };
        RoomsPoint? lastOk = null;
        foreach (var p in ordered) { if (Wt(p) <= waitLimit) lastOk = p; else break; }
        int N(RoomsPoint p) => examOnly ? p.ExamRoomsOpen : p.RoomsOpen;
        if (lastOk != null) { w.Floor = N(lastOk); w.UtilAtFloor = Ut(lastOk); w.WaitAtFloor = Wt(lastOk); }
        var hi = ordered.FirstOrDefault(p => Ut(p) >= utilTarget);
        if (hi != null) w.Ceiling = N(hi);
        return w;
    }
}
