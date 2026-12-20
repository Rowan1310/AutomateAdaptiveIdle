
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

    public static void Apply(
        Harmony harmony,
        IMonitor monitor
    )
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
                    "Could not locate Automate ModEntry or MachineGroup. No patches were applied; Automate will remain untouched.",
                    LogLevel.Warn
                );
                return;
            }

            MethodInfo? updateMethod = AccessTools.Method(
                automateType,
                "OnUpdateTicked"
            );

            MethodInfo? automateGroupMethod = AccessTools.Method(
                machineGroupType,
                "Automate"
            );

            FieldInfo? countdownField = AccessTools.Field(
                automateType,
                "AutomateCountdown"
            );

            if (
                updateMethod == null ||
                automateGroupMethod == null ||
                countdownField == null
            )
            {
                monitor.Log(
                    "Could not locate required Automate members. No patches were applied; Automate will remain untouched.",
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

            // Gate the actual machine processing first.
            harmony.Patch(
                automateGroupMethod,
                prefix: new HarmonyMethod(groupPrefix)
            );

            // Keep Automate's complete update method running.
            // This preserves GMCM registration and reload bookkeeping.
            harmony.Patch(
                updateMethod,
                prefix: new HarmonyMethod(updatePrefix),
                postfix: new HarmonyMethod(updatePostfix)
            );

            CountdownField = countdownField;

            Interlocked.Exchange(ref AutomationAwake, 1);

            IsPatched = true;

            monitor.Log(
                "Event-driven Automate patch installed on MachineGroup.Automate.",
                LogLevel.Info
            );
        }
        catch (Exception ex)
        {
            // Fail open: never leave Automate blocked after an error.
            CountdownField = null;

            Interlocked.Exchange(ref AutomationAwake, 1);

            IsPatched = false;

            monitor.Log(
                $"Failed to install event-driven patch. Automate will remain allowed to run:\n{ex}",
                LogLevel.Error
            );
        }
    }

    public static void Wake()
    {
        if (!IsPatched)
            return;

        // Every event gets a new generation.
        Interlocked.Increment(ref WakeGeneration);

        // Keep the active state until a complete cycle finishes.
        Interlocked.Exchange(ref AutomationAwake, 1);
    }

    private static void UpdatePrefix(
        object __instance,
        out int __state
    )
    {
        __state = Volatile.Read(ref WakeGeneration);

        if (Volatile.Read(ref AutomationAwake) == 1)
        {
            try
            {
                // Trigger the next complete Automate cycle.
                CountdownField?.SetValue(__instance, 0);
            }
            catch (Exception ex)
            {
                Monitor?.Log(
                    $"Couldn't reset Automate countdown. Normal timing will be used:\n{ex}",
                    LogLevel.Warn
                );
            }
        }
    }

    private static void UpdatePostfix(int __state)
    {
        // Sleep only after the entire update cycle.
        // If a new event arrived during processing,
        // preserve the awake state for the next cycle.
        if (Volatile.Read(ref WakeGeneration) == __state)
        {
            Interlocked.Exchange(ref AutomationAwake, 0);
        }
        else
        {
            Interlocked.Exchange(ref AutomationAwake, 1);
        }
    }

    private static bool MachineGroupPrefix()
    {
        // This is called for each machine group.
        // All groups in an active cycle remain allowed.
        return Volatile.Read(ref AutomationAwake) == 1;
    }
}
