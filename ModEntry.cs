
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Netcode;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Menus;
using StardewValley.Objects;
using SObject = StardewValley.Object;

namespace Rowan1310.AutomateAdaptiveIdle;

internal sealed class ModEntry : Mod
{
    private const int EventQuietTicks = 2;
    private const string JunimoChestGlobalInventoryId = "JunimoChests";
    private const int AutoGrabberParentSheetIndex = 165;

    private const string HeavyFurnaceQualifiedId = "(BC)HeavyFurnace";
    private const string HeavyFurnaceAlternateId = "HeavyFurnace";

    internal static ModEntry Instance { get; private set; } = null!;
    internal Config Config { get; private set; } = new();

    private Harmony? HarmonyInstance;

    private readonly HashSet<SObject> ObservedMachines = new();

    private readonly Dictionary<SObject, GameLocation>
        ObservedMachineLocations = new();

    private readonly Dictionary<NetIntDelta, SObject>
        ObservedMachineFields = new();

    private readonly HashSet<string> PendingWakeReasons =
        new(StringComparer.Ordinal);

    private int WakeQuietTicksRemaining;

    private bool RefreshPending;
    private int RefreshQuietTicksRemaining;

    private bool LastNormalModeState;
    private bool StorageContainerMenuOpen;
    private bool ForcedActivityActive;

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
            "Fish Smoker",
            "Dehydrator",
            "Cask"
        };

    private bool IsNormalModeActive => StorageContainerMenuOpen;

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
    }

    private void OnGameLaunched(
        object? sender,
        GameLaunchedEventArgs e
    )
    {
        if (!Config.Enabled)
            return;

        AutomatePatcher.Apply(HarmonyInstance!, Monitor);
    }

    private void OnSaveLoaded(
        object? sender,
        SaveLoadedEventArgs e
    )
    {
        if (!Config.Enabled)
            return;

        StorageContainerMenuOpen =
            IsStorageContainerMenu(Game1.activeClickableMenu);

        LastNormalModeState = IsNormalModeActive;

        UpdateForcedActivityState();

        AutomatePatcher.SetNormalSchedule(LastNormalModeState);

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

    private static bool IsStorageContainerMenu(object? menu)
    {
        if (menu is not ItemGrabMenu itemMenu)
            return false;

        return itemMenu.context is Chest
            || IsAutoGrabberContext(itemMenu.context);
    }

    private static bool IsAutoGrabberContext(object? context)
    {
        return context is SObject obj
            && obj.ParentSheetIndex == AutoGrabberParentSheetIndex;
    }

    private void OnMenuChanged(
        object? sender,
        MenuChangedEventArgs e
    )
    {
        if (!Config.Enabled || !Context.IsWorldReady)
            return;

        bool wasOpen = StorageContainerMenuOpen;

        bool oldMenuWasAutoGrabber = IsAutoGrabberContext(
            (e.OldMenu as ItemGrabMenu)?.context
        );

        StorageContainerMenuOpen =
            IsStorageContainerMenu(e.NewMenu);

        if (wasOpen == StorageContainerMenuOpen)
            return;

        SyncNormalModeState(
            oldMenuWasAutoGrabber
                ? "AutoGrabberMenuClosed"
                : "ChestStorageMenuClosed"
        );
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

        if (ForcedActivityActive || IsNormalModeActive)
            return;

        PendingWakeReasons.Add(reason);
        WakeQuietTicksRemaining = EventQuietTicks;
    }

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
        }
        else
        {
            AutomatePatcher.SetForcedSleep(false);

            ScheduleWake("ForcedActivityEnded");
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
            return;
        }

        AutomatePatcher.SetNormalSchedule(false);
        AutomatePatcher.Wake(wakeReason);
    }

    private void OnUpdateTicked(
        object? sender,
        UpdateTickedEventArgs e
    )
    {
        if (!Config.Enabled || !Context.IsWorldReady)
            return;

        UpdateForcedActivityState();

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

                AutomatePatcher.Wake($"Batched[{reasons}]");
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

        bool isPlacedChest =
            e.Location.Objects.TryGetValue(
                chest.TileLocation,
                out SObject? placedChest
            )
            && ReferenceEquals(placedChest, chest);

        bool isMillOutputChest =
            IsMillOutputChest(e.Location, chest);

        if (!isPlacedChest && !isMillOutputChest)
            return;

        if (IsNormalModeActive || AutomatePatcher.IsProcessing)
            return;

        if (isMillOutputChest)
        {
            ScheduleWake("MillOutputChanged");
            return;
        }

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

    private static bool IsMillOutputChest(
        GameLocation location,
        Chest chest
    )
    {
        foreach (Building building in location.buildings)
        {
            if (!string.Equals(
                building.buildingType.Value,
                "Mill",
                StringComparison.OrdinalIgnoreCase
            ))
            {
                continue;
            }

            Chest? outputChest =
                building.GetBuildingChest("Output");

            if (ReferenceEquals(outputChest, chest))
                return true;
        }

        return false;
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
        ObservedMachineLocations.Clear();
        ObservedMachineFields.Clear();

        foreach (GameLocation location in Game1.locations)
        {
            foreach (SObject obj in location.Objects.Values)
            {
                if (!IsMonitoredMachine(obj))
                    continue;

                obj.minutesUntilReady.fieldChangeEvent +=
                    OnMinutesUntilReadyChanged;

                ObservedMachines.Add(obj);
                ObservedMachineLocations[obj] = location;
                ObservedMachineFields[obj.minutesUntilReady] = obj;
            }
        }
    }

    private static bool IsMonitoredMachine(SObject obj)
    {
        if (MonitoredMachineNames.Contains(obj.Name))
            return true;

        string qualifiedItemId = obj.QualifiedItemId;

        return string.Equals(
            qualifiedItemId,
            HeavyFurnaceQualifiedId,
            StringComparison.OrdinalIgnoreCase
        )
        || string.Equals(
            qualifiedItemId,
            HeavyFurnaceAlternateId,
            StringComparison.OrdinalIgnoreCase
        );
    }

    // Dipanggil AutomatePatcher saat membangun cache grup.
    // Mesin dicocokkan menggunakan lokasi dan tile yang tepat.
    internal bool TryGetObservedMachineInArea(
        GameLocation location,
        int x,
        int y,
        int width,
        int height,
        out SObject? machine
    )
    {
        machine = null;

        if (width <= 0 || height <= 0)
            return false;

        foreach (KeyValuePair<SObject, GameLocation> pair
            in ObservedMachineLocations)
        {
            if (!ReferenceEquals(pair.Value, location))
                continue;

            SObject candidate = pair.Key;

            if (!ObservedMachines.Contains(candidate))
                continue;

            var tile = candidate.TileLocation;

            if (tile.X < x ||
                tile.X >= x + width ||
                tile.Y < y ||
                tile.Y >= y + height)
            {
                continue;
            }

            machine = candidate;
            return true;
        }

        return false;
    }

    private static void OnMinutesUntilReadyChanged(
        NetIntDelta field,
        int oldValue,
        int newValue
    )
    {
        if (oldValue <= 0 || newValue > 0)
            return;

        ModEntry? instance = Instance;

        if (instance is null)
            return;

        if (!instance.ObservedMachineFields.TryGetValue(
            field,
            out SObject? machine
        ))
        {
            return;
        }

        // Wake dan Auto Stack Merge dipicu oleh transisi yang sama.
        instance.ScheduleWake("MachineReady");

        // Merge langsung dijalankan. Tidak menggunakan pending.
        AutomatePatcher.AutoMergeCompletedMachine(machine);

        instance.Monitor.Log(
            $"AAI: monitored machine finished production: {machine.Name}. Wake and Auto Stack Merge triggered.",
            LogLevel.Trace
        );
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
            ObservedMachineLocations.Clear();
            ObservedMachineFields.Clear();
            PendingWakeReasons.Clear();

            RefreshPending = false;
            WakeQuietTicksRemaining = 0;
            RefreshQuietTicksRemaining = 0;

            StorageContainerMenuOpen = false;
            LastNormalModeState = false;
            ForcedActivityActive = false;

            AutomatePatcher.SetForcedSleep(false);
            AutomatePatcher.SetNormalSchedule(false);

            HarmonyInstance?.UnpatchAll(ModManifest.UniqueID);
        }

        base.Dispose(disposing);
    }
}
