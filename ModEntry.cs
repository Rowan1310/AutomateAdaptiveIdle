
using System;
using System.Collections.Generic;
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
    private const long InventoryWakeDebounceMs = 500;
    private const string JunimoChestGlobalInventoryId = "JunimoChests";
    private const string DeluxeGrabberFixUniqueId = "Rafia.DeluxeGrabberFix";

    internal static ModEntry Instance { get; private set; } = null!;

    internal Config Config { get; private set; } = new();

    private Harmony? HarmonyInstance;
    private IDeluxeGrabberFixApi? DeluxeGrabberFixApi;

    private readonly HashSet<SObject> ObservedMachines = new();

    private long LastInventoryWakeTickMs;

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

        helper.Events.World.ObjectListChanged += OnWorldChanged;
        helper.Events.World.BuildingListChanged += OnWorldChanged;
        helper.Events.World.LocationListChanged += OnWorldChanged;
        helper.Events.World.TerrainFeatureListChanged += OnWorldChanged;
        helper.Events.World.LargeTerrainFeatureListChanged += OnWorldChanged;

        helper.Events.World.ChestInventoryChanged += OnChestInventoryChanged;
        helper.Events.Player.InventoryChanged += OnInventoryChanged;
        helper.Events.Display.MenuChanged += OnMenuChanged;

        Monitor.Log("Automate Adaptive Idle initialized.", LogLevel.Info);
    }

    private void OnGameLaunched(object? sender, GameLaunchedEventArgs e)
    {
        if (!Config.Enabled)
        {
            Monitor.Log("Adaptive idle disabled.", LogLevel.Info);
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

        Monitor.Log(
            $"DELUXE GRABBER FIX EVENT RECEIVED: {item.QualifiedItemId} at {location.Name}",
            LogLevel.Trace
        );

        AutomatePatcher.Wake("DeluxeGrabberFixItemGrabbed");
    }

    private void OnSaveLoaded(object? sender, SaveLoadedEventArgs e)
    {
        RefreshMachineSubscriptions();
        AutomatePatcher.Wake("SaveLoaded");
    }

    private void OnDayStarted(object? sender, DayStartedEventArgs e)
    {
        RefreshMachineSubscriptions();
        AutomatePatcher.Wake("DayStarted");
    }

    private void OnWorldChanged(object? sender, EventArgs e)
    {
        RefreshMachineSubscriptions();
        AutomatePatcher.Wake("WorldChanged");
    }

    private void OnChestInventoryChanged(
        object? sender,
        ChestInventoryChangedEventArgs e
    )
    {
        if (string.Equals(
            e.Chest.GlobalInventoryId,
            JunimoChestGlobalInventoryId,
            StringComparison.Ordinal
        ))
        {
            Monitor.Log(
                $"JUNIMO CHEST EVENT RECEIVED. Location: {e.Location.Name}",
                LogLevel.Trace
            );

            AutomatePatcher.Wake("JunimoChestInventoryChanged");
            return;
        }

        Monitor.Log(
            $"CHEST EVENT RECEIVED. Location: {e.Location.Name}",
            LogLevel.Trace
        );

        AutomatePatcher.Wake("ChestInventoryChanged");
    }

    private void OnInventoryChanged(
        object? sender,
        InventoryChangedEventArgs e
    )
    {
        if (!Context.IsWorldReady || !e.IsLocalPlayer)
            return;

        long nowMs = Environment.TickCount64;

        if (nowMs - LastInventoryWakeTickMs <
            InventoryWakeDebounceMs)
            return;

        LastInventoryWakeTickMs = nowMs;

        AutomatePatcher.Wake("PlayerInventoryChanged");
    }

    private void OnMenuChanged(
        object? sender,
        MenuChangedEventArgs e
    )
    {
        if (e.OldMenu is not ItemGrabMenu)
            return;

        Monitor.Log(
            "ItemGrabMenu closed; waking Automate.",
            LogLevel.Trace
        );

        AutomatePatcher.Wake("ChestMenuClosed");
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
            AutomatePatcher.Wake("MachineReady");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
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

            HarmonyInstance?.UnpatchAll(ModManifest.UniqueID);
        }

        base.Dispose(disposing);
    }
}
