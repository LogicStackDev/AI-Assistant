using SystemControlPanel.Application.Audio;
using SystemControlPanel.Domain.Abstractions;
using SystemControlPanel.Domain.Models;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace SystemControlPanel.Infrastructure.Audio;

/// <summary>
/// Захват системного звука (WASAPI loopback) и/или микрофона через NAudio.
/// В режиме «оба источника» каждый источник обрабатывается собственным сегментатором.
/// Сырое аудио остаётся только в оперативной памяти; наружу выдаются WAV-сегменты.
/// </summary>
public sealed class NAudioAudioCaptureService : IAudioCaptureService
{
    private static readonly Serilog.ILogger Log = Serilog.Log.ForContext<NAudioAudioCaptureService>();

    private readonly object _sync = new();
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private List<AudioChannel> _channels = new();
    private bool _isCapturing;
    private bool _intentionalStop = true;
    private bool _faultRaised;
    private bool _disposed;

    /// <inheritdoc />
    public bool IsCapturing => _isCapturing;

    /// <inheritdoc />
    public event EventHandler<AudioSegmentEventArgs>? SegmentReady;

    /// <inheritdoc />
    public event EventHandler<AudioCaptureFaultedEventArgs>? Faulted;

    /// <inheritdoc />
    public IReadOnlyList<AudioDeviceInfo> GetOutputDevices()
    {
        return GetDevices(DataFlow.Render);
    }

    /// <inheritdoc />
    public IReadOnlyList<AudioDeviceInfo> GetInputDevices()
    {
        return GetDevices(DataFlow.Capture);
    }

