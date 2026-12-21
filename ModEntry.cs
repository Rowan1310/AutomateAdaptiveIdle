using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Netcode;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Objects;
using SObject = StardewValley.Object;

namespace Rowan1310.AutomateAdaptiveIdle;

internal sealed class ModEntry : Mod
{
    private const string JunimoChestGlobalInventoryId = "JunimoChests";
    private const int EventQuietTicks = 2;

    internal static ModEntry Instance { get; private set; } = null!;
    internal Config Config { get; private set; } = new();

    private Harmony? HarmonyInstance;

    private readonly HashSet<SObject> ObservedMachines = new();

    private readonly HashSet<string> PendingWakeReasons =
        new(StringComparer.Ordinal);

    // Chest internal grabber yang sudah memiliki pekerjaan tertunda.
    // Satu chest hanya boleh memicu Wake sekali sampai kosong kembali.
    private readonly HashSet<Chest> PendingGrabberChests = new();

    private int WakeQuietTicksRemaining;
    private bool RefreshPending;
    private int RefreshQuietTicksRemaining;

    private static readonly HashSet<string> MonitoredMachineNames =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "Furnace",
            "Recycling Machine",
            "Mayonnaise Machine",
            "Cheese Press",
            "Loom",
            "Oil Maker",
            "Keg",
            "Preserves Jar",
            "Bee House",
            "Slime Egg-Press",
            "Slime Incubator",
            "Fish Smoker",
            "Dehydrator",
            "Cask"
        };

    public override void Entry(IModHelper helper)
    {
        Instance = this;
        Config = helper.ReadConfig<Config>();
        HarmonyInstance = new Harmony(ModManifest.UniqueID);

        helper.Events.GameLoop.GameLaunched += OnGameLaunched;
        helper.Events.GameLoop.SaveLoaded += OnSaveLoaded;
        helper.Events.GameLoop.DayStarted += OnDayStarted;
        helper.Events.GameLoop.UpdateTicked += OnUpdateTicked;

        helper.Events.World.ObjectListChanged += OnObjectListChanged;
        helper.Events.World.BuildingListChanged += OnBuildingListChanged;
        helper.Events.World.LocationListChanged += OnLocationListChanged;

        helper.Events.World.ChestInventoryChanged += OnChestInventoryChanged;

        Monitor.Log(
            "Automate Adaptive Idle initialized.",
            LogLevel.Info
        );
    }

    private void OnGameLaunched(
        object? sender,
        GameLaunchedEventArgs e
    )
    {
        if (!Config.Enabled)
        {
            Monitor.Log("Adaptive idle disabled.", LogLevel.Info);
            return;
        }

        AutomatePatcher.Apply(HarmonyInstance!, Monitor);
    }

    private void OnSaveLoaded(
        object? sender,
        SaveLoadedEventArgs e
    )
    {
        if (!Config.Enabled)
            return;

        PendingGrabberChests.Clear();

        RefreshMachineSubscriptions();
        ScheduleWake("SaveLoaded");
    }

    private void OnDayStarted(
        object? sender,
        DayStartedEventArgs e
    )
    {
        if (!Config.Enabled)
            return;

        ScheduleWorldRefresh("DayStarted");
    }

    // ---------------------------------------------------------
    // WORLD CHANGE FILTERING
    // ---------------------------------------------------------

    private void OnObjectListChanged(
        object? sender,
        EventArgs e
    )
    {
        if (!Config.Enabled || !Context.IsWorldReady)
            return;

        if (!ContainsRelevantObjectChange(e))
            return;

        ScheduleWorldRefresh("RelevantObjectListChanged");
    }

    private void OnBuildingListChanged(
        object? sender,
        EventArgs e
    )
    {
        if (!Config.Enabled || !Context.IsWorldReady)
            return;

        ScheduleWorldRefresh("BuildingListChanged");
    }

    private void OnLocationListChanged(
        object? sender,
        EventArgs e
    )
    {
        if (!Config.Enabled || !Context.IsWorldReady)
            return;

        ScheduleWorldRefresh("LocationListChanged");
    }

    private static bool ContainsRelevantObjectChange(EventArgs e)
    {
        try
        {
            Type eventType = e.GetType();

            PropertyInfo? addedProperty = eventType.GetProperty(
                "Added",
                BindingFlags.Instance | BindingFlags.Public
            );

            PropertyInfo? removedProperty = eventType.GetProperty(
                "Removed",
                BindingFlags.Instance | BindingFlags.Public
            );

            object? added = addedProperty?.GetValue(e);
            object? removed = removedProperty?.GetValue(e);

            return ContainsRelevantObject(added)
                || ContainsRelevantObject(removed);
        }
        catch
        {
            return false;
        }
    }

    private static bool ContainsRelevantObject(object? collection)
    {
        if (collection is not IEnumerable enumerable)
            return false;

        foreach (object? entry in enumerable)
        {
            if (entry is null)
                continue;

            object? changedObject = entry;

            PropertyInfo? valueProperty = entry.GetType().GetProperty(
                "Value",
                BindingFlags.Instance | BindingFlags.Public
            );

            if (valueProperty is not null)
                changedObject = valueProperty.GetValue(entry);

            if (changedObject is not SObject obj)
                continue;

            if (IsMonitoredMachine(obj) || obj is Chest)
                return true;
        }

        return false;
    }

    // ---------------------------------------------------------
    // WAKE / REFRESH BATCHING
    // ---------------------------------------------------------

    private void ScheduleWorldRefresh(string reason)
    {
        if (!Config.Enabled || !Context.IsWorldReady)
            return;

        RefreshPending = true;
        RefreshQuietTicksRemaining = EventQuietTicks;

        ScheduleWake(reason);
    }

    private void ScheduleWake(string reason)
    {
        if (!Config.Enabled || !Context.IsWorldReady)
            return;

        PendingWakeReasons.Add(reason);
        WakeQuietTicksRemaining = EventQuietTicks;
    }

    private void OnUpdateTicked(
        object? sender,
        UpdateTickedEventArgs e
    )
    {
        if (!Config.Enabled || !Context.IsWorldReady)
            return;

        if (RefreshPending)
        {
            RefreshQuietTicksRemaining--;

            if (RefreshQuietTicksRemaining <= 0)
            {
                RefreshPending = false;
                RefreshQuietTicksRemaining = 0;

                RefreshMachineSubscriptions();
            }
        }

        if (PendingWakeReasons.Count > 0)
        {
            WakeQuietTicksRemaining--;

            if (WakeQuietTicksRemaining <= 0)
            {
                string reasons = string.Join(
                    ", ",
                    PendingWakeReasons
                );

                PendingWakeReasons.Clear();
                WakeQuietTicksRemaining = 0;

                AutomatePatcher.Wake($"Batched[{reasons}]");
            }
        }
    }

    // ---------------------------------------------------------
    // GRABBER PENDING WORK
    // ---------------------------------------------------------

    private static bool IsGrabberInternalChest(
        GameLocation location,
        Chest chest
    )
    {
        foreach (SObject obj in location.Objects.Values)
        {
            if (obj.heldObject.Value is Chest internalChest
                && ReferenceEquals(internalChest, chest))
            {
                return true;
            }
        }

        return false;
    }

    private void OnChestInventoryChanged(
        object? sender,
        ChestInventoryChangedEventArgs e
    )
    {
        if (!Config.Enabled || !Context.IsWorldReady)
            return;

        // Perubahan chest yang berasal dari proses Automate sendiri
        // tidak boleh dianggap sebagai pekerjaan grabber baru.
        if (AutomatePatcher.IsProcessing)
            return;

        Chest chest = e.Chest;

        // 1. Junimo Chest tetap menjadi pemicu Wake biasa.
        if (string.Equals(
            chest.GlobalInventoryId,
            JunimoChestGlobalInventoryId,
            StringComparison.Ordinal
        ))
        {
            ScheduleWake("JunimoChestInventoryChanged");
            return;
        }

        // 2. Periksa apakah chest ini merupakan penyimpanan internal
        //    dari objek grabber yang ditempatkan di lokasi tersebut.
        if (IsGrabberInternalChest(e.Location, chest))
        {
            if (chest.Items.Count > 0)
            {
                // Wake hanya pada transisi pertama ke Pending.
                if (PendingGrabberChests.Add(chest))
                {
                    Monitor.Log(
                        "Grabber storage changed: Idle -> Pending.",
                        LogLevel.Trace
                    );

                    ScheduleWake("GrabberPendingWork");
                }
            }
            else
            {
                PendingGrabberChests.Remove(chest);
            }

            return;
        }

        // 3. Fishing Treasure Chest dan chest sementara lainnya
        //    tidak boleh memicu Wake.
        if (!e.Location.Objects.TryGetValue(
                chest.TileLocation,
                out SObject placedChest
            )
            || !ReferenceEquals(placedChest, chest))
        {
            Monitor.Log(
                "Ignored inventory change from a temporary or non-placed chest.",
                LogLevel.Trace
            );

            return;
        }

        // 4. Chest dunia biasa.
        ScheduleWake("ChestInventoryChanged");
    }

    // Dipanggil setelah satu rangkaian MachineGroup.Automate selesai.
    // Perubahan inventori selama Automate diproses memang diabaikan,
    // sehingga status Pending perlu diperiksa kembali di sini.
    internal void OnAutomateProcessingCompleted()
    {
        if (PendingGrabberChests.Count == 0)
            return;

        List<Chest> completed = new();

        foreach (Chest chest in PendingGrabberChests)
        {
            if (chest.Items.Count == 0)
                completed.Add(chest);
        }

        foreach (Chest chest in completed)
        {
            PendingGrabberChests.Remove(chest);

            Monitor.Log(
                "Grabber storage emptied: Pending -> Idle.",
                LogLevel.Trace
            );
        }
    }

    // ---------------------------------------------------------
    // MACHINE SUBSCRIPTIONS
    // ---------------------------------------------------------

    private void RefreshMachineSubscriptions()
    {
        if (!Context.IsWorldReady)
            return;

        foreach (SObject machine in ObservedMachines)
        {
            machine.minutesUntilReady.fieldChangeEvent -=
                OnMinutesUntilReadyChanged;
        }

        ObservedMachines.Clear();

        int subscribed = 0;

        foreach (GameLocation location in Game1.locations)
        {
            foreach (SObject obj in location.Objects.Values)
            {
                if (!IsMonitoredMachine(obj))
                    continue;

                obj.minutesUntilReady.fieldChangeEvent +=
                    OnMinutesUntilReadyChanged;

                ObservedMachines.Add(obj);
                subscribed++;
            }
        }

        Monitor.Log(
            $"Machine subscriptions refreshed: {subscribed}.",
            LogLevel.Trace
        );
    }

    private static bool IsMonitoredMachine(SObject obj)
    {
        return MonitoredMachineNames.Contains(obj.Name);
    }

    private static void OnMinutesUntilReadyChanged(
        NetIntDelta field,
        int oldValue,
        int newValue
    )
    {
        if (oldValue > 0 && newValue <= 0)
            Instance?.ScheduleWake("MachineReady");
    }

    // ---------------------------------------------------------
    // DISPOSE
    // ---------------------------------------------------------

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Helper.Events.GameLoop.UpdateTicked -= OnUpdateTicked;

            foreach (SObject machine in ObservedMachines)
            {
                machine.minutesUntilReady.fieldChangeEvent -=
                    OnMinutesUntilReadyChanged;
            }

            ObservedMachines.Clear();
            PendingWakeReasons.Clear();
            PendingGrabberChests.Clear();

            RefreshPending = false;
            WakeQuietTicksRemaining = 0;
            RefreshQuietTicksRemaining = 0;

            HarmonyInstance?.UnpatchAll(ModManifest.UniqueID);
        }

        base.Dispose(disposing);
    }
}