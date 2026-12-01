using System;
using System.Collections.Generic;
using System.Linq;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Money;
using Il2CppScheduleOne.ObjectScripts.WateringCan;
using Il2CppScheduleOne.PlayerScripts;
using Il2CppScheduleOne.Trash;
using UnityEngine;

namespace Bums
{
    /// <summary>A bum that's currently in the world (hired or just wandering).</summary>
    public class BumActor
    {
        public string Name;
        public int Seed;
        public string SourceNpc;
        public HiredBum Hired;              // null = not hired yet (a wanderer)
        public BumAvatar.Body Body;
        public float LeaveAt;               // wanderers wander off at this time
        public TrashItem Target;
        public float PickupDoneAt = -1f;    // while picking up trash
        public float NextDecisionAt;
        public Vector3 TargetPoint;          // walkable spot by the litter they're heading for
        public Vector3 ProgressPos;          // where they were when they last made progress towards it
        public float ProgressAt;
        public bool Talking;                // frozen while the player talks to them
        public string Region;               // part of town they keep to (EMapRegion name)
        public bool SendAwayAfterTalk;      // sent to another part of town: walk off when the talk ends
        public bool Leaving;                // unhired and their time's up: walking away to disappear
        public float LeaveDeadline;
        public bool KnockedOut;             // lost a turf fight: lying out cold, then gone
        public float KnockedOutUntil;
        public float NextHeightCheck;       // roof check
        public float NextRouteAt;           // fights: when to re-route towards the other bum
        public float KoCheckAt = -1f;       // when to check the ragdoll actually dropped them

        public bool Alive => Body?.Root != null;
        public Vector3 Position => Body.Root.transform.position;
    }

    public static class BumManager
    {
        public static readonly List<BumActor> Actors = new();
        static readonly System.Random Rng = new();
        static float _nextSpawnCheck, _nextSim, _nextPayout;

        static readonly string[] Names =
        {
            "Rusty", "Pickles", "Tin Can Tom", "Gravel Gary", "Old Mo", "Sully", "Dumpster Dave", "Patches", "Scraps",
            "Lou", "Big Earl", "Skeeter", "Nickels", "Boots", "Cardboard Carl", "Murph", "Shaky Pete", "Grits",
            "Whistlin' Walt", "Doc", "Penny", "Rags", "Mumbles", "Lucky", "Hank the Tank", "Bottlecap Betty",
        };

        /// <summary>A name no hired or visible bum already has (two "Lou"s made fight notices read "Lou knocked out Lou").</summary>
        static string NewName()
        {
            var used = new HashSet<string>(Actors.Select(x => x.Name));
            if (Store.Data != null) foreach (var h in Store.Data.Hired) used.Add(h.Name);
            var free = Names.Where(n => !used.Contains(n)).ToList();
            if (free.Count > 0) return free[Rng.Next(free.Count)];
            for (int k = 2; ; k++)
            {
                var n = $"{Names[Rng.Next(Names.Length)]} the {(k == 2 ? "Second" : k == 3 ? "Third" : k + "th")}";
                if (!used.Contains(n)) return n;
            }
        }

        static Vector3? PlayerPos()
        {
            try { var m = PlayerSingleton<PlayerMovement>.Instance; return m != null ? m.transform.position : null; }
            catch { return null; }
        }

        public static void OnSaveChanged()
        {
            foreach (var a in Actors) Despawn(a, false);
            BumAvatar.ClearCache();
            Actors.Clear();
            Fights.Reset();
            float now = Time.unscaledTime;
            _nextSpawnCheck = now + 60f;                 // give the world a minute to settle
            _nextSim = now + Mod.Settings.SimIntervalSeconds;
            _nextPayout = now + Mod.Settings.PayoutMinutes * 60f;
        }

