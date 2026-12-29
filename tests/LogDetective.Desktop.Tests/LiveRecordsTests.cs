using LogDetective.Desktop.Services;
using LogDetective.Domain.Logs;

namespace LogDetective.Desktop.Tests;

public class LiveRecordsTests
{
    private static LogEntry[] Batch(int number) => [new LogEntry { RecordId = number.ToString(), SourceId = "s", Body = "text" }];

    [Fact]
    public async Task Without_a_listener_records_are_dropped()
    {
        var live = new LiveRecords();
        Assert.False(live.IsWanted);
        await live.PublishAsync(Batch(1), CancellationToken.None);
        var reader = live.Listen();
        Assert.True(live.IsWanted);
        Assert.False(reader.TryRead(out _));
    }

    [Fact]
    public async Task A_slow_listener_makes_the_tail_wait_and_loses_nothing()
    {
        var live = new LiveRecords();
        var reader = live.Listen();
        var writing = Task.Run(async () =>
        {
            for (var i = 0; i < 200; i++)
            {
                await live.PublishAsync(Batch(i), CancellationToken.None);
            }

            live.Complete();
        });
        await Task.Delay(100);
        Assert.False(writing.IsCompleted);
        var received = new List<string>();
        await foreach (var batch in reader.ReadAllAsync())
        {
            received.Add(batch[0].RecordId);
        }

        await writing;
        Assert.Equal(Enumerable.Range(0, 200).Select(i => i.ToString()), received);
        Assert.False(live.IsWanted);
    }

    [Fact]
    public async Task A_listener_that_leaves_does_not_stop_the_tail()
    {
        var live = new LiveRecords();
        live.Listen();
        for (var i = 0; i < 32; i++)
        {
            await live.PublishAsync(Batch(i), CancellationToken.None);
        }

        var waiting = live.PublishAsync(Batch(99), CancellationToken.None).AsTask();
        Assert.False(waiting.IsCompleted);
        live.Complete();
        await waiting.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_new_listener_ends_the_old_one()
    {
        var live = new LiveRecords();
        var old = live.Listen();
        var next = live.Listen();
        await old.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        await live.PublishAsync(Batch(1), CancellationToken.None);
        Assert.True(next.TryRead(out _));
    }
}
