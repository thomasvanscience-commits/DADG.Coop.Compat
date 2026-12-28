using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TaleWorlds.CampaignSystem.TournamentGames;
using TaleWorlds.Core;

namespace WOTR.TournamentCompat
{
    internal static class TournamentCompatPatches
    {
        private const string HarmonyId = "wotr.tournamentcompat";
        private const string FightTypeName = "TaleWorlds.CampaignSystem.TournamentGames.FightTournamentGame";
        private const string DadgFightingTypeName = "DellarteDellaGuerra.Tournament.Api.DadgFightingTournament";

        private static readonly HashSet<string> PatchedTargets = new HashSet<string>(StringComparer.Ordinal);
        private static Harmony _harmony;
        private static bool _enabledChecked;
        private static bool _corePatched;
        private static bool _missionsPatched;
        private static bool _missionsUnavailableLogged;
        private static bool _missionPatchFailureLogged;

        public static bool IsEnabled { get; private set; }
        public static void EnsureInstalled()
        {
            if (!_enabledChecked)
            {
                _enabledChecked = true;
                IsEnabled = !IsDisabledByEnvironment();
                Log("EnsureInstalled enter; enabled=" + IsEnabled);
                if (!IsEnabled)
                {
                    return;
                }
            }

            if (!IsEnabled)
            {
                return;
            }

            try
            {
                if (_harmony == null)
                {
                    _harmony = new Harmony(HarmonyId);
                }

                if (!_corePatched)
                {
                    Assembly gameInterface = LoadAssembly("GameInterface", out Exception gameInterfaceError);
                    if (gameInterface == null)
                    {
                        Log("GameInterface assembly not available yet: " + gameInterfaceError?.GetType().Name);
                        return;
                    }

                    bool ok = true;
                    ok &= PatchTranspiler(gameInterface, "GameInterface.Services.Tournaments.TournamentGameInterface", "TryResolveFreezeContext");
                    ok &= PatchTranspiler(gameInterface, "GameInterface.Services.Tournaments.TournamentGameInterface", "TryApplyLockedPrize");
                    ok &= PatchTranspiler(gameInterface, "GameInterface.Services.Tournaments.Handlers.TournamentSessionHandler", "TryResolveJoinSession");
                    ok &= PatchTranspiler(gameInterface, "GameInterface.Services.Tournaments.Handlers.TournamentStateSyncHandler", "CreateStateSnapshot");
                    ok &= PatchPrefix(gameInterface, "GameInterface.Services.Tournaments.UI.CoopTournamentCampaignBehavior", "IsSupportedTournament", nameof(IsSupportedTournamentPrefix));
                    ok &= PatchPrefix(gameInterface, "GameInterface.Services.Tournaments.TournamentGameInterface", "LockPrizeForFrozenRoster", nameof(LockPrizeForFrozenRosterPrefix));

                    if (!ok)
                    {
                        Log("Core patches incomplete; will retry on a later lifecycle callback.");
                        return;
                    }

                    _corePatched = true;
                    Log("Core patches installed.");
                }

                TryPatchMissions();
            }
            catch (Exception ex)
            {
                Log("EnsureInstalled exception: " + ex.GetType().Name);
            }
        }

        private static void TryPatchMissions()
        {
            if (_missionsPatched)
            {
                return;
            }

            Assembly missions = LoadAssembly("Missions", out Exception missionsError);
            if (missions == null)
            {
                if (!_missionsUnavailableLogged)
                {
                    _missionsUnavailableLogged = true;
                    Log("Missions assembly not available; skipping mission launcher patch (expected on a dedicated server): " + missionsError?.GetType().Name);
                }
                return;
            }

            bool patched = PatchTranspiler(missions, "Missions.Tournaments.CoopTournamentLauncher", "OpenCoopTournament");
            if (patched)
            {
                _missionsPatched = true;
                Log("Missions launcher patch installed.");
            }
            else if (!_missionPatchFailureLogged)
            {
                _missionPatchFailureLogged = true;
                Log("Missions launcher patch failed; cooperative mission entry may still reject DADG tournaments.");
            }
        }