        public static void Update()
        {
            if (Store.Data == null) return;
            var pp = PlayerPos();
            if (pp == null) return;
            var player = pp.Value;
            var s = Mod.Settings;
            float now = Time.unscaledTime;

            WalkCalibration.Update(player, BumAvatar.CachedNpcs);

            // Hired bums: show the ones near you, simulate the rest.
            foreach (var hb in Store.Data.Hired)
            {
                var actor = Actors.FirstOrDefault(a => a.Hired == hb);
                var pos = new Vector3(hb.X, hb.Y, hb.Z);
                if (hb.Region == null) { hb.Region = Regions.At(pos)?.ToString(); if (hb.Region != null) Store.MarkDirty(); }
                if (actor == null && (pos - player).sqrMagnitude < s.ShowDistance * s.ShowDistance)
                {
                    // Saved somewhere underground (the sewer) or up on a roof (ladders): bring them back to street level.
                    if (pos.y < player.y - 4f || BumAvatar.IsUpHigh(pos))
                    {
                        var zone = Regions.Parse(hb.Region);
                        var up = zone != null ? Regions.PointIn(zone.Value) : BumAvatar.RandomPoint(player, 20f, 40f);
                        if (up != null) { Mod.Log.Msg($"{hb.Name} was below ground or up on a roof; moving them to street level"); pos = up.Value; hb.X = pos.x; hb.Y = pos.y; hb.Z = pos.z; Store.MarkDirty(); }
                    }
                    var shown = Spawn(hb.Name, hb.Seed, hb.SourceNpc, pos, hb);
                    if (shown != null && hb.IsOutCold()) Fights.LayOut(shown); // still sleeping off a fight
                }
                else if (actor != null && actor.Alive && (actor.Position - player).sqrMagnitude > (s.ShowDistance + 30f) * (s.ShowDistance + 30f))
                {
                    Despawn(actor, true);
                    Actors.Remove(actor);
                }
            }

            // Now and then a wandering (unhired) bum turns up near you.
            if (now >= _nextSpawnCheck)
            {
                _nextSpawnCheck = now + s.SpawnCheckMinutes * 60f;
                bool haveWanderer = Actors.Any(a => a.Hired == null);
                if (!haveWanderer && Store.Data.Hired.Count < s.MaxHired && Rng.NextDouble() < s.SpawnChance)
                {
                    var spot = BumAvatar.RandomPoint(player, 25f, 45f);
                    if (spot != null)
                    {
                        var a = Spawn(NewName(), Rng.Next(1, int.MaxValue), null, spot.Value, null);
                        if (a != null) { a.LeaveAt = now + s.WanderMinutes * 60f; Mod.Log.Msg($"A bum named {a.Name} is wandering nearby"); }
                    }
                }
            }

            // Run the bums that are in the world.
            for (int i = Actors.Count - 1; i >= 0; i--)
            {
                var a = Actors[i];
                if (!a.Alive) { Actors.RemoveAt(i); continue; }
                if (a.KnockedOut)
                {
                    if (a.KoCheckAt > 0 && now >= a.KoCheckAt) Fights.CheckFallen(a);
                    // Lies where they fell, asleep. Gone when you leave the area; a hired bum whose time is up gets back
                    // up out of sight (removed here, then shown again standing by the hired-bum loop above).
                    float far = s.ShowDistance + 30f;
                    bool away = (a.Position - player).sqrMagnitude > far * far;
                    bool awake = a.Hired != null && !a.Hired.IsOutCold() && !OnScreen(a.Position + Vector3.up * 0.3f);
                    bool stale = a.Hired == null && now > a.KnockedOutUntil + 600f;
                    if (away || awake || stale)
                    {
                        if (awake) Mod.Trace($"bum {a.Name} came round");
                        Despawn(a, a.Hired != null);
                        Actors.RemoveAt(i);
                    }
                    continue;
                }
                if (Fights.IsFighting(a)) { BumAvatar.Animate(a.Body); continue; }
                if (a.Hired == null && !a.Talking && ShouldVanish(a, player, now))
                {
                    Despawn(a, false);
                    Actors.RemoveAt(i);
                    continue;
                }
                Tick(a, player, now);
            }

            // Only one bum per part of town: rivals fight it out.
            Fights.Update(player, now);

            // Off-screen work for hired bums that aren't shown.
            if (now >= _nextSim)
            {
                _nextSim = now + s.SimIntervalSeconds;
                Simulate(player);
            }

            if (now >= _nextPayout)
            {
                _nextPayout = now + s.PayoutMinutes * 60f;
                PayOut(false);
            }
        }

