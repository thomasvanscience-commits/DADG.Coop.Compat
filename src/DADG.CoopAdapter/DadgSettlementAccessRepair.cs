using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using GameInterface.Services.MobileParties.Extensions;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;

namespace DADG.CoopAdapter
{
    /// <summary>
    /// Server-only guard for DADG's settlement encounter validation.
    ///
    /// Co-op's SettlementEncounterDistanceValidator validates the server-side
    /// MobileParty.Position against the settlement gate.  On the DADG map the
    /// server's navmesh position can lag dozens of units behind the owning
    /// client's real position around large towns, so entry is rejected and the
    /// client is snapped back.  Before validation, align the player's server
    /// position with the client's latest authoritative PartyPosition when the
    /// client is genuinely at the gate.
    /// </summary>
    internal static class DadgSettlementAccessRepair
    {
        private static int _installed;
        private static int _aligns;
        private static int _errors;
        private static int _missingLogged;

        internal static void Install()
        {
            if (!SubModule.IsServer) return;
            if (Interlocked.Exchange(ref _installed, 1) != 0) return;
            try
            {
                Type validator = AppDomain.CurrentDomain.GetAssemblies()
                    .Select(a => { try { return a.GetType("Coop.Core.Server.Services.Settlements.SettlementEncounterDistanceValidator", false); } catch { return null; } })
                    .FirstOrDefault(t => t != null);
                if (validator == null)
                {
                    if (Interlocked.Exchange(ref _missingLogged, 1) == 0)
                        SubModule.Log("DADG settlement access repair: validator not available yet (waiting for Coop.Core)");
                    Interlocked.Exchange(ref _installed, 0);
                    return;
                }
                MethodInfo target = validator.GetMethod("TryValidate",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                    null,
                    new[] { typeof(MobileParty), typeof(Settlement), typeof(string).MakeByRefType() },
                    null);
                if (target == null)
                {
                    SubModule.Log("DADG settlement access repair: TryValidate not found");
                    Interlocked.Exchange(ref _installed, 0);
                    return;
                }
                var harmony = new Harmony("dadg.coop.adapter.settlementaccess.server");
                harmony.Patch(target, prefix: new HarmonyMethod(typeof(DadgSettlementAccessRepair).GetMethod(
                    "TryValidatePrefix", BindingFlags.NonPublic | BindingFlags.Static)));
                SubModule.Log("DADG settlement access repair: installed server-only validation guard");
            }
            catch (Exception ex)
            {
                SubModule.Log("DADG settlement access repair setup failed: " + ex.GetType().Name);
                Interlocked.Exchange(ref _installed, 0);
            }
        }

        private static void TryValidatePrefix(MobileParty party, Settlement settlement)
        {
            try
            {
                if (party == null || settlement == null) return;
                if (!MobilePartyExtensions.IsPlayerParty(party)
                    && !string.Equals(party.StringId, "Player", StringComparison.Ordinal)) return;
                CampaignVec2 clientPos;
                if (!DadgNavigationRepair.TryGetLastClientPosition(out clientPos)) return;
                if (party.IsCurrentlyAtSea || party.IsTargetingPort || party.HasNavalNavigationCapability) return;

                CampaignVec2 gate = settlement.GatePosition;
                CampaignVec2 serverPos = party.Position;
                float dServer = Dist(serverPos, gate);
                float dClient = Dist(clientPos, gate);
                if (dClient > 14f || dServer < 6f) return;

                // The client is at the gate but the server copy is still far away.
                // Align right before validation so the encounter uses the player's
                // true position and does not trigger CorrectPartyPosition snapback.
                party.Position = clientPos;
                int n = Interlocked.Increment(ref _aligns);
                if (n <= 15 || (n % 25) == 0)
                {
                    SubModule.Log("DADG settlement access repair#" + n + " aligned player before validation");
                }
            }
            catch (Exception ex)
            {
                if (Interlocked.Increment(ref _errors) <= 5)
                    SubModule.Log("DADG settlement access repair prefix failed: " + ex.GetType().Name);
            }
        }

        private static float Dist(CampaignVec2 a, CampaignVec2 b)
        {
            float dx = a.X - b.X;
            float dy = a.Y - b.Y;
            return (float)Math.Sqrt(dx * dx + dy * dy);
        }

    }
}
