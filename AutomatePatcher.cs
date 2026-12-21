
using System;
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

    private static int AwakeTicksRemaining;
    private static int WakeGeneration;
    private static int LastAppliedWakeGeneration;

    private static int ProcessingDepth;

    // 1 = jadwal pagi: Automate menggunakan alur normal.
    // 0 = Adaptive Wake/Sleep aktif.
    private static int NormalScheduleActive;

    private static bool IsPatched;

    internal static bool IsProcessing =>
        Volatile.Read(ref ProcessingDepth) > 0;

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
                    "Required Automate members not found.",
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

            Interlocked.Exchange(ref AwakeTicksRemaining, 0);
            Interlocked.Exchange(ref WakeGeneration, 0);
            Interlocked.Exchange(ref LastAppliedWakeGeneration, 0);
            Interlocked.Exchange(ref ProcessingDepth, 0);
            Interlocked.Exchange(ref NormalScheduleActive, 0);

            IsPatched = true;

            monitor.Log(
                $"Adaptive event-driven patch installed. Awake window: {AwakeDurationTicks} ticks.",
                LogLevel.Info
            );
        }
        catch (Exception ex)
        {
            CountdownField = null;

            Interlocked.Exchange(ref AwakeTicksRemaining, 0);
            Interlocked.Exchange(ref ProcessingDepth, 0);
            Interlocked.Exchange(ref NormalScheduleActive, 0);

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

        // Perlindungan tambahan:
        // Wake tidak boleh masuk selama jadwal normal pagi.
        if (Volatile.Read(ref NormalScheduleActive) == 1)
            return;

        int generation = Interlocked.Increment(
            ref WakeGeneration
        );

        Interlocked.Exchange(
            ref AwakeTicksRemaining,
            AwakeDurationTicks
        );

        Monitor?.Log(
            $"WAKE: {reason}. Generation: {generation}. Active window: {AwakeDurationTicks} ticks.",
            LogLevel.Trace
        );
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

        // Jangan membawa sisa Awake dari periode sebelumnya
        // ke dalam atau keluar jadwal normal pagi.
        Interlocked.Exchange(
            ref AwakeTicksRemaining,
            0
        );

        // Tandai generasi terakhir sebagai sudah ditangani.
        // Ini mencegah Wake lama diterapkan kembali.
        Volatile.Write(
            ref LastAppliedWakeGeneration,
            Volatile.Read(ref WakeGeneration)
        );

        if (enabled)
        {
            Monitor?.Log(
                "Normal schedule enabled. Original Automate countdown is untouched.",
                LogLevel.Trace
            );
        }
        else
        {
            Monitor?.Log(
                "Normal schedule disabled. Adaptive Wake/Sleep is active.",
                LogLevel.Trace
            );
        }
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

        // Jadwal pagi:
        // Jangan menyentuh AutomateCountdown.
        // Biarkan OnUpdateTicked asli bekerja sepenuhnya.
        if (Volatile.Read(ref NormalScheduleActive) == 1)
            return;

        bool awake = Volatile.Read(
            ref AwakeTicksRemaining
        ) > 0;

        if (!awake)
            return;

        if (Volatile.Read(ref LastAppliedWakeGeneration) == generation)
            return;

        try
        {
            // Di luar jadwal pagi, Wake mempercepat satu siklus
            // Automate dengan mengatur countdown menjadi nol.
            CountdownField?.SetValue(
                __instance,
                0
            );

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
    }

    private static void UpdatePostfix(int __state)
    {
        // Jangan menghitung Awake tick selama jadwal normal pagi.
        if (Volatile.Read(ref NormalScheduleActive) == 1)
            return;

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

            Monitor?.Log(
                "SLEEP: Automate active window expired.",
                LogLevel.Trace
            );
        }
    }

    private static bool MachineGroupPrefix(
        out bool __state
    )
    {
        bool normalSchedule =
            Volatile.Read(ref NormalScheduleActive) == 1;

        bool awake =
            Volatile.Read(ref AwakeTicksRemaining) > 0;

        // Jadwal normal mengizinkan Automate menjalankan
        // grup mesin ketika countdown asli mencapai waktunya.
        //
        // Di luar jadwal, grup hanya berjalan selama Awake window.
        bool allowed = normalSchedule || awake;

        __state = allowed;

        if (allowed)
        {
            Interlocked.Increment(
                ref ProcessingDepth
            );
        }

        return allowed;
    }

    private static void MachineGroupPostfix(bool __state)
    {
        if (!__state)
            return;

        int depth = Interlocked.Decrement(
            ref ProcessingDepth
        );

        if (depth < 0)
        {
            Interlocked.Exchange(
                ref ProcessingDepth,
                0
            );
        }
    }
}