        /// <summary>
        /// Unhired bums don't stick around: when their time's up they walk away from you and disappear once out of
        /// view, 45 m away or 30 s later. If you get more than 120 m away they disappear at once.
        /// </summary>
        static bool ShouldVanish(BumActor a, Vector3 player, float now)
        {
            float d2 = (a.Position - player).sqrMagnitude;
            if (d2 > 120f * 120f) return true;
            if (now < a.LeaveAt) return false;
            if (!a.Leaving)
            {
                a.Leaving = true;
                a.LeaveDeadline = now + 30f;
                var away = a.Position - player; away.y = 0;
                if (away.sqrMagnitude < 0.01f) away = Vector3.forward;
                var goal = BumAvatar.RandomPoint(a.Position + away.normalized * 35f, 0f, 8f);
                try { if (goal != null && a.Body.Agent != null && a.Body.Agent.isOnNavMesh) BumAvatar.Go(a.Body.Agent, goal.Value); } catch { }
                Mod.Trace($"bum {a.Name} is wandering off");
                return false;
            }
            return d2 > 45f * 45f || now > a.LeaveDeadline || !OnScreen(a.Position + Vector3.up);
        }

        static bool OnScreen(Vector3 p)
        {
            try
            {
                var cam = PlayerSingleton<PlayerCamera>.Instance?.Camera;
                if (cam == null) return true;
                var v = cam.WorldToViewportPoint(p);
                return v.z > 0 && v.x > -0.05f && v.x < 1.05f && v.y > -0.05f && v.y < 1.05f;
            }
            catch { return true; }
        }

        // ---------------------------------------------------------------- spawning

        static BumActor Spawn(string name, int seed, string sourceId, Vector3 pos, HiredBum hired)
        {
            try
            {
                var src = BumAvatar.PickSource(new System.Random(seed), sourceId);
                if (src == null) return null;
                Mod.Trace($"spawning bum {name}");
                var body = BumAvatar.Create(src, seed, pos);
                var a = new BumActor { Name = name, Seed = seed, SourceNpc = BumAvatar.Id(src), Hired = hired, Body = body };
                // Their zone: a hired bum's assigned region, or wherever a wanderer first turns up.
                a.Region = hired?.Region ?? Regions.At(pos)?.ToString();
                if (hired != null && hired.SourceNpc == null) { hired.SourceNpc = a.SourceNpc; Store.MarkDirty(); }
                Actors.Add(a);
                return a;
            }
            catch (Exception e)
            {
                Mod.Log.Error($"Could not spawn bum {name}: {e.Message}");
                return null;
            }
        }

        static void Despawn(BumActor a, bool remember)
        {
            try
            {
                if (remember && a.Hired != null && a.Alive)
                {
                    var p = a.Position;
                    a.Hired.X = p.x; a.Hired.Y = p.y; a.Hired.Z = p.z;
                    Store.MarkDirty();
                }
                if (a.Alive) { Mod.Trace($"removing bum {a.Name} from the world"); UnityEngine.Object.Destroy(a.Body.Root); }
            }
            catch { }
        }

        // ---------------------------------------------------------------- on-screen behaviour

