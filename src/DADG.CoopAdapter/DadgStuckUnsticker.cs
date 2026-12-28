using System;
using System.Reflection;
using System.Threading;
using GameInterface.Services.MobileParties.Extensions;
using Helpers;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;

namespace DADG.CoopAdapter
{
    /// <summary>
    /// Breaks DADG's settlement-gate navmesh-island deadlock: on the DADG map,
    /// many town gates sit on a face that is unreachable from the surrounding
    /// land island (or flagged invalid for Default navigation).  Both the player
    /// and AI villagers/patrols set _aiPathNotFound and freeze forever there.
    /// When a land party with a land target cannot find a path and is already
    /// within a few units of its target, move it to the nearest valid land face
    /// center and reset its path cache so AI can resume.
    /// </summary>
    internal static class DadgStuckUnsticker
    {
        private static int _installed;
        private static int _clientTicks;
        private static int _rescues;
        private static long _lastClientMs;
        private static long _lastServerMs;
        private static int _aiCursor;
        private static System.Collections.Generic.HashSet<int> _reachableIslands;
        private static object _reachableScene;

        internal static void Install()
        {
            if (Interlocked.Exchange(ref _installed, 1) != 0) return;
            SubModule.Log("DADG stuck unsticker: installed server=" + SubModule.IsServer);
        }

        internal static void Tick()
        {
            if (Volatile.Read(ref _installed) == 0 || Campaign.Current == null) return;
            long now = DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond;
            if (SubModule.IsServer) TickServer(now);
            else TickClient(now);
        }

        private static void TickClient(long now)
        {
            if (now - Interlocked.Read(ref _lastClientMs) < 500L) return;
            Interlocked.Exchange(ref _lastClientMs, now);
            MobileParty main = MobileParty.MainParty;
            if (main == null || !main.IsActive || main.CurrentSettlement != null) return;
            if (main.Party.MapEvent != null) return;
            int n = Interlocked.Increment(ref _clientTicks);
            if (!ReadBool(main, "_aiPathNotFound")) return;
            CampaignVec2 move = main.MoveTargetPoint;
            if (!move.IsOnLand || main.IsCurrentlyAtSea) return;
            CampaignVec2 pos = main.Position;
            float d = Distance(pos, move);
            if (d > 40f) return;
            CampaignVec2 safe = FindSafeLandPoint(move, pos);
            if (!safe.IsOnLand) return;
            if (Distance(pos, safe) < 0.5f) return;
            int r = Interlocked.Increment(ref _rescues);
            if (r <= 10 || r % 25 == 0)
                SubModule.Log("DADG stuck unsticker client#" + r);
            main.Position = safe;
            MobilePartyExtensions.ResetPath(main);
        }

        private static void TickServer(long now)
        {
            if (now - Interlocked.Read(ref _lastServerMs) < 1000L) return;
            Interlocked.Exchange(ref _lastServerMs, now);
            var parties = Campaign.Current.MobileParties;
            int count = parties == null ? 0 : parties.Count;
            if (count == 0) return;
            int batch = Math.Min(500, count);
            int cursor = Interlocked.Increment(ref _aiCursor);
            for (int i = 0; i < batch && i < count; i++)
            {
                MobileParty party;
                try { party = parties[(cursor + i) % count]; } catch { continue; }
                TryUnstickParty(party);
            }
        }

        private static void TryUnstickParty(MobileParty party)
        {
            if (party == null || !party.IsActive) return;
            if (party.CurrentSettlement != null || party.Party.MapEvent != null) return;
            if (party.IsCurrentlyAtSea || party.IsTargetingPort) return;
            if (!ReadBool(party, "_aiPathNotFound")) return;
            CampaignVec2 move = party.MoveTargetPoint;
            if (!move.IsOnLand) return;
            CampaignVec2 pos = party.Position;
            float d = Distance(pos, move);
            if (d > 40f) return;
            CampaignVec2 safe = FindSafeLandPoint(move, pos);
            if (!safe.IsOnLand || Distance(pos, safe) < 0.5f) return;
            bool isPlayer = party == MobileParty.MainParty
                || string.Equals(party.StringId, "Player", StringComparison.Ordinal)
                || MobilePartyExtensions.IsPlayerParty(party);
            int r = Interlocked.Increment(ref _rescues);
            if (r <= 10 || r % 25 == 0)
                SubModule.Log("DADG stuck unsticker server#" + r + " player=" + isPlayer);
            party.Position = safe;
            if (!IsUsable(move))
            {
                // The AI target itself sits on a water/invalid face; redirect it to
                // the reachable land face so pathfinding can succeed next tick.
                party.MoveTargetPoint = safe;
            }
            MobilePartyExtensions.ResetPath(party);
            if (isPlayer)
            {
                try
                {
                    object broker = typeof(TaleWorlds.Core.Game).Assembly.GetType("Common.Messaging.MessageBroker")?
                        .GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
                    if (broker != null)
                    {
                        Type patchType = FindType("GameInterface.Services.MobileParties.Data.PartyBehaviorChangeAttempted");
                        if (patchType != null)
                        {
                            object msg = Activator.CreateInstance(patchType, new object[] { party, true, false, false });
                            MethodInfo pub = broker.GetType().GetMethod("Publish", new[] { typeof(object), msg.GetType() });
                            pub?.Invoke(broker, new[] { party, msg });
                        }
                    }
                }
                catch (Exception ex)
                {
                    SubModule.Log("DADG stuck unsticker server broadcast failed: " + ex.GetType().Name);
                }
            }
        }

