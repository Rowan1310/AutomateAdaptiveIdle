
using System;
using System.Collections.Generic;
using HarmonyLib;
using Netcode;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using SObject = StardewValley.Object;

namespace Rowan1310.AutomateAdaptiveIdle;

internal sealed class ModEntry : Mod
{
    internal static ModEntry Instance { get; private set; } = null!;

    internal Config Config { get; private set; } = new();

    private Harmony? HarmonyInstance;

    private readonly HashSet<SObject> ObservedMachines = new();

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
        RefreshMachineSubscriptions();
        AutomatePatcher.Wake();
    }

    private void OnDayStarted(
        object? sender,
        DayStartedEventArgs e
    )
    {
        RefreshMachineSubscriptions();
        AutomatePatcher.Wake();
    }

    private void OnWorldChanged(
        object? sender,
        EventArgs e
    )
    {
        RefreshMachineSubscriptions();
        AutomatePatcher.Wake();
    }

    private void OnChestInventoryChanged(
        object? sender,
        ChestInventoryChangedEventArgs e
    )
    {
        // Chest changes are potential input/output activity.
        AutomatePatcher.Wake();
    }

    private void RefreshMachineSubscriptions()
    {
        if (!Context.IsWorldReady)
            return;

        // Remove old subscriptions first.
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
            $"Machine event subscriptions refreshed: {subscribed}.",
            LogLevel.Trace
        );
    }

    private static bool IsMonitoredMachine(SObject obj)
    {
        return MonitoredMachineNames.Contains(obj.Name);
    }

    private static void OnMinutesUntilReadyChanged(
        NetFieldBase<int, NetInt> field,
        int oldValue,
        int newValue
    )
    {
        // Only wake when processing has finished.
        // Starting a machine (0 -> positive) is not a completion.
        if (oldValue > 0 && newValue <= 0)
            AutomatePatcher.Wake();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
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
