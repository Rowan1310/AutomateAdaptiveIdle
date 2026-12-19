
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

    private static object? AutomateInstance;

    private static bool IsPatched;
    private static bool WakePending;

    private static int CurrentIdleIntervalTicks;

    private static readonly Dictionary<Type, MethodInfo>
        StateMethodCache = new();

    private static readonly Dictionary<Type, PropertyInfo>
        MachinesPropertyCache = new();

    private static readonly Dictionary<Type, MethodInfo>
        GroupsMethodCache = new();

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
                    "Automate was not found. Adaptive idle inactive.",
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

            MachineManagerField = AccessTools.Field(
                automateType,
                "MachineManager"
            );

            if (updateMethod == null ||
                CountdownField == null ||
                MachineManagerField == null)
            {
                monitor.Log(
                    "Could not locate Automate internal members.",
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
                "Adaptive idle with progressive backoff enabled.",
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

    public static void Wake()
    {
        try
        {
            if (!IsPatched ||
                !ModEntry.Instance.Config.Enabled)
                return;

            // Reset progressive backoff.
            CurrentIdleIntervalTicks = 0;

            WakePending = true;

            if (AutomateInstance == null ||
                CountdownField == null)
                return;

            int countdown = (int)(
                CountdownField.GetValue(AutomateInstance) ?? 0
            );

            if (countdown > 1)
            {
                CountdownField.SetValue(
                    AutomateInstance,
                    1
                );
            }
        }
        catch (Exception ex)
        {
            Monitor?.Log(
                $"Could not wake Automate:\n{ex}",
                LogLevel.Warn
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
            AutomateInstance = __instance;

            WakePending = false;

            if (!ModEntry.Instance.Config.Enabled)
                return;

            if (!StardewModdingAPI.Context.IsWorldReady)
                return;

            if (CountdownField == null)
                return;

            int countdown = (int)(
                CountdownField.GetValue(__instance) ?? 0
            );

            // Wait until the next actual automation cycle.
            if (countdown > 1)
                return;

            if (!AreAllMachinesIdle(__instance))
            {
                CurrentIdleIntervalTicks = 0;
                return;
            }

            __state = true;
        }
        catch (Exception ex)
        {
            Monitor?.Log(
                $"Idle detection failed. " +
                $"Using normal Automate behavior.\n{ex}",
                LogLevel.Warn
            );

            CurrentIdleIntervalTicks = 0;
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

            // An event occurred during automation.
            if (WakePending)
            {
                CurrentIdleIntervalTicks = 0;

                CountdownField.SetValue(
                    __instance,
                    1
                );

                return;
            }

            int baseInterval = Math.Clamp(
                ModEntry.Instance.Config.IdleIntervalTicks,
                60,
                600
            );

            int maximumInterval = 600;

            // Progressive backoff:
            // base -> 2x -> 3x -> 4x -> maximum.
            if (CurrentIdleIntervalTicks <= 0)
            {
                CurrentIdleIntervalTicks = baseInterval;
            }
            else
            {
                CurrentIdleIntervalTicks = Math.Min(
                    CurrentIdleIntervalTicks + baseInterval,
                    maximumInterval
                );
            }

            CountdownField.SetValue(
                __instance,
                CurrentIdleIntervalTicks
            );
        }
        catch (Exception ex)
        {
            Monitor?.Log(
                $"Couldn't adjust Automate countdown:\n{ex}",
                LogLevel.Warn
            );

            CurrentIdleIntervalTicks = 0;
        }
    }

    private static bool AreAllMachinesIdle(
        object automateInstance
    )
    {
        try
        {
            if (MachineManagerField == null)
                return false;

            object? manager =
                MachineManagerField.GetValue(automateInstance);

            if (manager == null)
                return false;

            Type managerType = manager.GetType();

            if (!GroupsMethodCache.TryGetValue(
                managerType,
                out MethodInfo? getGroups
            ))
            {
                getGroups = AccessTools.Method(
                    managerType,
                    "GetActiveMachineGroups"
                );

                if (getGroups == null)
                    return false;

                GroupsMethodCache[managerType] = getGroups;
            }

            object? result = getGroups.Invoke(
                manager,
                null
            );

            if (result is not IEnumerable groups)
                return false;

            foreach (object? group in groups)
            {
                if (group == null)
                    continue;

                Type groupType = group.GetType();

                if (!MachinesPropertyCache.TryGetValue(
                    groupType,
                    out PropertyInfo? machinesProperty
                ))
                {
                    machinesProperty = AccessTools.Property(
                        groupType,
                        "Machines"
                    );

                    if (machinesProperty == null)
                        return false;

                    MachinesPropertyCache[groupType] =
                        machinesProperty;
                }

                object? machinesObject =
                    machinesProperty.GetValue(group);

                if (machinesObject is not IEnumerable machines)
                    return false;

                foreach (object? machine in machines)
                {
                    if (machine == null)
                        continue;

                    Type machineType = machine.GetType();

                    if (!StateMethodCache.TryGetValue(
                        machineType,
                        out MethodInfo? getState
                    ))
                    {
                        getState = AccessTools.Method(
                            machineType,
                            "GetState"
                        );

                        if (getState == null)
                            return false;

                        StateMethodCache[machineType] =
                            getState;
                    }

                    object? state = getState.Invoke(
                        machine,
                        null
                    );

                    if (state == null)
                        return false;

                    string stateName =
                        state.ToString() ?? "";

                    if (stateName == "Empty" ||
                        stateName == "Done")
                    {
                        return false;
                    }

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
                "Could not inspect machine states. " +
                $"Using normal automation frequency.\n{ex}",
                LogLevel.Warn
            );

            return false;
        }
    }
}
