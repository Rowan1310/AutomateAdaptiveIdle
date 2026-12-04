
using StardewModdingAPI;
using StardewModdingAPI.Events;
using HarmonyLib;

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
                "Adaptive idle is disabled in config.",
                LogLevel.Info
            );

            return;
        }

        AutomatePatcher.Apply(HarmonyInstance!, Monitor);
    }
}
