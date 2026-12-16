using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Xunit;

namespace O2Html.Tests;

/// <summary>
/// Following the root collection of a serialization while its items are still being read.
/// </summary>
public class CollectionProgressTests
{
    [Fact]
    public void TheRootCollectionIsAnnouncedWithItsHeadersBeforeItsFirstItemIsRead()
    {
        var events = new List<string>();
        var serializer = HtmlSerializer.Create();

        serializer.RootCollectionStarted = progress =>
        {
            var headings = progress.Table.Head.ToHtml();
            events.Add($"started with {progress.Table.Body.Children.Count} rows, {progress.ItemCountHtml}, " +
                       $"{(headings.Contains(nameof(Reading.Value)) ? "has" : "no")} headings");
        };

        IEnumerable<Reading> Readings()
        {
            events.Add("read");
            yield return new Reading(1);
        }

        var readings = Readings();
        serializer.Serialize(readings, readings.GetType());

        Assert.Equal(new[] { "started with 0 rows, 0&nbsp;items, has headings", "read" }, events);
    }

    [Fact]
    public void TheTableGainsARowAndCountsItAsEachItemIsRead()
    {
        CollectionProgress? progress = null;
        var seen = new List<string>();
        var serializer = HtmlSerializer.Create();
        serializer.RootCollectionStarted = p => progress = p;

        IEnumerable<int> Numbers()
        {
            for (int i = 1; i <= 3; i++)
            {
                seen.Add($"{progress!.Table.Body.Children.Count} rows, {progress.ItemCountHtml}");
                yield return i;
            }

            seen.Add($"{progress!.Table.Body.Children.Count} rows, {progress.ItemCountHtml}");
        }

        var numbers = Numbers();
        serializer.Serialize(numbers, numbers.GetType());

        Assert.Equal(new[] { "0 rows, 0&nbsp;items", "1 rows, 1&nbsp;items", "2 rows, 2&nbsp;items", "3 rows, 3&nbsp;items" }, seen);
    }

    [Fact]
    public void TheCountSaysSoWhenTheCollectionIsTruncated()
    {
        CollectionProgress? progress = null;
        var serializer = HtmlSerializer.Create(new HtmlSerializerOptions { MaxCollectionSerializeLength = 2 });
        serializer.RootCollectionStarted = p => progress = p;

        var node = serializer.Serialize(new[] { 1, 2, 3 }, typeof(int[]));

        Assert.Equal("First&nbsp;2&nbsp;items", progress!.ItemCountHtml);
        Assert.Contains("First&nbsp;2&nbsp;items", node.ToHtml());
    }

    [Fact]
    public void AnItemIsReadAndSerializedWithoutTheLock()
    {
        CollectionProgress? progress = null;
        var lockHeld = new List<bool>();
        var serializer = HtmlSerializer.Create();
        serializer.RootCollectionStarted = p => progress = p;

        IEnumerable<Probe> Probes()
        {
            // Both can take a while, and the rows before the item can be read meanwhile.
            lockHeld.Add(Monitor.IsEntered(progress!.SyncRoot));
            yield return new Probe(() => lockHeld.Add(Monitor.IsEntered(progress.SyncRoot)));
        }

        var probes = Probes();
        serializer.Serialize(probes, probes.GetType());

        Assert.Equal(new[] { false, false }, lockHeld);
    }

    [Fact]
    public void ARowJoinsTheTableOnlyUnderItsLock()
    {
        CollectionProgress? progress = null;
        Thread? follower = null;
        int rowsWhileLockWasHeld = -1;
        var serializer = HtmlSerializer.Create();
        serializer.RootCollectionStarted = p => progress = p;

        // While the item is being serialized, another thread takes the lock and keeps it for a while.
        var probes = new[]
        {
            new Probe(() =>
            {
                using var lockTaken = new ManualResetEventSlim();

                follower = new Thread(() =>
                {
                    lock (progress!.SyncRoot)
                    {
                        lockTaken.Set();
                        Thread.Sleep(50);
                        rowsWhileLockWasHeld = progress.Table.Body.Children.Count;
                    }
                });

                follower.Start();
                lockTaken.Wait();
            })
        };

        serializer.Serialize(probes, probes.GetType());
        follower!.Join();

        Assert.Equal(0, rowsWhileLockWasHeld);
        Assert.Single(progress!.Table.Body.Children);
    }

    [Fact]
    public void AnItemThatFailsToSerializeLeavesNoRowBehind()
    {
        CollectionProgress? progress = null;
        var serializer = HtmlSerializer.Create();
        serializer.RootCollectionStarted = p => progress = p;

        static IEnumerable<int> Failing()
        {
            yield return 1;
            throw new System.InvalidOperationException("no more");
        }

        var items = new[]
        {
            new { Id = 1, Numbers = (IEnumerable<int>)new[] { 1 } },
            new { Id = 2, Numbers = Failing() },
        };

        Assert.Throws<System.InvalidOperationException>(() => serializer.Serialize(items, items.GetType()));

        // The second item's row had its Id cell when reading its numbers failed.
        Assert.Single(progress!.Table.Body.Children);
    }

    [Fact]
    public void CollectionsWithinTheRootCollectionAreNotAnnounced()
    {
        var announced = new List<CollectionProgress>();
        var serializer = HtmlSerializer.Create();
        serializer.RootCollectionStarted = announced.Add;

        var node = serializer.Serialize(new[] { new[] { 1, 2 }, new[] { 3 } }, typeof(int[][]));

        Assert.Same(node, Assert.Single(announced).Table);
    }

    [Fact]
    public void ARootThatIsNotACollectionIsNotAnnounced()
    {
        bool announced = false;
        var serializer = HtmlSerializer.Create();
        serializer.RootCollectionStarted = _ => announced = true;

        var root = new { Numbers = new[] { 1, 2 } };
        serializer.Serialize(root, root.GetType());

        Assert.False(announced);
    }

    [Theory]
    [MemberData(nameof(Collections))]
    public void FollowingACollectionDoesNotChangeItsHtml(object collection, uint? max)
    {
        var options = new HtmlSerializerOptions { MaxCollectionSerializeLength = max };
        var followed = HtmlSerializer.Create(options);
        followed.RootCollectionStarted = _ => { };

        Assert.Equal(
            HtmlSerializer.Create(options).Serialize(collection, collection.GetType()).ToHtml(),
            followed.Serialize(collection, collection.GetType()).ToHtml());
    }

    public static IEnumerable<object?[]> Collections()
    {
        yield return new object?[] { new[] { 1, 2, 3 }, null };
        yield return new object?[] { new[] { 1, 2, 3 }, 2u };
        yield return new object?[] { new[] { new Reading(1), new Reading(2) }, null };
        yield return new object?[] { new List<string>(), null };
        yield return new object?[] { new[] { "a", "bb" }.GroupBy(s => s.Length).First(), null };
    }

    public record Reading(int Value);

    public class Probe
    {
        private readonly System.Action _onRead;

        public Probe(System.Action onRead) => _onRead = onRead;

        public int Value
        {
            get
            {
                _onRead();
                return 1;
            }
        }
    }
}
