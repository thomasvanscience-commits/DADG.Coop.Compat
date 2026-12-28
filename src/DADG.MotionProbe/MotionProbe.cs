using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.MountAndBlade;

namespace DADG.MotionProbe
{
    /// <summary>
    /// Server-only compatibility repair for Coop v0.1.9's moving-party tick prefix.
    /// The prefix replaces the vanilla ParallelTickMovingParties implementation but
    /// omits its cache write-back. We remove only that in-memory prefix by its
    /// Harmony owner, leaving the original engine tick to run. No game or Coop file
    /// is modified, and no diagnostic sampler or log file is installed.
    /// </summary>
    public class SubModule : MBSubModuleBase
    {
        private const string CoopPatchType = "GameInterface.Services.MobileParties.Patches.ParallelRobustnessPatches";
        private static int _applied;
        private static int _ticks;

        protected override void OnSubModuleLoad()
        {
            base.OnSubModuleLoad();
            if (IsServerRole()) EnsureTickFix();
        }

        protected override void OnApplicationTick(float dt)
        {
            base.OnApplicationTick(dt);
            if (Volatile.Read(ref _applied) != 0 || !IsServerRole()) return;
            // The Coop prefix can be installed after submodule load. Check twice a
            // second; this is a handful of reflection calls, not a per-party loop.
            if ((Interlocked.Increment(ref _ticks) % 30) != 0) return;
            EnsureTickFix();
        }

        private static bool IsServerRole()
        {
            try
            {
                if (string.Equals(Environment.GetEnvironmentVariable("DADG_COOP_SERVER"), "1", StringComparison.Ordinal))
                    return true;
                string[] args = Environment.GetCommandLineArgs();
                foreach (string arg in args)
                {
                    if (arg == null) continue;
                    if (arg.IndexOf("dedicatedcustomserver", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        arg.IndexOf("DedicatedServer.Windows", StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }
            }
            catch (Exception)
            {
                // Role detection is best-effort; the explicit environment switch is preferred.
            }
            return false;
        }

        internal static void EnsureTickFix()
        {
            if (Volatile.Read(ref _applied) != 0) return;
            try
            {
                MethodInfo tick = typeof(CampaignTickCacheDataStore).GetMethod(
                    "ParallelTickMovingParties",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (tick == null) return;

                Patches before = Harmony.GetPatchInfo(tick);
                if (before == null || before.Prefixes == null || before.Prefixes.Count == 0) return;

                var owners = new HashSet<string>(StringComparer.Ordinal);
                foreach (Patch patch in before.Prefixes)
                {
                    MethodInfo patchMethod = patch.PatchMethod;
                    if (patchMethod != null && patchMethod.DeclaringType != null &&
                        string.Equals(patchMethod.DeclaringType.FullName, CoopPatchType, StringComparison.Ordinal))
                    {
                        owners.Add(patch.owner);
                    }
                }
                if (owners.Count == 0) return;

                var harmony = new Harmony("dadg.motionprobe.vanilla-moving-tick");
                foreach (string owner in owners)
                    harmony.Unpatch(tick, HarmonyPatchType.Prefix, owner);

                Patches after = Harmony.GetPatchInfo(tick);
                if (after != null && after.Prefixes != null)
                {
                    foreach (Patch patch in after.Prefixes)
                    {
                        MethodInfo patchMethod = patch.PatchMethod;
                        if (patchMethod != null && patchMethod.DeclaringType != null &&
                            string.Equals(patchMethod.DeclaringType.FullName, CoopPatchType, StringComparison.Ordinal))
                            return; // Still present; retry on a later tick.
                    }
                }

                Interlocked.Exchange(ref _applied, 1);
                Console.WriteLine("[DADG.MotionProbe] removed Coop moving-party prefix owners=" + owners.Count +
                    "; vanilla tick with cache write-back is active");
            }
            catch (Exception ex)
            {
                Console.WriteLine("[DADG.MotionProbe] tick-fix failed: " + ex.GetType().Name);
            }
        }
    }
}
