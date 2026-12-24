namespace StandbyAndTimer.Core.Models;

/// <summary>The size of the main window (Settings → Appearance).</summary>
public enum WindowSize
{
    /// <summary>760x520, the only size up to 3.0.16.</summary>
    Compact,

    /// <summary>836x572: 10 % bigger, the same shape, more air between the rows.</summary>
    Medium,

    /// <summary>912x624: 20 % bigger.</summary>
    Large,
}
