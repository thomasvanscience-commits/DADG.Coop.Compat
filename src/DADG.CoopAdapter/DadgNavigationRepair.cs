using System;
using System.Reflection;
using System.Threading;
using GameInterface.Services.MobileParties.Data;
using GameInterface.Services.MobileParties.Extensions;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Library;
using TaleWorlds.CampaignSystem.Map;

namespace DADG.CoopAdapter
{
    /// <summary>
    /// Server-only, discrete-command repair for the DADG player party's land
    /// navigation domain flag.  The Co-op snapshot can carry an inland town
    /// coordinate with CampaignVec2.IsOnLand == false.  Vanilla then validates
    /// and path-finds it as a naval destination, fails, and freezes the party.
    ///
    /// This class never patches the parallel movement pipeline.  It only runs
    /// after MobilePartyBehaviorSnapshot.ApplyBehavior has finished applying a
    /// complete behavior command on the game thread, and only touches the
    /// land-only player party when the destination is demonstrably a land point
    /// at the same coordinates.
    /// </summary>
    internal static class DadgNavigationRepair
    {
        private static int _installed;
        private static int _defects;
        private static int _errors;
        private static int _syncs;
        private static long _lastSyncMs;
        private static long _lastAiRepairMs;
        private static int _aiScanCursor;
        private static long _lastClientAuthorityMs;
        private static readonly object _clientPosLock = new object();
        private static CampaignVec2 _lastClientPos;

        internal static bool IsInstalled
        {
            get { return Volatile.Read(ref _installed) != 0; }
        }

        /// <summary>
        /// True while the owning client is actively sending authoritative on-land
        /// positions for its player party.  While this holds, the server must not
        /// "rescue" that party to a different server-navmesh land point and force
        /// it back onto the client: the two navmeshes disagree about river tiles,
        /// and that forced broadcast is the visible rubber-banding loop.
        /// </summary>
        internal static bool IsClientAuthoritative(MobileParty party)
        {
            if (party == null) return false;
            if (!string.Equals(party.StringId, "Player", StringComparison.Ordinal)
                && !MobilePartyExtensions.IsPlayerParty(party)) return false;
            long last = Interlocked.Read(ref _lastClientAuthorityMs);
            if (last == 0L) return false;
            long now = DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond;
            return now - last < 3000L;
        }

        /// <summary>
        /// Latest authoritative PartyPosition published by the owning client for
        /// the player party.  Used by the settlement-entry guard so validation
        /// checks the client's real position instead of a server-navmesh position
        /// that can lag dozens of units behind around DADG's town gates.
        /// </summary>
        internal static bool TryGetLastClientPosition(out CampaignVec2 pos)
        {
            lock (_clientPosLock)
            {
                pos = _lastClientPos;
            }
            long last = Interlocked.Read(ref _lastClientAuthorityMs);
            if (last == 0L) return false;
            long now = DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond;
            return now - last < 5000L && pos.IsOnLand;
        }

        internal static int Install()
        {
            if (!SubModule.IsServer) return 0;
            if (Volatile.Read(ref _installed) != 0) return 1;
            try
            {
                Type snapshot = FindType("GameInterface.Services.MobileParties.Data.MobilePartyBehaviorSnapshot");
                MethodInfo target = snapshot == null ? null : snapshot.GetMethod(
                    "TryApply",
                    BindingFlags.Public | BindingFlags.Instance,
                    null,
                    new[] { typeof(MobileParty), typeof(PartyBehaviorUpdateData), typeof(IInteractablePoint).MakeByRefType() },
                    null);
                if (target == null)
                {
                    SubModule.Log("DADG navigation repair: TryApply not found");
                    return 0;
                }

                Harmony harmony = new Harmony("dadg.coop.adapter.navigationrepair.server");
                harmony.Patch(
                    target,
                    postfix: new HarmonyMethod(typeof(DadgNavigationRepair).GetMethod("TryApplyPostfix", BindingFlags.NonPublic | BindingFlags.Static)));
                Type navRepair = FindType("GameInterface.Services.MobileParties.PartyNavigationRepair");
                if (navRepair != null)
                {
                    MethodInfo tryRepair = navRepair.GetMethod("TryRepair", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                        null, new[] { typeof(MobileParty), typeof(CampaignVec2).MakeByRefType() }, null);
                    MethodInfo tryRepairForOrder = navRepair.GetMethod("TryRepairForOrder", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                        null, new[] { typeof(MobileParty) }, null);
                    if (tryRepair != null)
                    {
                        harmony.Patch(tryRepair, prefix: new HarmonyMethod(typeof(DadgNavigationRepair).GetMethod(
                            "TryRepairPrefix", BindingFlags.NonPublic | BindingFlags.Static)));
                    }
                    if (tryRepairForOrder != null)
                    {
                        harmony.Patch(tryRepairForOrder, prefix: new HarmonyMethod(typeof(DadgNavigationRepair).GetMethod(
                            "TryRepairForOrderPrefix", BindingFlags.NonPublic | BindingFlags.Static)));
                    }
                    SubModule.Log("DADG navigation repair: island-nudge guard installed");
                }
                Interlocked.Exchange(ref _installed, 1);
                SubModule.Log("DADG navigation repair: installed server-only behavior postfix");
                return 1;
            }
            catch (Exception ex)
            {
                SubModule.Log("DADG navigation repair setup failed: " + ex.GetType().Name);
                return 0;
            }
        }