        static void Tick(BumActor a, Vector3 player, float now)
        {
            var agent = a.Body.Agent;
            BumAvatar.Animate(a.Body);
            if (agent == null || !agent.isOnNavMesh) return;

            // Up on a roof somehow (a ladder)? Every 10 s check, and when you're not looking put them back on the street.
            if (now >= a.NextHeightCheck)
            {
                a.NextHeightCheck = now + 10f;
                if (BumAvatar.IsUpHigh(a.Position) && !OnScreen(a.Position + Vector3.up))
                {
                    var down = RandomPointInZone(a, 5f, 30f) ?? BumAvatar.RandomPoint(a.Position, 5f, 30f);
                    if (down != null) { agent.Warp(down.Value); a.Target = null; a.NextDecisionAt = 0; Mod.Trace($"bum {a.Name} brought down from a roof"); }
                }
            }

            // Reached a manhole (an off-mesh link down to the sewer): don't go down; pick something else to do.
            if (agent.isOnOffMeshLink)
            {
                if (a.Target != null) MarkUnreachable(a.Target, now);
                a.Target = null;
                try { agent.Warp(agent.currentOffMeshLinkData.startPos); } catch { } // step off the link, or they stay stuck on it
                agent.ResetPath();
                a.NextDecisionAt = 0;
                Mod.Trace($"bum {a.Name} turned away from a manhole");
            }

            if (a.Talking)
            {
                agent.isStopped = true;
                var look = player - a.Position; look.y = 0;
                if (look.sqrMagnitude > 0.01f) a.Body.Root.transform.rotation = Quaternion.Slerp(a.Body.Root.transform.rotation, Quaternion.LookRotation(look), 0.1f);
                return;
            }
            agent.isStopped = false;
            agent.speed = Mathf.Clamp(a.Hired != null ? Mod.Settings.WorkSpeed : Mod.Settings.WanderSpeed, 0.2f, 3f);

            // Picking something up: crouch for a moment, then it's gone.
            a.Body.Crouch = a.PickupDoneAt >= 0;
            if (a.PickupDoneAt >= 0)
            {
                agent.isStopped = true;
                if (now < a.PickupDoneAt) return;
                a.PickupDoneAt = -1f;
                if (a.Target != null && a.Hired != null) Collect(a.Hired, a.Target);
                a.Target = null;
                a.NextDecisionAt = now + 1f;
                return;
            }

            if (a.Hired != null)
            {
                // Unity reports a destroyed object as == null (e.g. someone else picked it up).
                if (a.Target is object && (a.Target == null || a.Target.WasCollected)) a.Target = null;
                if (a.Target == null && now >= a.NextDecisionAt)
                {
                    a.Target = NearestReachableTrash(agent, a.Position, 18f, player, Regions.Parse(a.Region), now, out var spot);
                    if (a.Target != null)
                    {
                        a.TargetPoint = spot;
                        BumAvatar.Go(agent, spot);
                        a.ProgressPos = a.Position; a.ProgressAt = now;
                    }
                    else
                    {
                        // Nothing reachable nearby: roam further through their zone and look again on the way.
                        // (Only pushing the next decision back here left them standing still forever, because the
                        // wander step below also waits for it.)
                        var roam = RandomPointInZone(a, 8f, 25f);
                        if (roam != null) BumAvatar.Go(agent, roam.Value);
                        a.NextDecisionAt = now + UnityEngine.Random.Range(4f, 8f);
                    }
                }
                if (a.Target != null)
                {
                    if ((a.Target.transform.position - a.Position).sqrMagnitude < 1.4f * 1.4f ||
                        (a.TargetPoint - a.Position).sqrMagnitude < 0.6f * 0.6f)
                    {
                        a.PickupDoneAt = now + 1.6f;
                        return;
                    }
                    // Safety net: no real progress for 4 s (blocked, or the path was only partial) -> give up on it.
                    if ((a.Position - a.ProgressPos).sqrMagnitude > 0.5f * 0.5f) { a.ProgressPos = a.Position; a.ProgressAt = now; }
                    else if (now - a.ProgressAt > 4f)
                    {
                        MarkUnreachable(a.Target, now);
                        a.Target = null;
                        a.NextDecisionAt = now + 0.5f;
                    }
                    if (a.Target != null) return;
                }
            }

            if (a.Leaving) return; // heading off to disappear

            // Otherwise wander, with the odd pause.
            if (now >= a.NextDecisionAt && (!agent.hasPath || agent.remainingDistance < 0.8f))
            {
                a.NextDecisionAt = now + UnityEngine.Random.Range(3f, 9f);
                var p = RandomPointInZone(a, 4f, 16f);
                if (p != null) BumAvatar.Go(agent, p.Value);
            }
        }

