using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using HarmonyLib;
using InnerNet;
using UnityEngine;

namespace SuperNewRoles.Patches;

[HarmonyPatch(typeof(SceneChanger), nameof(SceneChanger.ExitGame))]
internal static class ApplicationExitTrace
{
    internal static bool IsExiting { get; private set; }

    internal static void Write(string message)
    {
        SuperNewRolesPlugin.Logger?.LogInfo($"[ApplicationExit] thread={Environment.CurrentManagedThreadId} {message}");
    }

    [HarmonyPrefix, HarmonyPriority(Priority.First)]
    private static void Prefix()
    {
        IsExiting = true;
        Write("SceneChanger.ExitGame begin");
    }

    [HarmonyPostfix, HarmonyPriority(Priority.Last)]
    private static void Postfix() => Write("SceneChanger.ExitGame returned");

    [HarmonyPatch(typeof(Application), "Internal_ApplicationWantsToQuit")]
    private static class WantsToQuitPatch
    {
        private static bool Prepare() =>
            AccessTools.Method(typeof(Application), "Internal_ApplicationWantsToQuit") != null;

        private static void Prefix() => Write("Application.Internal_ApplicationWantsToQuit begin");

        private static void Postfix(bool __result)
        {
            IsExiting = __result;
            Write($"Application.Internal_ApplicationWantsToQuit returned {__result}");
        }
    }

    [HarmonyPatch]
    private static class ShutdownPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            var targets = new[]
            {
                AccessTools.Method(typeof(Application), "Internal_ApplicationQuit"),
                AccessTools.Method(typeof(PersistentAccountLogger), "OnApplicationQuit"),
                AccessTools.Method(typeof(EOSManager), "OnDestroy"),
                AccessTools.Method(typeof(EOSManager), "DoShutdown"),
                AccessTools.Method(typeof(InnerNetClient), "OnDestroy"),
                AccessTools.Method(typeof(InnerNetClient), "DisconnectInternal")
            };
            foreach (var target in targets)
            {
                if (target != null)
                    yield return target;
            }
        }

        [HarmonyPriority(Priority.First)]
        private static void Prefix(MethodBase __originalMethod, out long __state)
        {
            if (__originalMethod.DeclaringType == typeof(Application))
                IsExiting = true;

            __state = IsExiting ? Stopwatch.GetTimestamp() : 0;
            if (__state != 0)
                Write($"{__originalMethod.DeclaringType.Name}.{__originalMethod.Name} begin");
        }

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(MethodBase __originalMethod, long __state)
        {
            if (__state != 0)
            {
                double elapsedMs = (Stopwatch.GetTimestamp() - __state) * 1000d / Stopwatch.Frequency;
                Write($"{__originalMethod.DeclaringType.Name}.{__originalMethod.Name} returned ({elapsedMs:F1} ms)");
            }
        }

        private static void Finalizer(MethodBase __originalMethod, long __state, Exception __exception)
        {
            if (__state != 0 && __exception != null)
                Write($"{__originalMethod.DeclaringType.Name}.{__originalMethod.Name} threw {__exception.GetType().Name}");
        }
    }
}
