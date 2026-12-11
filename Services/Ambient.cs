namespace DynamicIsland.Services;

/// <summary>
/// What is only for looks (the sung line's light, the cat, the spectrum, the garland) steps aside while an island moves:
/// the frames of a morph or a drag are the ones a person feels, and the see-through window is copied in full for each
/// of them, so a spectrum drawn in the same frame made them late. It all comes back the moment the island rests.
/// </summary>
public static class Ambient
{
    private static int _moving;

    /// <summary>An island is changing its size or place right now.</summary>
    public static bool Moving => Volatile.Read(ref _moving) > 0;

    public static void MoveStarted() => Interlocked.Increment(ref _moving);

    public static void MoveEnded()
    {
        if (Interlocked.Decrement(ref _moving) < 0) Interlocked.Exchange(ref _moving, 0);
    }
}
