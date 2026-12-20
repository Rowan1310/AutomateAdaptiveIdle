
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

    private static int WakeRequested = 1;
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

            if (automateType == null)
            {
                monitor.Log(
                    "Automate was not found.",
                    LogLevel.Warn
                );
                return;
            }

            MethodInfo? updateMethod = AccessTools.Method(
                automateType,
                "OnUpdateTicked"
            );

            CountdownField = AccessTools.Field(
                automateType,
                "AutomateCountdown"
            );

            if (updateMethod == null || CountdownField == null)
            {
                monitor.Log(
                    "Could not locate Automate update members.",
                    LogLevel.Warn
                );
                return;
            }

            MethodInfo prefix = AccessTools.Method(
                typeof(AutomatePatcher),
                nameof(Prefix)
            )!;

            harmony.Patch(
                updateMethod,
                prefix: new HarmonyMethod(prefix)
            );

            IsPatched = true;

            monitor.Log(
                "Event-driven Automate patch installed.",
                LogLevel.Info
            );
        }
        catch (Exception ex)
        {
            monitor.Log(
                $"Failed to install event-driven patch:\n{ex}",
                LogLevel.Error
            );
        }
    }

    public static void Wake()
    {
        if (!IsPatched)
            return;

        Interlocked.Exchange(ref WakeRequested, 1);
    }

    private static bool Prefix(object __instance)
    {
        try
        {
            // No event: skip Automate's entire update method.
            if (Interlocked.Exchange(ref WakeRequested, 0) == 0)
                return false;

            // Ensure Automate doesn't reject the requested run
            // because its own countdown hasn't expired.
            CountdownField?.SetValue(__instance, 0);

            return true;
        }
        catch (Exception ex)
        {
            Monitor?.Log(
                $"Event-driven update failed:\n{ex}",
                LogLevel.Error
            );

            // Fail safe: allow vanilla Automate to run.
            return true;
        }
    }
}