        /// <summary>A wander spot inside the bum's zone (falls back to anywhere nearby, e.g. right at a border).</summary>
        static Vector3? RandomPointInZone(BumActor a, float min, float max)
        {
            var zone = Regions.Parse(a.Region);
            if (zone == null) return BumAvatar.RandomPoint(a.Position, min, max);
            for (int i = 0; i < 6; i++)
            {
                var p = BumAvatar.RandomPoint(a.Position, min, max);
                if (p != null && Regions.At(p.Value) == zone) return p;
            }
            return Regions.At(a.Position) == zone ? null : Regions.PointIn(zone.Value); // outside it: head back in
        }

        // Litter a bum couldn't get to (other side of a wall/fence), skipped for a minute.
        static readonly Dictionary<IntPtr, float> _unreachableUntil = new();
        static readonly UnityEngine.AI.NavMeshPath _path = new();

        static void MarkUnreachable(TrashItem t, float now)
        {
            try { if (t != null) _unreachableUntil[t.Pointer] = now + 60f; } catch { }
        }

        /// <summary>
        /// The nearest litter the bum can actually walk to: candidates are tried nearest-first, and one is only chosen
        /// if the pathfinding finds a complete route to a walkable spot right next to it.
        /// </summary>
        static TrashItem NearestReachableTrash(UnityEngine.AI.NavMeshAgent agent, Vector3 from, float radius, Vector3 player,
            Il2CppScheduleOne.Map.EMapRegion? zone, float now, out Vector3 spot)
        {
            spot = Vector3.zero;
            var tm = NetworkSingleton<TrashManager>.Instance;
            if (tm == null || tm._trashItems == null) return null;
            if (_unreachableUntil.Count > 200)
                foreach (var k in _unreachableUntil.Where(kv => kv.Value < now).Select(kv => kv.Key).ToList()) _unreachableUntil.Remove(k);

            var near = new List<(TrashItem t, float d)>();
            var items = tm._trashItems;
            for (int i = 0; i < items.Count; i++)
            {
                var t = items[i];
                if (t == null) continue;
                var p = t.transform.position;
                var d = (p - from).sqrMagnitude;
                if (d > radius * radius || (p - player).sqrMagnitude < 1.5f) continue;
                if (_unreachableUntil.TryGetValue(t.Pointer, out var until) && until > now) continue;
                near.Add((t, d));
            }
            foreach (var (t, _) in near.OrderBy(x => x.d).Take(6))
            {
                try
                {
                    if (t.IsBeingDragged()) continue;
                    var p = t.transform.position;
                    if (zone != null && Regions.At(p) != zone) continue;
                    if (!UnityEngine.AI.NavMesh.SamplePosition(p, out var hit, 1.2f, UnityEngine.AI.NavMesh.AllAreas)) { MarkUnreachable(t, now); continue; }
                    if (BumAvatar.WalkableTo(agent, hit.position, _path))
                    {
                        spot = hit.position;
                        return t;
                    }
                    MarkUnreachable(t, now);
                }
                catch { }
            }
            return null;
        }

        // ---------------------------------------------------------------- money

