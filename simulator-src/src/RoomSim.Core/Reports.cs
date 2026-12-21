using System.Globalization;
using System.Text;

namespace RoomSim.Core;

public sealed record Metric(string Label, Func<PolicySummary, double> Get, string Format, bool LowerIsBetter, string Help);

public static class Reports
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static readonly Metric[] Metrics =
    {
        new("Room utilization (scheduled hours)", s => s.RoomUtilMean, "0%", false, "Patient minutes in rooms / scheduled clinic minutes (open to close, lunch excluded), averaged over rooms."),
        new("Visits completed per day", s => s.Visits, "F1", false, "Patients who finished their visit."),
        new("Wait for a room, median (min)", s => s.WaitRoomP50, "F0", true, "From the later of arrival and appointment time until roomed."),
        new("Wait for a room, 90th percentile (min)", s => s.WaitRoomP90, "F0", true, "1 in 10 patients waits at least this long."),
        new("Wait to see provider, 90th percentile (min)", s => s.WaitProviderP90, "F0", true, "From the later of arrival and appointment time until the provider walks in."),
        new("Lowest room utilization", s => s.RoomUtilMin, "0%", false, "The least-used room."),
        new("Highest room utilization", s => s.RoomUtilMax, "0%", false, "The most-used room."),
        new("Minutes a free room sat idle while a patient waited", s => s.IdleWhileWaitingMin, "F0", true, "A suitable room was free but the policy did not allow it."),
        new("Minutes a special-equipment patient waited behind a routine visit", s => s.SpecialRoomBlockedMin, "F0", true, "Every room with that equipment was held by a visit that did not need it."),
        new("Provider idle minutes with own patient in lobby", s => s.ProviderIdlePatientWaitingMin, "F0", true, "Provider free, patient waiting past appointment time, no room for them yet."),
        new("Last patient out, minutes after close", s => s.LastOutAfterClose, "F0", true, "Drives staff overtime."),
        new("Patients still not seen when the simulation stops", s => s.Unfinished, "F1", true, "Arrived but not finished by the simulation end time. Large values mean the day is overloaded."),
        new("Equipment mismatches (should be 0)", s => s.EquipmentMismatch, "F0", true, "Safety check: patient placed in a room without the needed equipment."),
    };

    public static string Fmt(double v, string f) => double.IsNaN(v) ? "–" : v.ToString(f, Inv);

    public static string SummaryCsv(RunResult r)
    {
        var sb = new StringBuilder();
        var pols = r.ByPolicy.Keys.ToList();
        sb.AppendLine("metric," + string.Join(",", pols.Select(p => Q(PolicyInfo.Label(p)))));
        foreach (var m in Metrics)
            sb.AppendLine(Q(m.Label) + "," + string.Join(",", pols.Select(p => m.Get(r.ByPolicy[p]).ToString("0.###", Inv))));
        sb.AppendLine();
        sb.AppendLine("room," + string.Join(",", pols.Select(p => Q(PolicyInfo.Short(p) + " utilization"))));
        for (int i = 0; i < r.RoomIds.Length; i++)
            sb.AppendLine(r.RoomIds[i] + "," + string.Join(",", pols.Select(p => r.ByPolicy[p].RoomUtil[i].ToString("0.###", Inv))));
        return sb.ToString();
    }

    public static string SummaryMarkdown(RunResult r)
    {
        var sb = new StringBuilder();
        var pols = r.ByPolicy.Keys.ToList();
        sb.AppendLine($"### {r.ScenarioName} ({r.Days} simulated days, same days for every policy, PLACEHOLDER data)");
        sb.AppendLine();
        sb.AppendLine("| Metric | " + string.Join(" | ", pols.Select(PolicyInfo.Label)) + " |");
        sb.AppendLine("|---|" + string.Concat(pols.Select(_ => "---|")));
        foreach (var m in Metrics)
            sb.AppendLine($"| {m.Label} | " + string.Join(" | ", pols.Select(p => Fmt(m.Get(r.ByPolicy[p]), m.Format))) + " |");
        return sb.ToString();
    }

    public static string InvestmentsCsv(InvestmentResult r)
    {
        var sb = new StringBuilder("investment,upfront_cost,yearly_cost,visits_per_day_change,p90_wait_change_min,wait_hours_saved_per_day,last_out_change_min,yearly_value,yearly_net\n");
        foreach (var x in r.Rows)
            sb.AppendLine(string.Join(",", Q(x.Name), N(x.Upfront), N(x.YearlyCost), N(x.VisitsPerDayChange), N(x.P90WaitChange),
                N(x.WaitHoursSavedPerDay), N(x.LastOutChange), N(x.YearlyValue), N(x.YearlyNet)));
        return sb.ToString();
    }

    public static string InvestmentsMarkdown(InvestmentResult r)
    {
        var b = r.Baseline;
        var sb = new StringBuilder();
        sb.AppendLine($"### Investment ranking (policy: {PolicyInfo.Label(r.Policy)}, {r.Days} simulated days each)");
        sb.AppendLine();
        sb.AppendLine($"Baseline: p90 wait for a room {b.WaitRoomP90:F0} min, {b.Visits:F0} visits/day, last patient out {b.LastOutAfterClose:F0} min after close. PLACEHOLDER costs and values.");
        sb.AppendLine();
        sb.AppendLine("| Investment | Upfront $ | Yearly cost $ | Visits/day | p90 wait (min) | Last out (min) | Yearly value $ | Yearly net $ |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (var x in r.Rows)
            sb.AppendLine($"| {x.Name} | {x.Upfront.ToString("N0", Inv)} | {x.YearlyCost.ToString("N0", Inv)} | {S(x.VisitsPerDayChange)} | " +
                          $"{S(x.P90WaitChange)} | {S(x.LastOutChange)} | {x.YearlyValue.ToString("N0", Inv)} | {x.YearlyNet.ToString("N0", Inv)} |");
        return sb.ToString();
    }

    public static string S(double v, int dec = 1)
    {
        double r = Math.Round(v, dec);
        if (r == 0) return (0.0).ToString("F" + dec, Inv);
        return (r > 0 ? "+" : "\u2212") + Math.Abs(r).ToString("F" + dec, Inv);
    }

    static string N(double v) => v.ToString("0.##", Inv);
    static string Q(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
}
