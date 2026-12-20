
using System;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using StardewModdingAPI;

namespace Rowan1310.AutomateAdaptiveIdle;

internal static class AutomatePatcher
{
    private const int AwakeDurationTicks = 120;

    private static IMonitor? Monitor;
    private static FieldInfo? CountdownField;

    private static int AwakeTicksRemaining;
    private static int WakeGeneration;
    private static bool IsPatched;

    public static void Apply(Harmony harmony, IMonitor monitor)
    {
        if (IsPatched)
            return;

        Monitor = monitor;

        try
        {
            Type? automateType = AccessTools.TypeByName(
                "Pathoschild.Stardew.Automate.ModEntry"
            );

            Type? machineGroupType = AccessTools.TypeByName(
                "Pathoschild.Stardew.Automate.Framework.MachineGroup"
            );

            if (automateType == null || machineGroupType == null)
            {
                monitor.Log(
                    "Automate types not found. Patch was not installed.",
                    LogLevel.Warn
                );
                return;
            }

            MethodInfo? updateMethod = AccessTools.Method(
                automateType,
                "OnUpdateTicked"
            );

            MethodInfo? groupMethod = AccessTools.Method(
                machineGroupType,
                "Automate"
            );

            FieldInfo? countdownField = AccessTools.Field(
                automateType,
                "AutomateCountdown"
            );

            if (updateMethod == null ||
                groupMethod == null ||
                countdownField == null)
            {
                monitor.Log(
                    "Required Automate members not found. Patch was not installed.",
                    LogLevel.Warn
                );
                return;
            }

            MethodInfo updatePrefix = AccessTools.Method(
                typeof(AutomatePatcher),
                nameof(UpdatePrefix)
            )!;

            MethodInfo updatePostfix = AccessTools.Method(
                typeof(AutomatePatcher),
                nameof(UpdatePostfix)
            )!;

            MethodInfo groupPrefix = AccessTools.Method(
                typeof(AutomatePatcher),
                nameof(MachineGroupPrefix)
            )!;

            harmony.Patch(
                groupMethod,
                prefix: new HarmonyMethod(groupPrefix)
            );

            harmony.Patch(
                updateMethod,
                prefix: new HarmonyMethod(updatePrefix),
                postfix: new HarmonyMethod(updatePostfix)
            );

            CountdownField = countdownField;

            Interlocked.Exchange(ref AwakeTicksRemaining, 0);
            Interlocked.Exchange(ref WakeGeneration, 0);

            IsPatched = true;

            monitor.Log(
                $"Adaptive event-driven patch installed. Awake window: {AwakeDurationTicks} ticks.",
                LogLevel.Info
            );
        }
        catch (Exception ex)
        {
            CountdownField = null;
            Interlocked.Exchange(ref AwakeTicksRemaining, 0);
            IsPatched = false;

            monitor.Log(
                $"Patch failed:\n{ex}",
                LogLevel.Error
            );
        }
    }

    public static void Wake(string reason)
    {
        if (!IsPatched)
            return;

        int generation = Interlocked.Increment(
            ref WakeGeneration
        );

        Interlocked.Exchange(
            ref AwakeTicksRemaining,
            AwakeDurationTicks
        );

        Monitor?.Log(
            $"WAKE: {reason}. Generation: {generation}. Active window: {AwakeDurationTicks} ticks.",
            LogLevel.Trace
        );
    }

    private static void UpdatePrefix(
        object __instance,
        out int __state
    )
    {
        __state = Volatile.Read(ref WakeGeneration);

        if (Volatile.Read(ref AwakeTicksRemaining) <= 0)
            return;

        try
        {
            CountdownField?.SetValue(__instance, 0);
        }
        catch (Exception ex)
        {
            Monitor?.Log(
                $"Could not reset Automate countdown:\n{ex}",
                LogLevel.Warn
            );
        }
    }

    private static void UpdatePostfix(int __state)
    {
        if (Volatile.Read(ref WakeGeneration) != __state)
            return;

        int remaining = Volatile.Read(
            ref AwakeTicksRemaining
        );

        if (remaining <= 0)
            return;

        int after = Interlocked.Decrement(
            ref AwakeTicksRemaining
        );

        if (after <= 0)
        {
            Interlocked.Exchange(
                ref AwakeTicksRemaining,
                0
            );

            Monitor?.Log(
                "SLEEP: Automate active window expired.",
                LogLevel.Trace
            );
        }
    }

    private static bool MachineGroupPrefix()
    {
        bool allowed = Volatile.Read(
            ref AwakeTicksRemaining
        ) > 0;

        if (allowed)
        {
            Monitor?.Log(
                "MACHINE GROUP: Processing allowed.",
                LogLevel.Trace
            );
        }

        return allowed;
    }
}
