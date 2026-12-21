using System.Collections.Concurrent;
using SystemControlPanel.Application.Audio;
using SystemControlPanel.Domain.Abstractions;
using SystemControlPanel.Domain.Models;

namespace SystemControlPanel.Tests;

public sealed class TranscriptionQueueTests
{
    private sealed class ControlledTranscriber : ITranscriber
    {
        private readonly object _gate = new();
        private readonly Dictionary<int, TaskCompletionSource<TranscriptResult>> _pending = new();
        private int _active;
        public int Started;
        public int MaxConcurrent;

        public async Task<TranscriptResult> TranscribeAsync(AudioSegment segment, CancellationToken cancellationToken = default)
        {
            var key = (int)segment.StartOffset.TotalMilliseconds;
            var tcs = new TaskCompletionSource<TranscriptResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate)
            {
                Started++;
                _active++;
                MaxConcurrent = Math.Max(MaxConcurrent, _active);
                _pending[key] = tcs;
            }

            try
            {
                return await tcs.Task.ConfigureAwait(false);
            }
            finally
            {
                lock (_gate)
                {
                    _active--;
                }
            }
        }

        public void Complete(int startOffsetMs, string text)
        {
            TaskCompletionSource<TranscriptResult> tcs;
            lock (_gate)
            {
                tcs = _pending[startOffsetMs];
            }

            tcs.SetResult(new TranscriptResult(text, 1000, "req"));
        }

        public void Fail(int startOffsetMs, Exception error)
        {
            TaskCompletionSource<TranscriptResult> tcs;
            lock (_gate)
            {
                tcs = _pending[startOffsetMs];
            }

            tcs.SetException(error);
        }

        public bool HasStarted(int startOffsetMs)
        {
            lock (_gate)
            {
                return _pending.ContainsKey(startOffsetMs);
            }
        }
    }

    private static AudioSegment Segment(int offsetMs)
    {
        return new AudioSegment(new byte[] { 1, 2, 3 }, TimeSpan.FromMilliseconds(offsetMs), TimeSpan.FromSeconds(1));
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Условие не выполнилось вовремя.");
            }

            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task ResultsAreDeliveredInArrivalOrderAndConcurrencyIsLimited()
    {
        var transcriber = new ControlledTranscriber();
        using var queue = new TranscriptionQueue(transcriber, maxConcurrency: 2);
        var outcomes = new ConcurrentQueue<TranscriptOutcome>();
        queue.OutcomeReady += (_, e) => outcomes.Enqueue(e.Outcome);

        queue.Enqueue(Segment(0));
        queue.Enqueue(Segment(1000));
        queue.Enqueue(Segment(2000));

        await WaitUntilAsync(() => transcriber.Started == 2);
        Assert.Equal(2, transcriber.MaxConcurrent);
        Assert.False(transcriber.HasStarted(2000));

        transcriber.Complete(1000, "one");
        await WaitUntilAsync(() => transcriber.HasStarted(2000));
        Assert.True(transcriber.HasStarted(2000));

        transcriber.Complete(2000, "two");
        await Task.Delay(80);
        Assert.Empty(outcomes);

        transcriber.Complete(0, "zero");
        await WaitUntilAsync(() => outcomes.Count == 3);

        var ordered = outcomes.ToArray().OrderBy(o => o.Sequence).ToArray();
        Assert.Equal(new[] { 0, 1, 2 }, ordered.Select(o => o.Sequence));
        Assert.Equal(new[] { "zero", "one", "two" }, ordered.Select(o => o.Result!.Text));
        Assert.Equal(2, transcriber.MaxConcurrent);
    }

    [Fact]
    public async Task ErrorOutcomeDoesNotBlockLaterSegments()
    {
        var transcriber = new ControlledTranscriber();
        using var queue = new TranscriptionQueue(transcriber, maxConcurrency: 2);
        var outcomes = new ConcurrentQueue<TranscriptOutcome>();
        queue.OutcomeReady += (_, e) => outcomes.Enqueue(e.Outcome);

        queue.Enqueue(Segment(0));
        queue.Enqueue(Segment(1000));
        await WaitUntilAsync(() => transcriber.Started == 2);

        transcriber.Fail(0, new InvalidOperationException("boom"));
        transcriber.Complete(1000, "ok");
        await WaitUntilAsync(() => outcomes.Count == 2);

        var ordered = outcomes.OrderBy(o => o.Sequence).ToArray();
        Assert.NotNull(ordered[0].Error);
        Assert.Null(ordered[0].Result);
        Assert.Equal("ok", ordered[1].Result!.Text);
    }
}
