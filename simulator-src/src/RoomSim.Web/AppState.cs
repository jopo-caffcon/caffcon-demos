using RoomSim.Core;

namespace RoomSim.Web;

/// <summary>Holds the current settings and the latest results, shared by every tab.</summary>
public sealed class AppState
{
    public SimConfig Config { get; private set; } = Presets.Baseline();
    public string ScenarioName { get; private set; } = Presets.Scenarios[0].Name;
    /// <summary>Key of the preset last loaded; null once settings are edited or pasted.</summary>
    public string? ScenarioKey { get; private set; } = Presets.Scenarios[0].Key;
    /// <summary>Minute the time-lapse should jump to on its next build (set when a scenario is opened to watch).</summary>
    public int? PendingFocus { get; set; } = Presets.Scenarios[0].Focus;
    public string Tab { get; private set; } = "timelapse";
    public void GoTo(string tab) { Tab = tab; Changed?.Invoke(); }
    public Presets.Scenario? Scenario => ScenarioKey == null ? null : Presets.Scenarios.FirstOrDefault(s => s.Key == ScenarioKey);
    public Dictionary<string, RunResult>? ScenarioMatrix; public int ScenarioMatrixDays;
    public int SettingsVersion { get; private set; }
    public event Action? Changed;

    public RunResult? Report; public int ReportVersion = -1;
    public InvestmentResult? Invest; public int InvestVersion = -1;
    public List<FrontierPoint>? Frontier; public int FrontierVersion = -1; public List<Policy> FrontierPolicies = new();

    public Dictionary<string, List<RoomsPoint>>? RoomsSets; public int RoomsLimit = 30; public int RoomsVersion = -1; public int RoomsUtil = 60, RoomsProviders, RoomsExtra;
    public Dictionary<string, List<ThresholdPoint>>? ThresholdSets; public int ThresholdLimit = 30; public int ThresholdVersion = -1;

    public bool Busy { get; set; }

    public void LoadScenario(string key)
    {
        var s = Presets.Scenarios.First(x => x.Key == key);
        var cfg = Presets.Baseline();
        s.Apply(cfg);
        Config = cfg;
        ScenarioName = s.Name; ScenarioKey = s.Key;
        Touch();
    }

    public void Replace(SimConfig cfg, string name)
    {
        Config = cfg; ScenarioName = name; ScenarioKey = null; Touch();
    }

    /// <summary>Call after any settings edit so results are marked out of date.</summary>
    public void Touch(bool edited = false)
    {
        if (edited && !ScenarioName.EndsWith(" (edited)")) { ScenarioName += " (edited)"; ScenarioKey = null; }
        SettingsVersion++;
        Changed?.Invoke();
    }

    public static readonly string[] TeamColors = { "#257de0", "#f47230", "#00b894", "#f2a600", "#ee7fac", "#6a4ce2", "#008a17", "#ec4647" };
    public static string TeamColor(int i) => TeamColors[i % TeamColors.Length];

    public static string PolicyColor(Policy p) => p switch
    {
        Policy.Dedicated => "#257de0",
        Policy.StaticPriority => "#f47230",
        Policy.Scored => "#f2a600",
        _ => "#00b894",
    };

    public static string Clock(int minuteOfDay)
    {
        int h = minuteOfDay / 60, m = minuteOfDay % 60;
        string ap = h >= 12 ? "pm" : "am";
        int h12 = h % 12 == 0 ? 12 : h % 12;
        return $"{h12}:{m:00} {ap}";
    }

    public static string HourLabel(int hour)
    {
        int h12 = hour % 12 == 0 ? 12 : hour % 12;
        return h12 + (hour >= 12 ? "p" : "a");
    }

    public static string Money(double v) => (v < 0 ? "−$" : "$") + Math.Abs(v).ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>Value formatters for chart tooltips and axes.</summary>
public static class Fmt
{
    public static string Rooms0(double v) => v.ToString("0") + " rooms";
    public static string Rooms1(double v) => v.ToString("0.0") + " rooms";
    public static string Min0(double v) => v.ToString("0") + " min";
    public static string Pct0(double v) => v.ToString("0") + "%";
    public static string Num0(double v) => v.ToString("0");
    public static string ClockAt(double minute) => AppState.Clock((int)Math.Round(minute));
}
