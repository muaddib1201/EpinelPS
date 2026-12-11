namespace EpinelPS.Models;

/// <summary>Birthday chosen in the lobby sub menu.</summary>
public class UserBirthday
{
    public int Month { get; set; }
    public int Day { get; set; }
    /// <summary>UTC ticks of the last change.</summary>
    public long ChangedAt { get; set; }
}
