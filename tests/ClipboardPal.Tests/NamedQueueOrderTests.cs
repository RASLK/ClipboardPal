using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

public sealed class NamedQueueOrderTests
{
    /// <summary>Projects live members in saved order independently of history order and default queue flags.</summary>
    [Fact]
    public void ProjectReturnsEachLiveMemberOnce()
    {
        var first = new ClipItem { SourceApp = "Example App" };
        var second = new ClipItem { IsQueued = true, QueuePosition = 7 };
        var trashed = new ClipItem { IsInTrash = true };
        var unavailableImageId = Guid.NewGuid();
        var queue = new ClipList(Guid.NewGuid(), "Review", ClipListKind.Queue,
            [first.Id, unavailableImageId, trashed.Id, second.Id, first.Id]);

        var projected = NamedQueueOrder.Project(queue, [second, trashed, new ClipItem(), first]);

        Assert.Equal(new[] { first, second }, projected);
        Assert.Equal(new[] { first.Id, unavailableImageId, trashed.Id, second.Id, first.Id }, queue.ItemIds);
        Assert.False(first.IsQueued);
        Assert.True(second.IsQueued);
        Assert.Equal(7L, second.QueuePosition);
    }

    /// <summary>Omits duplicate IDs even when one copy was sent to trash.</summary>
    [Fact]
    public void ProjectSkipsAmbiguousHistoryReferences()
    {
        var duplicated = new ClipItem();
        var liveAndTrashed = new ClipItem();
        var unique = new ClipItem();
        var queue = new ClipList(Guid.NewGuid(), "Review", ClipListKind.Queue, [duplicated.Id, unique.Id, liveAndTrashed.Id]);
        ClipItem[] history =
        [
            duplicated, new ClipItem { Id = duplicated.Id }, liveAndTrashed,
            unique, new ClipItem { Id = liveAndTrashed.Id, IsInTrash = true }, new ClipItem { Id = duplicated.Id }
        ];

        Assert.Same(unique, Assert.Single(NamedQueueOrder.Project(queue, history)));
    }

    /// <summary>Rotates only visible slots in either direction and leaves all other positions intact.</summary>
    [Theory]
    [InlineData(0, 2, 1, 2, 0)]
    [InlineData(2, 0, 2, 0, 1)]
    [InlineData(1, 0, 1, 0, 2)]
    [InlineData(1, 2, 0, 2, 1)]
    public void MovePreservesHiddenSlots(int source, int destination, int first, int second, int third)
    {
        var hiddenApp = new ClipItem { SourceApp = "Hidden App" };
        var trashed = new ClipItem { IsInTrash = true };
        var filtered = new ClipItem();
        var beyondPage = new ClipItem();
        var unavailableImageId = Guid.NewGuid();
        ClipItem[] visible = [new(), new(), new()];
        Guid[] ids =
        [
            hiddenApp.Id, visible[0].Id, trashed.Id, unavailableImageId,
            visible[1].Id, filtered.Id, visible[2].Id, beyondPage.Id
        ];
        var queue = new ClipList(Guid.NewGuid(), "Review", ClipListKind.Queue, ids);

        var reordered = Assert.IsType<ClipList>(NamedQueueOrder.Move(queue, visible, source, destination));

        Assert.Equal(new[] { hiddenApp.Id, visible[first].Id, trashed.Id, unavailableImageId,
            visible[second].Id, filtered.Id, visible[third].Id, beyondPage.Id }, reordered.ItemIds);
        Assert.Equal(new[] { hiddenApp.Id, visible[0].Id, trashed.Id, unavailableImageId,
            visible[1].Id, filtered.Id, visible[2].Id, beyondPage.Id }, ids);
        Assert.Equal(queue.Id, reordered.Id);
        Assert.Equal(queue.Name, reordered.Name);
        Assert.Equal(queue.Kind, reordered.Kind);
    }

    /// <summary>Rejects stale visible cards anywhere in the projection, including outside the moved range.</summary>
    [Fact]
    public void MoveRejectsStaleVisibleProjection()
    {
        var first = new ClipItem();
        var second = new ClipItem();
        var third = new ClipItem();
        var last = new ClipItem();
        var trashed = new ClipItem { IsInTrash = true };
        var queue = new ClipList(Guid.NewGuid(), "Review", ClipListKind.Queue, [first.Id, second.Id, third.Id, trashed.Id, last.Id]);

        Assert.Null(NamedQueueOrder.Move(queue, [first, second, new ClipItem()], 0, 1));
        Assert.Null(NamedQueueOrder.Move(queue, [first, second, new ClipItem { Id = second.Id }], 0, 1));
        Assert.Null(NamedQueueOrder.Move(queue, [first, second, trashed], 0, 1));
        Assert.Null(NamedQueueOrder.Move(queue, [first, second, last, third], 0, 1));
        Assert.Null(NamedQueueOrder.Move(queue with { ItemIds = [first.Id, second.Id, third.Id, first.Id] },
            [first, second], 0, 1));
    }

    /// <summary>Rejects indices outside the projection and moves to the current position.</summary>
    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, -1)]
    [InlineData(2, 0)]
    [InlineData(0, 2)]
    [InlineData(1, 1)]
    public void MoveRejectsInvalidIndicesAndNoOp(int source, int destination)
    {
        var first = new ClipItem();
        var second = new ClipItem();
        var queue = new ClipList(Guid.NewGuid(), "Review", ClipListKind.Queue, [first.Id, second.Id]);

        Assert.Null(NamedQueueOrder.Move(queue, [first, second], source, destination));
    }
}
