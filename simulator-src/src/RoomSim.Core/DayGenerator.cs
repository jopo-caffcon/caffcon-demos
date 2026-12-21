namespace RoomSim.Core;

/// <summary>Seeded random numbers. Same seed gives the same sequence on every machine.</summary>
public sealed class Rng
{
    readonly Random _r;
    public Rng(int seed) => _r = new Random(seed);
    public double Next() => _r.NextDouble();
    public double Uniform(double a, double b) => a + (b - a) * _r.NextDouble();
    /// <summary>Inclusive on both ends.</summary>
    public int Int(int a, int b) => b <= a ? a : _r.Next(a, b + 1);
    public double Gauss(double mean, double sd)
    {
        double u1 = 1.0 - _r.NextDouble(), u2 = _r.NextDouble();
        return mean + sd * Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }
    /// <summary>Exponential with the given rate (events per unit).</summary>
    public double Expo(double rate) => -Math.Log(1.0 - _r.NextDouble()) / rate;
    public double LogNormal(double median, double sigma) => median * Math.Exp(Gauss(0, sigma));
    public T Pick<T>(IReadOnlyList<T> items) => items[_r.Next(items.Count)];
    public int Weighted(IReadOnlyList<double> weights)
    {
        double total = weights.Sum(), u = _r.NextDouble() * total, acc = 0;
        for (int i = 0; i < weights.Count; i++) { acc += weights[i]; if (u < acc) return i; }
        return weights.Count - 1;
    }
}

public sealed class Patient
{
    public int Id;
    public int Team;            // index into config Teams
    public int Provider;        // index into Day.Providers
    public string VisitType = "";
    public int Sched;           // appointment minute of day
    public int? Arrival;        // null = no-show
    public bool WalkIn;
    public ulong Equip;         // bitmask of required equipment
    public int Intake, Exam, Wrap;
}

public sealed class ProviderDay
{
    public string Name = "";
    public int Team;
    public List<(int Start, int End)> Sessions = new();
    public List<(int Start, int End)> Away = new();
}

/// <summary>One generated clinic day: who works, who is booked, who shows up, how long each visit takes.</summary>
public sealed class Day
{
    public List<Patient> Patients = new();
    public List<ProviderDay> Providers = new();
    public double Overrun;
}

