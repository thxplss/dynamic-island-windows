using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>
/// Where one island window is and what it is attached to. The first island keeps it in the settings as before;
/// the second one (one more island, on the other monitor) has its own copy, so the two never move each other.
/// </summary>
public sealed class WindowPlace
{
    private readonly Settings _s;
    public bool IsSecond { get; }

    public WindowPlace(Settings s, bool second) { _s = s; IsSecond = second; }

    public double? CenterX { get => IsSecond ? _s.Second.CenterX : _s.CenterX; set { if (IsSecond) _s.Second.CenterX = value; else _s.CenterX = value; } }
    public double? Top { get => IsSecond ? _s.Second.Top : _s.Top; set { if (IsSecond) _s.Second.Top = value; else _s.Top = value; } }
    public bool Hidden { get => IsSecond ? _s.Second.Hidden : _s.Hidden; set { if (IsSecond) _s.Second.Hidden = value; else _s.Hidden = value; } }
    public string Attach { get => IsSecond ? _s.Second.Attach : _s.Attach; set { if (IsSecond) _s.Second.Attach = value; else _s.Attach = value; } }
    public double[]? AttachAt { get => IsSecond ? _s.Second.AttachAt : _s.AttachAt; set { if (IsSecond) _s.Second.AttachAt = value; else _s.AttachAt = value; } }
    public Dictionary<string, double[]> AppPlaces { get => IsSecond ? _s.Second.AppPlaces : _s.AppPlaces; set { if (IsSecond) _s.Second.AppPlaces = value; else _s.AppPlaces = value; } }
    /// <summary>The second island does not remember a place per program: it stays where it was put.</summary>
    public bool PlacePerApp { get => !IsSecond && _s.PlacePerApp; set { if (!IsSecond) _s.PlacePerApp = value; } }
}
