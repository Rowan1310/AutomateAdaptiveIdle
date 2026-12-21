using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Netcode;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Menus;
using StardewValley.Objects;
using SObject = StardewValley.Object;

namespace Rowan1310.AutomateAdaptiveIdle;

internal sealed class ModEntry : Mod
{
    private const int EventQuietTicks = 2;
    private const int NormalModeStartTime = 600;
    private const int AdaptiveModeStartTime = 620;
    private const string JunimoChestGlobalInventoryId = "JunimoChests";

    internal static ModEntry Instance { get; private set; } = null!;
    internal Config Config { get; private set; } = new();

    private Harmony? HarmonyInstance;

    private readonly HashSet<SObject> ObservedMachines = new();

    private readonly HashSet<string> PendingWakeReasons =
        new(StringComparer.Ordinal);

    private int WakeQuietTicksRemaining;

    private bool RefreshPending;
    private int RefreshQuietTicksRemaining;

    private bool LastNormalModeState;
    private bool ChestStorageMenuOpen;
    private bool ForcedActivityActive;

    private int SuppressedScheduledWakeEvents;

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

    private bool IsNormalMorningWindow =>
        Game1.timeOfDay >= NormalModeStartTime &&
        Game1.timeOfDay < AdaptiveModeStartTime;

    private bool IsNormalModeActive =>
        IsNormalMorningWindow || ChestStorageMenuOpen;

    public override void Entry(IModHelper helper)
    {
        Instance = this;
        Config = helper.ReadConfig<Config>();

        HarmonyInstance = new Harmony(ModManifest.UniqueID);

        helper.Events.GameLoop.GameLaunched += OnGameLaunched;
        helper.Events.GameLoop.SaveLoaded += OnSaveLoaded;
        helper.Events.GameLoop.DayStarted += OnDayStarted;
        helper.Events.GameLoop.UpdateTicked += OnUpdateTicked;

        helper.Events.Display.MenuChanged += OnMenuChanged;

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
            Monitor.Log(
                "Adaptive idle disabled.",
                LogLevel.Info
            );

            return;
        }