        private static Assembly LoadAssembly(string simpleName, out Exception error)
        {
            error = null;
            foreach (Assembly loaded in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (string.Equals(loaded.GetName().Name, simpleName, StringComparison.OrdinalIgnoreCase))
                {
                    return loaded;
                }
            }

            try
            {
                return Assembly.Load(simpleName);
            }
            catch (Exception ex)
            {
                error = ex;
                return null;
            }
        }

        private static bool PatchTranspiler(Assembly assembly, string typeName, string methodName)
        {
            string key = typeName + "." + methodName;
            if (PatchedTargets.Contains(key))
            {
                return true;
            }

            MethodInfo method = FindMethod(assembly, typeName, methodName);
            if (method == null)
            {
                return false;
            }

            try
            {
                MethodInfo transpilerMethod = typeof(TournamentCompatPatches).GetMethod(
                    nameof(FightTypeCheckTranspiler),
                    BindingFlags.Static | BindingFlags.NonPublic);
                _harmony.Patch(method, transpiler: new HarmonyMethod(transpilerMethod));
                PatchedTargets.Add(key);
                Log("Patched transpiler: " + key);
                return true;
            }
            catch (Exception ex)
            {
                Log("FAILED transpiler " + key + ": " + ex.GetType().Name);
                return false;
            }
        }

        private static bool PatchPrefix(Assembly assembly, string typeName, string methodName, string prefixName)
        {
            string key = typeName + "." + methodName;
            if (PatchedTargets.Contains(key))
            {
                return true;
            }

            MethodInfo method = FindMethod(assembly, typeName, methodName);
            if (method == null)
            {
                return false;
            }

            try
            {
                MethodInfo prefixMethod = typeof(TournamentCompatPatches).GetMethod(
                    prefixName,
                    BindingFlags.Static | BindingFlags.NonPublic);
                _harmony.Patch(method, prefix: new HarmonyMethod(prefixMethod));
                PatchedTargets.Add(key);
                Log("Patched prefix: " + key + " -> " + prefixName);
                return true;
            }
            catch (Exception ex)
            {
                Log("FAILED prefix " + key + ": " + ex.GetType().Name);
                return false;
            }
        }

        private static MethodInfo FindMethod(Assembly assembly, string typeName, string methodName)
        {
            Type type = assembly.GetType(typeName, false);
            if (type == null)
            {
                Log("Type not found: " + typeName);
                return null;
            }

            MethodInfo[] methods = type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(m => string.Equals(m.Name, methodName, StringComparison.Ordinal))
                .ToArray();
            if (methods.Length != 1)
            {
                Log("Method not uniquely found: " + typeName + "." + methodName + " count=" + methods.Length);
                return null;
            }

            return methods[0];
        }

        public static bool IsSupportedRuntimeType(Type type)
        {
            if (type == null)
            {
                return false;
            }

            if (type == typeof(FightTournamentGame))
            {
                return true;
            }

            return string.Equals(type.FullName, DadgFightingTypeName, StringComparison.Ordinal);
        }

        private static bool IsSupportedTournamentPrefix(TournamentGame tournamentGame, ref bool __result)
        {
            __result = tournamentGame != null && IsSupportedRuntimeType(tournamentGame.GetType());
            return false;
        }

        private static bool LockPrizeForFrozenRosterPrefix(FightTournamentGame tournamentGame, ref ItemObject __result)
        {
            try
            {
                if (tournamentGame != null &&
                    string.Equals(tournamentGame.GetType().FullName, DadgFightingTypeName, StringComparison.Ordinal))
                {
                    ItemObject prize = tournamentGame.Prize;
                    if (prize != null)
                    {
                        __result = prize;
                        Log("LockPrizeForFrozenRoster: preserved DADG prize");
                        return false;
                    }
                }
            }
            catch (Exception ex)
            {
                Log("LockPrizeForFrozenRoster prefix exception: " + ex.GetType().Name);
            }

            return true;
        }