        private static void TryApplyPostfix(MobileParty party, PartyBehaviorUpdateData data)
        {
            try
            {
                if (!SubModule.IsServer || party == null) return;

                if (string.Equals(party.StringId, "Player", StringComparison.Ordinal)
                    && !data.ForcePosition
                    && !string.IsNullOrEmpty(data.OriginControllerId)
                    && data.PartyPosition.IsOnLand)
                {
                    lock (_clientPosLock)
                    {
                        _lastClientPos = data.PartyPosition;
                    }
                    Interlocked.Exchange(ref _lastClientAuthorityMs,
                        DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond);
                }

                SyncClientPosition(party, data);
                TryRepair(party, allowAi: true);
            }
            catch (Exception ex)
            {
                if (Interlocked.Increment(ref _errors) <= 5) SubModule.Log("DADG navigation repair TryApply postfix failed: " + ex.GetType().Name);
            }
        }

        private static bool IsProtectedPlayer(MobileParty party)
        {
            if (party == null) return false;
            bool controlledPlayer = MobilePartyExtensions.IsPlayerParty(party)
                || string.Equals(party.StringId, "Player", StringComparison.Ordinal);
            return controlledPlayer && !party.IsCurrentlyAtSea && !party.IsTargetingPort
                && party.CurrentSettlement == null
                && party.Party.MapEvent == null;
        }

        private static bool TryRepairPrefix(MobileParty party, out CampaignVec2 previousPosition, ref bool __result)
        {
            previousPosition = party == null ? default(CampaignVec2) : party.Position;
            if (!IsProtectedPlayer(party)) return true;
            __result = false;
            return false;
        }

        private static bool TryRepairForOrderPrefix(MobileParty party, ref bool __result)
        {
            if (!IsProtectedPlayer(party)) return true;
            __result = false;
            return false;
        }

        private static void TryRepair(MobileParty party)
        {
            TryRepair(party, allowAi: false);
        }

        /// <summary>
        /// Normalize MoveTargetPoint.IsOnLand == false on land-only parties whose
        /// TargetPosition is a land point at the same coordinates.  Co-op's
        /// behavior snapshots serialize the destination without the land domain
        /// flag, so both the player and AI villagers/patrols/lords path-find as
        /// naval and get stuck (_aiPathNotFound == true) around DADG's towns.
        /// </summary>
        internal static void RepairAiMoveTargetPoints()
        {
            if (!SubModule.IsServer) return;
            long nowMs = DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond;
            long last = Interlocked.Read(ref _lastAiRepairMs);
            if (nowMs - last < 2000L) return;
            Interlocked.Exchange(ref _lastAiRepairMs, nowMs);
            Campaign campaign = Campaign.Current;
            if (campaign == null || campaign.MobileParties == null) return;
            var parties = campaign.MobileParties;
            int count = parties.Count;
            if (count <= 0) return;
            const int batch = 600;
            int cursor = Interlocked.Increment(ref _aiScanCursor);
            for (int i = 0; i < batch && i < count; i++)
            {
                int idx = (cursor + i) % count;
                MobileParty party;
                try { party = parties[idx]; } catch { continue; }
                if (party == null || !party.IsActive) continue;
                try { TryRepair(party, allowAi: true); }
                catch (Exception ex)
                {
                    if (Interlocked.Increment(ref _errors) <= 5)
                        SubModule.Log("DADG navigation repair AI pass failed: " + ex.GetType().Name);
                }
            }
        }