    /// <inheritdoc />
    public async Task StartAsync(AudioCaptureOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            // Остатки прошлого сеанса (в том числе после сбоя устройства) всегда убираем.
            await StopCoreAsync().ConfigureAwait(false);

            _intentionalStop = false;
            _faultRaised = false;

            var created = new List<AudioChannel>();
            try
            {
                if (options.Source is AudioSourceKind.SystemLoopback or AudioSourceKind.Both)
                {
                    created.Add(CreateLoopbackChannel(options));
                }

                if (options.Source is AudioSourceKind.Microphone or AudioSourceKind.Both)
                {
                    created.Add(CreateMicrophoneChannel(options));
                }

                if (created.Count == 0)
                {
                    throw new InvalidOperationException("Не выбран ни один источник звука.");
                }

                lock (_sync)
                {
                    _channels = created;
                    _isCapturing = true;
                }

                foreach (var channel in created)
                {
                    channel.Capture.DataAvailable += OnDataAvailable;
                    channel.Capture.RecordingStopped += OnRecordingStopped;
                    channel.Capture.StartRecording();
                }

                Log.Information(
                    "Audio capture started with {Source}; channels: {Channels}",
                    options.Source,
                    string.Join(", ", created.Select(c => c.Name)));
            }
            catch
            {
                _isCapturing = false;
                await CleanupChannelsAsync(created).ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    /// <inheritdoc />
    public async Task StopAsync()
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    private async Task StopCoreAsync()
    {
        _intentionalStop = true;
        List<AudioChannel> channels;
        lock (_sync)
        {
            _isCapturing = false;
            channels = _channels;
            _channels = new List<AudioChannel>();
        }

        if (channels.Count == 0)
        {
            return;
        }

        foreach (var channel in channels)
        {
            channel.Stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                channel.Capture.StopRecording();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Ошибка остановки аудиоканала {Channel}", channel.Name);
                channel.Stopped.TrySetResult();
            }
        }

        foreach (var channel in channels)
        {
            if (channel.Stopped is { } stopped)
            {
                await Task.WhenAny(stopped.Task, Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(false);
            }
        }

        foreach (var channel in channels)
        {
            try
            {
                foreach (var segment in channel.Segmenter.Flush())
                {
                    RaiseSegment(segment);
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Ошибка завершения сегмента аудиоканала {Channel}", channel.Name);
            }
        }

        await CleanupChannelsAsync(channels).ConfigureAwait(false);
    }

    private async Task CleanupChannelsAsync(List<AudioChannel> channels)
    {
        foreach (var channel in channels)
        {
            channel.Capture.DataAvailable -= OnDataAvailable;
            channel.Capture.RecordingStopped -= OnRecordingStopped;
            try
            {
                channel.Capture.Dispose();
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Ошибка освобождения аудиоканала {Channel}", channel.Name);
            }
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    private AudioChannel CreateLoopbackChannel(AudioCaptureOptions options)
    {
        var device = OpenDevice(DataFlow.Render, options.LoopbackDeviceId);
        IWaveIn? capture = null;
        try
        {
            capture = new WasapiLoopbackCapture(device);
            return CreateChannel("системный звук", capture, options);
        }
        catch
        {
            capture?.Dispose();
            device.Dispose();
            throw;
        }
    }

    private AudioChannel CreateMicrophoneChannel(AudioCaptureOptions options)
    {
        var device = OpenDevice(DataFlow.Capture, options.MicrophoneDeviceId);
        IWaveIn? capture = null;
        try
        {
            capture = new WasapiCapture(device);
            return CreateChannel("микрофон", capture, options);
        }
        catch
        {
            capture?.Dispose();
            device.Dispose();
            throw;
        }
    }

    private static AudioChannel CreateChannel(string name, IWaveIn capture, AudioCaptureOptions options)
    {
        var converter = new Pcm16kMonoConverter(capture.WaveFormat);
        var segmenter = new AudioSegmenter(options.MaxSegmentSeconds, options.SilenceTimeoutMs, options.VadThreshold);
        return new AudioChannel(name, capture, converter, segmenter);
    }

    private static MMDevice OpenDevice(DataFlow flow, string? deviceId)
    {
        using var enumerator = new MMDeviceEnumerator();
        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            foreach (var candidate in enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active))
            {
                if (string.Equals(candidate.ID, deviceId, StringComparison.Ordinal))
                {
                    return candidate;
                }

                candidate.Dispose();
            }
        }

        return enumerator.GetDefaultAudioEndpoint(flow, Role.Multimedia);
    }

    private static IReadOnlyList<AudioDeviceInfo> GetDevices(DataFlow flow)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            string defaultId = string.Empty;
            try
            {
                using var defaultDevice = enumerator.GetDefaultAudioEndpoint(flow, Role.Multimedia);
                defaultId = defaultDevice.ID;
            }
            catch (Exception)
            {
                // Устройство по умолчанию может отсутствовать — список всё равно покажем.
            }

            var result = new List<AudioDeviceInfo>();
            foreach (var device in enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active))
            {
                using (device)
                {
                    var name = string.IsNullOrWhiteSpace(device.FriendlyName) ? device.ID : device.FriendlyName;
                    result.Add(new AudioDeviceInfo(device.ID, name, string.Equals(device.ID, defaultId, StringComparison.Ordinal)));
                }
            }

            return result;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Не удалось перечислить аудиоустройства {Flow}", flow);
            return Array.Empty<AudioDeviceInfo>();
        }
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        AudioChannel? channel;
        lock (_sync)
        {
            channel = _channels.FirstOrDefault(c => ReferenceEquals(c.Capture, sender));
        }

        if (channel is null || !_isCapturing || _intentionalStop)
        {
            return;
        }

        try
        {
            var pcm = channel.Converter.Convert(e.Buffer, e.BytesRecorded);
            if (pcm.Length == 0)
            {
                return;
            }

            foreach (var segment in channel.Segmenter.Push(pcm))
            {
                RaiseSegment(segment);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Ошибка обработки аудиобуфера канала {Channel}", channel.Name);
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        AudioChannel? channel;
        bool intentional;
        lock (_sync)
        {
            channel = _channels.FirstOrDefault(c => ReferenceEquals(c.Capture, sender));
            intentional = _intentionalStop;
        }

        if (channel is null)
        {
            return;
        }

        channel.Stopped?.TrySetResult();
        if (intentional)
        {
            return;
        }

        var error = e.Exception ?? new InvalidOperationException("Запись звука неожиданно остановлена устройством.");
        Log.Warning(error, "Аудиоканал {Channel} остановлен неожиданно", channel.Name);

        bool raise;
        lock (_sync)
        {
            raise = !_faultRaised && !_intentionalStop;
            if (raise)
            {
                _faultRaised = true;
                _isCapturing = false;
            }
        }

        if (raise)
        {
            Faulted?.Invoke(this, new AudioCaptureFaultedEventArgs(error));
        }
    }

    private void RaiseSegment(AudioSegment segment)
    {
        SegmentReady?.Invoke(this, new AudioSegmentEventArgs(segment));
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        await StopAsync().ConfigureAwait(false);
        _disposed = true;
        _lifecycle.Dispose();
    }

    private sealed class AudioChannel(string name, IWaveIn capture, Pcm16kMonoConverter converter, AudioSegmenter segmenter)
    {
        public string Name { get; } = name;
        public IWaveIn Capture { get; } = capture;
        public Pcm16kMonoConverter Converter { get; } = converter;
        public AudioSegmenter Segmenter { get; } = segmenter;
        public TaskCompletionSource? Stopped { get; set; }
    }
}