        private static CampaignVec2 FindSafeLandPoint(CampaignVec2 target, CampaignVec2 from)
        {
            // DADG settlement gates/rivers are ringed by navmesh faces that are invalid
            // for Default navigation.  Advance the party to the FURTHEST usable point
            // along its direction of travel (never backwards), so AI makes forward
            // progress instead of oscillating on a nearest-face-center behind it.
            float dx = target.X - from.X;
            float dy = target.Y - from.Y;
            float dist = Distance(from, target);
            if (dist > 0.01f && dist <= 40f)
            {
                float ux = dx / dist;
                float uy = dy / dist;
                float[] steps = new float[] { 8f, 6f, 4f, 3f, 2f, 1f, 0.5f };
                foreach (float s in steps)
                {
                    CampaignVec2 c = new CampaignVec2(new Vec2(from.X + ux * s, from.Y + uy * s), true);
                    if (IsUsable(c)) return c;
                }
            }
            if (IsUsable(target) && Distance(from, target) <= 15f) return target;
            try
            {
                int[] invalid = Campaign.Current == null || Campaign.Current.Models == null
                    ? new int[0] : Campaign.Current.Models.PartyNavigationModel
                        .GetInvalidTerrainTypesForNavigationType(MobileParty.NavigationType.Default);
                CampaignVec2 nearest = NavigationHelper.GetClosestNavMeshFaceCenterPositionForPosition(from, invalid);
                if (nearest.IsOnLand && IsUsable(nearest) && Distance(from, nearest) <= 15f)
                    return nearest;
            }
            catch { }
            CampaignVec2[] offsets = new CampaignVec2[]
            {
                new CampaignVec2(new Vec2(target.X + 2f, target.Y + 2f), true),
                new CampaignVec2(new Vec2(target.X - 2f, target.Y - 2f), true),
                new CampaignVec2(new Vec2(target.X + 4f, target.Y - 4f), true),
                new CampaignVec2(new Vec2(target.X - 4f, target.Y + 4f), true),
                new CampaignVec2(new Vec2(target.X + 6f, target.Y + 6f), true),
                new CampaignVec2(new Vec2(target.X - 6f, target.Y - 6f), true),
                new CampaignVec2(new Vec2(target.X + 8f, target.Y), true),
                new CampaignVec2(new Vec2(target.X - 8f, target.Y), true),
                new CampaignVec2(new Vec2(target.X, target.Y + 8f), true),
                new CampaignVec2(new Vec2(target.X, target.Y - 8f), true),
                from
            };
            foreach (CampaignVec2 c in offsets)
                if (IsUsable(c)) return c;
            return default(CampaignVec2);
        }

        internal static bool IsUsable(CampaignVec2 position)
        {
            try
            {
                if (!NavigationHelper.IsPositionValidForNavigationType(position, MobileParty.NavigationType.Default))
                    return false;
                var islands = ReachableIslands();
                if (islands.Count > 0)
                {
                    int island = IslandOf(position);
                    if (island < 0 || !islands.Contains(island)) return false;
                }
                return true;
            }
            catch (Exception) { return false; }
        }

        private static System.Collections.Generic.HashSet<int> ReachableIslands()
        {
            try
            {
                object scene = Campaign.Current.MapSceneWrapper;
                if (_reachableIslands != null && ReferenceEquals(scene, _reachableScene))
                    return _reachableIslands;
                var set = new System.Collections.Generic.HashSet<int>();
                foreach (Settlement s in Settlement.All)
                {
                    CampaignVec2 gate = s.GatePosition;
                    if (NavigationHelper.IsPositionValidForNavigationType(gate, MobileParty.NavigationType.Default))
                    {
                        int island = IslandOf(gate);
                        if (island >= 0) set.Add(island);
                    }
                }
                if (set.Count > 0)
                {
                    _reachableIslands = set;
                    _reachableScene = scene;
                }
                return set;
            }
            catch (Exception) { return new System.Collections.Generic.HashSet<int>(); }
        }

        private static int IslandOf(CampaignVec2 position)
        {
            try
            {
                object face = position.Face;
                if (face == null) return -1;
                Type ft = face.GetType();
                object v = ft.GetProperty("FaceIslandIndex",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(face);
                if (v == null)
                    v = ft.GetField("FaceIslandIndex",
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(face);
                return v == null ? -1 : Convert.ToInt32(v);
            }
            catch (Exception) { return -1; }
        }

        private static bool ReadBool(object target, string name)
        {
            FieldInfo f = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            return f != null && f.FieldType == typeof(bool) && (bool)f.GetValue(target);
        }

        private static float Distance(CampaignVec2 a, CampaignVec2 b)
        {
            float dx = a.X - b.X;
            float dy = a.Y - b.Y;
            return (float)Math.Sqrt(dx * dx + dy * dy);
        }

        private static Type FindType(string fullName)
        {
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                try { Type t = a.GetType(fullName, false); if (t != null) return t; } catch { }
            }
            return null;
        }
    }
}
