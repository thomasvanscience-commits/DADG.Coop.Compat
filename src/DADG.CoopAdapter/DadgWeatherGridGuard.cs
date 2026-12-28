using System;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Map;
using TaleWorlds.Library;

namespace DADG.CoopAdapter
{
    /// <summary>
    /// Server-only bounds guard for the vanilla weather-node grid.
    ///
    /// DefaultMapWeatherModel.GetNodePositionForWeather computes
    /// xIndex = (int)(pos.x / (terrainSize.x / DefaultWeatherNodeDimension))
    /// and indexes _weatherDataCache[yIndex * dim + xIndex] without clamping.
    /// The total-conversion weather wrapper is available on the client but not on
    /// the dedicated server. Parties that drift beyond the terrain bounds can then
    /// throw IndexOutOfRangeException on every movement tick and stall the
    /// parallel moving-party simulation.
    ///
    /// This patch applies the same coordinate clamp server-side and suppresses
    /// any residual grid exception so a single out-of-bounds party cannot abort
    /// the tick of all other moving parties.
    /// </summary>
    internal static class DadgWeatherGridGuard
    {
        private static int _installed;
        private static int _clamped;
        private static int _suppressed;
        private static int _errors;

        internal static bool IsInstalled
        {
            get { return Volatile.Read(ref _installed) != 0; }
        }

        internal static int EnsureInstalled()
        {
            if (!SubModule.IsServer) return 0;
            if (Volatile.Read(ref _installed) != 0) return 1;
            try
            {
                Type target = typeof(DefaultMapWeatherModel);
                Harmony harmony = new Harmony("dadg.coop.adapter.weatherguard.server");
                Patch(harmony, target, "GetWeatherEventInPosition",
                    prefix: "GetWeatherEventInPositionPrefix",
                    finalizer: "GetWeatherEventInPositionFinalizer");
                Patch(harmony, target, "GetWeatherEffectOnTerrainForPosition",
                    prefix: "GetWeatherEffectOnTerrainForPositionPrefix",
                    finalizer: "GetWeatherEffectOnTerrainForPositionFinalizer");
                Patch(harmony, target, "UpdateWeatherForPosition",
                    prefix: "UpdateWeatherForPositionPrefix");
                Patch(harmony, target, "GetSnowAndRainDataForPosition",
                    prefix: "GetSnowAndRainDataForPositionPrefix");
                Patch(harmony, target, "GetWindForPosition",
                    prefix: "GetWindForPositionPrefix");
                Interlocked.Exchange(ref _installed, 1);
                SubModule.Log("DADG weather-grid guard: installed server-only clamp on "
                    + target.FullName + " (mirrors DadgMapWeatherModel.ClampToWeatherGrid)");
                return 1;
            }
            catch (Exception ex)
            {
                SubModule.Log("DADG weather-grid guard setup failed: " + ex.GetType().Name);
                return 0;
            }
        }

        private static void Patch(Harmony harmony, Type target, string name, string prefix = null, string finalizer = null)
        {
            MethodInfo method = target.GetMethod(name,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (method == null)
            {
                SubModule.Log("DADG weather-grid guard: method not found: " + target.FullName + "." + name);
                return;
            }
            HarmonyMethod pre = prefix == null ? null
                : new HarmonyMethod(typeof(DadgWeatherGridGuard).GetMethod(prefix, BindingFlags.NonPublic | BindingFlags.Static));
            HarmonyMethod fin = finalizer == null ? null
                : new HarmonyMethod(typeof(DadgWeatherGridGuard).GetMethod(finalizer, BindingFlags.NonPublic | BindingFlags.Static));
            harmony.Patch(method, prefix: pre, finalizer: fin);
        }

        private static void GetWeatherEventInPositionPrefix(ref Vec2 pos)
        {
            pos = Clamp(pos);
        }

        private static void GetWeatherEffectOnTerrainForPositionPrefix(ref Vec2 pos)
        {
            pos = Clamp(pos);
        }

        private static void UpdateWeatherForPositionPrefix(ref CampaignVec2 position)
        {
            CampaignVec2 clamped = Clamp(position);
            position = new CampaignVec2(clamped.ToVec2(), position.IsOnLand);
        }

        private static void GetSnowAndRainDataForPositionPrefix(ref Vec2 position)
        {
            position = Clamp(position);
        }

        private static void GetWindForPositionPrefix(ref CampaignVec2 position)
        {
            CampaignVec2 clamped = Clamp(position);
            position = new CampaignVec2(clamped.ToVec2(), position.IsOnLand);
        }

        private static Exception GetWeatherEventInPositionFinalizer(Exception __exception, ref MapWeatherModel.WeatherEvent __result)
        {
            if (__exception == null) return null;
            ReportSuppress(__exception);
            __result = MapWeatherModel.WeatherEvent.Clear;
            return null;
        }

        private static Exception GetWeatherEffectOnTerrainForPositionFinalizer(Exception __exception, ref MapWeatherModel.WeatherEventEffectOnTerrain __result)
        {
            if (__exception == null) return null;
            ReportSuppress(__exception);
            __result = MapWeatherModel.WeatherEventEffectOnTerrain.Default;
            return null;
        }

        private static void ReportSuppress(Exception ex)
        {
            int n = Interlocked.Increment(ref _suppressed);
            if (n <= 10 || (n % 100) == 0)
            {
                    SubModule.Log("DADG weather-grid guard: suppressed#" + n + " " + ex.GetType().Name);
            }
        }

        private static Vec2 Clamp(Vec2 pos)
        {
            try
            {
                Campaign campaign = Campaign.Current;
                IMapScene mapScene = campaign == null ? null : campaign.MapSceneWrapper;
                if (mapScene == null) return pos;
                Vec2 terrainSize = mapScene.GetTerrainSize();
                if (terrainSize.X <= 0f || terrainSize.Y <= 0f) return pos;
                if (float.IsNaN(pos.X) || float.IsInfinity(pos.X) || float.IsNaN(pos.Y) || float.IsInfinity(pos.Y))
                {
                    return Vec2.Zero;
                }
                float maxX = terrainSize.X - 0.001f;
                float maxY = terrainSize.Y - 0.001f;
                int dim = campaign.DefaultWeatherNodeDimension;
                if (dim > 1)
                {
                    maxX = Math.Min(maxX, (dim - 0.0001f) * (terrainSize.X / dim));
                    maxY = Math.Min(maxY, (dim - 0.0001f) * (terrainSize.Y / dim));
                }
                float x = Math.Max(0f, Math.Min(pos.X, maxX));
                float y = Math.Max(0f, Math.Min(pos.Y, maxY));
                if (x != pos.X || y != pos.Y)
                {
                    int n = Interlocked.Increment(ref _clamped);
                    if (n <= 10 || (n % 500) == 0)
                    {
                        SubModule.Log("DADG weather-grid guard: clamped#" + n + " (coordinates omitted)");
                    }
                    return new Vec2(x, y);
                }
            }
            catch (Exception ex)
            {
                int n = Interlocked.Increment(ref _errors);
                if (n <= 5) SubModule.Log("DADG weather-grid guard clamp failed: " + ex.GetType().Name);
            }
            return pos;
        }

        private static CampaignVec2 Clamp(CampaignVec2 position)
        {
            Vec2 clamped = Clamp(position.ToVec2());
            return new CampaignVec2(clamped, position.IsOnLand);
        }
    }
}
