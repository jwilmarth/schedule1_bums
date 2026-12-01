using System;
using System.Collections.Generic;
using System.Linq;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Map;
using UnityEngine;
using UnityEngine.AI;
using GameMap = Il2CppScheduleOne.Map.Map;

namespace Bums
{
    /// <summary>The six parts of Hyland Point (Northtown, Westville, Downtown, Docks, Suburbia, Uptown), via the game's map.</summary>
    public static class Regions
    {
        static GameMap MapInstance { get { try { return Singleton<GameMap>.Instance; } catch { return null; } } }

        public static EMapRegion? At(Vector3 position)
        {
            try { var m = MapInstance; return m != null ? m.GetRegionFromPosition(position) : null; }
            catch { return null; }
        }

        public static EMapRegion? Parse(string name) =>
            name != null && Enum.TryParse<EMapRegion>(name, out var r) ? r : null;

        public static string Name(EMapRegion r)
        {
            try
            {
                var d = MapInstance?.GetRegionData(r);
                if (d != null && !string.IsNullOrEmpty(d.Name)) return d.Name;
            }
            catch { }
            return r.ToString();
        }

        public static string Name(string region) => Parse(region) is EMapRegion r ? Name(r) : "around town";

        /// <summary>Regions the player has unlocked (all of them if the map isn't available).</summary>
        public static List<EMapRegion> Unlocked()
        {
            try
            {
                var list = MapInstance?.GetUnlockedRegions();
                if (list != null && list.Count > 0)
                {
                    var res = new List<EMapRegion>();
                    for (int i = 0; i < list.Count; i++) res.Add(list[i]);
                    return res;
                }
            }
            catch { }
            return Enum.GetValues(typeof(EMapRegion)).Cast<EMapRegion>().ToList();
        }

        /// <summary>A walkable spot somewhere in a region: one of its delivery locations, else null.</summary>
        public static Vector3? PointIn(EMapRegion region)
        {
            try
            {
                var locs = MapInstance?.GetRegionData(region)?.RegionDeliveryLocations;
                if (locs != null && locs.Length > 0)
                {
                    for (int tries = 0; tries < 6; tries++)
                    {
                        var loc = locs[UnityEngine.Random.Range(0, locs.Length)];
                        if (loc == null) continue;
                        if (NavMesh.SamplePosition(loc.transform.position, out var hit, 10f, NavMesh.AllAreas) && hit.position.y > loc.transform.position.y - 2.5f) return hit.position;
                    }
                }
            }
            catch { }
            return null;
        }
    }
}