        private static IEnumerable<CodeInstruction> FightTypeCheckTranspiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            List<CodeInstruction> input = instructions.ToList();
            List<CodeInstruction> output = new List<CodeInstruction>(input.Count);
            MethodInfo helper = typeof(TournamentCompatPatches).GetMethod(
                nameof(IsSupportedRuntimeType),
                BindingFlags.Static | BindingFlags.Public);
            int replaced = 0;

            for (int i = 0; i < input.Count; i++)
            {
                if (i + 2 < input.Count &&
                    IsFightTournamentToken(input[i]) &&
                    IsGetTypeFromHandle(input[i + 1]) &&
                    IsTypeComparison(input[i + 2], out bool isInequality))
                {
                    CodeInstruction first = input[i];
                    CodeInstruction call = new CodeInstruction(OpCodes.Call, helper);
                    call.labels.AddRange(first.labels);
                    if (first.blocks != null)
                    {
                        call.blocks.AddRange(first.blocks);
                    }

                    output.Add(call);
                    if (isInequality)
                    {
                        output.Add(new CodeInstruction(OpCodes.Ldc_I4_0));
                        output.Add(new CodeInstruction(OpCodes.Ceq));
                    }

                    replaced++;
                    i += 2;
                    continue;
                }

                output.Add(input[i]);
            }

            string methodLabel = original == null
                ? "<unknown>"
                : (original.DeclaringType == null ? "" : original.DeclaringType.FullName + ".") + original.Name;
            Log("FightTypeCheckTranspiler " + methodLabel + ": replaced=" + replaced);
            if (replaced != 1)
            {
                throw new InvalidOperationException(
                    "Expected exactly 1 FightTournamentGame type check in " + methodLabel + ", found " + replaced);
            }

            return output;
        }

        private static bool IsFightTournamentToken(CodeInstruction instruction)
        {
            if (instruction.opcode != OpCodes.Ldtoken)
            {
                return false;
            }

            Type type = instruction.operand as Type;
            return type != null && string.Equals(type.FullName, FightTypeName, StringComparison.Ordinal);
        }

        private static bool IsGetTypeFromHandle(CodeInstruction instruction)
        {
            MethodInfo method = instruction.operand as MethodInfo;
            return instruction.opcode == OpCodes.Call &&
                   method != null &&
                   string.Equals(method.Name, "GetTypeFromHandle", StringComparison.Ordinal) &&
                   method.DeclaringType == typeof(Type);
        }

        private static bool IsTypeComparison(CodeInstruction instruction, out bool isInequality)
        {
            isInequality = false;
            MethodInfo method = instruction.operand as MethodInfo;
            if (instruction.opcode != OpCodes.Call || method == null || method.DeclaringType != typeof(Type))
            {
                return false;
            }

            if (string.Equals(method.Name, "op_Equality", StringComparison.Ordinal))
            {
                return true;
            }

            if (string.Equals(method.Name, "op_Inequality", StringComparison.Ordinal))
            {
                isInequality = true;
                return true;
            }

            return false;
        }

        private static bool IsDisabledByEnvironment()
        {
            string disable = Environment.GetEnvironmentVariable("WOTR_TOURNAMENT_COMPAT_DISABLE");
            if (!string.IsNullOrEmpty(disable) &&
                (disable == "1" || disable.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                 disable.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
                 disable.Equals("on", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            string toggle = Environment.GetEnvironmentVariable("WOTR_TOURNAMENT_COMPAT");
            if (!string.IsNullOrEmpty(toggle) &&
                (toggle == "0" || toggle.Equals("false", StringComparison.OrdinalIgnoreCase) ||
                 toggle.Equals("off", StringComparison.OrdinalIgnoreCase) ||
                 toggle.Equals("disabled", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            return false;
        }

        public static void Log(string message)
        {
            string line = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "] [WOTR.TournamentCompat] " + message;
            try
            {
                Console.WriteLine(line);
            }
            catch
            {
            }

            try
            {
                System.Diagnostics.Debug.WriteLine(line);
            }
            catch
            {
            }
        }
    }
}
