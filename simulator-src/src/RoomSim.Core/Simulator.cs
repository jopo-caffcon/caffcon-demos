namespace RoomSim.Core;

public enum PState : byte { Pending, Lobby, Intake, Ready, Exam, Wrap, Done }
public enum RoomStatus : byte { Free, Cleaning, Intake, WaitingProvider, WithProvider, WrapUp, OutOfService }

/// <summary>What happened to one patient in one simulated day under one policy.</summary>
public struct PatientOutcome
{
    public int RoomedAt, ExamStart, LeftAt, Room;   // -1 when it never happened
    public PState State;
}

/// <summary>Per-minute picture of the floor, kept only when a time-lapse is requested.</summary>
public sealed class Timeline
{
    public int Start;                                  // minute of day of Frames[0]
    public List<RoomStatus[]> Status = new();
    public List<int[]> RoomPatient = new();            // patient id or -1
    public List<int[]> Lobby = new();                  // waiting patient ids, in queue order
    public List<int> CumPatientMinutes = new();        // running total of scheduled-time patient minutes (all rooms)
    public List<int> VisitsDone = new();
    public int End => Start + Status.Count - 1;
    public int Index(int minute) => Math.Clamp(minute - Start, 0, Status.Count - 1);
}

public sealed class DayResult
{
    public int Visits, Unfinished, Scheduled, NoShows, WalkIns;
    public double WaitRoomMean, WaitRoomP50, WaitRoomP90, WaitProviderP90;
    public double RoomUtilMean, RoomUtilMin, RoomUtilMax;
    public int IdleWhileWaitingMin, ProviderIdlePatientWaitingMin, SpecialRoomBlockedMin;
    public int LastOutAfterClose, EquipmentMismatch, Overlaps;
    public List<int> Waits = new();
    /// <summary>Waits of patients whose visit needs no procedure equipment (exam-rooms-only view).</summary>
    public List<int> WaitsExam = new();
    public double RoomUtilExam;
    public List<int> WaitsProvider = new();
    public double[] RoomUtil = Array.Empty<double>();
    public int[,] RoomHourMinutes = new int[0, 0];     // [room, hour index from open hour] patient minutes in scheduled time
    public int[] BusyByMinute = Array.Empty<int>();    // rooms holding a patient, minute index from clinic open
    public List<(int Hour, int Wait)> WaitBySchedHour = new();
    public PatientOutcome[] Outcomes = Array.Empty<PatientOutcome>();
    public Timeline? Timeline;
}

