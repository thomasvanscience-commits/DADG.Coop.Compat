using System;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Map;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Library;

namespace DADG.CoopAdapter
{
    /// <summary>
    /// Stops server-side PartyNavigationRepair forced-position packets from snapping the
    /// DADG player back to a stale nav-mesh face center while the player is walking on land.
    /// Deliberate teleports (settlement/port transitions, >150 units) are still applied.
    /// </summary>
    internal static class DadgForcedPositionGuard
    {
        private const string HarmonyId = "dadg.coop.adapter.forcedpositionguard";
        private static int _installed;
        private static int _suppressed;

        internal static void Install()
        {
            if (SubModule.IsServer || Interlocked.Exchange(ref _installed, 1) != 0) return;
            try
            {
                Type ext = typeof(MobileParty).Assembly.GetType(
                    "GameInterface.Services.MobileParties.Extensions.MobilePartyExtensions", false);
                if (ext == null)
                {
                    foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        ext = asm.GetType("GameInterface.Services.MobileParties.Extensions.MobilePartyExtensions", false);
                        if (ext != null) break;
                    }
                }
                MethodInfo method = ext?.GetMethod("ApplyForcedPosition",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (method == null)
                {
                    SubModule.Log("DADG forced-position guard: ApplyForcedPosition not found");
                    return;
                }
                MethodInfo prefix = typeof(DadgForcedPositionGuard)
                    .GetMethod("ApplyForcedPositionPrefix", BindingFlags.NonPublic | BindingFlags.Static);
                new Harmony(HarmonyId).Patch(method, prefix: new HarmonyMethod(prefix));
                SubModule.Log("DADG forced-position guard: installed");
            }
            catch (Exception ex)
            {
                SubModule.Log("DADG forced-position guard install failed: " + ex.GetType().Name);
                Interlocked.Exchange(ref _installed, 0);
            }
        }

        private static bool ApplyForcedPositionPrefix(MobileParty party, CampaignVec2 position, bool isCurrentlyAtSea)
        {
            try
            {
                if (party == null || party != MobileParty.MainParty || isCurrentlyAtSea || !position.IsOnLand)
                    return true;
                CampaignVec2 local = party.Position;
                if (!local.IsOnLand) return true;
                // Allow server rescue when the local party is path-finding deadlocked
                // at a settlement gate (the exact state that blocks leaving town).
                FieldInfo pn = party.GetType().GetField("_aiPathNotFound",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                if (pn != null && pn.FieldType == typeof(bool) && (bool)pn.GetValue(party))
                {
                    SubModule.Log("DADG forced-position guard: accepting server rescue while pathNotFound=true");
                    return true;
                }
                float dx = position.X - local.X;
                float dy = position.Y - local.Y;
                float dist2 = dx * dx + dy * dy;
                if (dist2 < 4f || dist2 > 150f * 150f) return true;
                if (!DadgStuckUnsticker.IsUsable(local)) return true;
                int n = Interlocked.Increment(ref _suppressed);
                if (n <= 10 || n % 50 == 0)
                {
                    SubModule.Log("DADG forced-position guard: ignored stale server snap #" + n);
                }
                return false;
            }
            catch { return true; }
        }
    }
}
