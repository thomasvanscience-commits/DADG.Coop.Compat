using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using GameInterface.Services.Modules;
using HarmonyLib;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace WOTR.CoopAdapter
{
    /// <summary>
    /// Server lifecycle bridge for the original WOTR server assemblies.
    /// The dedicated server runtime cannot run some client-side Harmony/UI
    /// initialisers, so plain MBSubModuleBase shells call the original WOTR
    /// loaders here. Only the adapters shipped with this repository are loaded
    /// by the engine; original WOTR and Coop files are never edited on disk.
    /// </summary>
    internal static class WotrRuntime
    {
        private static bool _loaded;
        private static Assembly _integrationAsm, _cannonsAsm, _privateWarsAsm, _pocAsm;
        private static Type _integrationType, _cannonsType, _privateWarsType, _pocType;
        private static object _integration, _cannons, _privateWars, _poc;
        private static bool _unloadDone;
        private static bool _artOfTradeIssueCompatInstalled;
        private static bool _nativeIssueLoadFilterInstalled;
        private static bool _moduleValidationCompatInstalled;
        private static bool _navalBanditDensityCompatInstalled;
        private static bool _getSkillValueCompatInstalled;
        private static bool _aiVisitRefreshSafeInstalled;
        private static bool _autoSyncNullGuardsInstalled;
        private static int _autoSyncNullGuardsSkipped;
        private static int _artOfTradeIssueCompatLogs;
        private static int _nativeIssueLoadLogs;
        private static int _getSkillValueCompatZeroes;
        private static int _navalSafeZoneExceptions;
        private static int _fishingCompatInstalled;
        private static int _fishingReinforceSkipped;
        private static int _campaignLifecycleGuardSkips;
        private static int _campaignLifecyclePatchErrors;
        private static readonly object _campaignLifecycleLock = new object();
        private static readonly HashSet<Assembly> _campaignLifecycleScanned = new HashSet<Assembly>();
        private static readonly HashSet<string> _campaignLifecyclePatched = new HashSet<string>();
        private static readonly HashSet<string> _campaignLifecycleHookNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "OnSessionStart", "OnAfterSessionStart", "OnNewGameCreated",
            "OnGameEarlyLoaded", "OnGameLoaded", "OnGameLoadFinished"
        };
        private static Harmony _campaignLifecycleHarmony;

        private static string ModulesRoot
        {
            get
            {
                if (!SubModule.IsServer)
                    return Path.GetFullPath(Path.Combine(SubModule.ModuleDirectory, @"..\..\.."));
                string fromEnv = Environment.GetEnvironmentVariable("WOTR_COOP_SERVER_MODULES");
                if (!string.IsNullOrEmpty(fromEnv)) return fromEnv;
                return Path.GetFullPath(Path.Combine(SubModule.ModuleDirectory, @"..\..\.."));
            }
        }

        public static void EnsureLoaded()
        {
            SubModule.EnsurePaths();
            SubModule.DetectServerRole();
            if (_loaded) return;
            _loaded = true;

            // Null-safety compatibility for campaign loading. These guards are
            // installed in memory on both roles and never edit original files.
            InstallGetSkillValueCompat();
            InstallArtOfTheTradeIssueCompat();
            InstallNativeIssueLoadFilter();
            InstallAiVisitRefreshSafe();
            EnsureCampaignLifecycleIsolationInstalled();

            // On a normal client Bannerlord loads the original WOTR modules itself.
            // Calling those loaders a second time would register duplicate DI keys.
            if (!SubModule.IsServer)
            {
                SubModule.Log("WOTR bridge: client role; original WOTR modules are loaded by Bannerlord");
                return;
            }

            try
            {
                string root = ModulesRoot;
                string bin = Path.Combine(root, "DellarteDellaGuerra", "bin", "Win64_Shipping_Server");
                SubModule.Log("WOTR bridge: loading original WOTR server assemblies");
                _integrationAsm = Assembly.LoadFrom(Path.Combine(bin, "DellarteDellaGuerra.Integration.dll"));
                _cannonsAsm = Assembly.LoadFrom(Path.Combine(bin, "Bannerlord.Cannons.dll"));
                _privateWarsAsm = Assembly.LoadFrom(Path.Combine(bin, "Bannerlord.PrivateWars.dll"));
                _pocAsm = Assembly.LoadFrom(Path.Combine(bin, "PocColor.Integration.dll"));
                _integrationType = _integrationAsm.GetType("DellarteDellaGuerra.Integration.SubModule", true);
                _cannonsType = _cannonsAsm.GetType("Bannerlord.Cannons.SubModule", true);
                _privateWarsType = _privateWarsAsm.GetType("Bannerlord.PrivateWars.SubModule", true);
                _pocType = _pocAsm.GetType("PocColor.PocColorSubModule", true);
                _integration = FormatterServices.GetUninitializedObject(_integrationType);
                _cannons = FormatterServices.GetUninitializedObject(_cannonsType);
                _privateWars = FormatterServices.GetUninitializedObject(_privateWarsType);
                _poc = FormatterServices.GetUninitializedObject(_pocType);

                InvokeLoad("DellarteDellaGuerra.Integration", _integration);
                EnsureIntegrationFallback();
                InvokeLoad("Bannerlord.Cannons", _cannons);
                EnsureCannonsFallback();
                InvokeLoad("Bannerlord.PrivateWars", _privateWars);
                EnsurePrivateWarsFallback();
                InvokeLoad("PocColor", _poc);
                EnsurePocFallback();

                SubModule.Log("WOTR bridge: original loaders complete");
                InstallModuleValidationCompat();
                EnsureCampaignLifecycleIsolationInstalled();
            }
            catch (Exception ex)
            {
                SubModule.Log("WOTR bridge EnsureLoaded failed: " + ex.GetType().Name);
            }
        }

        private static void InvokeLoad(string label, object instance)
        {
            try
            {
                Invoke(instance, "OnSubModuleLoad");
                SubModule.Log("WOTR bridge: " + label + ".OnSubModuleLoad completed");
            }
            catch (Exception ex)
            {
                SubModule.Log("WOTR bridge: " + label + ".OnSubModuleLoad stopped: " + ex.GetType().Name);
            }
        }

        private static void EnsureIntegrationFallback()
        {
            try
            {
                bool builtManually = false;
                object provider = GetField(_integration, "_serviceProvider");
                if (provider == null)
                {
                    SubModule.Log("WOTR bridge: integration provider missing; building DI manually");
                    provider = BuildProvider(_integrationAsm, "DellarteDellaGuerra.Integration.DI.DadgServiceContainer");
                    SetField(_integration, "_serviceProvider", provider);
                    builtManually = true;
                }
                if (!builtManually) return;
                try
                {
                    Type registrarType = _integrationAsm.GetType("DellarteDellaGuerra.Integration.Initialisation.DadgScriptComponentRegistrar", true);
                    object registrar = GetService(provider, registrarType);
                    Invoke(registrar, "RegisterLoadedDadgTypes");
                    SubModule.Log("WOTR bridge: integration RegisterLoadedDadgTypes OK");
                }
                catch (Exception ex)
                {
                    SubModule.Log("WOTR bridge: integration RegisterLoadedDadgTypes failed: " + ex.GetType().Name);
                }
            }
            catch (Exception ex)
            {
                SubModule.Log("WOTR bridge: integration fallback failed: " + ex.GetType().Name);
            }
        }

        private static void EnsureCannonsFallback()
        {
            string phase = "start";
            try
            {
                object provider = GetField(_cannons, "_serviceProvider");
                if (provider == null)
                {
                    provider = BuildProvider(_cannonsAsm, "Bannerlord.Cannons.DI.CannonsServiceContainer");
                    SetField(_cannons, "_serviceProvider", provider);
                }
                InvokeStatic(_cannonsAsm, "Bannerlord.Cannons.DI.CannonsRuntimeServices", "Set", provider);
                bool initialised = (bool)GetField(_cannons, "_isInitialised");
                if (initialised) return;
                phase = "bootstrap";
                object bootstrapper = GetService(provider, _cannonsAsm.GetType("Bannerlord.Cannons.Initialisation.CannonRegistryBootstrapper", true));
                object cannons = Invoke(bootstrapper, "Bootstrap");
                phase = "register";
                object registrar = GetService(provider, _cannonsAsm.GetType("Bannerlord.Cannons.Initialisation.DynamicScriptTypeRegistrar", true));
                try
                {
                    Invoke(registrar, "Register", cannons);
                }
                catch (Exception registerEx)
                {
                    Exception unwrapped = Unwrap(registerEx);
                    if (unwrapped.Message == null || unwrapped.Message.IndexOf("Duplicate type name", StringComparison.OrdinalIgnoreCase) < 0)
                        throw;
                    SubModule.Log("WOTR bridge: cannons types already emitted; using existing registry");
                }
                SetField(_cannons, "_isInitialised", true);
                SubModule.Log("WOTR bridge: cannons fallback completed");
            }
            catch (Exception ex)
            {
                SubModule.Log("WOTR bridge: cannons fallback failed at " + phase + ": " + ex.GetType().Name);
            }
        }

        private static void EnsurePrivateWarsFallback()
        {
            try
            {
                bool enabled = GetStaticProperty<bool>(_privateWarsAsm, "Bannerlord.PrivateWars.DI.PrivateWarsRuntimeServices", "IsEnabled");
                if (!enabled) return;
                object provider = GetField(_privateWars, "_serviceProvider");
                if (provider == null)
                {
                    provider = BuildProvider(_privateWarsAsm, "Bannerlord.PrivateWars.DI.PrivateWarsServiceContainer");
                    SetField(_privateWars, "_serviceProvider", provider);
                }
                InvokeStatic(_privateWarsAsm, "Bannerlord.PrivateWars.DI.PrivateWarsRuntimeServices", "Set", provider);
                SubModule.Log("WOTR bridge: private wars DI ready");
            }
            catch (Exception ex)
            {
                SubModule.Log("WOTR bridge: private wars fallback failed: " + ex.GetType().Name);
            }
        }

        private static void EnsurePocFallback()
        {
            try
            {
                object provider = GetField(_poc, "_serviceProvider");
                if (provider == null)
                {
                    provider = BuildProvider(_pocAsm, "PocColor.Integration.DI.PocColorServiceContainer");
                    SetField(_poc, "_serviceProvider", provider);
                }
            }
            catch (Exception ex)
            {
                SubModule.Log("WOTR bridge: PocColor fallback failed: " + ex.GetType().Name);
            }
        }

        // Co-op uses its own GameType. XML entries restricted to Campaign would be
        // skipped, so add the Co-op id to entries that already allow Campaign.
        private static void AlignCampaignXmlGameTypes(Game game)
        {
            try
            {
                string coopType = null;
                if (game != null)
                {
                    PropertyInfo gtProp = game.GetType().GetProperty("GameType", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    object gt = gtProp == null ? null : gtProp.GetValue(game, null);
                    PropertyInfo idProp = gt == null ? null : gt.GetType().GetProperty("GameTypeStringId", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    coopType = idProp == null ? null : idProp.GetValue(gt, null) as string;
                }
                if (string.IsNullOrEmpty(coopType))
                {
                    SubModule.Log("WOTR XML game-type alignment: Co-op GameTypeStringId unavailable");
                    return;
                }
                Assembly os = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "TaleWorlds.ObjectSystem");
                Type xmlResource = os == null ? null : os.GetType("TaleWorlds.ObjectSystem.XmlResource");
                FieldInfo listField = xmlResource == null ? null : xmlResource.GetField("XmlInformationList", BindingFlags.Public | BindingFlags.Static);
                IList entries = listField == null ? null : listField.GetValue(null) as IList;
                Type infoType = os == null ? null : os.GetType("TaleWorlds.ObjectSystem.MbObjectXmlInformation");
                FieldInfo includedField = infoType == null ? null : infoType.GetField("GameTypesIncluded", BindingFlags.Public | BindingFlags.Instance);
                if (entries == null || includedField == null)
                {
                    SubModule.Log("WOTR XML game-type alignment: XmlInformationList unavailable");
                    return;
                }
                int restricted = 0, aligned = 0;
                foreach (object boxed in entries)
                {
                    IList<string> types = includedField.GetValue(boxed) as IList<string>;
                    if (types == null || types.Count == 0) continue;
                    restricted++;
                    if (!types.Contains("Campaign") || types.Contains(coopType)) continue;
                    types.Add(coopType);
                    aligned++;
                }
                SubModule.Log("WOTR XML game-type alignment: entries=" + entries.Count + " restricted=" + restricted + " aligned=" + aligned);
            }
            catch (Exception ex)
            {
                SubModule.Log("WOTR XML game-type alignment failed: " + ex.GetType().Name);
            }
        }

        public static void InitializeGameStarter(Game game, IGameStarter starter)
        {
            InstallArtOfTheTradeIssueCompat();
            InstallNativeIssueLoadFilter();
            InstallNavalBanditDensityCompat();
            InstallFishingPartyCompat();
            AlignCampaignXmlGameTypes(game);
            InvokeLifecycle("Integration", _integration, "InitializeGameStarter", game, starter);
            InvokeLifecycle("Cannons", _cannons, "InitializeGameStarter", game, starter);
            try
            {
                // PrivateWars would otherwise try to apply client-only Harmony patches.
                FieldInfo flag = _privateWarsType.GetField("_villageMenuPatchesApplied", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                if (flag != null) flag.SetValue(null, true);
            }
            catch (Exception ex) { SubModule.Log("WOTR bridge: PrivateWars guard failed: " + ex.GetType().Name); }
            InvokeLifecycle("PrivateWars", _privateWars, "InitializeGameStarter", game, starter);
            InvokeLifecycle("PocColor", _poc, "InitializeGameStarter", game, starter);
        }

        public static void OnGameInitializationFinished(Game game)
        {
            InstallNavalBanditDensityCompat();
            InstallFishingPartyCompat();
            EnsureSandboxXmlsLoaded(game);
            InstallModuleValidationCompat();
            InvokeLifecycle("Integration", _integration, "OnGameInitializationFinished", game);
            InvokeLifecycle("PocColor", _poc, "OnGameInitializationFinished", game);
        }

        // The dedicated host does not run SandBoxSubModule.RegisterSubModuleObjects,
        // so the campaign Settlements XML must be loaded explicitly.
        private static void EnsureSandboxXmlsLoaded(Game game)
        {
            try
            {
                Assembly campaign = AppDomain.CurrentDomain.GetAssemblies()
                    .FirstOrDefault(a => a.GetName().Name == "TaleWorlds.CampaignSystem");
                Type campaignType = campaign == null ? null : campaign.GetType("TaleWorlds.CampaignSystem.Campaign");
                PropertyInfo current = campaignType == null ? null : campaignType.GetProperty("Current", BindingFlags.Public | BindingFlags.Static);
                object campaignObject = current == null ? null : current.GetValue(null, null);
                if (campaignObject == null) return;
                Type settlementType = campaign == null ? null : campaign.GetType("TaleWorlds.CampaignSystem.Settlements.Settlement");
                PropertyInfo allProp = settlementType == null ? null : settlementType.GetProperty("All", BindingFlags.Public | BindingFlags.Static);
                object allBefore = allProp == null ? null : allProp.GetValue(null, null);
                int registeredBefore = allBefore is ICollection beforeCollection ? beforeCollection.Count : -1;
                if (registeredBefore > 100)
                {
                    SubModule.Log("WOTR sandbox XML bootstrap: settlements already loaded=" + registeredBefore);
                    return;
                }
                PropertyInfo sandboxProp = campaignType.GetProperty("SandBoxManager", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                object sandbox = sandboxProp == null ? null : sandboxProp.GetValue(campaignObject, null);
                if (sandbox == null) return;
                PropertyInfo gameModeProp = campaignType.GetProperty("GameMode", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                object gameModeValue = gameModeProp == null ? null : gameModeProp.GetValue(campaignObject, null);
                if (gameModeProp != null && gameModeValue != null && gameModeValue.ToString() != "Campaign")
                {
                    MethodInfo setter = gameModeProp.GetSetMethod(true);
                    if (setter != null)
                    {
                        setter.Invoke(campaignObject, new object[] { Enum.Parse(gameModeProp.PropertyType, "Campaign") });
                        SubModule.Log("WOTR sandbox XML bootstrap: GameMode set to Campaign");
                    }
                }
                // Do not re-run InitializeSandboxXMLs: it duplicates LocationComplexTemplate ids.
                Assembly os = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "TaleWorlds.ObjectSystem");
                Type managerType = os == null ? null : os.GetType("TaleWorlds.ObjectSystem.MBObjectManager");
                PropertyInfo instProp = managerType == null ? null : managerType.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static);
                object manager = instProp == null ? null : instProp.GetValue(null, null);
                MethodInfo loadXmlById = managerType == null ? null : managerType.GetMethod("LoadXML", new[] { typeof(string), typeof(bool), typeof(string), typeof(bool) });
                if (manager == null || loadXmlById == null) return;
                IDisposable originalScope = EnterCoopOriginalsScope();
                try
                {
                    loadXmlById.Invoke(manager, new object[] { "Settlements", false, "Campaign", false });
                }
                finally
                {
                    if (originalScope != null) originalScope.Dispose();
                }
                object allAfter = allProp == null ? null : allProp.GetValue(null, null);
                int registeredAfter = allAfter is ICollection afterCollection ? afterCollection.Count : -1;
                SubModule.Log("WOTR sandbox XML bootstrap: Settlements loaded=" + registeredAfter);
            }
            catch (Exception ex)
            {
                SubModule.Log("WOTR sandbox XML bootstrap failed: " + ex.GetType().Name);
            }
        }

        // XML loading is not a gameplay mutation. Run it inside Coop's own
        // "call original" scope so AutoSync does not broadcast change messages.
        private static IDisposable EnterCoopOriginalsScope()
        {
            try
            {
                Assembly[] loaded = AppDomain.CurrentDomain.GetAssemblies();
                Assembly[] giAssemblies = loaded.Where(a => a.GetName().Name == "GameInterface").ToArray();
                Type policyType = giAssemblies
                    .Select(a => a.GetType("GameInterface.Policies.CallOriginalPolicy", false))
                    .FirstOrDefault(t => t != null);
                MethodInfo allow = policyType == null ? null : policyType.GetMethod("AllowOriginalsOnAllThreads", BindingFlags.Public | BindingFlags.Static);
                if (allow == null)
                {
                    SubModule.Log("WOTR Coop CallOriginalPolicy unavailable");
                    return null;
                }
                return allow.Invoke(null, null) as IDisposable;
            }
            catch (Exception ex)
            {
                SubModule.Log("WOTR Coop CallOriginalPolicy scope failed: " + ex.GetType().Name);
                return null;
            }
        }

        internal static void InstallAutoSyncNullGuards(Assembly autoSyncAssembly)
        {
            if (_autoSyncNullGuardsInstalled) return;
            try
            {
                Type patchType = autoSyncAssembly == null ? null : autoSyncAssembly.GetType("AutoSync.Fief_DynamicPatches", false);
                MethodInfo intercept = patchType == null ? null : patchType.GetMethod(
                    "GarrisonPartyComponent_Intercept", BindingFlags.Public | BindingFlags.Static);
                if (intercept == null) return;
                MethodInfo prefix = typeof(WotrRuntime).GetMethod("AutoSyncNullFiefInstancePrefix", BindingFlags.NonPublic | BindingFlags.Static);
                new Harmony("wotr.coop.adapter.autosync.nullfief").Patch(intercept, prefix: new HarmonyMethod(prefix));
                _autoSyncNullGuardsInstalled = true;
                SubModule.Log("WOTR AutoSync guard: installed null Fief guard");
            }
            catch (Exception ex) { SubModule.Log("WOTR AutoSync guard install failed: " + ex.GetType().Name); }
        }

        private static bool AutoSyncNullFiefInstancePrefix(object __0)
        {
            if (__0 != null) return true;
            int count = Interlocked.Increment(ref _autoSyncNullGuardsSkipped);
            if (count <= 12 || count % 512 == 0)
                SubModule.Log("WOTR AutoSync guard: skipped null Fief assignment, count=" + count);
            return false;
        }

        private static void InstallAiVisitRefreshSafe()
        {
            if (_aiVisitRefreshSafeInstalled) return;
            try
            {
                Assembly cs = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "TaleWorlds.CampaignSystem");
                Type aiVisit = cs == null ? null : cs.GetType("TaleWorlds.CampaignSystem.CampaignBehaviors.AiBehaviors.AiVisitSettlementBehavior", false);
                MethodInfo refresh = aiVisit == null ? null : aiVisit.GetMethod("RefreshTheTargetingSettlementDictionary", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (refresh == null) return;
                MethodInfo prefix = typeof(WotrRuntime).GetMethod("AiVisitRefreshPrefix", BindingFlags.NonPublic | BindingFlags.Static);
                new Harmony("wotr.coop.adapter.aivisitrefreshsafe").Patch(refresh, prefix: new HarmonyMethod(prefix) { priority = Priority.First });
                _aiVisitRefreshSafeInstalled = true;
                SubModule.Log("WOTR AI visit guard: installed safe targeting-dictionary refresh");
            }
            catch (Exception ex) { SubModule.Log("WOTR AI visit guard install failed: " + ex.GetType().Name); }
        }

        // A broken mod campaign receiver must not abort other receivers. Only
        // NullReferenceException and KeyNotFoundException are contained here.
        public static void EnsureCampaignLifecycleIsolationInstalled()
        {
            lock (_campaignLifecycleLock)
            {
                try
                {
                    Assembly cs = AppDomain.CurrentDomain.GetAssemblies()
                        .FirstOrDefault(a => a.GetName().Name == "TaleWorlds.CampaignSystem");
                    Type receiverType = cs == null ? null : cs.GetType("TaleWorlds.CampaignSystem.CampaignEventReceiver", false);
                    if (receiverType == null) return;
                    if (_campaignLifecycleHarmony == null)
                        _campaignLifecycleHarmony = new Harmony("wotr.coop.adapter.campaignlifecycle.guard");
                    foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies().ToArray())
                    {
                        if (assembly == null || assembly.IsDynamic || _campaignLifecycleScanned.Contains(assembly)) continue;
                        _campaignLifecycleScanned.Add(assembly);
                        try
                        {
                            Type[] types;
                            try { types = assembly.GetTypes(); }
                            catch (ReflectionTypeLoadException rtle) { types = rtle.Types.Where(t => t != null).ToArray(); }
                            int patchedNow = PatchCampaignLifecycleAssembly(receiverType, types);
                            if (patchedNow > 0)
                                SubModule.Log("WOTR lifecycle guard: patched " + patchedNow + " load-hook override(s); total=" + _campaignLifecyclePatched.Count);
                        }
                        catch (Exception ex)
                        {
                            if (Interlocked.Increment(ref _campaignLifecyclePatchErrors) <= 8)
                                SubModule.Log("WOTR lifecycle guard scan warning: " + Unwrap(ex).GetType().Name);
                        }
                    }
                }
                catch (Exception ex) { SubModule.Log("WOTR lifecycle guard install failed: " + Unwrap(ex).GetType().Name); }
            }
        }

        private static int PatchCampaignLifecycleAssembly(Type receiverType, Type[] types)
        {
            if (types == null) return 0;
            int patchedNow = 0;
            MethodInfo finalizer = typeof(WotrRuntime).GetMethod("CampaignLifecycleFinalizer", BindingFlags.NonPublic | BindingFlags.Static);
            foreach (Type type in types)
            {
                if (type == null || type.IsAbstract || type.IsInterface || type.ContainsGenericParameters) continue;
                bool isReceiver;
                try { isReceiver = receiverType.IsAssignableFrom(type); }
                catch { continue; }
                if (!isReceiver) continue;
                MethodInfo[] methods;
                try
                {
                    methods = type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                }
                catch { continue; }
                foreach (MethodInfo method in methods)
                {
                    if (method == null || !_campaignLifecycleHookNames.Contains(method.Name) ||
                        method.IsAbstract || method.ContainsGenericParameters || method.ReturnType != typeof(void)) continue;
                    string key = type.FullName + "::" + method.MetadataToken.ToString("X8");
                    if (_campaignLifecyclePatched.Contains(key)) continue;
                    try
                    {
                        _campaignLifecycleHarmony.Patch(method, finalizer: new HarmonyMethod(finalizer));
                        _campaignLifecyclePatched.Add(key);
                        patchedNow++;
                    }
                    catch (Exception ex)
                    {
                        _campaignLifecyclePatched.Add(key);
                        if (Interlocked.Increment(ref _campaignLifecyclePatchErrors) <= 8)
                            SubModule.Log("WOTR lifecycle guard could not patch " + type.FullName + "." + method.Name + ": " + Unwrap(ex).GetType().Name);
                    }
                }
            }
            return patchedNow;
        }

        private static Exception CampaignLifecycleFinalizer(Exception __exception, MethodBase __originalMethod, object __instance)
        {
            if (__exception == null) return null;
            if (!(__exception is NullReferenceException || __exception is KeyNotFoundException))
                return __exception;
            try
            {
                int count = Interlocked.Increment(ref _campaignLifecycleGuardSkips);
                if (count <= 20 || count % 100 == 0)
                {
                    string owner = __originalMethod == null ? "<unknown>"
                        : (__originalMethod.DeclaringType == null ? "<unknown>" : __originalMethod.DeclaringType.FullName) + "." + __originalMethod.Name;
                    SubModule.Log("WOTR lifecycle guard: contained " + __exception.GetType().Name + " in " + owner + "; count=" + count);
                }
                return null;
            }
            catch
            {
                return __exception;
            }
        }

        // Coop reads DefaultCharacterSkills.Skills directly. Some WOTR characters
        // restored from a save have no vanilla skill data; return zero for those.
        private static void InstallGetSkillValueCompat()
        {
            if (_getSkillValueCompatInstalled) return;
            try
            {
                MethodInfo target = typeof(BasicCharacterObject).GetMethod(
                    "GetSkillValue", BindingFlags.Public | BindingFlags.Instance, null,
                    new[] { typeof(SkillObject) }, null);
                if (target == null) return;
                MethodInfo prefix = typeof(WotrRuntime).GetMethod("GetSkillValueNullSafePrefix", BindingFlags.NonPublic | BindingFlags.Static);
                new Harmony("wotr.coop.adapter.getskillvaluesafe").Patch(target, prefix: new HarmonyMethod(prefix) { priority = Priority.First });
                _getSkillValueCompatInstalled = true;
            }
            catch (Exception ex) { SubModule.Log("WOTR GetSkillValue compat install failed: " + ex.GetType().Name); }
        }

        private static bool GetSkillValueNullSafePrefix(BasicCharacterObject __instance, SkillObject skill, ref int __result)
        {
            MBCharacterSkills characterSkills = __instance == null ? null : __instance.GetDefaultCharacterSkills();
            if (__instance != null && skill != null && characterSkills != null && characterSkills.Skills != null)
                return true;
            __result = 0;
            int count = Interlocked.Increment(ref _getSkillValueCompatZeroes);
            if (count <= 8 || count % 1024 == 0)
                SubModule.Log("WOTR GetSkillValue compat: returned zero for missing vanilla skill data, count=" + count);
            return false;
        }

        // Native campaigns may contain LandLordTheArtOfTheTradeIssue whose owner
        // has no village in the WOTR world. Its native OnGameLoad dereferences the
        // village chain and can terminate the process, so bypass that method.
        private static void InstallArtOfTheTradeIssueCompat()
        {
            if (_artOfTradeIssueCompatInstalled) return;
            try
            {
                Type issueType = AppDomain.CurrentDomain.GetAssemblies()
                    .Select(a => { try { return a.GetType("TaleWorlds.CampaignSystem.Issues.LandLordTheArtOfTheTradeIssueBehavior+LandLordTheArtOfTheTradeIssue", false); } catch { return null; } })
                    .FirstOrDefault(t => t != null);
                if (issueType == null) return;
                MethodInfo target = issueType.GetMethod("OnGameLoad", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (target == null) return;
                new Harmony("wotr.coop.adapter.artofthetradeissue").Patch(target,
                    prefix: new HarmonyMethod(typeof(WotrRuntime).GetMethod("ArtOfTradeIssueOnGameLoadPrefix", BindingFlags.NonPublic | BindingFlags.Static)));
                _artOfTradeIssueCompatInstalled = true;
            }
            catch (Exception ex)
            {
                SubModule.Log("WOTR trade-issue compat setup failed: " + ex.GetType().Name);
            }
        }

        private static bool ArtOfTradeIssueOnGameLoadPrefix(object __instance)
        {
            try
            {
                Type issueType = __instance.GetType();
                object owner = GetMemberValue(__instance, "IssueOwner");
                object settlement = owner == null ? null : GetMemberValue(owner, "CurrentSettlement");
                object village = settlement == null ? null : GetMemberValue(settlement, "Village");
                object villageType = village == null ? null : GetMemberValue(village, "VillageType");
                object production = villageType == null ? null : GetMemberValue(villageType, "PrimaryProduction");
                object selected = production ?? FindFallbackTradeIssueItem();
                FieldInfo selectedField = issueType.GetField("_selectedItemObject", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (selectedField != null && selected != null) selectedField.SetValue(__instance, selected);
                int logNumber = Interlocked.Increment(ref _artOfTradeIssueCompatLogs);
                if (logNumber <= 3)
                    SubModule.Log("WOTR trade-issue compat: OnGameLoad bypassed; fallbackItem=" + (production == null));
            }
            catch (Exception ex)
            {
                SubModule.Log("WOTR trade-issue compat prefix failed: " + Unwrap(ex).GetType().Name);
            }
            return false;
        }

        // Drop only native CampaignSystem/SandBox issues from an imported save.
        private static void InstallNativeIssueLoadFilter()
        {
            if (_nativeIssueLoadFilterInstalled) return;
            try
            {
                Type managerType = AppDomain.CurrentDomain.GetAssemblies()
                    .Select(a => { try { return a.GetType("TaleWorlds.CampaignSystem.Issues.IssueManager", false); } catch { return null; } })
                    .FirstOrDefault(t => t != null);
                if (managerType == null) return;
                MethodInfo target = managerType.GetMethod("InitializeForSavedGame", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (target == null) return;
                new Harmony("wotr.coop.adapter.nativeissuefilter").Patch(target,
                    prefix: new HarmonyMethod(typeof(WotrRuntime).GetMethod("NativeIssueLoadFilterPrefix", BindingFlags.NonPublic | BindingFlags.Static)));
                _nativeIssueLoadFilterInstalled = true;
            }
            catch (Exception ex)
            {
                SubModule.Log("WOTR native-issue filter setup failed: " + ex.GetType().Name);
            }
        }

        private static bool NativeIssueLoadFilterPrefix(object __instance)
        {
            try
            {
                FieldInfo issuesField = __instance.GetType().GetField("_issues", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                IDictionary issues = issuesField == null ? null : issuesField.GetValue(__instance) as IDictionary;
                if (issues == null) return true;
                int removed = 0;
                foreach (object owner in issues.Keys.Cast<object>().ToList())
                {
                    object issue = issues[owner];
                    if (issue == null) continue;
                    Type issueType = issue.GetType();
                    string assemblyName = issueType.Assembly.GetName().Name;
                    if (assemblyName != "TaleWorlds.CampaignSystem" && assemblyName != "SandBox") continue;
                    try
                    {
                        MethodInfo deactivate = owner.GetType().GetMethod("OnIssueDeactivatedForHero", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        if (deactivate != null) deactivate.Invoke(owner, null);
                    }
                    catch (Exception ex)
                    {
                        SubModule.Log("WOTR native-issue filter: clearing hero issue reference failed: " + Unwrap(ex).GetType().Name);
                    }
                    issues.Remove(owner);
                    removed++;
                }
                int logNumber = Interlocked.Increment(ref _nativeIssueLoadLogs);
                if (logNumber <= 3)
                    SubModule.Log("WOTR native-issue filter: removed=" + removed + " remaining=" + issues.Count);
            }
            catch (Exception ex)
            {
                SubModule.Log("WOTR native-issue filter prefix failed: " + Unwrap(ex).GetType().Name);
            }
            return true;
        }

        private static object GetMemberValue(object instance, string name)
        {
            if (instance == null) return null;
            try
            {
                Type t = instance.GetType();
                PropertyInfo property = t.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (property != null) return property.GetValue(instance, null);
                FieldInfo field = t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                return field == null ? null : field.GetValue(instance);
            }
            catch { return null; }
        }

        private static object FindFallbackTradeIssueItem()
        {
            try
            {
                Type managerType = AppDomain.CurrentDomain.GetAssemblies()
                    .Select(a => { try { return a.GetType("TaleWorlds.ObjectSystem.MBObjectManager", false); } catch { return null; } })
                    .FirstOrDefault(t => t != null);
                if (managerType == null) return null;
                PropertyInfo instanceProperty = managerType.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                object manager = instanceProperty == null ? null : instanceProperty.GetValue(null, null);
                MethodInfo getObject = managerType.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .FirstOrDefault(m => m.Name == "GetObject" && m.IsGenericMethodDefinition && m.GetGenericArguments().Length == 1 &&
                        m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(string));
                if (manager == null || getObject == null) return null;
                MethodInfo itemLookup = getObject.MakeGenericMethod(typeof(ItemObject));
                foreach (string id in new[] { "hardwood", "grain", "wool", "iron" })
                {
                    try
                    {
                        object item = itemLookup.Invoke(manager, new object[] { id });
                        if (item != null) return item;
                    }
                    catch { }
                }
            }
            catch { }
            return null;
        }

        // NavalDLCBanditDensityModel dereferences a null navmesh lookup on WOTR.
        // Treat the position as outside a naval safe zone on the dedicated server.
        private static void InstallNavalBanditDensityCompat()
        {
            if (_navalBanditDensityCompatInstalled) return;
            try
            {
                Type densityType = AppDomain.CurrentDomain.GetAssemblies()
                    .Select(a => { try { return a.GetType("NavalDLC.GameComponents.NavalDLCBanditDensityModel", false); } catch { return null; } })
                    .FirstOrDefault(t => t != null);
                if (densityType == null) return;
                MethodInfo target = densityType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                    .FirstOrDefault(m => m.Name == "IsPositionInsideNavalSafeZone" && m.GetParameters().Length == 1);
                if (target == null) return;
                new Harmony("wotr.coop.adapter.navalbanditdensity").Patch(target,
                    prefix: new HarmonyMethod(typeof(WotrRuntime).GetMethod("NavalBanditDensityPrefix", BindingFlags.NonPublic | BindingFlags.Static)) { priority = Priority.First },
                    finalizer: new HarmonyMethod(typeof(WotrRuntime).GetMethod("NavalBanditDensityFinalizer", BindingFlags.NonPublic | BindingFlags.Static)));
                _navalBanditDensityCompatInstalled = true;
            }
            catch (Exception ex)
            {
                SubModule.Log("WOTR NavalDLC compat setup failed: " + Unwrap(ex).GetType().Name);
            }
        }

        private static bool NavalBanditDensityPrefix(ref bool __result)
        {
            __result = false;
            int count = Interlocked.Increment(ref _navalSafeZoneExceptions);
            if (count <= 3 || (count % 1024) == 0)
                SubModule.Log("WOTR NavalDLC compat: bypassed naval safe-zone lookup, count=" + count);
            return false;
        }

        private static Exception NavalBanditDensityFinalizer(Exception __exception, ref bool __result)
        {
            if (__exception == null) return null;
            if (!(__exception is NullReferenceException)) return __exception;
            int count = Interlocked.Increment(ref _navalSafeZoneExceptions);
            if (count <= 3 || (count & 1023) == 0)
                SubModule.Log("WOTR NavalDLC compat: contained NullReferenceException in naval safe-zone lookup, count=" + count);
            __result = false;
            return null;
        }

        // NavalDLC fishing reinforcement assumes vanilla fishing-party data and
        // throws on WOTR fishing parties. Skip only that reinforcement on server.
        private static void InstallFishingPartyCompat()
        {
            if (!SubModule.IsServer || Interlocked.Exchange(ref _fishingCompatInstalled, 1) != 0) return;
            try
            {
                Type behaviorType = AppDomain.CurrentDomain.GetAssemblies()
                    .Select(a => { try { return a.GetType("NavalDLC.CampaignBehaviors.FishingPartyCampaignBehavior", false); } catch { return null; } })
                    .FirstOrDefault(t => t != null);
                if (behaviorType == null) { Interlocked.Exchange(ref _fishingCompatInstalled, 0); return; }
                MethodInfo target = behaviorType.GetMethod("TryReinforceParty", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (target == null) { Interlocked.Exchange(ref _fishingCompatInstalled, 0); return; }
                new Harmony("wotr.coop.adapter.fishingparty").Patch(target,
                    prefix: new HarmonyMethod(typeof(WotrRuntime).GetMethod("FishingReinforcePrefix", BindingFlags.NonPublic | BindingFlags.Static)) { priority = Priority.First });
                SubModule.Log("WOTR NavalDLC compat: installed server-only fishing reinforcement guard");
            }
            catch (Exception ex)
            {
                SubModule.Log("WOTR NavalDLC fishing compat setup failed: " + Unwrap(ex).GetType().Name);
                Interlocked.Exchange(ref _fishingCompatInstalled, 0);
            }
        }

        private static bool FishingReinforcePrefix(object __instance)
        {
            int count = Interlocked.Increment(ref _fishingReinforceSkipped);
            if (count <= 5 || (count % 256) == 0)
                SubModule.Log("WOTR NavalDLC compat: skipped fishing reinforcement, count=" + count);
            return false;
        }

        // Coop v0.1.9 rejects clients that list optional client-only modules the
        // dedicated server did not load. Filter only that explicit allow-list
        // from the server-side validation view; all gameplay modules remain checked.
        private static void InstallModuleValidationCompat()
        {
            if (_moduleValidationCompatInstalled) return;
            try
            {
                Type validatorType = AppDomain.CurrentDomain.GetAssemblies()
                    .Select(a => { try { return a.GetType("GameInterface.Services.Modules.Validators.ModuleValidator", false); } catch { return null; } })
                    .FirstOrDefault(t => t != null);
                if (validatorType == null) return;
                MethodInfo validate = validatorType.GetMethod("Validate", new[]
                {
                    typeof(IEnumerable<ModuleInfo>), typeof(IEnumerable<ModuleInfo>),
                    typeof(string).MakeByRefType(), typeof(IReadOnlyDictionary<string, string>)
                });
                if (validate == null) return;
                new Harmony("wotr.coop.adapter.modulevalidation").Patch(validate,
                    prefix: new HarmonyMethod(typeof(WotrRuntime).GetMethod("ModuleValidationCompatPrefix", BindingFlags.NonPublic | BindingFlags.Static)));
                _moduleValidationCompatInstalled = true;
                SubModule.Log("WOTR module-validation compat: installed client-only module filter");
            }
            catch (Exception ex)
            {
                SubModule.Log("WOTR module-validation compat setup failed: " + ex.GetType().Name);
            }
        }

        private static readonly HashSet<string> ClientOnlyModuleIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Bannerlord.Harmony", "DADG_CNs", "Bannerlord.ButterLib", "Bannerlord.MBOptionScreen",
            "NameplateCull", "BestTradePrice", "BannerColorPersistence"
        };

        private static void ModuleValidationCompatPrefix(ref IEnumerable<ModuleInfo> clientModules)
        {
            try
            {
                if (clientModules == null) return;
                List<ModuleInfo> original = clientModules.ToList();
                List<ModuleInfo> filtered = original.Where(m => !ClientOnlyModuleIds.Contains(m.Id ?? string.Empty)).ToList();
                int removed = original.Count - filtered.Count;
                if (removed > 0)
                {
                    clientModules = filtered;
                    SubModule.Log("WOTR module-validation compat: ignored client-only modules, count=" + removed);
                }
            }
            catch (Exception ex)
            {
                SubModule.Log("WOTR module-validation compat prefix failed: " + ex.GetType().Name);
            }
        }

        private static bool AiVisitRefreshPrefix(object __instance)
        {
            try
            {
                if (__instance == null) return false;
                FieldInfo dictField = null;
                for (Type bt = __instance.GetType(); bt != null && dictField == null; bt = bt.BaseType)
                    dictField = bt.GetField("_numberOfAlliedMobilePartiesTargetingSettlement", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                IDictionary dict = dictField == null ? null : dictField.GetValue(__instance) as IDictionary;
                if (dict == null) return false;
                Type mpType = AppDomain.CurrentDomain.GetAssemblies().Select(a => { try { return a.GetType("TaleWorlds.CampaignSystem.Party.MobileParty", false); } catch { return null; } }).FirstOrDefault(t => t != null);
                Type stType = AppDomain.CurrentDomain.GetAssemblies().Select(a => { try { return a.GetType("TaleWorlds.CampaignSystem.Settlements.Settlement", false); } catch { return null; } }).FirstOrDefault(t => t != null);
                if (mpType == null || stType == null) return false;
                IEnumerable settlements = stType.GetProperty("All", BindingFlags.Public | BindingFlags.Static)?.GetValue(null, null) as IEnumerable;
                IEnumerable lords = mpType.GetProperty("AllLordParties", BindingFlags.Public | BindingFlags.Static)?.GetValue(null, null) as IEnumerable;
                if (settlements == null || lords == null) return false;
                int forts = 0, villages = 0, targets = 0, missingKeys = 0, fieldsRestored = 0;
                dict.Clear();
                foreach (object s in settlements)
                {
                    fieldsRestored += RepairSettlementFieldsFromComponent(s);
                    bool isFort = (bool)(s.GetType().GetProperty("IsFortification", BindingFlags.Public | BindingFlags.Instance)?.GetValue(s, null) ?? false);
                    bool isVillage = (bool)(s.GetType().GetProperty("IsVillage", BindingFlags.Public | BindingFlags.Instance)?.GetValue(s, null) ?? false);
                    if (isFort) { dict[s] = 0; forts++; }
                    else if (isVillage) { dict[s] = 0; villages++; }
                }
                foreach (object p in lords)
                {
                    try
                    {
                        PropertyInfo armyProp = p.GetType().GetProperty("Army", BindingFlags.Public | BindingFlags.Instance);
                        PropertyInfo attachedProp = p.GetType().GetProperty("AttachedTo", BindingFlags.Public | BindingFlags.Instance);
                        object army = armyProp == null ? null : armyProp.GetValue(p, null);
                        object attached = attachedProp == null ? null : attachedProp.GetValue(p, null);
                        if (army != null && attached != null)
                        {
                            object leader = army.GetType().GetProperty("LeaderParty", BindingFlags.Public | BindingFlags.Instance)?.GetValue(army, null);
                            if (!ReferenceEquals(leader, p)) continue;
                        }
                        object target = p.GetType().GetProperty("TargetSettlement", BindingFlags.Public | BindingFlags.Instance)?.GetValue(p, null);
                        if (target == null) continue;
                        object current = p.GetType().GetProperty("CurrentSettlement", BindingFlags.Public | BindingFlags.Instance)?.GetValue(p, null);
                        if (ReferenceEquals(current, target)) continue;
                        object pf = p.GetType().GetProperty("MapFaction", BindingFlags.Public | BindingFlags.Instance)?.GetValue(p, null);
                        object tf = target.GetType().GetProperty("MapFaction", BindingFlags.Public | BindingFlags.Instance)?.GetValue(target, null);
                        if (!ReferenceEquals(pf, tf)) continue;
                        int num = 1;
                        if (army != null)
                        {
                            object count = army.GetType().GetProperty("LeaderPartyAndAttachedPartiesCount", BindingFlags.Public | BindingFlags.Instance)?.GetValue(army, null);
                            if (count is int) num = (int)count;
                        }
                        if (!dict.Contains(target))
                        {
                            missingKeys++;
                            dict[target] = num;
                        }
                        else dict[target] = (int)dict[target] + num;
                        targets++;
                    }
                    catch { }
                }
                if (missingKeys > 0 || fieldsRestored > 0)
                    SubModule.Log("WOTR AI visit guard: safe refresh complete; forts=" + forts + " villages=" + villages + " fieldsRestored=" + fieldsRestored + " targetedLordParties=" + targets + " missingKeysAdded=" + missingKeys);
            }
            catch (Exception ex) { SubModule.Log("WOTR AI visit guard failed: " + ex.GetType().Name); }
            return false;
        }

        private static int RepairSettlementFieldsFromComponent(object settlement)
        {
            if (settlement == null) return 0;
            try
            {
                Type t = settlement.GetType();
                object comp = t.GetProperty("SettlementComponent", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(settlement, null);
                if (comp == null) return 0;
                string compName = comp.GetType().Name;
                string fieldName = compName == "Town" ? "Town" : compName == "Village" ? "Village" : compName == "Hideout" ? "Hideout" : null;
                if (fieldName == null) return 0;
                FieldInfo f = null;
                for (Type bt = t; bt != null && f == null; bt = bt.BaseType)
                    f = bt.GetField(fieldName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (f == null) return 0;
                if (f.GetValue(settlement) != null) return 0;
                f.SetValue(settlement, comp);
                return 1;
            }
            catch { return 0; }
        }

        public static void OnBeforeMissionBehaviorInitialize(Mission mission)
        {
            InvokeLifecycle("Integration", _integration, "OnBeforeMissionBehaviorInitialize", mission);
        }

        public static void OnMissionBehaviorInitialize(Mission mission)
        {
            InvokeLifecycle("Cannons", _cannons, "OnMissionBehaviorInitialize", mission);
        }

        public static void OnApplicationTick(float dt)
        {
            // Deliberately empty. The WOTR political-map tick is UI-only; campaign
            // simulation is driven by the engine loop. Adapter guards are driven
            // from SubModule.OnApplicationTick without reflection into the game tick.
        }

        public static void OnSubModuleUnloaded()
        {
            if (_unloadDone) return;
            _unloadDone = true;
            InvokeLifecycle("Integration", _integration, "OnSubModuleUnloaded");
        }

        private static void InvokeLifecycle(string label, object instance, string method, params object[] args)
        {
            if (instance == null) return;
            try
            {
                Invoke(instance, method, args);
                SubModule.Log("WOTR bridge: " + label + "." + method + " completed");
            }
            catch (Exception ex)
            {
                SubModule.Log("WOTR bridge: " + label + "." + method + " failed: " + ex.GetType().Name);
            }
        }

        private static object BuildProvider(Assembly asm, string containerTypeName)
        {
            Type container = asm.GetType(containerTypeName, true);
            object instance = Activator.CreateInstance(container, true);
            MethodInfo build = container.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(m => m.Name == "Build" && m.GetParameters().Length == 0);
            if (build == null) throw new MissingMethodException(containerTypeName, "Build");
            return build.Invoke(instance, null);
        }

        private static object GetService(object provider, Type serviceType)
        {
            if (provider == null) throw new InvalidOperationException("DI provider is null for " + (serviceType == null ? "<null>" : serviceType.FullName));
            MethodInfo get = provider.GetType().GetMethod("GetService", new[] { typeof(Type) });
            if (get == null) throw new MissingMethodException(provider.GetType().FullName, "GetService(Type)");
            object service = get.Invoke(provider, new object[] { serviceType });
            if (service == null) throw new InvalidOperationException("DI service not found: " + serviceType.FullName);
            return service;
        }

        private static object GetField(object target, string name)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (field == null) throw new MissingFieldException(target.GetType().FullName, name);
            return field.GetValue(target);
        }

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (field == null) throw new MissingFieldException(target.GetType().FullName, name);
            field.SetValue(target, value);
        }

        private static bool GetStaticProperty<T>(Assembly asm, string typeName, string propertyName)
        {
            Type type = asm.GetType(typeName, true);
            PropertyInfo prop = type.GetProperty(propertyName, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (prop == null) throw new MissingMemberException(typeName, propertyName);
            return (bool)prop.GetValue(null, null);
        }

        private static object InvokeStatic(Assembly asm, string typeName, string methodName, params object[] args)
        {
            Type type = asm.GetType(typeName, true);
            MethodInfo method = type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(m => m.Name == methodName && m.GetParameters().Length == args.Length);
            if (method == null) throw new MissingMethodException(typeName, methodName);
            try { return method.Invoke(null, args); }
            catch (TargetInvocationException tie) { throw tie.InnerException ?? tie; }
        }

        private static object Invoke(object target, string methodName, params object[] args)
        {
            Type type = target.GetType();
            MethodInfo method = type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(m => m.Name == methodName && m.GetParameters().Length == args.Length);
            if (method == null) throw new MissingMethodException(type.FullName, methodName);
            try { return method.Invoke(target, args); }
            catch (TargetInvocationException tie) { throw tie.InnerException ?? tie; }
        }

        private static Exception Unwrap(Exception ex)
        {
            while (ex is TargetInvocationException && ex.InnerException != null) ex = ex.InnerException;
            return ex;
        }
    }

    public class WotrIntegrationSubModule : MBSubModuleBase
    {
        protected override void OnSubModuleLoad()
        {
            try { WotrRuntime.EnsureLoaded(); } catch (Exception ex) { SubModule.Log("WOTR bridge: load failed: " + ex.GetType().Name); }
        }

        protected override void InitializeGameStarter(Game game, IGameStarter gameStarter)
        {
            WotrRuntime.InitializeGameStarter(game, gameStarter);
        }

        public override void OnGameInitializationFinished(Game game)
        {
            WotrRuntime.OnGameInitializationFinished(game);
        }

        public override void OnBeforeMissionBehaviorInitialize(Mission mission)
        {
            WotrRuntime.OnBeforeMissionBehaviorInitialize(mission);
        }

        public override void OnMissionBehaviorInitialize(Mission mission)
        {
            WotrRuntime.OnMissionBehaviorInitialize(mission);
        }

        protected override void OnApplicationTick(float dt)
        {
            WotrRuntime.OnApplicationTick(dt);
        }

        protected override void OnSubModuleUnloaded()
        {
            WotrRuntime.OnSubModuleUnloaded();
        }
    }

    public class NoopSubModule : MBSubModuleBase
    {
        // UIExtenderEx is client-only; the server declares it for WOTR's dependency check only.
    }
}
