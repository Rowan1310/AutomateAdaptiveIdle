
using System;
using System.Collections;
using System.Collections.Generic;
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

    private static long IdleChecks;
    private static long IdleDetections;
    private static long ExtendedIntervals;
    private static long WakeRequests;
    private static long MachinesInspected;

    private static readonly Dictionary<Type, MethodInfo>
        StateMethodCache = new();

    private static readonly Dictionary<Type, PropertyInfo>
        MachinesPropertyCache = new();

    private static readonly Dictionary<Type, MethodInfo>
        GroupsMethodCache = new();

    private sealed class MachineStateValues
    {
        public required object Empty { get; init; }
        public required object Done { get; init; }
        public required object Processing { get; init; }
        public required object Disabled { get; init; }
    }

    private static readonly Dictionary<Type, MachineStateValues>
        StateValuesCache = new();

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
                    "Automate was not found. Adaptive idle remains inactive.",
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
                    "Could not locate Automate internal members. " +
                    "Adaptive idle remains inactive.",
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
                "Successfully patched Automate update loop. " +
                "Adaptive idle 1.2.0 is active.",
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

            WakeRequests++;

            if (AutomateInstance == null ||
                CountdownField == null)
                return;

            int currentCountdown =
                (int)(CountdownField.GetValue(AutomateInstance) ?? 0);

            if (currentCountdown > 1)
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

            if (!ModEntry.Instance.Config.Enabled)
                return;

            if (!StardewModdingAPI.Context.IsWorldReady)
                return;

            if (CountdownField == null)
                return;

            int countdown = (int)(
                CountdownField.GetValue(__instance) ?? 0
            );

            // Only inspect machines when Automate is about to run
            // its normal automation cycle.
            if (countdown > 1)
                return;

            IdleChecks++;

            if (!AreAllMachinesIdle(__instance))
                return;

            IdleDetections++;
            __state = true;
        }
        catch (Exception ex)
        {
            Monitor?.Log(
                "Idle detection failed. " +
                "Using normal Automate behavior.\n" + ex,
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

            int idleTicks = Math.Clamp(
                ModEntry.Instance.Config.IdleIntervalTicks,
                60,
                600
            );

            // Let the current Automate cycle finish normally.
            // Only extend the next cycle interval.
            CountdownField.SetValue(
                __instance,
                idleTicks
            );

            ExtendedIntervals++;
        }
        catch (Exception ex)
        {
            Monitor?.Log(
                $"Couldn't adjust Automate countdown:\n{ex}",
                LogLevel.Warn
            );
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

                    MachinesInspected++;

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

                    Type stateType = getState.ReturnType;

                    if (!StateValuesCache.TryGetValue(
                        stateType,
                        out MachineStateValues? values
                    ))
                    {
                        if (!stateType.IsEnum)
                            return false;

                        values = new MachineStateValues
                        {
                            Empty = Enum.Parse(stateType, "Empty"),
                            Done = Enum.Parse(stateType, "Done"),
                            Processing = Enum.Parse(stateType, "Processing"),
                            Disabled = Enum.Parse(stateType, "Disabled")
                        };

                        StateValuesCache[stateType] = values;
                    }

                    object? state = getState.Invoke(
                        machine,
                        null
                    );

                    if (state == null)
                        return false;

                    // Empty: can receive input.
                    // Done: has output ready.
                    // Both need normal Automate processing.
                    if (Equals(state, values.Empty) ||
                        Equals(state, values.Done))
                    {
                        return false;
                    }

                    // Only Processing and Disabled are considered idle.
                    // Unknown states fail open for compatibility.
                    if (!Equals(state, values.Processing) &&
                        !Equals(state, values.Disabled))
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
                "Could not inspect Automate machine states. " +
                "Using normal automation frequency.\n" + ex,
                LogLevel.Warn
            );

            return false;
        }
    }

    public static void LogStats()
    {
        if (Monitor == null)
            return;

        Monitor.Log(
            "=== Automate Adaptive Idle Statistics ===",
            LogLevel.Info
        );

        Monitor.Log(
            $"Idle checks: {IdleChecks}",
            LogLevel.Info
        );

        Monitor.Log(
            $"Idle detections: {IdleDetections}",
            LogLevel.Info
        );

        Monitor.Log(
            $"Extended intervals: {ExtendedIntervals}",
            LogLevel.Info
        );

        Monitor.Log(
            $"Wake requests: {WakeRequests}",
            LogLevel.Info
        );

        Monitor.Log(
            $"Machines inspected: {MachinesInspected}",
            LogLevel.Info
        );

        Monitor.Log(
            "==========================================",
            LogLevel.Info
        );

        IdleChecks = 0;
        IdleDetections = 0;
        ExtendedIntervals = 0;
        WakeRequests = 0;
        MachinesInspected = 0;
    }
}
