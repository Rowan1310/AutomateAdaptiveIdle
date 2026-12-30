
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

    private static readonly BindingFlags InstanceFlags =
        BindingFlags.Instance |
        BindingFlags.Public |
        BindingFlags.NonPublic;

    private static IMonitor? Monitor;
    private static FieldInfo? CountdownField;
    private static object? AutomateInstance;

    private static int AwakeTicksRemaining;
    private static int WakeGeneration;
    private static int LastAppliedWakeGeneration;

    private static int ProcessingDepth;
    private static int NormalScheduleActive;
    private static int ForcedSleepActive;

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

            AutomateInstance = null;

            Interlocked.Exchange(ref AwakeTicksRemaining, 0);
            Interlocked.Exchange(ref WakeGeneration, 0);
            Interlocked.Exchange(ref LastAppliedWakeGeneration, 0);
            Interlocked.Exchange(ref ProcessingDepth, 0);
            Interlocked.Exchange(ref NormalScheduleActive, 0);
            Interlocked.Exchange(ref ForcedSleepActive, 0);

            IsPatched = true;

            monitor.Log(
                "AAI patches installed. Auto Stack Merge will process all active Automate machine groups when a monitored machine finishes production. Junimo Chests excluded.",
                LogLevel.Info
            );
        }
        catch (Exception ex)
        {
            CountdownField = null;
            AutomateInstance = null;

            Interlocked.Exchange(ref AwakeTicksRemaining, 0);
            Interlocked.Exchange(ref ProcessingDepth, 0);
            Interlocked.Exchange(ref NormalScheduleActive, 0);
            Interlocked.Exchange(ref ForcedSleepActive, 0);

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
        // Simpan instance Automate untuk mengambil MachineGroup
        // aktif secara langsung ketika Auto Merge dipicu.
        AutomateInstance = __instance;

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

    internal static void AutoMergeCompletedMachine(SObject machine)
    {
        if (!IsPatched ||
            Volatile.Read(ref NormalScheduleActive) == 1 ||
            Volatile.Read(ref ForcedSleepActive) == 1)
            return;

        try
        {
            object? automate = AutomateInstance;

            if (automate == null)
            {
                Monitor?.Log(
                    "AAI Auto Stack Merge: Automate instance is not available.",
                    LogLevel.Trace
                );
                return;
            }

            // Ambil MachineManager milik Automate.
            FieldInfo? managerField = automate.GetType().GetField(
                "MachineManager",
                InstanceFlags
            );

            object? manager = managerField?.GetValue(automate);

            if (manager == null)
            {
                Monitor?.Log(
                    "AAI Auto Stack Merge: Automate MachineManager not found.",
                    LogLevel.Warn
                );
                return;
            }

            // Ambil semua grup aktif, bukan hanya grup mesin pemicu.
            MethodInfo? getGroupsMethod = manager.GetType().GetMethod(
                "GetActiveMachineGroups",
                InstanceFlags
            );

            if (getGroupsMethod?.Invoke(manager, null)
                is not IEnumerable groups)
            {
                Monitor?.Log(
                    "AAI Auto Stack Merge: could not retrieve active Automate machine groups.",
                    LogLevel.Warn
                );
                return;
            }

            int groupsProcessed = 0;

            foreach (object? group in groups)
            {
                if (group == null)
                    continue;

                ChestStackMerger.MergeGroupContainers(
                    group,
                    Monitor
                );

                groupsProcessed++;
            }

            Monitor?.Log(
                $"AAI Auto Stack Merge: machine '{machine.Name}' completed; processed {groupsProcessed} active Automate machine group(s).",
                LogLevel.Trace
            );
        }
        catch (Exception ex)
        {
            Monitor?.Log(
                $"AAI Auto Stack Merge failed for machine '{machine.Name}':\n{ex}",
                LogLevel.Warn
            );
        }
    }
}
