# Exam room simulator (prototype)

C# / .NET 10 / Blazor WebAssembly. Simulates clinic days for a 20-exam-room ambulatory clinic and compares
room assignment policies. Ported from the earlier Python prototype (`roomsim.py`); no Python is used.

**Every number in the default settings is a placeholder.** Team names (A to E), room equipment, provider
counts, visit lengths, lateness, no-show and emergency rates, costs and dollar values are invented for
testing. Results show that the tool works; they are not findings about Nemours until real data replaces them.

## What is in it
| Project | What it does |
|---|---|
| `src/RoomSim.Core` | The engine: config model, day generator, minute-by-minute simulator, 4 policies, multi-day runner, investment ranking ("bang for buck"), staffing frontier (reported as a range across three assumption sets, not one number), CSV/Markdown reports |
| `src/RoomSim.Web` | Blazor WebAssembly app: time-lapse floor map (two policies side by side), reports, bang for buck, staffing, settings, how it works |
| `src/RoomSim.Cli` | Command-line runner for the same engine |
| `tests/RoomSim.Tests` | xUnit checks: determinism, no double-booked rooms, no equipment mismatches, utilization definition, common random numbers |

## Run it
Needs the .NET 10 SDK (https://dotnet.microsoft.com/download).
```
dotnet run --project src/RoomSim.Web                      # opens the app on a local port (see console output)
dotnet run --project src/RoomSim.Cli -- run --days 100    # policy comparison table
dotnet run --project src/RoomSim.Cli -- run --days 100 --scenario rough_day
dotnet run --project src/RoomSim.Cli -- invest --days 60  # rank small investments by yearly net value
dotnet run --project src/RoomSim.Cli -- frontier --days 40 --max-extra 6
dotnet run --project src/RoomSim.Cli -- export-config > my-clinic.json   # edit, then add --config my-clinic.json
dotnet test
tools/publish-static.sh site                              # static files for any web host (folder "fw" instead of "_framework")
```
Scenarios (`--scenario`): the six demo situations `typical` (Typical morning), `walkin_surge`, `provider_late`, `room_out`, `no_show`, `proc_full` (names match the clickable prototype), plus what-ifs `rough_day`, `hire_two`, `equip_r9`, `c_standard_first`.

## Definitions
- **Room utilization** = minutes a patient is in the room ÷ scheduled clinic minutes (open to close, lunch and
  closed time excluded). Measured baseline about 40% (sensor data); target 60–70%.
- **Wait for a room** runs from the later of arrival and appointment time until roomed.
- Policies: team-owned rooms only; magnet board today (fixed order: own rooms, then nearest to team desk);
  recommender v1 (scored: preference, proximity, clustering, scarce-equipment and room-hoarding penalties);
  recommender v2 (v1 plus a penalty for taking a special room an upcoming visit will need).

## Modeling notes
- All policies run on the same generated days. Each provider and each team's walk-ins draw from their own
  random stream, so adding a provider or changing a room leaves everyone else's day identical.
- A patient who needs a large room is only generated when some room has everything the visit needs plus "large".
- Not modeled yet: MA/nurse staffing limits, walking time, room moves, patients leaving without being seen,
  provider session start/end times.
