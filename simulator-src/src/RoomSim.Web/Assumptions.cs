using RoomSim.Core;

namespace RoomSim.Web;

/// <summary>The three assumption sets used to turn one model run into a range (Staffing and Rooms needed tabs).</summary>
public sealed record Assumption(string Name, string What, string Color, bool Dashed, Action<SimConfig> Apply)
{
    public static readonly Assumption[] Sets =
    {
        new("Good days", "Visits run 0.9 to 1.05 times their usual length; 10% of patients late; providers pulled away on 15% of days.", "#00b894", true, c =>
        {
            c.DayVariation.OverrunMin = 0.9; c.DayVariation.OverrunMax = 1.05; c.DayVariation.LateProb = 0.10; c.DayVariation.PulledAwayProb = 0.15;
        }),
        new("As set", "The current Settings, unchanged.", "#257de0", false, _ => { }),
        new("Rough days", "Visits run 1.0 to 1.4 times their usual length; 35% of patients late by about 18 min; providers pulled away on 60% of days for 20 to 60 min.", "#f47230", true, c =>
        {
            c.DayVariation.LateProb = 0.35; c.DayVariation.LateMean = 18; c.DayVariation.OverrunMin = 1.0; c.DayVariation.OverrunMax = 1.4;
            c.DayVariation.PulledAwayProb = 0.6; c.DayVariation.PulledAwayMinMinutes = 20; c.DayVariation.PulledAwayMaxMinutes = 60;
        }),
    };
}
