
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using StardewModdingAPI;
using StardewValley;
using SObject = StardewValley.Object;

namespace Rowan1310.AutomateAdaptiveIdle;

internal static class AutomatePatcher
{
    private const int AwakeDurationTicks = 30;

    private static IMonitor? Monitor;
    private static FieldInfo? CountdownField;

    private static int AwakeTicksRemaining;
    private static int WakeGeneration;
    private static int LastAppliedWakeGeneration;

    private static int ProcessingDepth;
    private static int NormalScheduleActive;
    private static int ForcedSleepActive;

    private static readonly Dictionary<SObject, object> MachineGroups =
        new(ReferenceEqualityComparer.Instance);

    private static bool IsPatched;

    internal static bool IsProcessing =>
        Volatile.Read(ref ProcessingDepth) > 0;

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
                    "Required Automate members not found. AAI patches were not installed.",
                    LogLevel.Warn
                );
                return;
            }

            harmony.Patch(
                groupMethod,
                prefix: new HarmonyMethod(
                    AccessTools.Method(
                        typeof(AutomatePatcher),
                        nameof(MachineGroupPrefix)
                    )!
                ),
                postfix: new HarmonyMethod(
                    AccessTools.Method(
                        typeof(AutomatePatcher),
                        nameof(MachineGroupPostfix)
                    )!
                )
            );

            harmony.Patch(
                updateMethod,
                prefix: new HarmonyMethod(
                    AccessTools.Method(
                        typeof(AutomatePatcher),
                        nameof(UpdatePrefix)
                    )!
                ),
                postfix: new HarmonyMethod(
                    AccessTools.Method(
                        typeof(AutomatePatcher),
                        nameof(UpdatePostfix)
                    )!
                )
            );

            CountdownField = countdownField;

            Interlocked.Exchange(ref AwakeTicksRemaining, 0);
            Interlocked.Exchange(ref WakeGeneration, 0);
            Interlocked.Exchange(ref LastAppliedWakeGeneration, 0);
            Interlocked.Exchange(ref ProcessingDepth, 0);
            Interlocked.Exchange(ref NormalScheduleActive, 0);
            Interlocked.Exchange(ref ForcedSleepActive, 0);

            MachineGroups.Clear();
            IsPatched = true;

            monitor.Log(
                "AAI patches installed. Auto Stack Merge is triggered directly by monitored machine completion. Junimo Chests excluded.",
                LogLevel.Info
            );
        }
        catch (Exception ex)
        {
            CountdownField = null;

            Interlocked.Exchange(ref AwakeTicksRemaining, 0);
            Interlocked.Exchange(ref ProcessingDepth, 0);
            Interlocked.Exchange(ref NormalScheduleActive, 0);
            Interlocked.Exchange(ref ForcedSleepActive, 0);

            MachineGroups.Clear();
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

        if (Volatile.Read(ref NormalScheduleActive) == 1 ||
            Volatile.Read(ref ForcedSleepActive) == 1)
            return;

        Interlocked.Increment(ref WakeGeneration);

        Interlocked.Exchange(
            ref AwakeTicksRemaining,
            AwakeDurationTicks
        );

        Monitor?.Log(
            $"AAI Wake: {reason}",
            LogLevel.Trace
        );
    }

    internal static void SetForcedSleep(bool enabled)
    {
        if (!IsPatched)
            return;

        int value = enabled ? 1 : 0;

        int previous = Interlocked.Exchange(
            ref ForcedSleepActive,
            value
        );

        if (previous == value)
            return;

        if (enabled)
        {
            Interlocked.Exchange(ref AwakeTicksRemaining, 0);

            Volatile.Write(
                ref LastAppliedWakeGeneration,
                Volatile.Read(ref WakeGeneration)
            );
        }
    }

    internal static void SetNormalSchedule(bool enabled)
    {
        if (!IsPatched)
            return;

        int value = enabled ? 1 : 0;

        int previous = Interlocked.Exchange(
            ref NormalScheduleActive,
            value
        );

        if (previous == value)
            return;

        Interlocked.Exchange(ref AwakeTicksRemaining, 0);

        Volatile.Write(
            ref LastAppliedWakeGeneration,
            Volatile.Read(ref WakeGeneration)
        );
    }

    private static bool UpdatePrefix(
        object __instance,
        out int __state
    )
    {
        int generation = Volatile.Read(ref WakeGeneration);

        __state = generation;

        if (Volatile.Read(ref ForcedSleepActive) == 1)
            return false;

        if (Volatile.Read(ref NormalScheduleActive) == 1)
            return true;

        if (Volatile.Read(ref AwakeTicksRemaining) <= 0)
            return true;

        if (Volatile.Read(ref LastAppliedWakeGeneration) == generation)
            return true;

        try
        {
            CountdownField?.SetValue(__instance, 0);

            Volatile.Write(
                ref LastAppliedWakeGeneration,
                generation
            );
        }
        catch (Exception ex)
        {
            Monitor?.Log(
                $"Could not reset Automate countdown:\n{ex}",
                LogLevel.Warn
            );
        }

        return true;
    }

    private static void UpdatePostfix(int __state)
    {
        if (Volatile.Read(ref ForcedSleepActive) == 1 ||
            Volatile.Read(ref NormalScheduleActive) == 1)
            return;

        if (Volatile.Read(ref WakeGeneration) != __state)
            return;

        int remaining = Volatile.Read(ref AwakeTicksRemaining);

        if (remaining <= 0)
            return;

        int after = Interlocked.Decrement(
            ref AwakeTicksRemaining
        );

        if (after <= 0)
            Interlocked.Exchange(ref AwakeTicksRemaining, 0);
    }

    private static bool MachineGroupPrefix(
        object __instance,
        out bool __state
    )
    {
        __state = false;

        // Cache grup tetap diperbarui sebelum keputusan sleep.
        CacheMachineGroup(__instance);

        if (Volatile.Read(ref ForcedSleepActive) == 1)
            return false;

        bool normalSchedule =
            Volatile.Read(ref NormalScheduleActive) == 1;

        bool awake =
            Volatile.Read(ref AwakeTicksRemaining) > 0;

        bool allowed = normalSchedule || awake;

        __state = allowed;

        if (allowed)
            Interlocked.Increment(ref ProcessingDepth);

        return allowed;
    }

    private static void MachineGroupPostfix(bool __state)
    {
        if (!__state)
            return;

        int depth = Interlocked.Decrement(ref ProcessingDepth);

        if (depth < 0)
            Interlocked.Exchange(ref ProcessingDepth, 0);
    }

    private static void CacheMachineGroup(object machineGroup)
    {
        try
        {
            PropertyInfo? machinesProperty =
                machineGroup.GetType().GetProperty(
                    "Machines",
                    BindingFlags.Instance |
                    BindingFlags.Public |
                    BindingFlags.NonPublic
                );

            if (machinesProperty?.GetValue(machineGroup)
                is not IEnumerable machines)
                return;

            foreach (object? automateMachine in machines)
            {
                if (automateMachine is null)
                    continue;

                Type machineType = automateMachine.GetType();

                PropertyInfo? locationProperty =
                    machineType.GetProperty(
                        "Location",
                        BindingFlags.Instance |
                        BindingFlags.Public |
                        BindingFlags.NonPublic
                    );

                PropertyInfo? tileAreaProperty =
                    machineType.GetProperty(
                        "TileArea",
                        BindingFlags.Instance |
                        BindingFlags.Public |
                        BindingFlags.NonPublic
                    );

                if (locationProperty?.GetValue(automateMachine)
                    is not GameLocation location)
                    continue;

                object? tileArea =
                    tileAreaProperty?.GetValue(automateMachine);

                if (tileArea is null)
                    continue;

                Type areaType = tileArea.GetType();

                int x = ReadIntProperty(areaType, tileArea, "X");
                int y = ReadIntProperty(areaType, tileArea, "Y");
                int width = ReadIntProperty(areaType, tileArea, "Width");
                int height = ReadIntProperty(areaType, tileArea, "Height");

                if (ModEntry.Instance.TryGetObservedMachineInArea(
                    location,
                    x,
                    y,
                    width,
                    height,
                    out SObject? machine
                ) && machine is not null)
                {
                    MachineGroups[machine] = machineGroup;
                }
            }
        }
        catch (Exception ex)
        {
            Monitor?.Log(
                $"AAI could not cache an Automate machine group:\n{ex}",
                LogLevel.Warn
            );
        }
    }

    private static int ReadIntProperty(
        Type type,
        object instance,
        string propertyName
    )
    {
        PropertyInfo? property = type.GetProperty(
            propertyName,
            BindingFlags.Instance |
            BindingFlags.Public |
            BindingFlags.NonPublic
        );

        return property?.GetValue(instance) is int value
            ? value
            : 0;
    }

    internal static void AutoMergeCompletedMachine(SObject machine)
    {
        if (!IsPatched ||
            Volatile.Read(ref NormalScheduleActive) == 1 ||
            Volatile.Read(ref ForcedSleepActive) == 1)
            return;

        if (!MachineGroups.TryGetValue(
            machine,
            out object? machineGroup
        ))
        {
            Monitor?.Log(
                $"AAI Auto Stack Merge: no cached Automate group found for completed machine '{machine.Name}'.",
                LogLevel.Trace
            );
            return;
        }

        // Eksekusi merger langsung dari event produksi.
        ChestStackMerger.MergeGroupContainers(
            machineGroup,
            Monitor
        );

        Monitor?.Log(
            $"AAI Auto Stack Merge: triggered directly by completed machine '{machine.Name}'.",
            LogLevel.Trace
        );
    }
}
