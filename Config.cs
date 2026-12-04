
namespace Rowan1310.AutomateAdaptiveIdle;

internal class Config
{
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Number of ticks to wait between Automate cycles
    /// while all machines are processing or disabled.
    /// </summary>
    public int IdleIntervalTicks { get; set; } = 120;
}
