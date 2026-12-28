using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Xml;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.ObjectSystem;

namespace DADG.CoopAdapter
{
    /// <summary>
    /// Repairs the runtime-only Village._bound link after a Coop-generated
    /// campaign is deserialized, and initializes DADG settlement ownership from
    /// DellarteDellaGuerra's authoritative settlements.xml.  The XML still holds
    /// the village -> town relation and the Faction.&lt;clanId&gt; owner for every
    /// DADG town/castle; only the deserialized object graph lost them.  Both
    /// repairs are one-shot, idempotent, and never overwrite a settlement whose
    /// current owner is already a DADG clan (so later player conquests survive).
    /// </summary>
    internal static class DadgVillageBoundRepair
    {
        private const string FactionPrefix = "Faction.";
        private const string SentinelClanId = "clan_lancaster";
        private static bool _installed;
        private static bool _completed;
        private static int _factionsLoaded;
        private static int _running;
        private static DateTime _lastAttempt = DateTime.MinValue;
        private static readonly object _gate = new object();

        public static void EnsureInstalledAndRepair()
        {
            if (_completed) return;
            try
            {
                if (!_installed)
                {
                    Type vm = null;
                    foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        vm = a.GetType("SandBox.ViewModelCollection.Nameplate.SettlementNameplatesVM", false);
                        if (vm != null) break;
                    }
                    MethodInfo init = vm == null ? null : vm.GetMethod("Initialize",
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (init != null)
                    {
                        Harmony harmony = new Harmony("dadg.coop.adapter.villageboundrepair");
                        harmony.Patch(init, prefix: new HarmonyMethod(typeof(DadgVillageBoundRepair),
                            nameof(NameplatesInitializePrefix)) { priority = Priority.First });
                        _installed = true;
                        SubModule.Log("DADG village-bound/owner repair: installed before SettlementNameplatesVM.Initialize");
                    }
                }
                RepairNow("application-tick");
            }
            catch (Exception ex)
            {
                SubModule.Log("DADG village-bound/owner repair: tick/install failed: " + ex.GetType().Name);
            }
        }

        private static void NameplatesInitializePrefix()
        {
            RepairNow("before-nameplates");
        }

        private static string ParseOwnerClanId(string ownerAttr)
        {
            if (string.IsNullOrEmpty(ownerAttr)) return null;
            string id = ownerAttr.StartsWith(FactionPrefix, StringComparison.Ordinal)
                ? ownerAttr.Substring(FactionPrefix.Length)
                : ownerAttr;
            return string.IsNullOrEmpty(id) ? null : id;
        }