        private static void TryRepair(MobileParty party, bool allowAi)
        {
            bool controlledPlayer = MobilePartyExtensions.IsPlayerParty(party)
                || string.Equals(party.StringId, "Player", StringComparison.Ordinal);
            if (!controlledPlayer && !allowAi) return;
            // DADG marks virtually every party naval-capable (river boats); only
            // exclude parties that are actually at sea or heading to a sea port.
            if (party.IsCurrentlyAtSea || party.IsTargetingPort) return;
            if (party.CurrentSettlement != null) return;
            if (party.Party != null && party.Party.MapEvent != null) return;

            CampaignVec2 move = party.MoveTargetPoint;
            CampaignVec2 final = party.TargetPosition;
            if (move.IsOnLand) return;

            float x = move.X;
            float y = move.Y;
            if (float.IsNaN(x) || float.IsInfinity(x) || float.IsNaN(y) || float.IsInfinity(y)) return;
            // DADG Main_map terrain is 1120 x 1120 (server extents patched to match).
            if (x < 0f || y < 0f || x > 1120f || y > 1120f) return;

            // Only repair when both fields describe the same destination.  This
            // avoids changing any deliberate intermediate/non-land movement point.
            float dx = x - final.X;
            float dy = y - final.Y;
            if (dx * dx + dy * dy > 0.01f) return;

            int n = Interlocked.Increment(ref _defects);
            if (n <= 20 || (n % 100) == 0)
            {
                SubModule.Log("DADG navigation defect#" + n);
            }

            // The coordinates are already on land (TargetPosition is a land
            // domain point and the on-land party is not targeting a port).  Only
            // the domain flag is wrong.  Rebuild the struct to invalidate its
            // cached face, then clear the failed path/cache state.
            party.MoveTargetPoint = new CampaignVec2(new Vec2(x, y), true);
            MobilePartyExtensions.ResetPath(party);

            if (n <= 20 || (n % 100) == 0)
            {
                SubModule.Log("DADG navigation repair#" + n);
            }
        }

        /// <summary>
        /// Co-op's ApplyBehavior never updates party.Position on the server for
        /// normal (non-ForcePosition) behavior updates. On DADG's map the
        /// server-side navmesh can disagree with the client's land path, leaving
        /// the server's Player party frozen while the client reaches the
        /// settlement gate; the server then rejects entry and snaps the client
        /// back ("rubber-banding"). Mirror the owning client's authoritative
        /// PartyPosition for the land-only player party so encounter checks use
        /// the same coordinates the player sees.
        /// </summary>
        private static void SyncClientPosition(MobileParty party, PartyBehaviorUpdateData data)
        {
            if (!SubModule.IsServer) return;
            bool controlledPlayer = MobilePartyExtensions.IsPlayerParty(party)
                || string.Equals(party.StringId, "Player", StringComparison.Ordinal);
            if (!controlledPlayer) return;
            if (party.IsCurrentlyAtSea || party.IsTargetingPort) return;
            if (party.CurrentSettlement != null || party.Party.MapEvent != null) return;

            string origin = data.OriginControllerId;
            if (string.IsNullOrEmpty(origin)) return;
            if (data.ForcePosition) return;

            CampaignVec2 clientPos = data.PartyPosition;
            float x = clientPos.X;
            float y = clientPos.Y;
            if (float.IsNaN(x) || float.IsInfinity(x) || float.IsNaN(y) || float.IsInfinity(y)) return;
            if (!clientPos.IsOnLand) return;
            if (x < 0f || y < 0f || x > 1120f || y > 1120f) return;

            CampaignVec2 serverPos = party.Position;
            float dx = x - serverPos.X;
            float dy = y - serverPos.Y;
            if (dx * dx + dy * dy < 0.25f) return;

            long nowMs = DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond;
            if (nowMs - Interlocked.Read(ref _lastSyncMs) < 500) return;
            Interlocked.Exchange(ref _lastSyncMs, nowMs);

            int n = Interlocked.Increment(ref _syncs);
            if (n <= 20 || (n % 100) == 0)
                SubModule.Log("DADG server position sync#" + n);

            party.Position = clientPos;
            MobilePartyExtensions.ResetPath(party);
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
