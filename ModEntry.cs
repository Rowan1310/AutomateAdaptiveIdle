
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
using SObject = StardewValley.Object;

namespace Rowan1310.AutomateAdaptiveIdle;

internal sealed class ModEntry : Mod
{
    private const string JunimoChestGlobalInventoryId = "JunimoChests";
    private const string DeluxeGrabberFixUniqueId = "Rafia.DeluxeGrabberFix";

    private const int EventQuietTicks = 2;

    internal static ModEntry Instance { get; private set; } = null!;

    internal Config Config { get; private set; } = new();

    private Harmony? HarmonyInstance;
    private IDeluxeGrabberFixApi? DeluxeGrabberFixApi;

    private readonly HashSet<SObject> ObservedMachines = new();

    private readonly HashSet<string> PendingWakeReasons =
        new(StringComparer.Ordinal);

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

        // Only relevant structural world changes are monitored.
        helper.Events.World.ObjectListChanged += OnObjectListChanged;
        helper.Events.World.BuildingListChanged += OnBuildingListChanged;
        helper.Events.World.LocationListChanged += OnLocationListChanged;

        // Chest changes remain Wake triggers.
        // Includes ordinary chests and Junimo Chests.
        helper.Events.World.ChestInventoryChanged += OnChestInventoryChanged;

        // Player.InventoryChanged is intentionally not subscribed.
        helper.Events.Display.MenuChanged += OnMenuChanged;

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

        AutomatePatcher.Apply(HarmonyInstance!, Monitor);
        ConnectDeluxeGrabberFix();
    }

    private void ConnectDeluxeGrabberFix()
    {
        try
        {
            DeluxeGrabberFixApi =
                Helper.ModRegistry.GetApi<IDeluxeGrabberFixApi>(
                    DeluxeGrabberFixUniqueId
                );

            if (DeluxeGrabberFixApi is null)
            {
                Monitor.Log(
                    "DeluxeGrabberFix API not found; its grab events will be ignored.",
                    LogLevel.Trace
                );
                return;
            }

            DeluxeGrabberFixApi.OnItemGrabbed +=
                OnDeluxeGrabberFixItemGrabbed;

            Monitor.Log(
                "Connected to DeluxeGrabberFix OnItemGrabbed API event.",
                LogLevel.Info
            );
        }
        catch (Exception ex)
        {
            DeluxeGrabberFixApi = null;

            Monitor.Log(
                $"Could not connect to DeluxeGrabberFix API. {ex}",
                LogLevel.Warn
            );
        }
    }

    private void OnDeluxeGrabberFixItemGrabbed(
        Item item,
        GameLocation location
    )
    {
        if (!Config.Enabled || !Context.IsWorldReady)
            return;

        ScheduleWake("DeluxeGrabberFixItemGrabbed");
    }

    private void OnSaveLoaded(
        object? sender,
        SaveLoadedEventArgs e
    )
    {
        if (!Config.Enabled)
            return;

        // Initial scan is needed once after loading a save.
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

        // Ignore unrelated objects such as fishing-related
        // objects or monster drops.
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
            // If the event data cannot be inspected safely,
            // ignore it rather than performing a full world scan.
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

            // ObjectListChanged commonly exposes dictionary
            // entries containing position + object.
            PropertyInfo? valueProperty = entry.GetType().GetProperty(
                "Value",
                BindingFlags.Instance | BindingFlags.Public
            );

            if (valueProperty is not null)
                changedObject = valueProperty.GetValue(entry);

            if (changedObject is not SObject obj)
                continue;

            if (IsMonitoredMachine(obj)
                || obj is StardewValley.Objects.Chest)
            {
                return true;
            }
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

        // Reset the quiet window whenever another event arrives.
        WakeQuietTicksRemaining = EventQuietTicks;
    }

    private void OnUpdateTicked(
        object? sender,
        UpdateTickedEventArgs e
    )
    {
        if (!Config.Enabled || !Context.IsWorldReady)
            return;

        // Refresh subscriptions once after a burst of
        // relevant structural changes.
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

        // Combine multiple Wake events into one call.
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

    // ---------------------------------------------------------
    // CHEST EVENTS
    // ---------------------------------------------------------

    private void OnChestInventoryChanged(
        object? sender,
        ChestInventoryChangedEventArgs e
    )
    {
        if (!Config.Enabled || !Context.IsWorldReady)
            return;

        if (string.Equals(
            e.Chest.GlobalInventoryId,
            JunimoChestGlobalInventoryId,
            StringComparison.Ordinal
        ))
        {
            ScheduleWake("JunimoChestInventoryChanged");
            return;
        }

        ScheduleWake("ChestInventoryChanged");
    }

    private void OnMenuChanged(
        object? sender,
        MenuChangedEventArgs e
    )
    {
        if (!Config.Enabled || !Context.IsWorldReady)
            return;

        if (e.OldMenu is not ItemGrabMenu)
            return;

        ScheduleWake("ChestMenuClosed");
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

            if (DeluxeGrabberFixApi is not null)
            {
                DeluxeGrabberFixApi.OnItemGrabbed -=
                    OnDeluxeGrabberFixItemGrabbed;

                DeluxeGrabberFixApi = null;
            }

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

            HarmonyInstance?.UnpatchAll(ModManifest.UniqueID);
        }

        base.Dispose(disposing);
    }
}
