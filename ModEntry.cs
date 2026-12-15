
using HarmonyLib;
using StardewModdingAPI;
using StardewModdingAPI.Events;

namespace Rowan1310.AutomateAdaptiveIdle;

internal sealed class ModEntry : Mod
{
    internal static ModEntry Instance { get; private set; } = null!;

    internal Config Config { get; private set; } = new();

    private Harmony? HarmonyInstance;

    public override void Entry(IModHelper helper)
    {
        Instance = this;

        Config = helper.ReadConfig<Config>();

        Config.IdleIntervalTicks =
            Math.Clamp(Config.IdleIntervalTicks, 60, 600);

        HarmonyInstance = new Harmony(ModManifest.UniqueID);

        helper.Events.GameLoop.GameLaunched += OnGameLaunched;

        helper.Events.World.ObjectListChanged +=
            (_, _) => AutomatePatcher.Wake();

        helper.Events.World.BuildingListChanged +=
            (_, _) => AutomatePatcher.Wake();

        helper.Events.World.LocationListChanged +=
            (_, _) => AutomatePatcher.Wake();

        helper.Events.World.TerrainFeatureListChanged +=
            (_, _) => AutomatePatcher.Wake();

        helper.Events.World.LargeTerrainFeatureListChanged +=
            (_, _) => AutomatePatcher.Wake();

        helper.Events.GameLoop.SaveLoaded +=
            (_, _) => AutomatePatcher.Wake();

        helper.Events.GameLoop.DayStarted +=
            (_, _) => AutomatePatcher.Wake();

        helper.Events.GameLoop.DayEnding +=
            (_, _) => AutomatePatcher.LogStats();

        helper.Events.Player.Warped +=
            (_, e) =>
            {
                if (e.IsLocalPlayer)
                    AutomatePatcher.Wake();
            };

        Monitor.Log(
            "Automate Adaptive Idle 1.2.0 initialized.",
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
                "Adaptive idle is disabled in config.",
                LogLevel.Info
            );

            return;
        }

        AutomatePatcher.Apply(HarmonyInstance!, Monitor);
    }
}