        static void Collect(HiredBum hb, TrashItem t)
        {
            try
            {
                if (t == null) return;
                float value = Mathf.Max(1, t.SellValue) * Mod.Settings.RevenueMultiplier;
                float share = value * Mathf.Clamp01(Mod.Settings.PlayerShare);
                hb.ItemsCollected++;
                hb.Revenue += value;
                hb.PlayerEarned += share;
                hb.Pending += share;
                t.DestroyTrash();
                Store.MarkDirty();
            }
            catch (Exception e) { Mod.Log.Warning($"Bum pickup failed: {e.Message}"); }
        }

        /// <summary>Off-screen: each hired bum not in view collects a few real pieces of trash from away from you.</summary>
        static void Simulate(Vector3 player)
        {
            var tm = NetworkSingleton<TrashManager>.Instance;
            if (tm == null || tm._trashItems == null || tm._trashItems.Count == 0) return;
            // Trash away from you, tagged with the part of town it's in (each bum only works their own zone).
            var away = new List<(TrashItem t, Il2CppScheduleOne.Map.EMapRegion? r)>();
            var items = tm._trashItems;
            for (int i = 0; i < items.Count; i++)
            {
                var t = items[i];
                if (t != null && (t.transform.position - player).sqrMagnitude > 60f * 60f) away.Add((t, Regions.At(t.transform.position)));
            }
            int total = 0;
            foreach (var hb in Store.Data.Hired)
            {
                if (Actors.Any(a => a.Hired == hb)) continue; // shown bums work for real
                if (hb.IsOutCold()) continue;                  // sleeping off a turf fight
                var zone = Regions.Parse(hb.Region);
                var mine = away.Where(x => zone == null || x.r == zone).ToList();
                int n = Rng.Next(0, Mod.Settings.SimMaxItemsPerInterval + 1);
                for (int k = 0; k < n && mine.Count > 0; k++)
                {
                    int idx = Rng.Next(mine.Count);
                    var t = mine[idx].t;
                    mine.RemoveAt(idx);
                    away.RemoveAll(x => x.t == t);
                    var p = t.transform.position; // they drift towards where they've been working
                    hb.X = Mathf.Lerp(hb.X, p.x, 0.3f); hb.Y = p.y; hb.Z = Mathf.Lerp(hb.Z, p.z, 0.3f);
                    Collect(hb, t);
                    total++;
                }
            }
            if (total > 0) Mod.Trace($"off-screen bums collected {total} piece(s) of trash");
        }

        /// <summary>Pay your share into your bank.</summary>
        public static void PayOut(bool force)
        {
            if (Store.Data == null) return;
            float pending = Store.Data.Hired.Sum(h => h.Pending);
            if (pending < (force ? 0.01f : 1f)) return;
            try
            {
                var mm = NetworkSingleton<MoneyManager>.Instance;
                if (mm == null) return;
                int n = Store.Data.Hired.Count(h => h.Pending > 0);
                mm.CreateOnlineTransaction("Bum recycling", (float)Math.Round(pending, 2), 1f, $"Your share from {n} bum(s)");
                foreach (var h in Store.Data.Hired) h.Pending = 0;
                Store.MarkDirty();
                Mod.Log.Msg($"Paid ${pending:0.00} of bum recycling money into your bank");
            }
            catch (Exception e) { Mod.Log.Warning($"Bum payout failed (will retry): {e.Message}"); }
        }

        // ---------------------------------------------------------------- hiring

        public static int HiredCount => Store.Data?.Hired.Count ?? 0;

        /// <summary>F7: spawn a wandering bum close by right now (for testing; replaces any current wanderer).</summary>
        public static void SpawnWandererNow()
        {
            if (Store.Data == null) return;
            var pp = PlayerPos();
            if (pp == null) return;
            foreach (var w in Actors.Where(a => a.Hired == null && !a.Talking).ToList()) { Despawn(w, false); Actors.Remove(w); }
            var spot = BumAvatar.RandomPoint(pp.Value, 4f, 8f);
            if (spot == null) { Mod.Log.Msg("No walkable spot near you for a bum"); return; }
            var a = Spawn(NewName(), Rng.Next(1, int.MaxValue), null, spot.Value, null);
            if (a != null) { a.LeaveAt = Time.unscaledTime + Mod.Settings.WanderMinutes * 60f; Mod.Log.Msg($"Spawned {a.Name} near you (F7)"); }
        }

