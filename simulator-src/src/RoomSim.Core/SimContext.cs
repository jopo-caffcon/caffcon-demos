namespace RoomSim.Core;

/// <summary>Precomputed lookups for one config: equipment bitmasks, room order per team, duration estimates.</summary>
public sealed class SimContext
{
    public readonly SimConfig Cfg;
    public readonly int RoomCount;
    public readonly string[] RoomIds;
    public readonly int[] RoomPos;
    public readonly ulong[] RoomEquip;
    /// <summary>Equipment that makes a room a procedure room (SimConfig.ProcedureEquipment). Used only for the exam-rooms-only measures.</summary>
    public readonly ulong ProcMask;
    public readonly bool[] InService;
    public readonly Dictionary<string, int> EquipIndex = new();
    public readonly int[] EquipCount;              // rooms that have each equipment bit
    public readonly int MaxPosSpan;
    public readonly int[][] Priority;              // per team: room indices in magnet-board order
    public readonly int[][] PriorityRank;          // per team, per room: index in Priority
    public readonly bool[][] Owns;                 // per team, per room
    public readonly double[][] DurationEstimate;   // per team, per visit type: P-quantile minutes in room
    public readonly Dictionary<string, int>[] VisitIndex;

    public SimContext(SimConfig cfg)
    {
        Cfg = cfg;
        RoomCount = cfg.Rooms.Count;
        RoomIds = cfg.Rooms.Select(r => r.Id).ToArray();
        RoomPos = cfg.Rooms.Select(r => r.Pos).ToArray();
        foreach (var e in cfg.EquipmentTypes())
            if (!EquipIndex.ContainsKey(e)) EquipIndex[e] = EquipIndex.Count;
        if (EquipIndex.Count > 64) throw new InvalidOperationException("At most 64 equipment types are supported.");
        RoomEquip = cfg.Rooms.Select(r => Mask(r.Equipment)).ToArray();
        ProcMask = Mask(SimConfig.ProcedureEquipment);
        InService = cfg.Rooms.Select(r => !r.OutOfService).ToArray();
        EquipCount = new int[EquipIndex.Count];
        for (int r = 0; r < RoomCount; r++)
            if (InService[r]) for (int b = 0; b < EquipCount.Length; b++) if ((RoomEquip[r] & (1UL << b)) != 0) EquipCount[b]++;
        MaxPosSpan = Math.Max(1, RoomPos.Max() - RoomPos.Min());

        var roomIdx = RoomIds.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i);
        int nt = cfg.Teams.Count;
        Priority = new int[nt][]; PriorityRank = new int[nt][]; Owns = new bool[nt][];
        DurationEstimate = new double[nt][]; VisitIndex = new Dictionary<string, int>[nt];
        double z = InvNormal(cfg.PolicyParams.DurationQuantile);
        double turnover = (cfg.Clinic.TurnoverMin + cfg.Clinic.TurnoverMax) / 2.0;
        for (int ti = 0; ti < nt; ti++)
        {
            var t = cfg.Teams[ti];
            var own = t.OwnRooms.Where(roomIdx.ContainsKey).Select(id => roomIdx[id]).ToList();
            Owns[ti] = new bool[RoomCount];
            foreach (var r in own) Owns[ti][r] = true;
            List<int> order;
            var listed = t.PriorityList.Where(roomIdx.ContainsKey).Select(id => roomIdx[id]).Distinct().ToList();
            if (listed.Count > 0)
                order = listed.Concat(Enumerable.Range(0, RoomCount).Where(r => !listed.Contains(r))).ToList();
            else
                order = own.Concat(Enumerable.Range(0, RoomCount).Where(r => !Owns[ti][r])
                    .OrderBy(r => Math.Abs(RoomPos[r] - t.WorkstationPos)).ThenBy(r => r)).ToList();
            Priority[ti] = order.ToArray();
            PriorityRank[ti] = new int[RoomCount];
            for (int k = 0; k < order.Count; k++) PriorityRank[ti][order[k]] = k;

            VisitIndex[ti] = new();
            DurationEstimate[ti] = new double[t.VisitTypes.Count];
            for (int v = 0; v < t.VisitTypes.Count; v++)
            {
                var vt = t.VisitTypes[v];
                VisitIndex[ti][vt.Name] = v;
                DurationEstimate[ti][v] = vt.Intake + vt.ExamMedian * Math.Exp(z * vt.ExamSigma) + vt.Wrap + turnover;
            }
        }
    }

    public ulong Mask(IEnumerable<string> equipment)
    {
        ulong m = 0;
        foreach (var e in equipment) if (EquipIndex.TryGetValue(e, out var b)) m |= 1UL << b;
        return m;
    }
    public ulong Mask(string equipment) => EquipIndex.TryGetValue(equipment, out var b) ? 1UL << b : 0;

    public bool Feasible(ulong need, int room) => (need & ~RoomEquip[room]) == 0;

    public double Estimate(Patient p) =>
        VisitIndex[p.Team].TryGetValue(p.VisitType, out var v) ? DurationEstimate[p.Team][v] : 30;

    public string EquipLabel(ulong mask) =>
        string.Join(", ", EquipIndex.Where(kv => (mask & (1UL << kv.Value)) != 0).Select(kv => kv.Key));

    /// <summary>Inverse standard normal CDF (Acklam's approximation, error below 1e-9).</summary>
    public static double InvNormal(double p)
    {
        p = Math.Clamp(p, 1e-9, 1 - 1e-9);
        double[] a = { -3.969683028665376e+01, 2.209460984245205e+02, -2.759285104469687e+02, 1.383577518672690e+02, -3.066479806614716e+01, 2.506628277459239e+00 };
        double[] b = { -5.447609879822406e+01, 1.615858368580409e+02, -1.556989798598866e+02, 6.680131188771972e+01, -1.328068155288572e+01 };
        double[] c = { -7.784894002430293e-03, -3.223964580411365e-01, -2.400758277161838e+00, -2.549732539343734e+00, 4.374664141464968e+00, 2.938163982698783e+00 };
        double[] d = { 7.784695709041462e-03, 3.224671290700398e-01, 2.445134137142996e+00, 3.754408661907416e+00 };
        const double plow = 0.02425;
        double q, r;
        if (p < plow)
        {
            q = Math.Sqrt(-2 * Math.Log(p));
            return (((((c[0] * q + c[1]) * q + c[2]) * q + c[3]) * q + c[4]) * q + c[5]) / ((((d[0] * q + d[1]) * q + d[2]) * q + d[3]) * q + 1);
        }
        if (p > 1 - plow)
        {
            q = Math.Sqrt(-2 * Math.Log(1 - p));
            return -(((((c[0] * q + c[1]) * q + c[2]) * q + c[3]) * q + c[4]) * q + c[5]) / ((((d[0] * q + d[1]) * q + d[2]) * q + d[3]) * q + 1);
        }
        q = p - 0.5; r = q * q;
        return (((((a[0] * r + a[1]) * r + a[2]) * r + a[3]) * r + a[4]) * r + a[5]) * q / (((((b[0] * r + b[1]) * r + b[2]) * r + b[3]) * r + b[4]) * r + 1);
    }
}
