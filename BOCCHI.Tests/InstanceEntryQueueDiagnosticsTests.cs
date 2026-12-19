using BOCCHI.Automator.Services.InstanceRotation;
using Xunit;

namespace BOCCHI.Tests;

public class InstanceEntryQueueDiagnosticsTests
{
    [Fact]
    public void QueueTransitionIsOnlyReportedOnce()
    {
        InstanceEntryQueueSnapshot idle = new(false, false);
        InstanceEntryQueueSnapshot queued = new(true, true);

        Assert.Equal(InstanceEntryQueueEvent.QueueChanged,
            InstanceEntryQueueDiagnostics.Classify(idle, queued, 1278, 1346));
        Assert.Equal(InstanceEntryQueueEvent.None,
            InstanceEntryQueueDiagnostics.Classify(queued, queued, 1278, 1346));
    }

    [Fact]
    public void QueueEndingWithoutTargetTerritoryIsAFailure()
    {
        InstanceEntryQueueSnapshot queued = new(true, true);
        InstanceEntryQueueSnapshot idle = new(false, false);

        Assert.Equal(InstanceEntryQueueEvent.QueueEndedWithoutEntry,
            InstanceEntryQueueDiagnostics.Classify(queued, idle, 1278, 1346));
    }

    [Fact]
    public void ReachingTargetTerritoryIsNotAQueueFailure()
    {
        InstanceEntryQueueSnapshot queued = new(true, true);
        InstanceEntryQueueSnapshot idle = new(false, false);

        Assert.Equal(InstanceEntryQueueEvent.QueueChanged,
            InstanceEntryQueueDiagnostics.Classify(queued, idle, 1346, 1346));
    }
}
