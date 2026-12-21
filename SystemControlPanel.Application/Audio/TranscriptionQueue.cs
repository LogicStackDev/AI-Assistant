using SystemControlPanel.Domain.Abstractions;
using SystemControlPanel.Domain.Models;

namespace SystemControlPanel.Application.Audio;

/// <summary>Итог распознавания одного сегмента: либо текст, либо ошибка.</summary>
public sealed record TranscriptOutcome(int Sequence, AudioSegment Segment, TranscriptResult? Result, Exception? Error);

public sealed class TranscriptOutcomeEventArgs(TranscriptOutcome outcome) : EventArgs
{
    public TranscriptOutcome Outcome { get; } = outcome;
}

/// <summary>
/// Отправляет сегменты в ASR не более чем с заданной параллельностью и выдаёт результаты
/// строго в порядке поступления аудио, даже если более поздний запрос завершился раньше.
/// </summary>
public sealed class TranscriptionQueue : IDisposable
{
    private readonly ITranscriber _transcriber;
    private readonly SemaphoreSlim _concurrency;
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly object _gate = new();
    private readonly Dictionary<int, TranscriptOutcome> _completed = new();

    private int _nextSequence;
    private int _nextToEmit;
    private bool _disposed;

    public TranscriptionQueue(ITranscriber transcriber, int maxConcurrency = 2)
    {
        _transcriber = transcriber ?? throw new ArgumentNullException(nameof(transcriber));
        ArgumentOutOfRangeException.ThrowIfLessThan(maxConcurrency, 1);
        _concurrency = new SemaphoreSlim(maxConcurrency, maxConcurrency);
    }

    /// <summary>Событие вызывается в порядке поступления сегментов (возможно, из фонового потока).</summary>
    public event EventHandler<TranscriptOutcomeEventArgs>? OutcomeReady;

    /// <summary>Ставит сегмент в очередь на распознавание.</summary>
    public void Enqueue(AudioSegment segment)
    {
        ArgumentNullException.ThrowIfNull(segment);
        int sequence;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            sequence = _nextSequence++;
        }

        _ = ProcessAsync(sequence, segment);
    }

    private async Task ProcessAsync(int sequence, AudioSegment segment)
    {
        var token = _disposeCts.Token;
        TranscriptResult? result = null;
        Exception? error = null;

        try
        {
            await _concurrency.WaitAsync(token).ConfigureAwait(false);
            try
            {
                result = await _transcriber.TranscribeAsync(segment, token).ConfigureAwait(false);
            }
            finally
            {
                _concurrency.Release();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            error = ex;
        }

        Complete(new TranscriptOutcome(sequence, segment, result, error));
    }

    private void Complete(TranscriptOutcome outcome)
    {
        List<TranscriptOutcome> ready = new();
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _completed[outcome.Sequence] = outcome;
            while (_completed.Remove(_nextToEmit, out var next))
            {
                ready.Add(next);
                _nextToEmit++;
            }
        }

        foreach (var item in ready)
        {
            OutcomeReady?.Invoke(this, new TranscriptOutcomeEventArgs(item));
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _disposeCts.Cancel();
        _disposeCts.Dispose();
        _concurrency.Dispose();
    }
}
