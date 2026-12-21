using System;
using System.Diagnostics;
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
    private static PropertyInfo? MachinesProperty;

    private static int AwakeTicksRemaining;
    private static int WakeGeneration;
    private static int LastAppliedWakeGeneration;

    // Menandai saat Automate sedang menjalankan MachineGroup.
    private static int ProcessingDepth;

    internal static bool IsProcessing =>
        Volatile.Read(ref ProcessingDepth) > 0;

    // Diagnostik MachineGroup.Automate.
    private static long DiagnosticGroupCalls;
    private static long DiagnosticMachineCount;
    private static long DiagnosticElapsedTimestampTicks;
    private static int DiagnosticLargestGroup;

    private static bool IsPatched;

    private struct GroupDiagnosticState
    {
        public bool Enabled;
        public long StartTimestamp;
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

            FieldInfo? countdownField = AccessTools.Field(
                automateType,
                "AutomateCountdown"
            );

            PropertyInfo? machinesProperty =
                machineGroupType.GetProperty(
                    "Machines",
                    BindingFlags.Instance | BindingFlags.Public
                );

            if (updateMethod == null ||
                groupMethod == null ||
                countdownField == null ||
                machinesProperty == null)
            {
                monitor.Log(
                    "Required Automate members not found. Patch was not installed.",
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

            MethodInfo groupPostfix = AccessTools.Method(
                typeof(AutomatePatcher),
                nameof(MachineGroupPostfix)
            )!;

            harmony.Patch(
                groupMethod,
                prefix: new HarmonyMethod(groupPrefix),
                postfix: new HarmonyMethod(groupPostfix)
            );

            harmony.Patch(
                updateMethod,
                prefix: new HarmonyMethod(updatePrefix),
                postfix: new HarmonyMethod(updatePostfix)
            );

            CountdownField = countdownField;
            MachinesProperty = machinesProperty;

            Interlocked.Exchange(ref AwakeTicksRemaining, 0);
            Interlocked.Exchange(ref WakeGeneration, 0);
            Interlocked.Exchange(ref LastAppliedWakeGeneration, 0);
            Interlocked.Exchange(ref ProcessingDepth, 0);

            ResetDiagnostics();

            IsPatched = true;

            monitor.Log(
                $"Adaptive event-driven patch installed. Awake window: {AwakeDurationTicks} ticks. MachineGroup diagnostics enabled.",
                LogLevel.Info
            );
        }
        catch (Exception ex)
        {
            CountdownField = null;
            MachinesProperty = null;

            Interlocked.Exchange(ref AwakeTicksRemaining, 0);
            Interlocked.Exchange(ref WakeGeneration, 0);
            Interlocked.Exchange(ref LastAppliedWakeGeneration, 0);
            Interlocked.Exchange(ref ProcessingDepth, 0);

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

        int generation = Interlocked.Increment(
            ref WakeGeneration
        );

        Interlocked.Exchange(
            ref AwakeTicksRemaining,
            AwakeDurationTicks
        );

        ResetDiagnostics();

        Monitor?.Log(
            $"WAKE: {reason}. Generation: {generation}. Active window: {AwakeDurationTicks} ticks.",
            LogLevel.Trace
        );
    }

    private static void ResetDiagnostics()
    {
        Interlocked.Exchange(ref DiagnosticGroupCalls, 0);
        Interlocked.Exchange(ref DiagnosticMachineCount, 0);
        Interlocked.Exchange(ref DiagnosticElapsedTimestampTicks, 0);
        Interlocked.Exchange(ref DiagnosticLargestGroup, 0);
    }

    private static void UpdatePrefix(
        object __instance,
        out int __state
    )
    {
        int generation = Volatile.Read(
            ref WakeGeneration
        );

        __state = generation;

        if (Volatile.Read(ref AwakeTicksRemaining) <= 0)
            return;

        if (Volatile.Read(
                ref LastAppliedWakeGeneration
            ) == generation)
        {
            return;
        }

        try
        {
            CountdownField?.SetValue(__instance, 0);

            Volatile.Write(
                ref LastAppliedWakeGeneration,
                generation
            );

            Monitor?.Log(
                $"Automation countdown reset for Wake generation {generation}.",
                LogLevel.Trace
            );
        }
        catch (Exception ex)
        {
            Monitor?.Log(
                $"Could not reset Automate countdown:\n{ex}",
                LogLevel.Warn
            );
        }
    }

    private static void UpdatePostfix(int __state)
    {
        if (Volatile.Read(ref WakeGeneration) != __state)
            return;

        int remaining = Volatile.Read(
            ref AwakeTicksRemaining
        );

        if (remaining <= 0)
            return;

        int after = Interlocked.Decrement(
            ref AwakeTicksRemaining
        );

        if (after <= 0)
        {
            Interlocked.Exchange(
                ref AwakeTicksRemaining,
                0
            );

            LogDiagnosticSummary();

            Monitor?.Log(
                "SLEEP: Automate active window expired.",
                LogLevel.Trace
            );
        }
    }

    // ---------------------------------------------------------
    // MACHINE GROUP PROCESSING + DIAGNOSTICS
    // ---------------------------------------------------------

    private static bool MachineGroupPrefix(
        object __instance,
        out GroupDiagnosticState __state
    )
    {
        __state = default;

        if (Volatile.Read(ref AwakeTicksRemaining) <= 0)
            return false;

        __state.Enabled = true;
        __state.StartTimestamp = Stopwatch.GetTimestamp();

        // Mulai menandai proses internal Automate.
        Interlocked.Increment(ref ProcessingDepth);

        try
        {
            int machineCount = 0;

            if (MachinesProperty?.GetValue(__instance) is Array machines)
                machineCount = machines.Length;

            Interlocked.Increment(
                ref DiagnosticGroupCalls
            );

            Interlocked.Add(
                ref DiagnosticMachineCount,
                machineCount
            );

            UpdateLargestGroup(machineCount);
        }
        catch (Exception ex)
        {
            Monitor?.Log(
                $"MachineGroup diagnostic count failed: {ex.Message}",
                LogLevel.Trace
            );
        }

        return true;
    }

    private static void MachineGroupPostfix(
        GroupDiagnosticState __state
    )
    {
        if (!__state.Enabled)
            return;

        long elapsed = Stopwatch.GetTimestamp()
            - __state.StartTimestamp;

        if (elapsed > 0)
        {
            Interlocked.Add(
                ref DiagnosticElapsedTimestampTicks,
                elapsed
            );
        }

        // Akhiri penandaan proses internal Automate.
        int depth = Interlocked.Decrement(
            ref ProcessingDepth
        );

        if (depth <= 0)
        {
            Interlocked.Exchange(
                ref ProcessingDepth,
                0
            );

            // Periksa apakah chest internal grabber sudah kosong.
            ModEntry.Instance?.OnAutomateProcessingCompleted();
        }
    }

    private static void UpdateLargestGroup(int count)
    {
        int current;

        do
        {
            current = Volatile.Read(
                ref DiagnosticLargestGroup
            );

            if (count <= current)
                return;

        } while (
            Interlocked.CompareExchange(
                ref DiagnosticLargestGroup,
                count,
                current
            ) != current
        );
    }

    private static void LogDiagnosticSummary()
    {
        long groups = Interlocked.Read(
            ref DiagnosticGroupCalls
        );

        long machines = Interlocked.Read(
            ref DiagnosticMachineCount
        );

        long elapsedTicks = Interlocked.Read(
            ref DiagnosticElapsedTimestampTicks
        );

        int largestGroup = Volatile.Read(
            ref DiagnosticLargestGroup
        );

        double totalMilliseconds =
            elapsedTicks * 1000.0 / Stopwatch.Frequency;

        double averageMilliseconds =
            groups > 0
                ? totalMilliseconds / groups
                : 0;

        Monitor?.Log(
            $"AUTOMATE DIAGNOSTICS: " +
            $"Group calls={groups}, " +
            $"Machine entries={machines}, " +
            $"Largest group={largestGroup}, " +
            $"Total processing={totalMilliseconds:F2} ms, " +
            $"Average/group={averageMilliseconds:F2} ms.",
            LogLevel.Trace
        );
    }
}