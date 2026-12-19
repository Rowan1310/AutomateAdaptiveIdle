
namespace Rowan1310.AutomateAdaptiveIdle;

internal class Config
{
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Fallback interval while all machines are processing
    /// or disabled. Also detects machines that finish processing
    /// without triggering a world-change event.
    /// </summary>
    public int IdleIntervalTicks { get; set; } = 120;
}
