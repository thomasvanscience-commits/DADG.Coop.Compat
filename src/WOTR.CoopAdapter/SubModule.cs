using System;
using System.IO;
using System.Linq;
using System.Reflection;
using TaleWorlds.MountAndBlade;

namespace WOTR.CoopAdapter
{
    /// <summary>
    /// External compatibility module for running the WOTR total conversion under
    /// Bannerlord Co-op. This is original adapter code: it applies Harmony patches
    /// in process memory at runtime and never modifies third-party files on disk.
    /// </summary>
    public class SubModule : MBSubModuleBase
    {
        internal const string ModuleId = "WOTR.CoopAdapter";
        internal static string ModuleDirectory;
        internal static string RuntimeDirectory;
        internal static string LogPath;
        internal static bool IsServer;
        private static bool _initialised;
        private static bool _resolverRegistered;
        private static bool _autoSyncGuardRegistered;

        static SubModule()
        {
            BootLog("static ctor");
        }

        public SubModule()
        {
            BootLog("instance ctor");
            try
            {
                ModuleDirectory = ResolveModuleDirectory();
                RuntimeDirectory = Path.Combine(ModuleDirectory, "runtime");
                LogPath = Path.Combine(ModuleDirectory, "logs", "adapter.log");
                RegisterResolver();
                Log("instance ctor: resolver registered; runtime present=" + Directory.Exists(RuntimeDirectory));
            }
            catch (Exception ex)
            {
                BootLog("ctor setup EXCEPTION: " + ex.GetType().Name);
            }
        }

        private static void RegisterResolver()
        {
            if (_resolverRegistered) return;
            _resolverRegistered = true;
            AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;
        }

