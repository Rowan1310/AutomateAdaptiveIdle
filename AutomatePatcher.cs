
using System.Collections;
using System.Reflection;
using HarmonyLib;
using StardewModdingAPI;

namespace Rowan1310.AutomateAdaptiveIdle;

internal static class AutomatePatcher
{
    private static IMonitor? Monitor;

    private static FieldInfo? CountdownField;
    private static FieldInfo? MachineManagerField;

    private static MethodInfo? GetGroupsMethod;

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

            if (automateType == null)
            {
                monitor.Log(
                    "Automate was not found. Adaptive idle will remain inactive.",
                    LogLevel.Warn
                );

                return;
            }

            MethodInfo? updateMethod = AccessTools.Method(
                automateType,
                "OnUpdateTicked"
            );

            if (updateMethod == null)
            {
                monitor.Log(
                    "Could not find Automate.OnUpdateTicked.",
                    LogLevel.Warn
                );

                return;
            }

            CountdownField = AccessTools.Field(
                automateType,
                "AutomateCountdown"
            );

            MachineManagerField = AccessTools.Field(
                automateType,
                "MachineManager"
            );

            if (CountdownField == null || MachineManagerField == null)
            {
                monitor.Log(
                    "Could not locate Automate internal fields.",
                    LogLevel.Warn
                );

                return;
            }

            MethodInfo prefix = AccessTools.Method(
                typeof(AutomatePatcher),
                nameof(Prefix)
            )!;

            MethodInfo postfix = AccessTools.Method(
                typeof(AutomatePatcher),
                nameof(Postfix)
            )!;

            harmony.Patch(
                updateMethod,
                prefix: new HarmonyMethod(prefix),
                postfix: new HarmonyMethod(postfix)
            );

            IsPatched = true;

            monitor.Log(
                "Successfully patched Automate update loop.",
                LogLevel.Info
            );
        }
        catch (Exception ex)
        {
            monitor.Log(
                $"Failed to patch Automate:\n{ex}",
                LogLevel.Error
            );
        }
    }

    private static void Prefix(
        object __instance,
        out bool __state
    )
    {
        __state = false;

        try
        {
            if (!ModEntry.Instance.Config.Enabled)
                return;

            if (!StardewModdingAPI.Context.IsWorldReady)
                return;

            if (CountdownField == null)
                return;

            int countdown = (int)(
                CountdownField.GetValue(__instance) ?? 0
            );

            // Only inspect machine groups when an automation
            // cycle is about to run.
            if (countdown > 1)
                return;

            if (!AreAllMachinesIdle(__instance))
                return;

            // Remember that the original Automate update
            // is about to reach its normal automation cycle.
            __state = true;
        }
        catch (Exception ex)
        {
            Monitor?.Log(
                $"Idle detection failed; using normal Automate behavior.\n{ex}",
                LogLevel.Warn
            );

            __state = false;
        }
    }

    private static void Postfix(
        object __instance,
        bool __state
    )
    {
        if (!__state)
            return;

        try
        {
            if (CountdownField == null)
                return;

            int idleTicks = ModEntry.Instance.Config.IdleIntervalTicks;

            idleTicks = Math.Clamp(idleTicks, 60, 600);

            // Automate has already performed its normal update.
            // Extend the next countdown while machines are idle.
            CountdownField.SetValue(
                __instance,
                idleTicks
            );
        }
        catch (Exception ex)
        {
            Monitor?.Log(
                $"Couldn't adjust Automate countdown:\n{ex}",
                LogLevel.Warn
            );
        }
    }

    private static bool AreAllMachinesIdle(object automateInstance)
    {
        try
        {
            if (MachineManagerField == null)
                return false;

            object? manager = MachineManagerField.GetValue(
                automateInstance
            );

            if (manager == null)
                return false;

            Type managerType = manager.GetType();

            MethodInfo? getGroups = managerType.GetMethod(
                "GetActiveMachineGroups",
                BindingFlags.Instance |
                BindingFlags.Public |
                BindingFlags.NonPublic
            );

            if (getGroups == null)
                return false;

            object? result = getGroups.Invoke(manager, null);

            if (result is not IEnumerable groups)
                return false;

            foreach (object? group in groups)
            {
                if (group == null)
                    continue;

                PropertyInfo? machinesProperty = group.GetType()
                    .GetProperty(
                        "Machines",
                        BindingFlags.Instance |
                        BindingFlags.Public |
                        BindingFlags.NonPublic
                    );

                if (machinesProperty == null)
                    return false;

                object? machinesObject = machinesProperty.GetValue(group);

                if (machinesObject is not IEnumerable machines)
                    return false;

                foreach (object? machine in machines)
                {
                    if (machine == null)
                        continue;

                    MethodInfo? getState = machine.GetType().GetMethod(
                        "GetState",
                        BindingFlags.Instance |
                        BindingFlags.Public |
                        BindingFlags.NonPublic
                    );

                    if (getState == null)
                        return false;

                    object? state = getState.Invoke(machine, null);

                    if (state == null)
                        return false;

                    string stateName = state.ToString() ?? "";

                    // Empty is deliberately considered active.
                    // It may have input waiting in a connected chest.
                    if (stateName == "Empty" || stateName == "Done")
                        return false;

                    if (stateName != "Processing" &&
                        stateName != "Disabled")
                    {
                        return false;
                    }
                }
            }

            return true;
        }
        catch (Exception ex)
        {
            Monitor?.Log(
                $"Could not inspect Automate machine states:\n{ex}",
                LogLevel.Warn
            );

            // Fail open: never slow Automate when uncertain.
            return false;
        }
    }
}
