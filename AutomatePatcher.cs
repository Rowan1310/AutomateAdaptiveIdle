using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using StardewModdingAPI;

namespace Rowan1310.AutomateAdaptiveIdle;

internal static class AutomatePatcher
{
    private const int AwakeDurationTicks = 30;

    private static IMonitor? Monitor;
    private static FieldInfo? CountdownField;

    private static Func<object, bool>? IsMonitoredMachine;

    private static int AwakeTicksRemaining;
    private static int WakeGeneration;
    private static int LastAppliedWakeGeneration;

    private static int ProcessingDepth;
    private static int NormalScheduleActive;
    private static int ForcedSleepActive;

    private static bool IsPatched;

    // Grup yang menghasilkan output dari mesin pantauan AAI.
    private static readonly HashSet<object> GroupsWithOutput =
        new(ReferenceEqualityComparer.Instance);

    private static readonly Queue<object> PendingMergeGroups = new();

    private static readonly HashSet<object> QueuedMergeGroups =
        new(ReferenceEqualityComparer.Instance);

    internal static bool IsProcessing =>
        Volatile.Read(ref ProcessingDepth) > 0;

    internal static void SetMonitoredMachinePredicate(
        Func<object, bool> predicate
    )
    {
        IsMonitoredMachine = predicate;
    }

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

            MethodInfo? pushOutputMethod = AccessTools.Method(
                machineGroupType,
                "TryPushOutput"
            );

            FieldInfo? countdownField = AccessTools.Field(
                automateType,
                "AutomateCountdown"
            );

            if (updateMethod == null ||
                groupMethod == null ||
                pushOutputMethod == null ||
                countdownField == null)
            {
                monitor.Log(
                    "Required Automate members not found. AAI patches were not installed.",
                    LogLevel.Warn
                );

                return;
            }

            harmony.Patch(
                pushOutputMethod,
                postfix: new HarmonyMethod(
                    AccessTools.Method(
                        typeof(AutomatePatcher),
                        nameof(TryPushOutputPostfix)
                    )!
                )
            );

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

            GroupsWithOutput.Clear();
            PendingMergeGroups.Clear();
            QueuedMergeGroups.Clear();

            IsPatched = true;

            monitor.Log(
                "AAI patches installed. Auto Merge is restricted to monitored machine output; Junimo Chests excluded.",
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

            GroupsWithOutput.Clear();
            PendingMergeGroups.Clear();
            QueuedMergeGroups.Clear();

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
        {
            return;
        }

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

            GroupsWithOutput.Clear();
            PendingMergeGroups.Clear();
            QueuedMergeGroups.Clear();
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
        ProcessOnePendingMerge();

        if (Volatile.Read(ref ForcedSleepActive) == 1 ||
            Volatile.Read(ref NormalScheduleActive) == 1)
        {
            return;
        }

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

    private static bool MachineGroupPrefix(out bool __state)
    {
        if (Volatile.Read(ref ForcedSleepActive) == 1)
        {
            __state = false;
            return false;
        }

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

    // Dipanggil setelah TryPushOutput berhasil.
    //
    // __0 = IMachine
    // __result = keberhasilan output
    //
    // Hanya mesin pantauan AAI yang diteruskan
    // ke sistem Auto Merge.
    private static void TryPushOutputPostfix(
        object __instance,
        object __0,
        bool __result
    )
    {
        if (!__result)
            return;

        Func<object, bool>? predicate = IsMonitoredMachine;

        if (predicate is null)
            return;

        bool isMonitored;

        try
        {
            isMonitored = predicate(__0);
        }
        catch (Exception ex)
        {
            Monitor?.Log(
                $"AAI could not verify machine output:\n{ex}",
                LogLevel.Warn
            );

            return;
        }

        if (!isMonitored)
            return;

        // Wake sekaligus mencatat alasan output mesin.
        ModEntry.Instance.NotifyMonitoredMachineOutput();

        // Tandai grup ini untuk Auto Merge setelah
        // MachineGroup.Automate selesai diproses.
        GroupsWithOutput.Add(__instance);

        Monitor?.Log(
            "Monitored machine output accepted; Auto Merge group queued after Automate completes.",
            LogLevel.Trace
        );
    }

    private static void MachineGroupPostfix(
        object __instance,
        bool __state
    )
    {
        if (!__state)
            return;

        int depth = Interlocked.Decrement(ref ProcessingDepth);

        if (depth < 0)
            Interlocked.Exchange(ref ProcessingDepth, 0);

        // Grup hanya masuk antrean jika ada output
        // dari mesin yang dipantau AAI.
        if (!GroupsWithOutput.Remove(__instance))
            return;

        if (QueuedMergeGroups.Add(__instance))
        {
            PendingMergeGroups.Enqueue(__instance);

            Monitor?.Log(
                "AAI Auto Merge: monitored machine group queued.",
                LogLevel.Trace
            );
        }
    }

    private static void ProcessOnePendingMerge()
    {
        if (Volatile.Read(ref ForcedSleepActive) == 1)
            return;

        if (PendingMergeGroups.Count == 0)
            return;

        object machineGroup = PendingMergeGroups.Dequeue();

        QueuedMergeGroups.Remove(machineGroup);

        ChestStackMerger.MergeGroupContainers(
            machineGroup,
            Monitor
        );
    }
}