        // Early boot messages go to the module-relative logs folder (or the folder
        // named by WOTR_COOP_ADAPTER_LOG_DIR). No machine-specific path is assumed.
        private static void BootLog(string message)
        {
            try
            {
                string dir = Environment.GetEnvironmentVariable("WOTR_COOP_ADAPTER_LOG_DIR");
                if (string.IsNullOrEmpty(dir))
                {
                    try
                    {
                        string location = typeof(SubModule).Assembly.Location;
                        if (!string.IsNullOrEmpty(location))
                            dir = Path.Combine(Path.GetDirectoryName(location), "logs");
                    }
                    catch (Exception ex)
                    {
                        // Location can be unavailable for a byte[]-loaded assembly.
                        System.Diagnostics.Debug.WriteLine("WOTR boot log location unavailable: " + ex.GetType().Name);
                    }
                    if (string.IsNullOrEmpty(dir)) dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");
                }
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "adapter_boot.log"),
                    "[" + DateTime.Now.ToString("HH:mm:ss.fff") + "] [" + AppDomain.CurrentDomain.FriendlyName + "] "
                    + WotrPrivacy.Sanitize(message) + Environment.NewLine);
            }
            catch (Exception)
            {
                // Logging must never prevent module startup.
            }
        }

        private static string ResolveModuleDirectory()
        {
            string fromEnv = Environment.GetEnvironmentVariable("WOTR_COOP_ADAPTER_HOME");
            if (!string.IsNullOrEmpty(fromEnv) && Directory.Exists(fromEnv)) return fromEnv;
            try
            {
                string location = typeof(SubModule).Assembly.Location;
                if (!string.IsNullOrEmpty(location)) return Path.GetDirectoryName(location);
            }
            catch (Exception ex) { BootLog("Assembly.Location unavailable: " + ex.GetType().Name); }
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string[] candidates =
            {
                Path.GetFullPath(Path.Combine(baseDir, @"..\..\Modules\WOTR.CoopAdapter\bin\Win64_Shipping_Server")),
                Path.GetFullPath(Path.Combine(baseDir, @"..\..\Modules\WOTR.CoopAdapter\bin\Win64_Shipping_Client"))
            };
            foreach (string candidate in candidates)
            {
                if (Directory.Exists(candidate)) return candidate;
            }
            return baseDir;
        }

        protected override void OnSubModuleLoad()
        {
            BootLog("OnSubModuleLoad enter");
            try
            {
                base.OnSubModuleLoad();
                Initialise();
                BootLog("OnSubModuleLoad done");
            }
            catch (Exception ex)
            {
                BootLog("OnSubModuleLoad EXCEPTION: " + ex.GetType().Name);
            }
        }

        internal static void Initialise()
        {
            if (_initialised) return;
            _initialised = true;
            BootLog("Initialise enter");
            ModuleDirectory = ResolveModuleDirectory();
            RuntimeDirectory = Path.Combine(ModuleDirectory, "runtime");
            LogPath = Path.Combine(ModuleDirectory, "logs", "adapter.log");
            BootLog("module directory resolved; runtimeExists=" + Directory.Exists(RuntimeDirectory));
            try
            {
                DetectServerRole();
                // Command-line arguments are intentionally never logged: they can
                // contain a join address, a token or a local profile name.
                Log("Initialise: role=" + (IsServer ? "server" : "client"));
                RegisterResolver();
                RegisterAutoSyncGuardHook();
                Log("AssemblyResolve registered; runtime present=" + Directory.Exists(RuntimeDirectory));
                WotrRuntime.EnsureLoaded();
            }
            catch (Exception ex)
            {
                Log("Initialise EXCEPTION: " + ex.GetType().Name);
            }
        }

        /// <summary>
        /// Bannerlord also instantiates every other MBSubModuleBase subclass found in
        /// this assembly (WotrIntegrationSubModule). Its OnSubModuleLoad can run BEFORE
        /// SubModule.OnSubModuleLoad, so the role must be derivable from the process
        /// itself rather than from state that Initialise() has not written yet.
        /// </summary>
        internal static void DetectServerRole()
        {
            try
            {
                string[] args = Environment.GetCommandLineArgs();
                IsServer = string.Equals(Environment.GetEnvironmentVariable("WOTR_COOP_SERVER"), "1", StringComparison.Ordinal)
                    || args.Any(a => a.IndexOf("dedicatedcustomserver", StringComparison.OrdinalIgnoreCase) >= 0)
                    || args.Any(a => a.IndexOf("DedicatedServer.Windows", StringComparison.OrdinalIgnoreCase) >= 0);
            }
            catch (Exception)
            {
                // Process inspection is best-effort; role also comes from explicit env vars.
            }
        }

        internal static void EnsurePaths()
        {
            if (string.IsNullOrEmpty(ModuleDirectory))
            {
                ModuleDirectory = ResolveModuleDirectory();
                RuntimeDirectory = Path.Combine(ModuleDirectory, "runtime");
                LogPath = Path.Combine(ModuleDirectory, "logs", "adapter.log");
            }
        }

        private static Assembly OnAssemblyResolve(object sender, ResolveEventArgs args)
        {
            try
            {
                string simpleName = new AssemblyName(args.Name).Name;
                if (string.IsNullOrEmpty(simpleName)) return null;
                string fileName = simpleName + ".dll";
                var candidates = new System.Collections.Generic.List<string>();
                if (!string.IsNullOrEmpty(RuntimeDirectory)) candidates.Add(Path.Combine(RuntimeDirectory, fileName));
                string clientRoot = Environment.GetEnvironmentVariable("WOTR_COOP_CLIENT_ROOT");
                if (string.IsNullOrEmpty(clientRoot) && !string.IsNullOrEmpty(ModuleDirectory))
                {
                    // Normal client layout: <Game>\Modules\WOTR.CoopAdapter\bin\Win64_Shipping_Client.
                    string localRoot = Path.GetFullPath(Path.Combine(ModuleDirectory, @"..\..\..\.."));
                    if (Directory.Exists(Path.Combine(localRoot, "bin", "Win64_Shipping_Client"))) clientRoot = localRoot;
                }
                if (!string.IsNullOrEmpty(clientRoot))
                {
                    string clientBin = Path.Combine(clientRoot, @"bin\Win64_Shipping_Client");
                    candidates.Add(Path.Combine(clientBin, fileName));
                }
                // The server intentionally lacks client UI assemblies. Load the original
                // client-side copies for reflection/type-loading only; no UI code is invoked here.
                // WOTR's own server-side dependencies (Microsoft.Extensions.*,
                // NLog, Newtonsoft.Json, ...) live next to its assemblies.
                // IMPORTANT: the dedicated server's Coop bin must be searched BEFORE
                // any client module bin.  DedicatedServer later calls
                // CoopDriver.EnsureLoaded("0Harmony") against its own server-side copy;
                // if this resolver hands WOTR the client copy first, the CLR already
                // holds an assembly with the same identity from another path and
                // EnsureLoaded fails with FileLoadException.  The server-side Coop bin
                // also carries the matching MonoMod.* versions used by that 0Harmony.
                string serverModules = Path.GetFullPath(Path.Combine(ModuleDirectory, @"..\..\.."));
                string[] serverBins =
                {
                    @"Coop\bin\Win64_Shipping_Server",
                    @"DellarteDellaGuerra\bin\Win64_Shipping_Server",
                    @"Bannerlord.UIExtenderEx\bin\Win64_Shipping_Server"
                };
                foreach (string rel in serverBins) candidates.Add(Path.Combine(serverModules, rel, fileName));
                string[] clientModuleBins =
                {
                    @"Modules\SandBox\bin\Win64_Shipping_Client",
                    @"Modules\SandBoxCore\bin\Win64_Shipping_Client",
                    @"Modules\Native\bin\Win64_Shipping_Client",
                    @"Modules\CustomBattle\bin\Win64_Shipping_Client",
                    @"Modules\StoryMode\bin\Win64_Shipping_Client",
                    @"Modules\Bannerlord.UIExtenderEx\bin\Win64_Shipping_Client",
                    @"Modules\DellarteDellaGuerra\bin\Win64_Shipping_Client",
                    @"Modules\Coop\bin\Win64_Shipping_Client"
                };
                if (!string.IsNullOrEmpty(clientRoot))
                {
                    foreach (string rel in clientModuleBins) candidates.Add(Path.Combine(clientRoot, rel, fileName));
                }
                // Bannerlord.Harmony is a client-first module whose SubModule.OnSubModuleLoad
                // touches System.Windows.Forms (hotkey plumbing). The dedicated server only
                // bundles Microsoft.NETCore.App, so serve the official .NET 8 Desktop
                // assemblies from the local SDK/runtime installation to the server process.
                string desktopOverride = Environment.GetEnvironmentVariable("WOTR_COOP_WINDOWSDESKTOP_DIR");
                if (!string.IsNullOrEmpty(desktopOverride)) candidates.Add(Path.Combine(desktopOverride, fileName));
                foreach (string candidate in candidates)
                {
                    if (!File.Exists(candidate)) continue;
                    // Candidate paths stay internal; only the assembly identity is logged.
                    Log("Resolving " + args.Name + " -> resolved from configured probe folders");
                    return Assembly.LoadFrom(candidate);
                }
                Log("Resolve MISS " + args.Name + " requestedBy=" + (args.RequestingAssembly == null ? "<null>" : args.RequestingAssembly.FullName));
                return null;
            }
            catch (Exception ex)
            {
                Log("Resolve EXCEPTION for " + args.Name + ": " + ex.GetType().Name);
                return null;
            }
        }

        // AutoSync is compiled in memory by Coop at startup. The only adapter hook
        // is a null guard for its GarrisonPartyComponent interceptor. It never
        // enables source export, writes generated code, or patches export methods.
        private static void RegisterAutoSyncGuardHook()
        {
            if (_autoSyncGuardRegistered) return;
            _autoSyncGuardRegistered = true;
            AppDomain.CurrentDomain.AssemblyLoad += OnAssemblyLoadedForAutoSyncGuard;
            foreach (Assembly loaded in AppDomain.CurrentDomain.GetAssemblies())
                InstallAutoSyncGuardWhenLoaded(loaded);
        }

        private static void OnAssemblyLoadedForAutoSyncGuard(object sender, AssemblyLoadEventArgs e)
        {
            InstallAutoSyncGuardWhenLoaded(e.LoadedAssembly);
        }

        private static void InstallAutoSyncGuardWhenLoaded(Assembly assembly)
        {
            try
            {
                if (assembly == null) return;
                AssemblyName name = assembly.GetName();
                if (!string.Equals(name.Name, "AutoSync", StringComparison.OrdinalIgnoreCase)) return;
                WotrRuntime.InstallAutoSyncNullGuards(assembly);
            }
            catch (Exception ex)
            {
                Log("AutoSync null-guard hook failed: " + ex.GetType().Name);
            }
        }

        // Per-frame path: only idempotent guard installation and bounded repair
        // ticks. No campaign sampling unless opt-in redacted diagnostics are on.
        protected override void OnApplicationTick(float dt)
        {
            base.OnApplicationTick(dt);
            WotrRuntime.EnsureCampaignLifecycleIsolationInstalled();
            // Server-only: the dedicated loader reads NavalDLC's Main_map when WarSails
            // is on, while the client reads DADG's Main_map. Align the server to DADG.
            WotrDedicatedMapPatch.EnsureInstalled();
            // Server-only bounds protection for weather lookups on the larger WOTR
            // map. Client builds may use a different weather wrapper, so the same
            // input protection is applied here for dedicated-server parity.
            WotrWeatherGridGuard.EnsureInstalled();
            WotrNavigationRepair.Install();
            WotrRiverRescue.Tick();
            WotrStuckUnsticker.Tick();
            WotrSettlementAccessRepair.Install();
            WotrNavigationRepair.RepairAiMoveTargetPoints();
            WotrForcedPositionGuard.Install();
            WotrStuckUnsticker.Install();
            // A Coop-generated save can deserialize Village with Bound == null.
            // Restore the relation from WOTR's XML on both roles; the same
            // repair also runs just before the client nameplate initializer.
            WotrVillageBoundRepair.EnsureInstalledAndRepair();
            // Do not sample MobileParty getters from the engine application tick.
            // The per-frame path stays limited to idempotent install attempts and
            // no campaign object access.
        }

        internal static void Log(string message)
        {
            try
            {
                string line = "[" + DateTime.Now.ToString("HH:mm:ss.fff") + "] [WOTR.CoopAdapter] "
                    + WotrPrivacy.Sanitize(message) + Environment.NewLine;
                if (string.IsNullOrEmpty(LogPath)) return;
                string directory = Path.GetDirectoryName(LogPath);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                File.AppendAllText(LogPath, line);
            }
            catch (Exception)
            {
                // Logging is best-effort and must not affect campaign execution.
            }
        }

        /// <summary>Opt-in verbose trace (WOTR_COOP_DIAG=1); redacted even when enabled.</summary>
        internal static void Diag(string message)
        {
            if (!WotrPrivacy.DiagnosticsEnabled) return;
            try
            {
                string line = "[" + DateTime.Now.ToString("HH:mm:ss.fff") + "] [WOTR.CoopAdapter][diag] "
                    + WotrPrivacy.SanitizeDiagnostic(message) + Environment.NewLine;
                if (string.IsNullOrEmpty(LogPath)) return;
                string directory = Path.GetDirectoryName(LogPath);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                File.AppendAllText(LogPath, line);
            }
            catch (Exception)
            {
                // Optional diagnostics must never affect gameplay.
            }
        }
    }
}