        AutomatePatcher.Apply(
            HarmonyInstance!,
            Monitor
        );
    }

    private void OnSaveLoaded(
        object? sender,
        SaveLoadedEventArgs e
    )
    {
        if (!Config.Enabled)
            return;

        ChestStorageMenuOpen =
            IsStorageChestMenu(Game1.activeClickableMenu);

        LastNormalModeState = IsNormalModeActive;

        UpdateForcedActivityState();

        AutomatePatcher.SetNormalSchedule(
            LastNormalModeState
        );

        RefreshMachineSubscriptions();

        if (!LastNormalModeState && !ForcedActivityActive)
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

    private static bool IsStorageChestMenu(object? menu)
    {
        return menu is ItemGrabMenu itemMenu
            && itemMenu.context is Chest;
    }

    private void OnMenuChanged(
        object? sender,
        MenuChangedEventArgs e
    )
    {
        if (!Config.Enabled || !Context.IsWorldReady)
            return;

        bool wasOpen = ChestStorageMenuOpen;

        ChestStorageMenuOpen =
            IsStorageChestMenu(e.NewMenu);

        if (wasOpen == ChestStorageMenuOpen)
            return;

        if (ChestStorageMenuOpen)
        {
            Monitor.Log(
                "Storage chest menu opened.",
                LogLevel.Trace
            );
        }
        else
        {
            Monitor.Log(
                "Storage chest menu closed.",
                LogLevel.Trace
            );
        }

        SyncNormalModeState("ChestStorageMenuClosed");
    }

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

        if (ForcedActivityActive)
            return;

        if (IsNormalModeActive)
        {
            SuppressedScheduledWakeEvents++;
            return;
        }

        PendingWakeReasons.Add(reason);
        WakeQuietTicksRemaining = EventQuietTicks;
    }

    // Deteksi cutscene dan minigame.
    private void UpdateForcedActivityState()
    {
        bool forcedSleep =
            Game1.eventUp ||
            Game1.CurrentEvent != null ||
            Game1.currentMinigame != null;

        if (forcedSleep == ForcedActivityActive)
            return;

        ForcedActivityActive = forcedSleep;

        if (forcedSleep)
        {
            PendingWakeReasons.Clear();
            WakeQuietTicksRemaining = 0;

            AutomatePatcher.SetForcedSleep(true);

            Monitor.Log(
                "FORCED SLEEP: cutscene or minigame started. Automate update and machine processing are paused.",
                LogLevel.Info
            );
        }
        else
        {
            AutomatePatcher.SetForcedSleep(false);

            Monitor.Log(
                "FORCED SLEEP ended: AAI resumed. No automatic Wake was issued.",
                LogLevel.Info
            );
        }
    }

    private void SyncNormalModeState(string wakeReason)
    {
        bool normalModeActive = IsNormalModeActive;

        if (normalModeActive == LastNormalModeState)
            return;

        LastNormalModeState = normalModeActive;

        PendingWakeReasons.Clear();
        WakeQuietTicksRemaining = 0;

        if (normalModeActive)
        {
            AutomatePatcher.SetNormalSchedule(true);

            string reason = ChestStorageMenuOpen
                ? "storage chest menu"
                : "06:00 morning schedule";

            Monitor.Log(
                $"AAI OFF: {reason}. Automate uses its original countdown.",
                LogLevel.Info
            );

            return;
        }

        AutomatePatcher.SetNormalSchedule(false);

        Monitor.Log(
            $"AAI ON: {wakeReason}. Starting a 30-tick Wake window.",
            LogLevel.Info
        );

        AutomatePatcher.Wake(wakeReason);

        if (wakeReason == "MorningScheduleEnded")
        {
            Monitor.Log(
                $"Suppressed events during normal mode: {SuppressedScheduledWakeEvents}.",
                LogLevel.Trace
            );

            SuppressedScheduledWakeEvents = 0;
        }
    }

    private void OnUpdateTicked(
        object? sender,
        UpdateTickedEventArgs e
    )
    {
        if (!Config.Enabled || !Context.IsWorldReady)
            return;

        UpdateForcedActivityState();

        SyncNormalModeState("MorningScheduleEnded");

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

        if (IsNormalModeActive || ForcedActivityActive)
            return;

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

                AutomatePatcher.Wake(
                    $"Batched[{reasons}]"
                );
            }
        }
    }

    private void OnChestInventoryChanged(
        object? sender,
        ChestInventoryChangedEventArgs e
    )
    {
        if (!Config.Enabled || !Context.IsWorldReady)
            return;

        Chest chest = e.Chest;

        if (!e.Location.Objects.TryGetValue(
            chest.TileLocation,
            out SObject? placedChest
        ))
        {
            return;
        }

        if (!ReferenceEquals(placedChest, chest))
            return;

        if (IsNormalModeActive)
        {
            SuppressedScheduledWakeEvents++;
            return;
        }

        if (AutomatePatcher.IsProcessing)
            return;

        if (string.Equals(
            chest.GlobalInventoryId,
            JunimoChestGlobalInventoryId,
            StringComparison.Ordinal
        ))
        {
            ScheduleWake("JunimoChestInventoryChanged");
            return;
        }

        ScheduleWake("ChestInventoryChanged");
    }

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

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Helper.Events.GameLoop.UpdateTicked -= OnUpdateTicked;
            Helper.Events.Display.MenuChanged -= OnMenuChanged;

            foreach (SObject machine in ObservedMachines)
            {
                machine.minutesUntilReady.fieldChangeEvent -=
                    OnMinutesUntilReadyChanged;
            }

            ObservedMachines.Clear();
            PendingWakeReasons.Clear();

            RefreshPending = false;
            WakeQuietTicksRemaining = 0;
            RefreshQuietTicksRemaining = 0;
            SuppressedScheduledWakeEvents = 0;

            ChestStorageMenuOpen = false;
            LastNormalModeState = false;
            ForcedActivityActive = false;

            AutomatePatcher.SetForcedSleep(false);
            AutomatePatcher.SetNormalSchedule(false);

            HarmonyInstance?.UnpatchAll(
                ModManifest.UniqueID
            );
        }

        base.Dispose(disposing);
    }
}