public static class Simulator
{
    public static DayResult Run(SimContext ctx, Day day, Policy policy, int turnoverSeed, bool record = false)
    {
        var cfg = ctx.Cfg; var c = cfg.Clinic;
        var rng = new Rng(turnoverSeed);
        int open = c.OpenMin, close = c.CloseMin, end = c.SimEndMin;
        int nR = ctx.RoomCount, nP = day.Patients.Count, nV = day.Providers.Count;
        var pats = day.Patients;
        int cap = c.RoomedPerProviderCap;

        var state = new PState[nP];
        var roomedAt = Fill(nP, -1); var examStart = Fill(nP, -1); var leftAt = Fill(nP, -1); var room = Fill(nP, -1);
        var wrapEnd = new int[nP];
        var roomPt = Fill(nR, -1);            // patient in room, -1 none
        var cleanUntil = Fill(nR, -1);        // >=0 while cleaning
        var provBusy = Fill(nV, -1);
        var held = new List<int>[nV];
        for (int v = 0; v < nV; v++) held[v] = new List<int>();
        var waitingForProvider = new int[nV];
        var readyQ = new List<int>[nV];
        for (int v = 0; v < nV; v++) readyQ[v] = new List<int>();
        var lobby = new List<int>();
        var active = new List<int>();         // roomed patients (intake/ready/exam/wrap)
        var patientMinutes = new int[nR];
        int openHour = open / 60, nHours = Math.Max(1, (close + 59) / 60 - openHour);
        var roomHour = new int[nR, nHours];
        var busyByMinute = new int[Math.Max(1, end - open)];
        int idleWhileWaiting = 0, provIdle = 0, specialBlocked = 0, visitsDone = 0, cumPm = 0;

        // arrivals sorted by minute; upcoming equipment-needing visits sorted by appointment time
        var arrivals = Enumerable.Range(0, nP).Where(i => pats[i].Arrival.HasValue).OrderBy(i => pats[i].Arrival!.Value).ThenBy(i => i).ToArray();
        var equipVisits = Enumerable.Range(0, nP).Where(i => pats[i].Equip != 0).OrderBy(i => pats[i].Sched).ToArray();
        int arrPtr = 0;
        int t0 = Math.Min(open, arrivals.Length > 0 ? pats[arrivals[0]].Arrival!.Value : open) - 1;
        double pShow = 1 - cfg.DayVariation.NoShowProb;
        var pp = cfg.PolicyParams;
        var timeline = record ? new Timeline { Start = t0 } : null;
        var freeBuf = new List<int>(nR);

        bool Away(int v, int t)
        {
            foreach (var (a, b) in day.Providers[v].Away) if (t >= a && t < b) return true;
            return false;
        }

        int t = t0;
        for (; t < end; t++)
        {
            // arrivals
            while (arrPtr < arrivals.Length && pats[arrivals[arrPtr]].Arrival!.Value <= t)
            {
                int i = arrivals[arrPtr++];
                state[i] = PState.Lobby; lobby.Add(i);
            }
            // rooms finishing cleaning
            for (int r = 0; r < nR; r++) if (cleanUntil[r] >= 0 && cleanUntil[r] <= t) cleanUntil[r] = -1;
            // patient progress
            for (int k = 0; k < active.Count; k++)
            {
                int i = active[k]; var p = pats[i];
                switch (state[i])
                {
                    case PState.Intake when t >= roomedAt[i] + p.Intake:
                        state[i] = PState.Ready; readyQ[p.Provider].Add(i); break;
                    case PState.Exam when t >= examStart[i] + p.Exam:
                        state[i] = PState.Wrap; provBusy[p.Provider] = -1; wrapEnd[i] = t + p.Wrap; break;
                    case PState.Wrap when t >= wrapEnd[i]:
                        state[i] = PState.Done; leftAt[i] = t; visitsDone++;
                        held[p.Provider].Remove(room[i]);
                        roomPt[room[i]] = -1;
                        cleanUntil[room[i]] = t + rng.Int(c.TurnoverMin, c.TurnoverMax);
                        break;
                }
            }
            active.RemoveAll(i => state[i] == PState.Done);
            // providers start their longest-roomed ready patient
            for (int v = 0; v < nV; v++)
            {
                if (provBusy[v] >= 0 || readyQ[v].Count == 0 || Away(v, t)) continue;
                int best = readyQ[v][0];
                foreach (var i in readyQ[v]) if (roomedAt[i] < roomedAt[best]) best = i;
                readyQ[v].Remove(best);
                state[best] = PState.Exam; examStart[best] = t; provBusy[v] = best; waitingForProvider[v]--;
            }
            // rooming, in order of max(appointment, arrival) then arrival
            lobby.Sort((a, b) =>
            {
                int ka = Math.Max(pats[a].Sched, pats[a].Arrival!.Value), kb = Math.Max(pats[b].Sched, pats[b].Arrival!.Value);
                if (ka != kb) return ka.CompareTo(kb);
                int x = pats[a].Arrival!.Value.CompareTo(pats[b].Arrival!.Value);
                return x != 0 ? x : a.CompareTo(b);
            });
            for (int k = 0; k < lobby.Count; k++)
            {
                int i = lobby[k]; var p = pats[i];
                if (waitingForProvider[p.Provider] >= cap) continue;
                freeBuf.Clear();
                for (int r = 0; r < nR; r++) if (roomPt[r] < 0 && cleanUntil[r] < 0 && ctx.InService[r]) freeBuf.Add(r);
                int rid = Choose(policy, ctx, pats, state, i, t, freeBuf, held[p.Provider], equipVisits, pShow, pp);
                if (rid < 0) continue;
                roomPt[rid] = i; held[p.Provider].Add(rid);
                room[i] = rid; roomedAt[i] = t; state[i] = PState.Intake;
                waitingForProvider[p.Provider]++;
                active.Add(i);
                lobby.RemoveAt(k); k--;
            }

            // per-minute metrics
            freeBuf.Clear();
            for (int r = 0; r < nR; r++) if (roomPt[r] < 0 && cleanUntil[r] < 0 && ctx.InService[r]) freeBuf.Add(r);
            bool idle = false, blocked = false;
            foreach (var i in lobby)
            {
                var p = pats[i];
                if (t < p.Sched || waitingForProvider[p.Provider] >= cap) continue;
                if (!idle) foreach (var r in freeBuf) if (ctx.Feasible(p.Equip, r)) { idle = true; break; }
                if (!blocked && p.Equip != 0)
                {
                    for (int b = 0; b < 64 && !blocked; b++)
                    {
                        ulong e = 1UL << b;
                        if ((p.Equip & e) == 0) continue;
                        bool anyFree = false;
                        foreach (var r in freeBuf) if ((ctx.RoomEquip[r] & e) != 0) { anyFree = true; break; }
                        if (anyFree) continue;
                        for (int r = 0; r < nR; r++)
                            if (roomPt[r] >= 0 && (ctx.RoomEquip[r] & e) != 0 && (pats[roomPt[r]].Equip & e) == 0) { blocked = true; break; }
                    }
                }
            }
            if (idle) idleWhileWaiting++;
            if (blocked) specialBlocked++;
            // provider idle while one of their patients sits in the lobby past appointment time
            for (int v = 0; v < nV; v++)
            {
                if (provBusy[v] >= 0 || waitingForProvider[v] != 0 || Away(v, t)) continue;
                foreach (var i in lobby) if (pats[i].Provider == v && t >= pats[i].Sched) { provIdle++; break; }
            }
            int busy = 0;
            for (int r = 0; r < nR; r++) if (roomPt[r] >= 0) busy++;
            if (t >= open && t - open < busyByMinute.Length) busyByMinute[t - open] = busy;
            if (c.IsScheduled(t))
            {
                int h = t / 60 - openHour;
                for (int r = 0; r < nR; r++)
                    if (roomPt[r] >= 0) { patientMinutes[r]++; cumPm++; if (h >= 0 && h < nHours) roomHour[r, h]++; }
            }

            if (timeline != null)
            {
                var st = new RoomStatus[nR]; var rp = new int[nR];
                for (int r = 0; r < nR; r++)
                {
                    int i = roomPt[r]; rp[r] = i;
                    st[r] = i >= 0 ? state[i] switch
                    {
                        PState.Intake => RoomStatus.Intake,
                        PState.Ready => RoomStatus.WaitingProvider,
                        PState.Exam => RoomStatus.WithProvider,
                        _ => RoomStatus.WrapUp,
                    } : !ctx.InService[r] ? RoomStatus.OutOfService : cleanUntil[r] >= 0 ? RoomStatus.Cleaning : RoomStatus.Free;
                }
                timeline.Status.Add(st); timeline.RoomPatient.Add(rp);
                timeline.Lobby.Add(lobby.ToArray());
                timeline.CumPatientMinutes.Add(cumPm); timeline.VisitsDone.Add(visitsDone);
            }

            if (t >= close && arrPtr == arrivals.Length && lobby.Count == 0 && active.Count == 0) break;
        }

        // results
        var res = new DayResult { Timeline = timeline, Scheduled = pats.Count(p => !p.WalkIn), WalkIns = pats.Count(p => p.WalkIn), NoShows = pats.Count(p => p.Arrival == null) };
        int seen = 0, lastOut = close;
        for (int i = 0; i < nP; i++)
        {
            var p = pats[i];
            if (p.Arrival == null) continue;
            seen++;
            int from = Math.Max(p.Arrival.Value, p.Sched);   // early arrivals are not counted as waiting
            if (roomedAt[i] >= 0)
            {
                int w = Math.Max(0, roomedAt[i] - from);
                res.Waits.Add(w);
                if ((p.Equip & ctx.ProcMask) == 0) res.WaitsExam.Add(w);
                res.WaitBySchedHour.Add((p.Sched / 60, w));
            }
            else
            {
                // never placed in a room before the simulation stopped: count the time waited so far, so an
                // overloaded day cannot look better by dropping its longest waits
                int w = Math.Max(0, end - from);
                res.Waits.Add(w);
                if ((p.Equip & ctx.ProcMask) == 0) res.WaitsExam.Add(w);
                res.WaitBySchedHour.Add((p.Sched / 60, w));
            }
            if (examStart[i] >= 0) res.WaitsProvider.Add(Math.Max(0, examStart[i] - from));
            if (leftAt[i] > lastOut) lastOut = leftAt[i];
            if (room[i] >= 0 && !ctx.Feasible(p.Equip, room[i])) res.EquipmentMismatch++;
        }
        res.Visits = visitsDone;
        res.Unfinished = seen - visitsDone;
        int sched = Math.Max(1, c.ScheduledMinutes);
        res.RoomUtil = patientMinutes.Select(m => (double)m / sched).ToArray();
        // utilization is over rooms in service: a room closed for the day has no scheduled hours
        var live = res.RoomUtil.Where((_, r) => ctx.InService[r]).ToArray();
        res.RoomUtilMean = live.Length > 0 ? live.Average() : 0;
        var exam = res.RoomUtil.Where((_, r) => ctx.InService[r] && (ctx.RoomEquip[r] & ctx.ProcMask) == 0).ToArray();
        res.RoomUtilExam = exam.Length > 0 ? exam.Average() : 0;
        res.RoomUtilMin = live.Length > 0 ? live.Min() : 0;
        res.RoomUtilMax = live.Length > 0 ? live.Max() : 0;
        res.WaitRoomMean = res.Waits.Count > 0 ? res.Waits.Average() : 0;
        res.WaitRoomP50 = Stats.Pct(res.Waits, 50);
        res.WaitRoomP90 = Stats.Pct(res.Waits, 90);
        res.WaitProviderP90 = Stats.Pct(res.WaitsProvider, 90);
        res.IdleWhileWaitingMin = idleWhileWaiting;
        res.ProviderIdlePatientWaitingMin = provIdle;
        res.SpecialRoomBlockedMin = specialBlocked;
        res.LastOutAfterClose = Math.Max(0, lastOut - close);
        res.RoomHourMinutes = roomHour;
        res.BusyByMinute = busyByMinute;
        res.Outcomes = new PatientOutcome[nP];
        for (int i = 0; i < nP; i++)
            res.Outcomes[i] = new PatientOutcome { RoomedAt = roomedAt[i], ExamStart = examStart[i], LeftAt = leftAt[i], Room = room[i], State = state[i] };
        res.Overlaps = CountOverlaps(res.Outcomes, nR);
        return res;
    }

