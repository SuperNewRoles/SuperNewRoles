using System;
using System.Diagnostics;
using HarmonyLib;
using InnerNet;
using UnityEngine;

namespace SuperNewRoles.Patches;

[HarmonyPatch(typeof(SceneChanger), nameof(SceneChanger.ExitGame))]
internal static class ApplicationExitTrace
{
    private const string ExitTarget = nameof(SceneChanger) + "." + nameof(SceneChanger.ExitGame);
    private static bool IsExiting { get; set; }

    private static void Write(string message)
    {
        SuperNewRolesPlugin.Logger?.LogInfo($"[ApplicationExit] thread={Environment.CurrentManagedThreadId} {message}");
    }

    [HarmonyPrefix, HarmonyPriority(Priority.First)]
    private static void Prefix()
    {
        IsExiting = true;
        Write($"{ExitTarget} begin");
    }

    [HarmonyPostfix, HarmonyPriority(Priority.Last)]
    private static void Postfix() => Write($"{ExitTarget} returned");

    [HarmonyPatch(typeof(Application), nameof(Application.Internal_ApplicationWantsToQuit))]
    private static class WantsToQuitPatch
    {
        private const string Target = nameof(Application) + "." + nameof(Application.Internal_ApplicationWantsToQuit);

        private static void Prefix() => Write($"{Target} begin");

        private static void Postfix(bool __result)
        {
            IsExiting = __result;
            Write($"{Target} returned {__result}");
        }
    }

    private static long BeginShutdown(string target)
    {
        if (!IsExiting)
            return 0;

        long started = Stopwatch.GetTimestamp();
        Write($"{target} begin");
        return started;
    }

    private static void EndShutdown(string target, long started)
    {
        if (started == 0)
            return;

        double elapsedMs = (Stopwatch.GetTimestamp() - started) * 1000d / Stopwatch.Frequency;
        Write($"{target} returned ({elapsedMs:F1} ms)");
    }

    private static void LogShutdownException(string target, long started, Exception exception)
    {
        if (started != 0 && exception != null)
            Write($"{target} threw {exception.GetType().Name}");
    }

    [HarmonyPatch(typeof(Application), nameof(Application.Internal_ApplicationQuit))]
    private static class UnityQuitPatch
    {
        private const string Target = nameof(Application) + "." + nameof(Application.Internal_ApplicationQuit);

        [HarmonyPriority(Priority.First)]
        private static void Prefix(out long __state)
        {
            IsExiting = true;
            __state = BeginShutdown(Target);
        }

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(long __state) => EndShutdown(Target, __state);

        private static void Finalizer(long __state, Exception __exception) =>
            LogShutdownException(Target, __state, __exception);
    }

    [HarmonyPatch(typeof(PersistentAccountLogger), nameof(PersistentAccountLogger.OnApplicationQuit))]
    private static class AccountLoggerQuitPatch
    {
        private const string Target = nameof(PersistentAccountLogger) + "." + nameof(PersistentAccountLogger.OnApplicationQuit);

        [HarmonyPriority(Priority.First)]
        private static void Prefix(out long __state) => __state = BeginShutdown(Target);

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(long __state) => EndShutdown(Target, __state);

        private static void Finalizer(long __state, Exception __exception) =>
            LogShutdownException(Target, __state, __exception);
    }

    [HarmonyPatch(typeof(EOSManager), nameof(EOSManager.OnDestroy))]
    private static class EosDestroyPatch
    {
        private const string Target = nameof(EOSManager) + "." + nameof(EOSManager.OnDestroy);

        [HarmonyPriority(Priority.First)]
        private static void Prefix(out long __state) => __state = BeginShutdown(Target);

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(long __state) => EndShutdown(Target, __state);

        private static void Finalizer(long __state, Exception __exception) =>
            LogShutdownException(Target, __state, __exception);
    }

    [HarmonyPatch(typeof(EOSManager), nameof(EOSManager.DoShutdown))]
    private static class EosShutdownPatch
    {
        private const string Target = nameof(EOSManager) + "." + nameof(EOSManager.DoShutdown);

        [HarmonyPriority(Priority.First)]
        private static void Prefix(out long __state) => __state = BeginShutdown(Target);

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(long __state) => EndShutdown(Target, __state);

        private static void Finalizer(long __state, Exception __exception) =>
            LogShutdownException(Target, __state, __exception);
    }

    [HarmonyPatch(typeof(InnerNetClient), nameof(InnerNetClient.OnDestroy))]
    private static class NetworkDestroyPatch
    {
        private const string Target = nameof(InnerNetClient) + "." + nameof(InnerNetClient.OnDestroy);

        [HarmonyPriority(Priority.First)]
        private static void Prefix(out long __state) => __state = BeginShutdown(Target);

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(long __state) => EndShutdown(Target, __state);

        private static void Finalizer(long __state, Exception __exception) =>
            LogShutdownException(Target, __state, __exception);
    }

    [HarmonyPatch(typeof(InnerNetClient), nameof(InnerNetClient.DisconnectInternal))]
    private static class NetworkDisconnectPatch
    {
        private const string Target = nameof(InnerNetClient) + "." + nameof(InnerNetClient.DisconnectInternal);

        [HarmonyPriority(Priority.First)]
        private static void Prefix(out long __state) => __state = BeginShutdown(Target);

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(long __state) => EndShutdown(Target, __state);

        private static void Finalizer(long __state, Exception __exception) =>
            LogShutdownException(Target, __state, __exception);
    }
}