public static class DayGenerator
{
    public static Day Generate(SimConfig cfg, SimContext ctx, Rng rng)
    {
        var c = cfg.Clinic; var dv = cfg.DayVariation;
        int open = c.OpenMin, close = c.CloseMin, l0 = c.LunchStartMin, l1 = c.LunchEndMin;
        var day = new Day { Overrun = rng.Uniform(dv.OverrunMin, dv.OverrunMax) };
        // Each provider and each team's walk-ins draw from their own random stream, so adding a provider
        // or changing a room leaves everyone else's day identical (common random numbers).
        int baseSeed = rng.Int(0, int.MaxValue - 1);
        int pid = 0;

        Patient Make(Rng rng, int team, int prov, int sched, bool walkIn)
        {
            var t = cfg.Teams[team];
            var vt = t.VisitTypes[rng.Weighted(t.VisitTypes.Select(v => v.Prob).ToList())];
            ulong eq = ctx.Mask(vt.Equipment);
            // Some patients need a large room. Only applied when a room exists with everything this visit needs plus "large".
            if (rng.Next() < c.LargeRoomProb)
            {
                ulong withLarge = eq | ctx.Mask("large");
                for (int r = 0; r < ctx.RoomCount; r++) if (ctx.InService[r] && ctx.Feasible(withLarge, r)) { eq = withLarge; break; }
            }
            int? arrival;
            if (walkIn) arrival = sched;
            else if (rng.Next() < dv.NoShowProb) arrival = null;
            else
            {
                double u = rng.Next();
                if (u < dv.EarlyProb) arrival = sched - rng.Int(0, dv.EarlyMax);
                else if (u < dv.EarlyProb + dv.LateProb) arrival = sched + (int)rng.Expo(1.0 / Math.Max(0.1, dv.LateMean)) + 5;
                else arrival = sched + (int)Math.Round(rng.Gauss(0, dv.OntimeSd));
            }
            var p = new Patient
            {
                Id = pid++, Team = team, Provider = prov, VisitType = vt.Name, Sched = sched, Arrival = arrival, WalkIn = walkIn, Equip = eq,
                Intake = Math.Max(3, (int)Math.Round(rng.LogNormal(vt.Intake, 0.25))),
                Exam = Math.Max(4, (int)Math.Round(rng.LogNormal(vt.ExamMedian, vt.ExamSigma) * day.Overrun)),
                Wrap = Math.Max(2, (int)Math.Round(rng.LogNormal(vt.Wrap, 0.3))),
            };
            return p;
        }

        for (int ti = 0; ti < cfg.Teams.Count; ti++)
        {
            var t = cfg.Teams[ti];
            var teamProvs = new List<int>();
            for (int i = 0; i < t.Providers; i++)
            {
                var prng = new Rng(Mix(baseSeed, t.Name, i));
                if (prng.Next() < dv.ProviderAbsentProb) continue;
                var sessions = new List<(int, int)>();
                if (prng.Next() < t.SessionProbAm) sessions.Add((open, l0));
                if (prng.Next() < t.SessionProbPm) sessions.Add((l1, close));
                if (sessions.Count == 0) continue;
                var pd = new ProviderDay { Name = $"{t.Name}{i + 1}", Team = ti, Sessions = sessions };
                if (i == 0 && dv.LateProviderTeam == t.Name && dv.LateProviderMinutes > 0)
                    pd.Away.Add((0, sessions[0].Item1 + dv.LateProviderMinutes));   // starts late: no exams before then
                int provIdx = day.Providers.Count;
                day.Providers.Add(pd);
                teamProvs.Add(provIdx);
                double fill = prng.Uniform(t.SlotFillMin, t.SlotFillMax);
                foreach (var (s0, s1) in sessions)
                    for (int sched = s0; sched <= s1 - t.SlotMinutes; sched += t.SlotMinutes)
                        if (prng.Next() < fill) day.Patients.Add(Make(prng, ti, provIdx, sched, false));
                if (prng.Next() < dv.PulledAwayProb)
                {
                    var (s0, s1) = prng.Pick(sessions);
                    int start = prng.Int(s0, Math.Max(s0, s1 - 30));
                    pd.Away.Add((start, start + prng.Int(dv.PulledAwayMinMinutes, Math.Max(dv.PulledAwayMinMinutes, dv.PulledAwayMaxMinutes))));
                }
            }
            // Walk-ins: random arrivals through clinic hours (not lunch), to a working provider on this team.
            if (teamProvs.Count > 0 && t.WalkinsPerHour > 0)
            {
                var wrng = new Rng(Mix(baseSeed, t.Name, -1));
                // surge window handled by thinning: draw at the peak rate, keep each arrival with probability rate(t) / peak
                double mult = Math.Max(1, dv.WalkinSurgeMultiplier);
                int s0w = dv.WalkinSurgeStart.Hour * 60 + dv.WalkinSurgeStart.Minute, s1w = dv.WalkinSurgeEnd.Hour * 60 + dv.WalkinSurgeEnd.Minute;
                double rate = t.WalkinsPerHour / 60.0 * mult;
                double tm = open + wrng.Expo(rate);
                while (tm < close - 30)
                {
                    bool inSurge = tm >= s0w && tm < s1w;
                    bool keep = inSurge || wrng.Next() < 1.0 / mult;
                    if (keep && !(tm >= l0 && tm < l1)) day.Patients.Add(Make(wrng, ti, wrng.Pick(teamProvs), (int)tm, true));
                    tm += wrng.Expo(rate);
                }
            }
        }
        return day;
    }

    static int Mix(int seed, string team, int k)
    {
        unchecked
        {
            uint h = 2166136261;
            foreach (char ch in team) { h ^= ch; h *= 16777619; }
            h ^= (uint)seed; h *= 16777619;
            h ^= (uint)k; h *= 16777619;
            h ^= h >> 15;
            return (int)(h & 0x7fffffff);
        }
    }
}
