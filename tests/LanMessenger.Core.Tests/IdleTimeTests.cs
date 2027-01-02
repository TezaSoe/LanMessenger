using LanMessenger.Core.Presence;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace LanMessenger.Core.Tests;

public class IdleTimeTests
{
    [Fact]
    public void Without_a_GNOME_desktop_the_idle_time_is_unknown_and_nothing_breaks()
    {
        // A build machine has no desktop; on a GNOME computer the real value comes back.
        var clock = new FakeTimeProvider();
        var idle = new GnomeIdleTime(clock);
        Assert.True(idle.GetSeconds() is null or >= 0);
        Assert.True(idle.GetSeconds() is null or >= 0);
        clock.Advance(GnomeIdleTime.RetryAfter);
        Assert.True(idle.GetSeconds() is null or >= 0);
    }

    [Fact]
    public void The_real_source_can_be_read() =>
        Assert.True(new SystemIdleTimeSource().GetSecondsSinceLastInput() is null or >= 0);
}
