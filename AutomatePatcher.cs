
using System;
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
    private static FieldInfo? ActiveMachineGroupsField;

    private static PropertyInfo? JunimoMachineGroupProperty;
    private static PropertyInfo? HasInternalAutomationProperty;

    private static object? AutomateInstance;

    private static bool IsPatched;
    private static bool WakePending;
    private static int CurrentIdleIntervalTicks;

    private static readonly Dictionary<Type, PropertyInfo>
        MachinesPropertyCache = new();

    private static readonly Dictionary<Type, Func<object, bool>>
        StateReaderCache = new();

    private static readonly HashSet<Type>
        UnsupportedStateTypes = new();

    private static readonly MethodInfo StateReaderFactoryMethod =
        typeof(AutomatePatcher).GetMethod(
            nameof(CreateStateReader),
            BindingFlags.Static | BindingFlags.NonPublic
        )!;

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

            Type managerType = MachineManagerField.FieldType;

            ActiveMachineGroupsField = AccessTools.Field(
                managerType,
                "ActiveMachineGroups"
            );

            JunimoMachineGroupProperty = AccessTools.Property(
                managerType,
                "JunimoMachineGroup"
            );

            if (ActiveMachineGroupsField == null ||
                JunimoMachineGroupProperty == null)
            {
                monitor.Log(
                    "Could not locate cached machine-group members.",
                    LogLevel.Warn
                );
                return;
            }

            HasInternalAutomationProperty = AccessTools.Property(
                JunimoMachineGroupProperty.PropertyType,
                "HasInternalAutomation"
            );

            if (HasInternalAutomationProperty == null)
            {
                monitor.Log(
                    "Could not locate HasInternalAutomation.",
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
                "Adaptive idle enabled with cached machine arrays and state delegates.",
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

            const int maximumInterval = 600;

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
            if (MachineManagerField == null ||
                ActiveMachineGroupsField == null ||
                JunimoMachineGroupProperty == null ||
                HasInternalAutomationProperty == null)
                return false;

            object? manager =
                MachineManagerField.GetValue(automateInstance);

            if (manager == null)
                return false;

            object? junimoGroup =
                JunimoMachineGroupProperty.GetValue(manager);

            if (junimoGroup != null &&
                HasInternalAutomationProperty.GetValue(junimoGroup) is bool hasAutomation &&
                hasAutomation)
            {
                if (!AreMachinesIdle(junimoGroup))
                    return false;
            }

            object? activeGroupsObject =
                ActiveMachineGroupsField.GetValue(manager);

            if (activeGroupsObject is not Array activeGroups)
                return false;

            for (int i = 0; i < activeGroups.Length; i++)
            {
                object? group = activeGroups.GetValue(i);

                if (group == null)
                    continue;

                if (!AreMachinesIdle(group))
                    return false;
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

    private static bool AreMachinesIdle(object group)
    {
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

            MachinesPropertyCache[groupType] = machinesProperty;
        }

        object? machinesObject = machinesProperty.GetValue(group);

        if (machinesObject is not Array machines)
            return false;

        for (int i = 0; i < machines.Length; i++)
        {
            object? machine = machines.GetValue(i);

            if (machine == null)
                continue;

            Func<object, bool>? stateReader =
                GetStateReader(machine.GetType());

            if (stateReader == null || !stateReader(machine))
                return false;
        }

        return true;
    }

    private static Func<object, bool>? GetStateReader(
        Type machineType
    )
    {
        if (StateReaderCache.TryGetValue(
            machineType,
            out Func<object, bool>? cachedReader
        ))
            return cachedReader;

        if (UnsupportedStateTypes.Contains(machineType))
            return null;

        MethodInfo? getState = AccessTools.Method(
            machineType,
            "GetState"
        );

        if (getState == null || !getState.ReturnType.IsEnum)
        {
            UnsupportedStateTypes.Add(machineType);
            return null;
        }

        try
        {
            Type returnType = getState.ReturnType;

            Type delegateType = typeof(Func<,>).MakeGenericType(
                machineType,
                returnType
            );

            Delegate typedStateDelegate =
                getState.CreateDelegate(delegateType);

            MethodInfo factory = StateReaderFactoryMethod.MakeGenericMethod(
                machineType,
                returnType
            );

            Func<object, bool>? reader =
                factory.Invoke(
                    null,
                    new object[] { typedStateDelegate }
                ) as Func<object, bool>;

            if (reader == null)
            {
                UnsupportedStateTypes.Add(machineType);
                return null;
            }

            StateReaderCache[machineType] = reader;
            return reader;
        }
        catch (Exception ex)
        {
            UnsupportedStateTypes.Add(machineType);

            Monitor?.Log(
                $"Could not create cached state reader for {machineType.FullName}. " +
                $"Using normal automation frequency.\n{ex}",
                LogLevel.Warn
            );

            return null;
        }
    }

    private static Func<object, bool> CreateStateReader<TMachine, TState>(
        Delegate stateDelegate
    )
        where TState : struct, Enum
    {
        Func<TMachine, TState> getState =
            (Func<TMachine, TState>)stateDelegate;

        TState processing = Enum.Parse<TState>("Processing");
        TState disabled = Enum.Parse<TState>("Disabled");

        return machine =>
        {
            TState state = getState((TMachine)machine);

            return EqualityComparer<TState>.Default.Equals(
                       state, processing
                   ) ||
                   EqualityComparer<TState>.Default.Equals(
                       state, disabled
                   );
        };
    }
}