    /// <summary>Safety check: two patients in the same room at the same time. Always expected to be 0.</summary>
    static int CountOverlaps(PatientOutcome[] o, int nR)
    {
        int overlaps = 0;
        foreach (var g in o.Where(x => x.Room >= 0 && x.LeftAt >= 0).GroupBy(x => x.Room))
        {
            var s = g.OrderBy(x => x.RoomedAt).ToList();
            for (int k = 1; k < s.Count; k++) if (s[k].RoomedAt < s[k - 1].LeftAt) overlaps++;
        }
        return overlaps;
    }

    static int[] Fill(int n, int v) { var a = new int[n]; Array.Fill(a, v); return a; }

    // ------------------------------------------------------------------ policies
    static int Choose(Policy policy, SimContext ctx, List<Patient> pats, PState[] state, int i, int now,
        List<int> free, List<int> heldByProvider, int[] equipVisits, double pShow, PolicyParams pp)
    {
        var p = pats[i];
        var prio = ctx.Priority[p.Team];
        int nR = ctx.RoomCount;
        Span<bool> cand = stackalloc bool[nR];
        bool any = false;
        foreach (var r in free) if (ctx.Feasible(p.Equip, r)) { cand[r] = true; any = true; }
        if (!any) return -1;

        switch (policy)
        {
            case Policy.Dedicated:
            {
                foreach (var r in prio) if (cand[r] && ctx.Owns[p.Team][r]) return r;
                // exception: the team owns no room with the needed equipment, so it may borrow one
                bool ownsFeasible = false;
                for (int r = 0; r < nR; r++) if (ctx.Owns[p.Team][r] && ctx.InService[r] && ctx.Feasible(p.Equip, r)) { ownsFeasible = true; break; }
                if (!ownsFeasible) foreach (var r in prio) if (cand[r]) return r;
                return -1;
            }
            case Policy.StaticPriority:
                foreach (var r in prio) if (cand[r]) return r;
                return -1;
            default:
            {
                int best = -1; double bestScore = double.NegativeInfinity;
                foreach (var r in prio)   // ties go to the earlier room in the team's list
                {
                    if (!cand[r]) continue;
                    double s = Score(ctx, p, r, heldByProvider, pp);
                    if (policy == Policy.Lookahead) s -= LookaheadPenalty(ctx, pats, state, i, r, now, free, equipVisits, pShow, pp);
                    if (s > bestScore) { bestScore = s; best = r; }
                }
                return best;
            }
        }
    }