        // Called on the game main thread from RepairNow.  When the dedicated
        // server bootstraps from the vanilla default_new_game_warsails.sav
        // template it skips DellarteDellaGuerra's Heroes/Kingdoms/Factions XML,
        // so Campaign.Current.Clans has no DADG clans.  Load those standard-id
        // XMLs once and register the resulting objects with CampaignObjectManager
        // so the settlement owner initialization below can resolve them.
        private static void EnsureDadgFactionsLoadedOnce(Campaign campaign)
        {
            if (!SubModule.IsServer) return;
            if (Interlocked.CompareExchange(ref _factionsLoaded, 1, 0) != 0) return;
            try
            {
                HashSet<string> existingClans = new HashSet<string>(StringComparer.Ordinal);
                if (campaign.Clans != null)
                {
                    foreach (Clan c in campaign.Clans)
                        if (c != null && !string.IsNullOrEmpty(c.StringId)) existingClans.Add(c.StringId);
                }
                if (existingClans.Contains(SentinelClanId))
                {
                    SubModule.Log("DADG server faction XML load: sentinel clan already present; clans=" + existingClans.Count);
                    return;
                }

                MBObjectManager manager = MBObjectManager.Instance;
                if (manager == null)
                {
                    SubModule.Log("DADG server faction XML load: MBObjectManager.Instance unavailable");
                    return;
                }
                IDisposable originalsScope = EnterCoopOriginalsScope();
                try
                {
                    LoadXmlById(manager, "NPCCharacters");
                    LoadXmlById(manager, "SPCultures");
                    LoadXmlById(manager, "Heroes");
                    LoadXmlById(manager, "Kingdoms");
                    LoadXmlById(manager, "Factions");
                }
                finally
                {
                    if (originalsScope != null) originalsScope.Dispose();
                }

                int heroesAdded = RegisterLoadedObjects<Hero>(
                    manager.GetObjectTypeList<Hero>(), campaign, "AddHero",
                    h => h == null ? null : h.StringId,
                    () => CollectHeroIds(campaign));
                int kingdomsAdded = RegisterLoadedObjects<Kingdom>(
                    manager.GetObjectTypeList<Kingdom>(), campaign, "AddKingdom",
                    k => k == null ? null : k.StringId,
                    () => CollectKingdomIds(campaign));
                int clansAdded = RegisterLoadedObjects<Clan>(
                    manager.GetObjectTypeList<Clan>(), campaign, "AddClan",
                    c => c == null ? null : c.StringId,
                    () => CollectClanIds(campaign));

                int heroesTotal = manager.GetObjectTypeList<Hero>() == null ? 0 : manager.GetObjectTypeList<Hero>().Count;
                int kingdomsTotal = campaign.Kingdoms == null ? 0 : campaign.Kingdoms.Count;
                int clansTotal = campaign.Clans == null ? 0 : campaign.Clans.Count;
                SubModule.Log("DADG server faction XML load: added heroes=" + heroesAdded + " kingdoms=" + kingdomsAdded +
                    " clans=" + clansAdded + "; loaded Heroes=" + heroesTotal +
                    " campaign Kingdoms=" + kingdomsTotal + " campaign Clans=" + clansTotal);
            }
            catch (Exception ex)
            {
                SubModule.Log("DADG server faction XML load EXCEPTION: " + ex.GetType().Name);
            }
        }

        private static void LoadXmlById(MBObjectManager manager, string id)
        {
            try
            {
                manager.LoadXML(id, false, "Campaign", false);
                SubModule.Log("DADG server faction XML load: XML group loaded");
            }
            catch (Exception ex)
            {
                SubModule.Log("DADG server faction XML load: XML group load failed: " + ex.GetType().Name);
            }
        }

        private static HashSet<string> CollectClanIds(Campaign campaign)
        {
            HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
            if (campaign.Clans != null)
                foreach (Clan c in campaign.Clans) if (c != null && !string.IsNullOrEmpty(c.StringId)) ids.Add(c.StringId);
            return ids;
        }

        private static HashSet<string> CollectKingdomIds(Campaign campaign)
        {
            HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
            if (campaign.Kingdoms != null)
                foreach (Kingdom k in campaign.Kingdoms) if (k != null && !string.IsNullOrEmpty(k.StringId)) ids.Add(k.StringId);
            return ids;
        }

        private static HashSet<string> CollectHeroIds(Campaign campaign)
        {
            HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
            if (campaign.AliveHeroes != null)
                foreach (Hero h in campaign.AliveHeroes) if (h != null && !string.IsNullOrEmpty(h.StringId)) ids.Add(h.StringId);
            if (campaign.DeadOrDisabledHeroes != null)
                foreach (Hero h in campaign.DeadOrDisabledHeroes) if (h != null && !string.IsNullOrEmpty(h.StringId)) ids.Add(h.StringId);
            return ids;
        }

