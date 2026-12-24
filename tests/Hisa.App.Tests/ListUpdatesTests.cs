using Avalonia.Collections;

namespace Hisa.App.Tests;

public sealed class ListUpdatesTests
{
    [Theory]
    [InlineData("", "a,b")]
    [InlineData("a,b", "")]
    [InlineData("a,b,c", "a,b,c")]
    [InlineData("a,b,c", "a,x,c")]
    [InlineData("a,c", "a,b,c")]
    [InlineData("a,b,c,d", "a,d")]
    [InlineData("a,a", "a,a,a")]
    [InlineData("a,b,c", "c,b,a")]
    public void ReplaceChanged_EndsOnTheNewList(string from, string to)
    {
        var shown = new AvaloniaList<string>(from.Split(',', StringSplitOptions.RemoveEmptyEntries));
        var rows = to.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var changes = 0;
        shown.CollectionChanged += (_, _) => changes++;
        ListUpdates.ReplaceChanged(shown, rows);
        Assert.Equal(rows, shown);
        if (from == to) Assert.Equal(0, changes);
    }
}
