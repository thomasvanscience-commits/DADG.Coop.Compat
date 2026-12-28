using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace WOTR.CoopAdapter
{
    /// <summary>
    /// The dedicated server reads its campaign map through NavalDLC's lightweight
    /// Main_map scene when WarSails is enabled, while the client reads the WOTR
    /// Main_map. This adapter keeps the server's working scene selection and only
    /// overrides the map extents so both sides agree on the larger WOTR map.
    /// The matching map data must be installed in the server's map folder by the
    /// pack's documented installation procedure; this class never edits files.
    /// </summary>
    internal static class WotrDedicatedMapPatch
    {
        private const string DadgExtentsJson = "{\"borderMin\":[0.0,0.0],\"borderMax\":[1000.0,1120.0],\"borderMaxHeight\":620.0,\"terrainSize\":[1120.0,1120.0]}";
        private static bool _attempted;
        private static bool _installed;

        internal static void EnsureInstalled()
        {
            if (_attempted || _installed || !SubModule.IsServer) return;
            try
            {
                Assembly core = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "DedicatedServer.Core");
                if (core == null) return; // Assembly not loaded yet; retry on a later tick.
                _attempted = true;

                Type iType = core.GetType("A.i", false);
                if (iType == null)
                {
                    Report("server map extent descriptor type not found; extents unchanged");
                    return;
                }

                var harmony = new Harmony("wotr.coop.adapter.dedicatedmap");
                Type mapExtentsType = core.GetType("DedicatedServer.MapExtents", false);
                MethodInfo extentsFromStruct = mapExtentsType == null ? null : mapExtentsType.GetMethod("A", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public, null, new[] { iType }, null);
                if (extentsFromStruct == null || extentsFromStruct.ReturnType != mapExtentsType)
                {
                    Report("server map extent conversion not found; extents unchanged");
                    return;
                }
                harmony.Patch(extentsFromStruct, postfix: new HarmonyMethod(typeof(WotrDedicatedMapPatch).GetMethod(nameof(ExtentsPostfix), BindingFlags.Static | BindingFlags.NonPublic)));
                _installed = true;
                Report("installed: server map extents follow the WOTR map");
            }
            catch (Exception ex)
            {
                Report("install failed: " + ex.GetType().Name);
            }
        }

        private static void ExtentsPostfix(ref object __result)
        {
            try
            {
                Type mapExtentsType = __result == null ? null : __result.GetType();
                MethodInfo parse = mapExtentsType == null ? null : mapExtentsType.GetMethod("Parse", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(string) }, null);
                if (parse == null)
                {
                    Report("server map extent parser not found; extents unchanged");
                    return;
                }
                object extents = parse.Invoke(null, new object[] { DadgExtentsJson });
                if (extents != null)
                {
                    __result = extents;
                    Report("server map extents set to the WOTR map");
                }
            }
            catch (Exception ex)
            {
                Report("extent override failed: " + ex.GetType().Name);
            }
        }

        private static void Report(string message)
        {
            SubModule.Log("WOTR dedicated-map patch: " + message);
        }
    }
}
