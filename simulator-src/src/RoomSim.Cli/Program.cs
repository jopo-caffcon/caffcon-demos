using System.Diagnostics;
using RoomSim.Core;

// Command-line runner for the same engine the web app uses. Examples:
//   dotnet run --project src/RoomSim.Cli -- run --days 100
//   dotnet run --project src/RoomSim.Cli -- run --days 100 --scenario rough_day
//   dotnet run --project src/RoomSim.Cli -- invest --days 60
//   dotnet run --project src/RoomSim.Cli -- frontier --days 40 --max-extra 6
//   dotnet run --project src/RoomSim.Cli -- rooms --days 40 --max-close 10   (same patients, fewer rooms)
//   dotnet run --project src/RoomSim.Cli -- export-config > config.json   (edit, then --config config.json)
var cmd = args.Length > 0 ? args[0] : "run";
string? Opt(string name) { int i = Array.IndexOf(args, "--" + name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
int days = int.Parse(Opt("days") ?? (cmd == "run" ? "100" : "40"));
int seed = int.Parse(Opt("seed") ?? "1");
var cfg = Opt("config") is { } path ? SimConfig.FromJson(File.ReadAllText(path)) : Presets.Baseline();
var scenKey = Opt("scenario") ?? "typical";
var scen = Presets.Scenarios.FirstOrDefault(s => s.Key == scenKey) ?? throw new ArgumentException($"Unknown scenario '{scenKey}'. Known: {string.Join(", ", Presets.Scenarios.Select(s => s.Key))}");
scen.Apply(cfg);
var errs = cfg.Validate();
if (errs.Count > 0) { Console.Error.WriteLine(string.Join("\n", errs)); return 1; }
var sw = Stopwatch.StartNew();
switch (cmd)
{
    case "run":
        var r = Runner.RunMany(cfg, days, seed, PolicyInfo.All, scen.Name);
        Console.WriteLine(Reports.SummaryMarkdown(r));
        if (Opt("csv") is { } csv) File.WriteAllText(csv, Reports.SummaryCsv(r));
        break;
    case "invest":
        var pol = Enum.Parse<Policy>(Opt("policy") ?? cfg.Investment.Policy.ToString(), true);
        var inv = await Investments.RankAsync(cfg, days, seed, pol);
        Console.WriteLine(Reports.InvestmentsMarkdown(inv));
        if (Opt("csv") is { } icsv) File.WriteAllText(icsv, Reports.InvestmentsCsv(inv));
        break;
    case "frontier":
        var pts = await Investments.FrontierAsync(cfg, days, seed, int.Parse(Opt("max-extra") ?? "6"), PolicyInfo.All);
        Console.WriteLine("providers,added,policy,wait_room_p90,visits,room_util,last_out_after_close");
        foreach (var p in pts) Console.WriteLine($"{p.Providers},{p.Added},{p.Policy},{p.WaitRoomP90:F1},{p.Visits:F1},{p.RoomUtil:F3},{p.LastOutAfterClose:F1}");
        break;
    case "rooms":
        var rp = await RoomsNeeded.SweepAsync(cfg, days, seed, int.Parse(Opt("max-close") ?? "8"), new[] { Policy.StaticPriority, Policy.Lookahead });
        Console.WriteLine("rooms_open,closed,policy,wait_room_p90,visits,room_util,last_out_after_close,unfinished,exam_rooms,exam_p90,exam_util");
        foreach (var p in rp) Console.WriteLine($"{p.RoomsOpen},\"{p.Closed}\",{p.Policy},{p.WaitRoomP90:F1},{p.Visits:F1},{p.RoomUtil:F3},{p.LastOutAfterClose:F1},{p.Unfinished:F2},{p.ExamRoomsOpen},{p.WaitRoomP90Exam:F1},{p.RoomUtilExam:F3}");
        break;
    case "threshold":
        var tp = await ProviderRoomThreshold.SweepAsync(cfg, days, seed, int.Parse(Opt("max-extra") ?? "8"), int.Parse(Opt("max-add") ?? "4"),
            Enum.Parse<Policy>(Opt("policy") ?? "Lookahead", true), double.Parse(Opt("limit") ?? "30"));
        Console.WriteLine("providers,added,rooms_needed,or_fewer,room_util,wait_room_p90,rooms_added,standard_closed,same_mix_needed");
        foreach (var p in tp) Console.WriteLine($"{p.Providers},{p.Added},{(p.RoomsNeeded?.ToString() ?? "over")},{p.OrFewer},{p.RoomUtil:F3},{p.WaitRoomP90:F1},\"{string.Join("; ", p.RoomsAdded)}\",{p.StandardClosed},{p.SameMixNeeded?.ToString() ?? "over"}");
        break;
    case "satisfactory":
        double wl = double.Parse(Opt("wait") ?? "30"), ut = double.Parse(Opt("util") ?? "0.6");
        var sp = await Satisfactory.SweepAsync(cfg, days, seed, PolicyInfo.All, wl, ut);
        Console.WriteLine($"Targets: p90 wait <= {wl} min, utilization >= {ut:0%}");
        foreach (var sPol in PolicyInfo.All)
        {
            var w = Satisfactory.Window(sp, sPol, wl, ut, args.Contains("--exam-only"));
            Console.WriteLine($"{PolicyInfo.Short(sPol),-22} fewest {w.Floor?.ToString() ?? "over"} (util {w.UtilAtFloor:0%}, p90 {w.WaitAtFloor:0}), most {w.Ceiling?.ToString() ?? "-"}, satisfactory {(w.Satisfactory ? $"{w.Floor}-{w.Ceiling} rooms" : "no")}");
        }
        break;
    case "export-config":
        Console.WriteLine(cfg.ToJson());
        return 0;
    default:
        Console.Error.WriteLine("Commands: run | invest | frontier | rooms | threshold | satisfactory | export-config");
        return 1;
}
Console.Error.WriteLine($"({sw.Elapsed.TotalSeconds:F1}s)");
return 0;
