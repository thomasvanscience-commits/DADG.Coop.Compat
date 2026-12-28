using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using GameInterface.Services.MobileParties.Extensions;
using Helpers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;

namespace WOTR.CoopAdapter
{
    /// <summary>
    /// Server-only safety net that extracts land parties (especially the player)
    /// from rivers, lakes, and other unusable navmesh faces.
    ///
    /// Co-op's PartyNavigationRepair.TryRepair only runs on the "I'm stuck" menu
    /// command or on a move-order attempt. When the client's party is already
    /// sitting on an inland water face and the weather/tick storm interrupts the
    /// repair path, the party stays stuck in the river indefinitely. This watcher
    /// checks the player party every few seconds and moves it to the nearest
    /// usable land position, then broadcasts a forced position to clients through
    /// the same PartyBehaviorChangeAttempted message Co-op uses.
    /// </summary>
    internal static class WotrRiverRescue
    {
        private const MobileParty.NavigationType Land = MobileParty.NavigationType.Default;
        private static DateTime _lastCheck = DateTime.MinValue;
        private static DateTime _lastBoundsCheck = DateTime.MinValue;
        private static int _rescues;
        private static int _boundsRescues;
        private static int _errors;

        internal static void Tick()
        {
            if (!SubModule.IsServer) return;
            DateTime now = DateTime.UtcNow;
            if ((now - _lastCheck).TotalSeconds >= 2.0)
            {
                _lastCheck = now;
                try
                {
                    Campaign campaign = Campaign.Current;
                    if (campaign != null && campaign.MobileParties != null)
                    {
                        foreach (MobileParty party in campaign.MobileParties)
                        {
                            if (party == null || !party.IsActive) continue;
                            if (!MobilePartyExtensions.IsPlayerParty(party)
                                && !string.Equals(party.StringId, "Player", StringComparison.Ordinal)) continue;
                            Rescue(party);
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (Interlocked.Increment(ref _errors) <= 5)
                        SubModule.Log("WOTR river rescue watcher failed: " + ex.GetType().Name);
                }
            }
            TickBounds(now);
        }

        /// <summary>
        /// The WOTR settlements.xml contains Scottish villages with posY up to
        /// 1076.7, while the dedicated server's terrain is 1040x1040. Parties
        /// spawned near those villages leave the terrain grid, which triggers
        /// out-of-bounds weather/navmesh queries and ultimately a native access
        /// violation in the campaign tick. Clamp every land party back inside the
        /// server terrain and broadcast the forced position to clients.
        /// </summary>
        private static void TickBounds(DateTime now)
        {
            if ((now - _lastBoundsCheck).TotalSeconds < 1.0) return;
            _lastBoundsCheck = now;
            try
            {
                Campaign campaign = Campaign.Current;
                if (campaign == null || campaign.MobileParties == null || campaign.MapSceneWrapper == null) return;
                Vec2 terrainSize = campaign.MapSceneWrapper.GetTerrainSize();
                if (terrainSize.X <= 4f || terrainSize.Y <= 4f) return;
                const float margin = 2f;
                float minX = margin;
                float minY = margin;
                float maxX = terrainSize.X - margin;
                float maxY = terrainSize.Y - margin;
                foreach (MobileParty party in campaign.MobileParties)
                {
                    if (party == null || !party.IsActive) continue;
                    try
                    {
                        if (party.IsCurrentlyAtSea || party.IsTargetingPort || party.HasNavalNavigationCapability) continue;
                        if (party.CurrentSettlement != null || party.BesiegerCamp != null || party.AttachedTo != null) continue;
                        CampaignVec2 pos = party.Position;
                        float x = pos.X;
                        float y = pos.Y;
                        if (!float.IsNaN(x) && !float.IsInfinity(x)
                            && !float.IsNaN(y) && !float.IsInfinity(y)
                            && x >= minX && x <= maxX && y >= minY && y <= maxY) continue;

                        x = float.IsNaN(x) || float.IsInfinity(x) ? minX : Math.Max(minX, Math.Min(x, maxX));
                        y = float.IsNaN(y) || float.IsInfinity(y) ? minY : Math.Max(minY, Math.Min(y, maxY));
                        CampaignVec2 candidate = new CampaignVec2(new Vec2(x, y), true);
                        CampaignVec2 destination = candidate;
                        string method = "clamp";
                        if (!IsUsable(candidate))
                        {
                            CampaignVec2 found;
                            string foundMethod;
                            if (TryFindUsablePosition(candidate, out found, out foundMethod))
                            {
                                destination = found;
                                method = "clamp+" + foundMethod;
                            }
                        }
                        party.Position = destination;
                        party.ResetPath();
                        PublishForcedPosition(party);
                        int count = Interlocked.Increment(ref _boundsRescues);
                        if (count <= 10 || (count % 100) == 0)
                        {
                            SubModule.Log("WOTR bounds guard#" + count + " moved a party via " + method);
                        }
                    }
                    catch (Exception partyEx)
                    {
                        int n = Interlocked.Increment(ref _errors);
                        if (n <= 5) SubModule.Log("WOTR bounds guard party error: " + partyEx.GetType().Name);
                    }
                }
            }
            catch (Exception ex)
            {
                int n = Interlocked.Increment(ref _errors);
                if (n <= 5) SubModule.Log("WOTR bounds guard failed: " + ex.GetType().Name);
            }
        }

        private static void Rescue(MobileParty party)
        {
            if (party.IsCurrentlyAtSea || party.IsTargetingPort || party.HasNavalNavigationCapability) return;
            if (party.CurrentSettlement != null || party.BesiegerCamp != null || party.AttachedTo != null) return;
            if (party.Party != null && party.Party.MapEvent != null) return;

            // The owning client actively reports this party as on land. Server
            // and client navmeshes disagree on river tiles; relocating to the
            // server's nearest land point and broadcasting it would drag the
            // player backwards. SyncClientPosition keeps the server aligned to
            // the client instead.
            if (WotrNavigationRepair.IsClientAuthoritative(party)) return;

            CampaignVec2 pos = party.Position;
            if (IsUsable(pos)) return;

            CampaignVec2 destination;
            string method;
            if (!TryFindUsablePosition(pos, out destination, out method))
            {
                int n = Interlocked.Increment(ref _errors);
                if (n <= 5) SubModule.Log("WOTR river rescue: no usable land spot");
                return;
            }

            party.Position = destination;
            party.ResetPath();
            PublishForcedPosition(party);

            int count = Interlocked.Increment(ref _rescues);
            SubModule.Log("WOTR river rescue#" + count + " moved a party via " + method);
        }

        /// <summary>
        /// NavigationHelper.IsPositionValidForNavigationType dereferences
        /// CampaignVec2.Face, which throws NullReferenceException on the dedicated
        /// server when the navmesh face is missing/invalid (exactly the stuck-in-water
        /// case). Treat any exception as "not usable land".
        /// </summary>
        private static bool IsUsable(CampaignVec2 position)
        {
            try
            {
                return NavigationHelper.IsPositionValidForNavigationType(position, Land);
            }
            catch (Exception)
            {
                return false;
            }
        }

        internal static bool TryFindUsablePosition(CampaignVec2 from, out CampaignVec2 destination, out string method)
        {
            method = "unknown";
            Campaign campaign = Campaign.Current;
            int[] invalid = campaign == null || campaign.Models == null || campaign.Models.PartyNavigationModel == null
                ? new int[0]
                : campaign.Models.PartyNavigationModel.GetInvalidTerrainTypesForNavigationType(Land);

            // First try the navmesh closest-face helper (may throw when the source
            // face is null, which is why it is guarded).
            try
            {
                CampaignVec2 candidate = NavigationHelper.GetClosestNavMeshFaceCenterPositionForPosition(from, invalid);
                if (IsUsable(candidate))
                {
                    destination = candidate;
                    method = "navmesh";
                    return true;
                }
            }
            catch (Exception) { }

            // Then probe small offsets around the stuck position to find the
            // nearest land point without teleporting the party far away.
            float[] radii = { 0.5f, 1f, 2f, 4f, 8f };
            for (int r = 0; r < radii.Length; r++)
            {
                for (int a = 0; a < 16; a++)
                {
                    double angle = a * Math.PI / 8.0;
                    CampaignVec2 candidate = new CampaignVec2(
                        new Vec2(
                            from.X + (float)(Math.Cos(angle) * radii[r]),
                            from.Y + (float)(Math.Sin(angle) * radii[r])),
                        true);
                    if (IsUsable(candidate))
                    {
                        destination = candidate;
                        method = "offset(" + radii[r] + ")";
                        return true;
                    }
                }
            }

            // Last resort: nearest settlement gate (XML-defined gates are land).
            float best = float.MaxValue;
            bool found = false;
            destination = default(CampaignVec2);
            foreach (Settlement settlement in (List<Settlement>)Settlement.All)
            {
                if (settlement == null) continue;
                CampaignVec2 gate = settlement.GatePosition;
                float d = gate.Distance(from);
                if (d < best)
                {
                    best = d;
                    destination = gate;
                    method = "settlement";
                    found = true;
                }
            }
            return found;
        }

        internal static void PublishForcedPosition(MobileParty party)
        {
            try
            {
                Type messageType = FindType("GameInterface.Services.MobileParties.Messages.Behavior.PartyBehaviorChangeAttempted");
                if (messageType == null)
                {
                    SubModule.Log("WOTR river rescue: PartyBehaviorChangeAttempted type not found");
                    return;
                }
                object message = Activator.CreateInstance(messageType);
                SetField(messageType, message, "Party", party);
                SetField(messageType, message, "ForcePosition", true);
                SetField(messageType, message, "IsCurrentlyAtSea", party.IsCurrentlyAtSea);
                SetField(messageType, message, "ResetMovementToHold", false);
                Type brokerType = FindType("Common.Messaging.MessageBroker");
                PropertyInfo instanceProp = brokerType == null ? null : brokerType.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                object broker = instanceProp == null ? null : instanceProp.GetValue(null);
                MethodInfo publish = null;
                if (brokerType != null)
                {
                    foreach (MethodInfo candidate in brokerType.GetMethods(
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                    {
                        if (candidate.Name == "Publish" && candidate.IsGenericMethodDefinition
                            && candidate.GetParameters().Length == 2)
                        {
                            publish = candidate.MakeGenericMethod(messageType);
                            break;
                        }
                    }
                }
                if (broker == null || publish == null)
                {
                    SubModule.Log("WOTR river rescue: MessageBroker.Publish<T> not found");
                    return;
                }
                publish.Invoke(broker, new object[] { party, message });
            }
            catch (Exception ex)
            {
                SubModule.Log("WOTR river rescue: forced-position sync failed: " + ex.GetType().Name);
            }
        }

        private static void SetField(Type type, object instance, string name, object value)
        {
            FieldInfo field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (field != null) field.SetValue(instance, value);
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