        private static int RegisterLoadedObjects<T>(IEnumerable<T> objects, Campaign campaign, string addMethod,
            Func<T, string> getId, Func<HashSet<string>> collectExisting)
        {
            if (objects == null) return 0;
            CampaignObjectManager com = campaign.CampaignObjectManager;
            MethodInfo add = com == null ? null : typeof(CampaignObjectManager).GetMethod(addMethod,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (add == null)
            {
                SubModule.Log("DADG server faction XML load: campaign registration method unavailable");
                return 0;
            }
            HashSet<string> existing = collectExisting();
            int added = 0;
            foreach (T obj in objects)
            {
                string id = getId(obj);
                if (string.IsNullOrEmpty(id) || existing.Contains(id)) continue;
                try
                {
                    add.Invoke(com, new object[] { obj });
                    existing.Add(id);
                    added++;
                }
                catch (Exception ex)
                {
                    if (added <= 8)
                        SubModule.Log("DADG server faction XML load: object registration failed: " + ex.GetType().Name);
                }
            }
            return added;
        }

        // Mirrors DadgRuntime.EnterCoopOriginalsScope so dynamic XML loading
        // does not broadcast Coop AutoSync change messages.
        private static IDisposable EnterCoopOriginalsScope()
        {
            try
            {
                Type policyType = AppDomain.CurrentDomain.GetAssemblies()
                    .Where(a => a.GetName().Name == "GameInterface")
                    .Select(a => a.GetType("GameInterface.Policies.CallOriginalPolicy", false))
                    .FirstOrDefault(t => t != null);
                MethodInfo allow = policyType == null ? null : policyType.GetMethod("AllowOriginalsOnAllThreads", BindingFlags.Public | BindingFlags.Static);
                return allow == null ? null : allow.Invoke(null, null) as IDisposable;
            }
            catch (Exception ex)
            {
                SubModule.Log("DADG server faction XML load: CallOriginalPolicy scope failed: " + ex.GetType().Name);
                return null;
            }
        }

        private static void RepairNow(string trigger)
        {
            if (_completed) return;
            lock (_gate)
            {
                if (_completed) return;
                // One-shot startup repair on the game main thread; throttle retries
                // while the campaign graph is still being populated.
                DateTime now = DateTime.UtcNow;
                if ((now - _lastAttempt).TotalSeconds < 3.0) return;
                _lastAttempt = now;
                if (System.Threading.Interlocked.Exchange(ref _running, 1) != 0) return;
                try
                {
                    Campaign campaign = Campaign.Current;
                    if (campaign == null || campaign.Settlements == null) return;
                    // Server-only, main-thread, once-per-session XML completion
                    // must run before clansById and OwnerClan initialization.
                    EnsureDadgFactionsLoadedOnce(campaign);
                    Dictionary<string, Settlement> byId = new Dictionary<string, Settlement>(StringComparer.Ordinal);
                    Dictionary<string, Clan> clansById = new Dictionary<string, Clan>(StringComparer.Ordinal);
                    int villageCount = 0;
                    foreach (Settlement s in campaign.Settlements)
                    {
                        if (s == null || string.IsNullOrEmpty(s.StringId)) continue;
                        byId[s.StringId] = s;
                        if (s.Village != null) villageCount++;
                    }
                    if (campaign.Clans != null)
                    {
                        foreach (Clan c in campaign.Clans)
                        {
                            if (c != null && !string.IsNullOrEmpty(c.StringId)) clansById[c.StringId] = c;
                        }
                    }
                    // Wait until the campaign graph has actually been populated.
                    if (villageCount == 0 || clansById.Count == 0) return;

                    string modulesRoot;
                    if (SubModule.IsServer)
                    {
                        modulesRoot = Environment.GetEnvironmentVariable("DADG_COOP_SERVER_MODULES");
                        if (string.IsNullOrEmpty(modulesRoot))
                            modulesRoot = Path.GetFullPath(Path.Combine(SubModule.ModuleDirectory, @"..\..\.."));
                    }
                    else
                    {
                        modulesRoot = Path.GetFullPath(Path.Combine(SubModule.ModuleDirectory, @"..\..\.."));
                    }
                    string xmlPath = Path.Combine(modulesRoot, "DellarteDellaGuerra", "ModuleData", "settlements.xml");
                    if (!File.Exists(xmlPath))
                    {
                        SubModule.Log("DADG village-bound/owner repair: settlements.xml not found");
                        return;
                    }
                    XmlDocument doc = new XmlDocument();
                    doc.Load(xmlPath);
                    PropertyInfo boundProp = typeof(Village).GetProperty("Bound", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    MethodInfo setter = boundProp == null ? null : boundProp.GetSetMethod(true);
                    FieldInfo boundField = typeof(Village).GetField("_bound", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

                    XmlNodeList nodes = doc.SelectNodes("/Settlements/Settlement");
                    if (nodes == null) return;

                    // Pass 1: collect all DADG clan ids declared in the XML so an
                    // existing DADG owner (including a later player conquest) is
                    // never overwritten by this initialization pass.
                    HashSet<string> dadgClanIds = new HashSet<string>(StringComparer.Ordinal);
                    foreach (XmlNode node in nodes)
                    {
                        string clanId = ParseOwnerClanId(node.Attributes?["owner"]?.Value);
                        if (clanId != null) dadgClanIds.Add(clanId);
                    }

                    int declared = 0, missing = 0, repaired = 0, unresolved = 0;
                    int ownerDeclared = 0, ownerInitialized = 0, ownerSkipped = 0, ownerUnresolved = 0, ownerFactionMismatch = 0;
                    int villagesAligned = 0, villageFactionMismatch = 0;

                    // Pass 2: repair village -> town links and initialize fortification
                    // owner clans from the XML owner="Faction.<clanId>" attributes.
                    foreach (XmlNode node in nodes)
                    {
                        string settlementId = node.Attributes?["id"]?.Value;
                        if (string.IsNullOrEmpty(settlementId)) continue;
                        string expectedClanId = ParseOwnerClanId(node.Attributes?["owner"]?.Value);

                        // DADG (like vanilla 1.5.7) nests the component under
                        // <Components><Village .../></Components>.  Keep the
                        // direct-child fallback for older/custom settlement XML.
                        XmlNode vn = node.SelectSingleNode("Components/Village")
                            ?? node.SelectSingleNode("Village");

                        if (vn != null && expectedClanId == null)
                        {
                            string boundId = vn.Attributes?["bound"]?.Value;
                            if (string.IsNullOrEmpty(boundId)) continue;
                            declared++;
                            if (boundId.StartsWith("Settlement.", StringComparison.Ordinal))
                                boundId = boundId.Substring("Settlement.".Length);
                            Settlement villageSettlement;
                            Settlement townSettlement = null;
                            if (!byId.TryGetValue(settlementId, out villageSettlement) || villageSettlement.Village == null)
                            {
                                unresolved++;
                                if (unresolved <= 16)
                                    SubModule.Log("DADG village-bound/owner repair: campaign village not found");
                                continue;
                            }
                            Village village = villageSettlement.Village;
                            if (village.Bound == null)
                            {
                                missing++;
                                if (!byId.TryGetValue(boundId, out townSettlement) || townSettlement == null)
                                {
                                    unresolved++;
                                    if (unresolved <= 16)
                                        SubModule.Log("DADG village-bound/owner repair: unresolved town");
                                    continue;
                                }
                                try
                                {
                                    if (setter != null) setter.Invoke(village, new object[] { townSettlement });
                                    else if (boundField != null) boundField.SetValue(village, townSettlement);
                                    else { unresolved++; continue; }
                                    if (village.Bound == null) { unresolved++; continue; }
                                    repaired++;
                                }
                                catch (Exception ex)
                                {
                                    unresolved++;
                                    if (unresolved <= 16)
                                        SubModule.Log("DADG village-bound/owner repair: bind failed: " + ex.GetType().Name);
                                }
                            }
                            // Village.OwnerClan / MapFaction derive from Village.Bound,
                            // so a successful bind aligns the village with its town.
                            if (village.Bound != null && townSettlement == null)
                            {
                                string resolvedBoundId = village.Bound.StringId;
                                if (string.IsNullOrEmpty(resolvedBoundId)) resolvedBoundId = boundId;
                                byId.TryGetValue(resolvedBoundId, out townSettlement);
                            }
                            if (village.Bound != null && townSettlement != null)
                            {
                                if (villageSettlement.MapFaction == townSettlement.MapFaction)
                                {
                                    villagesAligned++;
                                }
                                else
                                {
                                    villageFactionMismatch++;
                                    if (villageFactionMismatch <= 8)
                                        SubModule.Log("DADG village-bound/owner repair: village faction mismatch");
                                }
                            }
                            continue;
                        }

                        if (expectedClanId == null) continue;
                        ownerDeclared++;
                        Settlement fort;
                        if (!byId.TryGetValue(settlementId, out fort) || fort == null || !fort.IsFortification || fort.Town == null)
                        {
                            ownerUnresolved++;
                            if (ownerUnresolved <= 16)
                                SubModule.Log("DADG village-bound/owner repair: campaign fortification not found");
                            continue;
                        }
                        Clan expectedClan;
                        if (!clansById.TryGetValue(expectedClanId, out expectedClan))
                        {
                            ownerUnresolved++;
                            if (ownerUnresolved <= 16)
                                SubModule.Log("DADG village-bound/owner repair: clan not found");
                            continue;
                        }
                        Clan current = fort.OwnerClan;
                        bool isOwnerUnassigned = ((SettlementComponent)fort.Town).IsOwnerUnassigned;
                        bool currentIsDadgClan = current != null && dadgClanIds.Contains(current.StringId ?? "");
                        bool needsInit = current == null || isOwnerUnassigned || !currentIsDadgClan;
                        if (needsInit)
                        {
                            try
                            {
                                fort.Town.OwnerClan = expectedClan;
                                ((SettlementComponent)fort.Town).IsOwnerUnassigned = false;
                                if (fort.Party != null) fort.Party.SetVisualAsDirty();
                                ownerInitialized++;
                            }
                            catch (Exception ex)
                            {
                                ownerUnresolved++;
                                if (ownerUnresolved <= 16)
                                    SubModule.Log("DADG village-bound/owner repair: owner assignment failed: " + ex.GetType().Name);
                                continue;
                            }
                        }
                        else
                        {
                            ownerSkipped++;
                        }
                        if (fort.OwnerClan != expectedClan)
                        {
                            ownerUnresolved++;
                        }
                        else if (fort.MapFaction != expectedClan.MapFaction)
                        {
                            ownerFactionMismatch++;
                            if (ownerFactionMismatch <= 8)
                                SubModule.Log("DADG village-bound/owner repair: owner faction mismatch");
                        }
                    }
                    // Never report success when the XML shape did not match at all.
                    _completed = declared > 0 && unresolved == 0 &&
                        ownerDeclared > 0 && ownerUnresolved == 0 && (ownerInitialized + ownerSkipped) > 0;
                    SubModule.Log("DADG village-bound/owner repair: villages=" + villageCount +
                        " declared=" + declared + " missing=" + missing + " repaired=" + repaired + " unresolved=" + unresolved +
                        " villagesAligned=" + villagesAligned + " villageFactionMismatch=" + villageFactionMismatch +
                        " ownerDeclared=" + ownerDeclared + " ownerInitialized=" + ownerInitialized +
                        " ownerSkipped=" + ownerSkipped + " ownerUnresolved=" + ownerUnresolved +
                        " ownerFactionMismatch=" + ownerFactionMismatch +
                        " completed=" + _completed);
                }
                catch (Exception ex)
                {
                    SubModule.Log("DADG village-bound/owner repair: failed: " + ex.GetType().Name);
                }
                finally
                {
                    System.Threading.Interlocked.Exchange(ref _running, 0);
                }
            }
        }
    }
}