    public static double Score(SimContext ctx, Patient p, int r, List<int> heldByProvider, PolicyParams pp)
    {
        var t = ctx.Cfg.Teams[p.Team];
        int n = ctx.Priority[p.Team].Length;
        double pref = ctx.Owns[p.Team][r] ? 1.0 : Math.Max(0.0, 0.5 * (1 - (double)ctx.PriorityRank[p.Team][r] / n));
        int pos = ctx.RoomPos[r];
        double prox = 1 - Math.Abs(pos - t.WorkstationPos) / (double)ctx.MaxPosSpan;
        double cluster = 0;
        foreach (var h in heldByProvider) if (Math.Abs(ctx.RoomPos[h] - pos) == 1) { cluster = 1; break; }
        ulong unneeded = ctx.RoomEquip[r] & ~p.Equip;
        double scarcity = 0;
        for (int b = 0; b < ctx.EquipCount.Length; b++) if ((unneeded & (1UL << b)) != 0) scarcity += 1.0 / ctx.EquipCount[b];
        scarcity = Math.Min(1.0, scarcity);
        double hoard = heldByProvider.Count >= pp.HoardCap ? 1.0 : 0.0;
        return pp.WeightPref * pref + pp.WeightProx * prox + pp.WeightCluster * cluster - pp.WeightScarcity * scarcity - pp.WeightHoard * hoard;
    }