        public static bool HasGrabber() => FindGrabberSlot() != null;

        static HotbarSlot FindGrabberSlot()
        {
            var inv = PlayerSingleton<PlayerInventory>.Instance;
            if (inv == null || inv.hotbarSlots == null) return null;
            for (int i = 0; i < inv.hotbarSlots.Count; i++)
            {
                var slot = inv.hotbarSlots[i];
                if (slot?.ItemInstance != null && slot.ItemInstance.TryCast<TrashGrabberInstance>() != null) return slot;
            }
            return null;
        }

        public static float Cash
        {
            get { try { return NetworkSingleton<MoneyManager>.Instance?.cashBalance ?? 0f; } catch { return 0f; } }
        }

        /// <returns>null on success, otherwise why not.</returns>
        public static string Hire(BumActor a)
        {
            var s = Mod.Settings;
            if (Store.Data == null) return "No save loaded.";
            if (a.Hired != null) return "Already working for you.";
            if (HiredCount >= s.MaxHired) return $"You already have {s.MaxHired} bums working for you.";
            if (Cash < s.HireCost) return $"You need ${s.HireCost:0} in cash.";
            var slot = FindGrabberSlot();
            if (slot == null) return "You need a trash grabber in your hotbar.";

            slot.ChangeQuantity(-1);
            NetworkSingleton<MoneyManager>.Instance.ChangeCashBalance(-s.HireCost, true, true);
            var p = a.Position;
            a.Hired = new HiredBum
            {
                Name = a.Name, Seed = a.Seed, SourceNpc = a.SourceNpc, X = p.x, Y = p.y, Z = p.z,
                Region = a.Region ?? Regions.At(p)?.ToString(),
                HiredOn = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
            };
            Store.Data.Hired.Add(a.Hired);
            a.Leaving = false; // in case they'd started wandering off
            Store.MarkDirty();
            Mod.Trace($"hired bum {a.Name}");
            Mod.Log.Msg($"Hired {a.Name}");
            return null;
        }

        /// <summary>Send a hired bum to work in another part of town. They walk off when the conversation ends.</summary>
        /// <returns>null on success, otherwise why not.</returns>
        public static string SendTo(BumActor a, Il2CppScheduleOne.Map.EMapRegion region)
        {
            if (a.Hired == null) return "They don't work for you.";
            var spot = Regions.PointIn(region);
            if (spot == null) return "\"Never heard of it... can't find a way there.\"";
            a.Hired.Region = region.ToString();
            a.Hired.X = spot.Value.x; a.Hired.Y = spot.Value.y; a.Hired.Z = spot.Value.z;
            a.Region = a.Hired.Region;
            a.SendAwayAfterTalk = true;
            Store.MarkDirty();
            Mod.Trace($"sent bum {a.Name} to {region}");
            return null;
        }

        /// <summary>The bum leaves this spot (after being sent elsewhere); they reappear in their new zone.</summary>
        public static void WalkOff(BumActor a)
        {
            Despawn(a, false);
            Actors.Remove(a);
        }

        public static void LetGo(BumActor a)
        {
            if (a.Hired == null || Store.Data == null) return;
            PayOut(true);
            Store.Data.Hired.Remove(a.Hired);
            a.Hired = null;
            a.LeaveAt = Time.unscaledTime + 20f; // wanders off soon after
            a.Leaving = false;
            Store.MarkDirty();
            Mod.Trace($"let bum {a.Name} go");
        }
    }
}
