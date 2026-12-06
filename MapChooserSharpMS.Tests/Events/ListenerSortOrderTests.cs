using System.Collections.Generic;
using System.Linq;
using MapChooserSharpMS.Shared.Events;
using Xunit;
using McsEventManager = MapChooserSharpMS.Modules.EventManager.EventManager;

namespace MapChooserSharpMS.Tests.Events;

public class ListenerSortOrderTests
{
    private sealed record Listener(string Name, int ListenerPriority) : IEventListenerBase;

    [Fact]
    public void SamePriority_KeepsRegistrationOrder()
    {
        // List.Sort reordered this exact case to Z, Y, X.
        var list = new List<IEventListenerBase>
        {
            new Listener("X", 0),
            new Listener("Y", 0),
            new Listener("Z", 10),
        };

        McsEventManager.SortListeners(list);

        Assert.Equal(["Z", "X", "Y"], list.Cast<Listener>().Select(l => l.Name));
    }

    [Fact]
    public void HigherPriorityFirst()
    {
        var list = new List<IEventListenerBase>
        {
            new Listener("low", -5),
            new Listener("high", 100),
            new Listener("mid", 0),
        };

        McsEventManager.SortListeners(list);

        Assert.Equal(["high", "mid", "low"], list.Cast<Listener>().Select(l => l.Name));
    }
}
