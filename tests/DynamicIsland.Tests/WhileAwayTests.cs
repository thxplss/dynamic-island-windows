using DynamicIsland.Views;
using Xunit;

namespace DynamicIsland.Tests;

public class WhileAwayTests
{
    private static readonly DateTime Locked = new(2026, 11, 29, 12, 0, 0);

    private static NotificationStack.Item Item(string title, DateTime at) => new("", null, title, null, at, null);

    [Fact]
    public void KeepsOnlyWhatCameAfterTheLockNewestFirst()
    {
        var items = new[]
        {
            Item("before", Locked.AddMinutes(-5)),
            Item("first", Locked.AddMinutes(1)),
            Item("second", Locked.AddMinutes(7)),
        };
        var missed = MainWindow.WhileAway(items, Locked);
        Assert.Equal(["second", "first"], missed.Select(i => i.Title));
    }

    [Fact]
    public void NothingNewMeansNothingToTell()
    {
        Assert.Empty(MainWindow.WhileAway([Item("old", Locked.AddSeconds(-1))], Locked));
    }
}