    /// <summary>Penalize taking a room whose special equipment an upcoming visit will need before this
    /// visit is likely done, when not enough other rooms with that equipment are free.</summary>
    static double LookaheadPenalty(SimContext ctx, List<Patient> pats, PState[] state, int self, int r, int now,
        List<int> free, int[] equipVisits, double pShow, PolicyParams pp)
    {
        ulong unneeded = ctx.RoomEquip[r] & ~pats[self].Equip;
        if (unneeded == 0) return 0;
        double doneBy = now + ctx.Estimate(pats[self]);
        int horizon = now + pp.LookaheadMinutes;
        double risk = 0;
        for (int b = 0; b < ctx.EquipCount.Length; b++)
        {
            ulong e = 1UL << b;
            if ((unneeded & e) == 0) continue;
            double need = 0;
            foreach (var u in equipVisits)
            {
                var q = pats[u];
                if (q.Sched > horizon) break;
                // An overdue patient still needs the room: skip only those who are over 30 minutes late and not here yet.
                bool longGone = q.Sched < now && !(state[u] == PState.Lobby || q.Sched >= now - 30);
                if (u == self || longGone || q.Sched >= doneBy || (q.Equip & e) == 0) continue;
                if (state[u] != PState.Pending && state[u] != PState.Lobby) continue;
                need += pShow;
            }
            int otherFree = 0;
            foreach (var f in free) if (f != r && (ctx.RoomEquip[f] & e) != 0) otherFree++;
            risk += Math.Max(0.0, need - otherFree);
        }
        return pp.LookaheadLambda * risk;
    }
}

public static class Stats
{
    /// <summary>Percentile with linear interpolation (same method as the earlier prototype).</summary>
    public static double Pct(IReadOnlyCollection<int> xs, double q)
    {
        if (xs.Count == 0) return 0;
        var s = xs.OrderBy(x => x).ToArray();
        double k = (s.Length - 1) * q / 100.0;
        int f = (int)Math.Floor(k);
        int c = Math.Min(f + 1, s.Length - 1);
        return s[f] + (s[c] - s[f]) * (k - f);
    }
}
