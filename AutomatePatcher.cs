
using System;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using StardewModdingAPI;

namespace Rowan1310.AutomateAdaptiveIdle;

internal static class AutomatePatcher
{
    private static IMonitor? Monitor;
    private static FieldInfo? CountdownField;

    private static int AutomationAwake = 1;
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
                monitor.Log("Automate types not found.", LogLevel.Warn);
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
                monitor.Log("Required Automate members not found.", LogLevel.Warn);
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
            Interlocked.Exchange(ref AutomationAwake, 1);

            IsPatched = true;

            monitor.Log(
                "AdaptiveIdle diagnostic patch installed.",
                LogLevel.Info
            );
        }
        catch (Exception ex)
        {
            CountdownField = null;
            Interlocked.Exchange(ref AutomationAwake, 1);
            IsPatched = false;

            monitor.Log(
                $"Patch failed. Automate remains allowed:\n{ex}",
                LogLevel.Error
            );
        }
    }

    public static void Wake(string reason)
    {
        if (!IsPatched)
            return;

        int generation = Interlocked.Increment(ref WakeGeneration);

        Interlocked.Exchange(ref AutomationAwake, 1);

        Monitor?.Log(
            $"WAKE RECEIVED: {reason}. Generation: {generation}",
            LogLevel.Trace
        );
    }

    private static void UpdatePrefix(
        object __instance,
        out int __state
    )
    {
        __state = Volatile.Read(ref WakeGeneration);

        if (Volatile.Read(ref AutomationAwake) != 1)
            return;

        try
        {
            CountdownField?.SetValue(__instance, 0);

            Monitor?.Log(
                "UPDATE PREFIX: Automate awake; countdown reset.",
                LogLevel.Trace
            );
        }
        catch (Exception ex)
        {
            Monitor?.Log(
                $"Countdown reset failed:\n{ex}",
                LogLevel.Warn
            );
        }
    }

    private static void UpdatePostfix(int __state)
    {
        if (Volatile.Read(ref WakeGeneration) == __state)
        {
            Interlocked.Exchange(ref AutomationAwake, 0);

            Monitor?.Log(
                "UPDATE POSTFIX: Automate entered sleep.",
                LogLevel.Trace
            );
        }
        else
        {
            Interlocked.Exchange(ref AutomationAwake, 1);

            Monitor?.Log(
                "UPDATE POSTFIX: New wake event detected; staying awake.",
                LogLevel.Trace
            );
        }
    }

    private static bool MachineGroupPrefix()
    {
        bool allowed = Volatile.Read(ref AutomationAwake) == 1;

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
