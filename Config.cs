
namespace Rowan1310.AutomateAdaptiveIdle;

internal class Config
{
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Fallback interval while all active machines are processing
    /// or disabled. Detects machines that finish without a world event.
    /// </summary>
    public int IdleIntervalTicks { get; set; } = 300;
}
