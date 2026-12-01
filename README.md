# Schedule I: Bums

A MelonLoader mod for **Schedule I**. Down-on-their-luck townspeople sometimes wander Hyland Point. Give one **$100
and a trash grabber** and they'll pick up litter around their part of town, splitting the recycling money with you.

## How it plays

- **Meeting bums:** every few minutes there's a chance a bum turns up near you (ragged clothes, a name like Rusty or
  Tin Can Tom). Unhired bums wander for a while, then walk off and disappear.
- **Hiring:** look at a bum and press **E** to talk. Hiring takes $100 cash and a trash grabber from your hotbar.
- **Working:** a hired bum keeps to the part of town (region) where you met them.
  - Near you, they walk to litter they can reach, crouch to pick it up, and it's removed from the world.
  - Away from you, they're simulated: every minute each one removes a few real pieces of trash from their region.
- **Turf:** bums don't like sharing. Two hired bums in the same part of town fight when they run into each other:
  near you, when one comes within `NoticeDistance` (15 m) of the other they walk up and trade blows; away from you,
  they cross paths now and then (`OffscreenFightChance`, 2% a minute per pair). So several bums in one area can pay,
  but it's a gamble. The incumbent wins 60% of the time; the loser drops in a ragdoll and is out cold until
  the next morning (7:00), like any knocked-out townsperson: no work, no fights, "Zzz" in the Bum Tracker. Then they
  get up and carry on. Away from
  you, you get a phone notification.
- **Money:** each piece earns its in-game recycling value. Your share (50% by default) is paid into your bank as a
  "Bum recycling" transaction every few minutes.
- **Talking to a hired bum** shows what they've collected and earned you, and lets you **send them to another part of
  town** (any region you've unlocked) or **let them go**.
- **Bum Tracker app:** a phone app listing your hired bums, the part of town each is working in, how much
  they've collected, which are near you, and "Zzz" for any sleeping off a turf fight.
- **Saving:** hired bums are saved per save in `UserData\Bums\Saves\`, written only when the game saves, so reloading
  without saving puts the bums and the world back together.

## Settings (`UserData\Bums.json`, created on first run)

| Setting | Default | Meaning |
|---|---|---|
| `HireCost` | 100 | Cash needed to hire |
| `PlayerShare` | 0.5 | Your share of recycling revenue |
| `RevenueMultiplier` | 1 | Multiplies each item's recycling value |
| `MaxHired` | 10 | Most bums you can employ |
| `SpawnCheckMinutes` / `SpawnChance` | 4 / 0.4 | How often, and how likely, a wandering bum appears |
| `WanderMinutes` | 12 | How long an unhired bum hangs around |
| `SimIntervalSeconds` / `SimMaxItemsPerInterval` | 60 / 3 | Off-screen collecting rate |
| `PayoutMinutes` | 3 | How often your share is paid |
| `ShowDistance` | 70 | Hired bums appear and work on screen within this many metres |
| `WanderSpeed` / `WorkSpeed` | 1.5 / 1.85 | Walking pace (m/s) unhired / hired |
| `NoticeDistance` | 15 | Bums sharing a part of town fight when this close (m) |
| `OffscreenFightChance` | 0.02 | Chance per minute that a pair sharing a part of town meets away from you |

**F7** spawns a wandering bum next to you (for testing). **F6** writes everything on the nearest bum (and anything shown just above their head) to the log.

## Building

Requires Schedule I with MelonLoader 0.7.x (game started once) and the .NET SDK. If the game isn't at
`D:\SteamLibrary\steamapps\common\Schedule I`, change `GameDir` in `Bums.csproj`.

```bash
dotnet build -c Release
```

The build copies `Bums.dll` into the game's `Mods` folder (moving a locked old copy to `ModsOld` if the game is running).

## How it works

- No Harmony hooks on game code: everything is polled from the mod's own update.
- A bum's body is a copy of a random townsperson's avatar with the NPC's AI, networking and animation scripts removed
  before they run, re-dressed in a seeded ragged outfit, and moved by a `NavMeshAgent` on a root at its feet. The mod
  drives the walk animation itself, using a walk value measured from real NPCs walking nearby.
- Litter targets are only chosen if pathfinding finds a complete route; a bum gives up on a piece after 4 seconds
  without progress and roams further when nothing is reachable.
- `MelonLoader\Latest.log` gets `[trace]` lines for notable actions, for diagnosing problems.

## Files

`Mod.cs` (entry point), `Store.cs` (settings and per-save data), `BumManager.cs` (spawning, behaviour, simulation,
money), `BumAvatar.cs` (bodies, outfits, walking, animation), `BumUI.cs` (talk prompt and window), `Fights.cs` (turf fights), `TrackerApp.cs` (Bum Tracker phone app), `Regions.cs` (map
regions), `GameClock.cs` (in-game time).
