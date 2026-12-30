using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Jellyfin.Plugin.DirectCastTV.Models;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.DirectCastTV.Services;

public class StreamRelayManager
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly HaWebhookService _haWebhook;
    private readonly WeatherMapService _weatherMaps;
    private readonly ILogger<StreamRelayManager> _logger;
    private readonly ConcurrentDictionary<string, IptvBroadcastSession> _activeIptvSessions = new();
    private readonly ConcurrentDictionary<string, TrackedChannelState> _activeChannelStates = new();
    private readonly ConcurrentDictionary<string, (CancellationTokenSource Cts, string ChannelId)> _deviceLocks = new(StringComparer.OrdinalIgnoreCase);

    private readonly object _singleStreamLock = new();
    private readonly object _iptvSlotLock = new();
    private CancellationTokenSource? _activeStreamCts;
    private Process? _activeFfmpegProcess;
    private string? _activeChannelId;

    public StreamRelayManager(
        IHttpClientFactory httpClientFactory,
        HaWebhookService haWebhook,
        WeatherMapService weatherMaps,
        ILogger<StreamRelayManager> logger)
    {
        _httpClientFactory = httpClientFactory;
        _haWebhook = haWebhook;
        _weatherMaps = weatherMaps;
        _logger = logger;
    }

    public int ActiveRelayCount => _activeIptvSessions.Count;

    public bool TryCanOpenIptvStream(ParsedM3uChannel channel)
    {
        lock (_iptvSlotLock)
        {
            if (_activeIptvSessions.ContainsKey(channel.ChannelId))
            {
                return true;
            }
            var srcCfg = Plugin.Instance?.Configuration.IptvSources
                .FirstOrDefault(s => string.Equals(s.Id, channel.SourceId, StringComparison.OrdinalIgnoreCase));
            var maxStreams = Math.Max(1, srcCfg?.MaxConcurrentStreams ?? 1);
            var activeForSource = _activeIptvSessions.Values
                .Count(s => string.Equals(s.SourceId, channel.SourceId, StringComparison.OrdinalIgnoreCase));
            return activeForSource < maxStreams;
        }
    }
    public int ActiveClientCount => _activeChannelStates.Values.Sum(s => Math.Max(0, Volatile.Read(ref s.ClientCount)));
    public string? ActiveChannelId { get { lock (_singleStreamLock) { return _activeChannelId; } } }

    public IReadOnlyList<ActiveRelayInfo> GetActiveRelays()
    {
        return _activeChannelStates.Values
            .Select(s => s.ToInfo())
            .Where(i => i.ClientCount > 0)
            .OrderByDescending(i => i.StartedUtc)
            .ToList();
    }

    public ActiveRelayInfo? GetPrimaryActiveRelay()
    {
        var activeId = ActiveChannelId;
        if (!string.IsNullOrWhiteSpace(activeId) && _activeChannelStates.TryGetValue(activeId, out var state))
        {
            var info = state.ToInfo();
            if (info.ClientCount > 0) return info;
        }

        return GetActiveRelays().FirstOrDefault();
    }

    /// <summary>
    /// Force-closes active IPTV relays and/or virtual streams. If channelId is omitted, stops all.
    /// Returns the number of relays/streams terminated.
    /// </summary>
    public int StopRelays(string? channelId = null)
    {
        int stopped = 0;

        if (string.IsNullOrWhiteSpace(channelId))
        {
            CancellationTokenSource? prevCts;
            Process? prevProc;
            lock (_singleStreamLock)
            {
                prevCts = _activeStreamCts;
                prevProc = _activeFfmpegProcess;
                _activeStreamCts = null;
                _activeFfmpegProcess = null;
                _activeChannelId = null;
            }

            if (prevCts != null)
            {
                stopped++;
                try { prevCts.Cancel(); } catch { }
                try { prevCts.Dispose(); } catch { }
            }

            if (prevProc != null)
            {
                try { if (!prevProc.HasExited) prevProc.Kill(entireProcessTree: true); } catch { }
            }

            foreach (var kv in _activeIptvSessions.ToArray())
            {
                kv.Value.ForceClose();
                if (_activeIptvSessions.TryRemove(kv.Key, out _))
                {
                    stopped++;
                }
            }

            foreach (var kv in _activeChannelStates.ToArray())
            {
                kv.Value.CancelAll();
                if (_activeChannelStates.TryRemove(kv.Key, out var state))
                {
                    _haWebhook.NotifyChannelStopped(
                        state.ChannelId, state.ChannelName, state.ChannelNumber,
                        state.ChannelType, state.ProgramTitle, state.ProgramSeries, state.ProgramGenre);
                }
            }

            _logger.LogInformation("DirectCastTV: Force-stopped all active relays/streams (count={Count})", stopped);
            return stopped;
        }

        // Stop a specific channel
        if (_activeIptvSessions.TryRemove(channelId, out var session))
        {
            session.ForceClose();
            stopped++;
        }

        if (_activeChannelStates.TryRemove(channelId, out var targeted))
        {
            targeted.CancelAll();
            stopped++;
            _haWebhook.NotifyChannelStopped(
                targeted.ChannelId, targeted.ChannelName, targeted.ChannelNumber,
                targeted.ChannelType, targeted.ProgramTitle, targeted.ProgramSeries, targeted.ProgramGenre);
        }

        lock (_singleStreamLock)
        {
            if (string.Equals(_activeChannelId, channelId, StringComparison.Ordinal))
            {
                if (_activeStreamCts != null)
                {
                    try { _activeStreamCts.Cancel(); } catch { }
                    try { _activeStreamCts.Dispose(); } catch { }
                    _activeStreamCts = null;
                }
                if (_activeFfmpegProcess != null)
                {
                    try { if (!_activeFfmpegProcess.HasExited) _activeFfmpegProcess.Kill(entireProcessTree: true); } catch { }
                    _activeFfmpegProcess = null;
                }
                _activeChannelId = null;
            }
        }

        _logger.LogInformation("DirectCastTV: Force-stopped channel {ChannelId} (count={Count})", channelId, stopped);
        return stopped;
    }

    private CancellationTokenSource BeginExclusiveStream(string channelId, CancellationToken clientCt, string? deviceKey = null)
    {
        var config = Plugin.Instance?.Configuration;
        var enforceGlobal = config?.SingleActiveChannelOnly ?? true;
        var perDevice = config?.PerDeviceChannelLock ?? false;
        var linked = CancellationTokenSource.CreateLinkedTokenSource(clientCt);

        if (perDevice && !string.IsNullOrWhiteSpace(deviceKey))
        {
            if (_deviceLocks.TryGetValue(deviceKey, out var prevDev))
            {
                _logger.LogInformation("DirectCastTV: Per-device lock closing previous stream for device {DeviceKey} before opening {ChannelId}", deviceKey, channelId);
                try { prevDev.Cts.Cancel(); } catch { }
            }
            _deviceLocks[deviceKey] = (linked, channelId);
            lock (_singleStreamLock) { _activeChannelId = channelId; }
            return linked;
        }

        if (!enforceGlobal)
        {
            lock (_singleStreamLock) { _activeChannelId = channelId; }
            return linked;
        }

        CancellationTokenSource? prevCts;
        Process? prevProc;
        lock (_singleStreamLock)
        {
            prevCts = _activeStreamCts;
            prevProc = _activeFfmpegProcess;
            _activeStreamCts = linked;
            _activeFfmpegProcess = null;
            _activeChannelId = channelId;
        }

        if (prevCts != null)
        {
            _logger.LogInformation("DirectCastTV: Single-channel lock closing previous stream before opening {ChannelId}", channelId);
            try { prevCts.Cancel(); } catch { }
            try { prevCts.Dispose(); } catch { }
        }

        if (prevProc != null)
        {
            try
            {
                if (!prevProc.HasExited) prevProc.Kill(entireProcessTree: true);
            }
            catch { }
        }

        foreach (var kv in _activeIptvSessions.ToArray())
        {
            if (!string.Equals(kv.Key, channelId, StringComparison.Ordinal))
            {
                kv.Value.ForceClose();
                _activeIptvSessions.TryRemove(kv.Key, out _);
            }
        }

        foreach (var kv in _activeChannelStates.ToArray())
        {
            if (!string.Equals(kv.Key, channelId, StringComparison.Ordinal))
            {
                kv.Value.CancelAll();
                if (_activeChannelStates.TryRemove(kv.Key, out var prevState))
                {
                    _haWebhook.NotifyChannelStopped(
                        prevState.ChannelId, prevState.ChannelName, prevState.ChannelNumber,
                        prevState.ChannelType, prevState.ProgramTitle, prevState.ProgramSeries, prevState.ProgramGenre);
                }
            }
        }

        return linked;
    }

    private void EndStream(CancellationTokenSource linked)
    {
        lock (_singleStreamLock)
        {
            if (ReferenceEquals(_activeStreamCts, linked))
            {
                _activeStreamCts = null;
                _activeFfmpegProcess = null;
                _activeChannelId = null;
            }
        }
        try { linked.Dispose(); } catch { }
    }

    private TrackedChannelState RegisterClientStart(
        string channelId,
        string channelName,
        string channelNumber,
        string channelType,
        string? programTitle,
        string? programSeries,
        string? programGenre,
        CancellationTokenSource linked)
    {
        var state = _activeChannelStates.GetOrAdd(channelId, _ => new TrackedChannelState
        {
            ChannelId = channelId,
            ChannelName = channelName,
            ChannelNumber = channelNumber,
            ChannelType = channelType,
            ProgramTitle = programTitle,
            ProgramSeries = programSeries,
            ProgramGenre = programGenre,
            StartedUtc = DateTime.UtcNow
        });

        state.ProgramTitle = programTitle;
        state.ProgramSeries = programSeries;
        state.ProgramGenre = programGenre;
        state.AddCts(linked);
        var count = Interlocked.Increment(ref state.ClientCount);

        if (count == 1)
        {
            _haWebhook.NotifyChannelStarted(
                channelId, channelName, channelNumber, channelType,
                programTitle, programSeries, programGenre);
        }

        return state;
    }

    private void RegisterClientStop(TrackedChannelState state, CancellationTokenSource linked)
    {
        state.RemoveCts(linked);
        var remaining = Interlocked.Decrement(ref state.ClientCount);
        if (remaining <= 0)
        {
            if (_activeChannelStates.TryRemove(state.ChannelId, out _))
            {
                _haWebhook.NotifyChannelStopped(
                    state.ChannelId, state.ChannelName, state.ChannelNumber,
                    state.ChannelType, state.ProgramTitle, state.ProgramSeries, state.ProgramGenre);
            }
        }
    }

    public async Task StreamIptvAsync(
        ParsedM3uChannel channel,
        Stream outputStream,
        CancellationToken clientCt,
        XmlTvProgram? currentProgram = null)
    {
        IptvBroadcastSession session;
        lock (_iptvSlotLock)
        {
            if (!_activeIptvSessions.TryGetValue(channel.ChannelId, out var existing))
            {
                var srcCfg = Plugin.Instance?.Configuration.IptvSources
                    .FirstOrDefault(s => string.Equals(s.Id, channel.SourceId, StringComparison.OrdinalIgnoreCase));
                var maxStreams = Math.Max(1, srcCfg?.MaxConcurrentStreams ?? 1);
                var activeForSource = _activeIptvSessions.Values
                    .Count(s => string.Equals(s.SourceId, channel.SourceId, StringComparison.OrdinalIgnoreCase));
                if (activeForSource >= maxStreams)
                {
                    _logger.LogWarning("DirectCastTV: MaxConcurrentStreams ({Max}) reached for source {SourceId}", maxStreams, channel.SourceId);
                    _haWebhook.RecordAndNotifyError("relay_error", channel.Name, $"MaxConcurrentStreams ({maxStreams}) reached");
                    throw new InvalidOperationException($"MaxConcurrentStreams ({maxStreams}) reached for source '{channel.SourceId}'.");
                }
                existing = new IptvBroadcastSession(
                    channel,
                    _httpClientFactory,
                    _haWebhook,
                    _logger,
                    self => _activeIptvSessions.TryRemove(new KeyValuePair<string, IptvBroadcastSession>(channel.ChannelId, self)));
                _activeIptvSessions[channel.ChannelId] = existing;
            }
            session = existing;
        }

        CancellationTokenSource? linked = null;
        TrackedChannelState? state = null;
        ChannelReader<byte[]> reader;
        try
        {
            linked = BeginExclusiveStream(channel.ChannelId, clientCt);
            state = RegisterClientStart(
                channel.ChannelId,
                channel.Name,
                channel.Number,
                "iptv",
                currentProgram?.Title,
                null,
                string.IsNullOrWhiteSpace(currentProgram?.Category) ? null : currentProgram.Category,
                linked);
            reader = session.Subscribe();
        }
        catch
        {
            if (state != null && linked != null) RegisterClientStop(state, linked);
            if (linked != null) EndStream(linked);
            session.RemoveIfEmpty();
            throw;
        }
        try
        {
            await foreach (var chunk in reader.ReadAllAsync(linked.Token).ConfigureAwait(false))
            {
                await outputStream.WriteAsync(chunk, linked.Token).ConfigureAwait(false);
                await outputStream.FlushAsync(linked.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            session.Unsubscribe(reader);
            RegisterClientStop(state, linked);
            EndStream(linked);
        }
    }

    public async Task StreamVirtualChannelAsync(
        VirtualScheduleSlot initialSlot,
        Func<DateTime?, VirtualScheduleSlot?> slotProvider,
        Stream outputStream,
        CancellationToken clientCt,
        string channelId = "virtual",
        string channelName = "Virtual Channel",
        string channelNumber = "",
        string? deviceKey = null)
    {
        if (initialSlot == null)
        {
            return;
        }

        var linked = BeginExclusiveStream(channelId, clientCt, deviceKey);
        var state = RegisterClientStart(
            channelId,
            channelName,
            channelNumber,
            "virtual",
            initialSlot.Title,
            initialSlot.SeriesName,
            initialSlot.Genre,
            linked);

        var ffmpegPath = Plugin.Instance?.Configuration.FfmpegPath;
        if (string.IsNullOrWhiteSpace(ffmpegPath))
        {
            ffmpegPath = "/usr/lib/jellyfin-ffmpeg/ffmpeg";
        }

        try
        {
            VirtualScheduleSlot? currentSlot = initialSlot;
            bool isFirstSlot = true;
            double cumulativeTsOffsetSec = 0.0;
            var streamEpoch = DateTime.UtcNow;

            while (!linked.Token.IsCancellationRequested && currentSlot != null)
            {
                if (!isFirstSlot)
                {
                    state.ProgramTitle = currentSlot.Title;
                    state.ProgramSeries = currentSlot.SeriesName;
                    state.ProgramGenre = currentSlot.Genre;
                    _haWebhook.NotifyChannelStarted(
                        channelId,
                        channelName,
                        channelNumber,
                        "virtual",
                        currentSlot.Title,
                        currentSlot.SeriesName,
                        currentSlot.Genre);
                }

                var seekSeconds = isFirstSlot ? Math.Max(0, (int)currentSlot.SeekOffset.TotalSeconds) : 0;
                var slotStartWall = DateTime.UtcNow;

                var psi = new ProcessStartInfo
                {
                    FileName = ffmpegPath,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                psi.ArgumentList.Add("-nostats");
                psi.ArgumentList.Add("-loglevel");
                psi.ArgumentList.Add("warning");
                var cfg = Plugin.Instance?.Configuration;
                var useQsvNormalize = (cfg?.NormalizeMixedCodecsWithQsv ?? true) && HardwareProbe.IsIntelQsvAvailable;
                var targetW = Math.Clamp(cfg?.NormalizeWidth ?? 1280, 640, 3840);
                var targetH = Math.Clamp(cfg?.NormalizeHeight ?? 720, 360, 2160);
                var targetKbps = Math.Clamp(cfg?.NormalizeVideoBitrateKbps ?? 4500, 1000, 20000);

                psi.ArgumentList.Add("-re");
                psi.ArgumentList.Add("-fflags");
                psi.ArgumentList.Add("+genpts+discardcorrupt");

                if (useQsvNormalize)
                {
                    psi.ArgumentList.Add("-init_hw_device");
                    psi.ArgumentList.Add("vaapi=va:,vendor_id=0x8086,driver=iHD");
                    psi.ArgumentList.Add("-init_hw_device");
                    psi.ArgumentList.Add("qsv=qs@va");
                    psi.ArgumentList.Add("-filter_hw_device");
                    psi.ArgumentList.Add("qs");
                }

                if (currentSlot.IsAudioOnly)
                {
                    if (!string.IsNullOrWhiteSpace(currentSlot.ImagePath) && File.Exists(currentSlot.ImagePath))
                    {
                        psi.ArgumentList.Add("-loop");
                        psi.ArgumentList.Add("1");
                        psi.ArgumentList.Add("-framerate");
                        psi.ArgumentList.Add("30");
                        psi.ArgumentList.Add("-i");
                        psi.ArgumentList.Add(currentSlot.ImagePath);
                    }
                    else
                    {
                        psi.ArgumentList.Add("-f");
                        psi.ArgumentList.Add("lavfi");
                        psi.ArgumentList.Add("-i");
                        psi.ArgumentList.Add($"color=c=#0f172a:s={targetW}x{targetH}:r=30");
                    }

                    if (seekSeconds > 0)
                    {
                        psi.ArgumentList.Add("-ss");
                        psi.ArgumentList.Add(seekSeconds.ToString(CultureInfo.InvariantCulture));
                    }
                    psi.ArgumentList.Add("-i");
                    psi.ArgumentList.Add(currentSlot.FilePath);
                    psi.ArgumentList.Add("-map");
                    psi.ArgumentList.Add("0:v:0");
                    psi.ArgumentList.Add("-map");
                    psi.ArgumentList.Add("1:a:0");
                    psi.ArgumentList.Add("-shortest");

                    if (useQsvNormalize)
                    {
                        psi.ArgumentList.Add("-vf");
                        psi.ArgumentList.Add($"scale={targetW}:{targetH}:force_original_aspect_ratio=decrease,pad={targetW}:{targetH}:(ow-iw)/2:(oh-ih)/2,fps=30,format=nv12,hwupload=extra_hw_frames=64");
                        psi.ArgumentList.Add("-c:v");
                        psi.ArgumentList.Add("h264_qsv");
                        psi.ArgumentList.Add("-preset");
                        psi.ArgumentList.Add("veryfast");
                    }
                    else
                    {
                        psi.ArgumentList.Add("-vf");
                        psi.ArgumentList.Add($"scale={targetW}:{targetH}:force_original_aspect_ratio=decrease,pad={targetW}:{targetH}:(ow-iw)/2:(oh-ih)/2,fps=30,format=yuv420p");
                        psi.ArgumentList.Add("-c:v");
                        psi.ArgumentList.Add("libx264");
                        psi.ArgumentList.Add("-preset");
                        psi.ArgumentList.Add("ultrafast");
                        psi.ArgumentList.Add("-tune");
                        psi.ArgumentList.Add("stillimage");
                    }
                    psi.ArgumentList.Add("-g");
                    psi.ArgumentList.Add("60");
                    psi.ArgumentList.Add("-keyint_min");
                    psi.ArgumentList.Add("60");
                    psi.ArgumentList.Add("-b:v");
                    psi.ArgumentList.Add("1500k");
                    psi.ArgumentList.Add("-c:a");
                    psi.ArgumentList.Add("aac");
                    psi.ArgumentList.Add("-b:a");
                    psi.ArgumentList.Add("192k");
                    psi.ArgumentList.Add("-ac");
                    psi.ArgumentList.Add("2");
                    psi.ArgumentList.Add("-ar");
                    psi.ArgumentList.Add("48000");
                }
                else
                {
                    if (seekSeconds > 0)
                    {
                        psi.ArgumentList.Add("-ss");
                        psi.ArgumentList.Add(seekSeconds.ToString(CultureInfo.InvariantCulture));
                    }
                    psi.ArgumentList.Add("-i");
                    psi.ArgumentList.Add(currentSlot.FilePath);

                    if (useQsvNormalize)
                    {
                        psi.ArgumentList.Add("-vf");
                        psi.ArgumentList.Add($"scale={targetW}:{targetH}:force_original_aspect_ratio=decrease,pad={targetW}:{targetH}:(ow-iw)/2:(oh-ih)/2,fps=30,format=nv12,hwupload=extra_hw_frames=64");
                        psi.ArgumentList.Add("-c:v");
                        psi.ArgumentList.Add("h264_qsv");
                        psi.ArgumentList.Add("-preset");
                        psi.ArgumentList.Add("veryfast");
                        psi.ArgumentList.Add("-g");
                        psi.ArgumentList.Add("60");
                        psi.ArgumentList.Add("-keyint_min");
                        psi.ArgumentList.Add("60");
                        psi.ArgumentList.Add("-b:v");
                        psi.ArgumentList.Add($"{targetKbps}k");
                        psi.ArgumentList.Add("-maxrate");
                        psi.ArgumentList.Add($"{(int)(targetKbps * 1.33)}k");
                        psi.ArgumentList.Add("-bufsize");
                        psi.ArgumentList.Add($"{targetKbps * 2}k");
                        psi.ArgumentList.Add("-c:a");
                        psi.ArgumentList.Add("aac");
                        psi.ArgumentList.Add("-b:a");
                        psi.ArgumentList.Add("192k");
                        psi.ArgumentList.Add("-ac");
                        psi.ArgumentList.Add("2");
                        psi.ArgumentList.Add("-ar");
                        psi.ArgumentList.Add("48000");
                    }
                    else
                    {
                        psi.ArgumentList.Add("-c");
                        psi.ArgumentList.Add("copy");
                    }
                }

                if (cumulativeTsOffsetSec > 0.0)
                {
                    psi.ArgumentList.Add("-output_ts_offset");
                    psi.ArgumentList.Add(cumulativeTsOffsetSec.ToString("F3", CultureInfo.InvariantCulture));
                }
                psi.ArgumentList.Add("-mpegts_flags");
                psi.ArgumentList.Add("+resend_headers");
                psi.ArgumentList.Add("-f");
                psi.ArgumentList.Add("mpegts");
                psi.ArgumentList.Add("pipe:1");

                state.TsOffsetSec = cumulativeTsOffsetSec;
                _logger.LogInformation(
                    "DirectCastTV: Playing {ChannelName} ({ChannelId}) -> {Title} (seek={Seek}s, tsOffset={Offset:F1}s, mode={Mode})",
                    channelName, channelId, currentSlot.Title, seekSeconds, cumulativeTsOffsetSec, useQsvNormalize ? "qsv-normalize" : "copy");

                using var process = Process.Start(psi)
                    ?? throw new InvalidOperationException($"Failed to start ffmpeg at '{ffmpegPath}'.");

                var stderrTail = new Queue<string>(24);
                var stderrDrainTask = Task.Run(async () =>
                {
                    try
                    {
                        string? line;
                        while ((line = await process.StandardError.ReadLineAsync().ConfigureAwait(false)) != null)
                        {
                            if (!string.IsNullOrWhiteSpace(line))
                            {
                                lock (stderrTail)
                                {
                                    if (stderrTail.Count >= 20) stderrTail.Dequeue();
                                    stderrTail.Enqueue(line);
                                }
                                _logger.LogDebug("DirectCastTV ffmpeg [{ChannelId}]: {Line}", channelId, line);
                            }
                        }
                    }
                    catch
                    {
                    }
                });

                lock (_singleStreamLock)
                {
                    if (ReferenceEquals(_activeStreamCts, linked))
                    {
                        _activeFfmpegProcess = process;
                    }
                }

                using var reg = linked.Token.Register(() =>
                {
                    try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
                });

                bool clientDisconnected = false;
                try
                {
                    await process.StandardOutput.BaseStream.CopyToAsync(outputStream, 65536, linked.Token).ConfigureAwait(false);
                    await outputStream.FlushAsync(linked.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    clientDisconnected = true;
                }
                catch (IOException)
                {
                    clientDisconnected = true;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "DirectCastTV: Virtual stream error for {ChannelName}", channelName);
                    _haWebhook.RecordAndNotifyError("relay_error", channelName, ex.Message);
                }
                finally
                {
                    if (!process.HasExited)
                    {
                        try { process.Kill(entireProcessTree: true); } catch { }
                    }
                    try { process.WaitForExit(150); } catch { }
                    try { await Task.WhenAny(stderrDrainTask, Task.Delay(250)).ConfigureAwait(false); } catch { }
                    if (!clientDisconnected && !linked.Token.IsCancellationRequested && process.HasExited && process.ExitCode != 0)
                    {
                        string tailText;
                        lock (stderrTail) { tailText = string.Join(" | ", stderrTail); }
                        _logger.LogWarning("DirectCastTV: ffmpeg exited {Code} for {ChannelId} ({Title}). Tail: {Tail}", process.ExitCode, channelId, currentSlot.Title, tailText);
                    }
                }

                if (clientDisconnected || linked.Token.IsCancellationRequested)
                {
                    break;
                }

                // Prevent tight CPU spin if a file is broken or unreadable
                if (DateTime.UtcNow - slotStartWall < TimeSpan.FromSeconds(2))
                {
                    await Task.Delay(1000, linked.Token).ConfigureAwait(false);
                }

                // Keep MPEG-TS timestamps strictly monotonic across episode transitions
                cumulativeTsOffsetSec = Math.Max(cumulativeTsOffsetSec + 1.0, (DateTime.UtcNow - streamEpoch).TotalSeconds);

                // Advance seamlessly to the next scheduled show/movie on the channel
                var nextUtc = currentSlot.EndUtc.AddSeconds(1);
                if (nextUtc < DateTime.UtcNow)
                {
                    nextUtc = DateTime.UtcNow;
                }
                currentSlot = slotProvider(nextUtc);
                isFirstSlot = false;
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            RegisterClientStop(state, linked);
            EndStream(linked);
        }
    }


    public async Task StreamAudioUrlWithVisualAsync(
        string audioUrl,
        string channelId,
        string channelName,
        string channelNumber,
        string overlayText,
        Stream outputStream,
        CancellationToken clientCt,
        string? deviceKey = null)
    {
        var linked = BeginExclusiveStream(channelId, clientCt, deviceKey);
        var state = RegisterClientStart(channelId, channelName, channelNumber, "external", overlayText, null, "Radio", linked);
        var cfg = Plugin.Instance?.Configuration;
        var ffmpegPath = string.IsNullOrWhiteSpace(cfg?.FfmpegPath) ? "/usr/lib/jellyfin-ffmpeg/ffmpeg" : cfg.FfmpegPath;
        var targetW = Math.Clamp(cfg?.NormalizeWidth ?? 1280, 640, 3840);
        var targetH = Math.Clamp(cfg?.NormalizeHeight ?? 720, 360, 2160);
        var useQsv = false;
        var safeText = EscapeDrawText(overlayText);

        var psi = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-nostats");
        psi.ArgumentList.Add("-loglevel");
        psi.ArgumentList.Add("warning");
        psi.ArgumentList.Add("-re");
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("lavfi");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add($"color=c=#0f172a:s={targetW}x{targetH}:r=30");
        psi.ArgumentList.Add("-reconnect");
        psi.ArgumentList.Add("1");
        psi.ArgumentList.Add("-reconnect_streamed");
        psi.ArgumentList.Add("1");
        psi.ArgumentList.Add("-reconnect_delay_max");
        psi.ArgumentList.Add("5");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(audioUrl);
        psi.ArgumentList.Add("-map");
        psi.ArgumentList.Add("0:v:0");
        psi.ArgumentList.Add("-map");
        psi.ArgumentList.Add("1:a:0");

        var draw = $"drawtext=text='{safeText}':fontcolor=white:fontsize=36:x=(w-text_w)/2:y=(h-text_h)/2";
        if (useQsv)
        {
            psi.ArgumentList.Add("-init_hw_device");
            psi.ArgumentList.Add("vaapi=va:,vendor_id=0x8086,driver=iHD");
            psi.ArgumentList.Add("-init_hw_device");
            psi.ArgumentList.Add("qsv=qs@va");
            psi.ArgumentList.Add("-filter_hw_device");
            psi.ArgumentList.Add("qs");
            psi.ArgumentList.Add("-vf");
            psi.ArgumentList.Add($"{draw},format=nv12,hwupload=extra_hw_frames=64");
            psi.ArgumentList.Add("-c:v");
            psi.ArgumentList.Add("h264_qsv");
            psi.ArgumentList.Add("-preset");
            psi.ArgumentList.Add("veryfast");
        }
        else
        {
            psi.ArgumentList.Add("-vf");
            psi.ArgumentList.Add($"{draw},format=yuv420p");
            psi.ArgumentList.Add("-c:v");
            psi.ArgumentList.Add("libx264");
            psi.ArgumentList.Add("-preset");
            psi.ArgumentList.Add("ultrafast");
            psi.ArgumentList.Add("-tune");
            psi.ArgumentList.Add("stillimage");
        }
        psi.ArgumentList.Add("-g");
        psi.ArgumentList.Add("60");
        psi.ArgumentList.Add("-b:v");
        psi.ArgumentList.Add("1200k");
        psi.ArgumentList.Add("-c:a");
        psi.ArgumentList.Add("aac");
        psi.ArgumentList.Add("-b:a");
        psi.ArgumentList.Add("192k");
        psi.ArgumentList.Add("-ac");
        psi.ArgumentList.Add("2");
        psi.ArgumentList.Add("-ar");
        psi.ArgumentList.Add("48000");
        psi.ArgumentList.Add("-mpegts_flags");
        psi.ArgumentList.Add("+resend_headers");
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("mpegts");
        psi.ArgumentList.Add("pipe:1");

        await RunSimpleFfmpegToOutputAsync(psi, channelId, channelName, state, linked, outputStream).ConfigureAwait(false);
    }

    public async Task StreamInfoCardAsync(
        string channelId,
        string channelName,
        string channelNumber,
        string header,
        IReadOnlyList<string> lines,
        string bgHex,
        Stream outputStream,
        CancellationToken clientCt,
        string? deviceKey = null,
        Func<string?>? backgroundAudioProvider = null)
    {
        var linked = BeginExclusiveStream(channelId, clientCt, deviceKey);
        var state = RegisterClientStart(channelId, channelName, channelNumber, "infocard", header, null, "Info", linked);
        var cfg = Plugin.Instance?.Configuration;
        var ffmpegPath = string.IsNullOrWhiteSpace(cfg?.FfmpegPath) ? "/usr/lib/jellyfin-ffmpeg/ffmpeg" : cfg.FfmpegPath;
        var targetW = Math.Clamp(cfg?.NormalizeWidth ?? 1280, 640, 3840);
        var targetH = Math.Clamp(cfg?.NormalizeHeight ?? 720, 360, 2160);
        var safeHeader = EscapeDrawText(header);

        var bodyLines = lines.Take(8).Select(EscapeDrawText).ToList();
        var filters = new List<string>
        {
            $"drawtext=text='{safeHeader}':fontcolor=#93c5fd:fontsize=44:x=64:y=56"
        };
        int y = 132;
        foreach (var line in bodyLines)
        {
            var color = line.StartsWith("ALERT", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("EXTREME", StringComparison.OrdinalIgnoreCase)
                ? "#fca5a5"
                : "white";
            filters.Add($"drawtext=text='{line}':fontcolor={color}:fontsize=26:x=64:y={y}");
            y += 62;
        }
        filters.Add("format=yuv420p");

        try
        {
            double cumulativeTsOffsetSec = 0.0;
            var streamEpoch = DateTime.UtcNow;

            while (!linked.Token.IsCancellationRequested)
            {
                var audioPath = backgroundAudioProvider?.Invoke();
                var hasMusic = !string.IsNullOrWhiteSpace(audioPath) && File.Exists(audioPath);
                var trackStartWall = DateTime.UtcNow;

                var psi = new ProcessStartInfo
                {
                    FileName = ffmpegPath,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("-nostats");
                psi.ArgumentList.Add("-loglevel");
                psi.ArgumentList.Add("warning");
                psi.ArgumentList.Add("-re");
                psi.ArgumentList.Add("-f");
                psi.ArgumentList.Add("lavfi");
                psi.ArgumentList.Add("-i");
                psi.ArgumentList.Add($"color=c={bgHex}:s={targetW}x{targetH}:r=30");

                if (hasMusic)
                {
                    psi.ArgumentList.Add("-i");
                    psi.ArgumentList.Add(audioPath!);
                    psi.ArgumentList.Add("-shortest");
                    state.ProgramTitle = $"{header} — {Path.GetFileNameWithoutExtension(audioPath)}";
                }
                else
                {
                    psi.ArgumentList.Add("-f");
                    psi.ArgumentList.Add("lavfi");
                    psi.ArgumentList.Add("-i");
                    psi.ArgumentList.Add("anullsrc=r=48000:cl=stereo");
                }

                psi.ArgumentList.Add("-vf");
                psi.ArgumentList.Add(string.Join(",", filters));
                psi.ArgumentList.Add("-c:v");
                psi.ArgumentList.Add("libx264");
                psi.ArgumentList.Add("-preset");
                psi.ArgumentList.Add("ultrafast");
                psi.ArgumentList.Add("-tune");
                psi.ArgumentList.Add("stillimage");
                psi.ArgumentList.Add("-g");
                psi.ArgumentList.Add("60");
                psi.ArgumentList.Add("-b:v");
                psi.ArgumentList.Add("800k");
                psi.ArgumentList.Add("-c:a");
                psi.ArgumentList.Add("aac");
                psi.ArgumentList.Add("-b:a");
                psi.ArgumentList.Add(hasMusic ? "192k" : "64k");
                psi.ArgumentList.Add("-ac");
                psi.ArgumentList.Add("2");
                psi.ArgumentList.Add("-ar");
                psi.ArgumentList.Add("48000");
                if (cumulativeTsOffsetSec > 0.0)
                {
                    psi.ArgumentList.Add("-output_ts_offset");
                    psi.ArgumentList.Add(cumulativeTsOffsetSec.ToString("F3", CultureInfo.InvariantCulture));
                }
                psi.ArgumentList.Add("-mpegts_flags");
                psi.ArgumentList.Add("+resend_headers");
                psi.ArgumentList.Add("-f");
                psi.ArgumentList.Add("mpegts");
                psi.ArgumentList.Add("pipe:1");

                bool disconnected = await RunFfmpegIterationAsync(psi, channelId, channelName, linked, outputStream).ConfigureAwait(false);
                if (disconnected || linked.Token.IsCancellationRequested || !hasMusic)
                {
                    break;
                }

                if (DateTime.UtcNow - trackStartWall < TimeSpan.FromSeconds(2))
                {
                    await Task.Delay(1000, linked.Token).ConfigureAwait(false);
                }

                cumulativeTsOffsetSec = Math.Max(cumulativeTsOffsetSec + 1.0, (DateTime.UtcNow - streamEpoch).TotalSeconds);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            RegisterClientStop(state, linked);
            EndStream(linked);
        }
    }


    /// <summary>
    /// Weather channel slideshow: conditions card, then rotating live map slides
    /// (radar / satellite / space weather), each ~PwsSlideSeconds. Same segment-loop
    /// and silent-AAC behavior as StreamInfoCardAsync. A slide whose image cannot be
    /// fetched (and has no stale cache) is skipped; if every slide fails, the
    /// conditions card simply repeats. Never throws for a bad image source.
    /// </summary>
    public async Task StreamWeatherSlidesAsync(
        string channelId,
        string channelName,
        string channelNumber,
        string header,
        IReadOnlyList<string> lines,
        string bgHex,
        Stream outputStream,
        CancellationToken clientCt,
        string? deviceKey = null,
        Func<CancellationToken, Task<IReadOnlyList<string>>>? linesProvider = null,
        Func<CancellationToken, Task<string?>>? narrationFooterProvider = null)
    {
        var linked = BeginExclusiveStream(channelId, clientCt, deviceKey);
        var state = RegisterClientStart(channelId, channelName, channelNumber, "weatherslides", header, null, "Info", linked);
        var cfg = Plugin.Instance?.Configuration;
        var ffmpegPath = string.IsNullOrWhiteSpace(cfg?.FfmpegPath) ? "/usr/lib/jellyfin-ffmpeg/ffmpeg" : cfg.FfmpegPath;
        var targetW = Math.Clamp(cfg?.NormalizeWidth ?? 1280, 640, 3840);
        var targetH = Math.Clamp(cfg?.NormalizeHeight ?? 720, 360, 2160);
        var defaultSeconds = Math.Clamp(cfg?.PwsSlideSeconds ?? 12, 4, 120);
        var slides = (cfg?.PwsMapSlides ?? new List<Configuration.PwsMapSlideConfig>())
            .Where(s => !string.IsNullOrWhiteSpace(s.Url))
            .ToList();
        // Config saved before v1.25 pins the old 6-slide list in XML; merge in new defaults.
        if ((cfg?.PwsMapSlidesVersion ?? 0) < 2)
        {
            var have = new HashSet<string>(slides.Select(x => x.Url), StringComparer.OrdinalIgnoreCase);
            foreach (var d in Configuration.PluginConfiguration.DefaultPwsMapSlides())
            {
                if (!have.Contains(d.Url)) slides.Add(d);
            }
            var order = Configuration.PluginConfiguration.DefaultPwsMapSlides().Select((d, i) => (d.Url, i)).ToDictionary(x => x.Url, x => x.i, StringComparer.OrdinalIgnoreCase);
            slides = slides.OrderBy(x => order.TryGetValue(x.Url, out var i) ? i : 999).ToList();
        }
        var currentLines = lines;
        var narrationFooter = string.Empty;

        try
        {
            double cumulativeTsOffsetSec = 0.0;
            var streamEpoch = DateTime.UtcNow;

            while (!linked.Token.IsCancellationRequested)
            {
                if (narrationFooterProvider != null)
                {
                    try
                    {
                        var footerText = await narrationFooterProvider(linked.Token).ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(footerText)) narrationFooter = footerText;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { /* keep last narration footer */ }
                }
                // Segment 0: conditions card. Segments 1..n: map slides.
                var sequence = new List<int> { -1 };
                for (int i = 0; i < slides.Count; i++) { sequence.Add(i); if ((i + 1) % 6 == 0 && i + 1 < slides.Count) sequence.Add(-1); }
                for (int segment = 0; segment < sequence.Count && !linked.Token.IsCancellationRequested; segment++)
                {
                    var segmentStart = DateTime.UtcNow;
                    int seconds = defaultSeconds;
                    ProcessStartInfo psi;

                    if (sequence[segment] < 0)
                    {
                        if (linesProvider != null)
                        {
                            try
                            {
                                var fresh = await linesProvider(linked.Token).ConfigureAwait(false);
                                if (fresh.Count > 0) currentLines = fresh;
                            }
                            catch (OperationCanceledException) { throw; }
                            catch { /* keep last good lines */ }
                        }
                        state.ProgramTitle = header;
                        psi = BuildWeatherSegmentPsi(ffmpegPath, targetW, targetH, seconds, cumulativeTsOffsetSec,
                            inputArgs: new[] { "-re", "-f", "lavfi", "-i", $"color=c={bgHex}:s={targetW}x{targetH}:r=30" },
                            videoFilter: BuildInfoCardFilter(header, currentLines));
                    }
                    else
                    {
                        var slide = slides[sequence[segment]];
                        seconds = slide.Seconds > 0 ? Math.Clamp(slide.Seconds, 4, 120) : defaultSeconds;
                        if (slide.Url.StartsWith("card:", StringComparison.OrdinalIgnoreCase))
                        {
                            var cardLines = await _weatherMaps.GetDataCardLinesAsync(slide.Url.Substring(5).Trim().ToLowerInvariant(), linked.Token).ConfigureAwait(false);
                            if (cardLines == null || cardLines.Count == 0) continue;
                            state.ProgramTitle = $"{header} — {slide.Label}";
                            psi = BuildWeatherSegmentPsi(ffmpegPath, targetW, targetH, seconds, cumulativeTsOffsetSec,
                                inputArgs: new[] { "-re", "-f", "lavfi", "-i", $"color=c={bgHex}:s={targetW}x{targetH}:r=30" },
                                videoFilter: BuildInfoCardFilter(slide.Label, cardLines));
                            bool cardDisconnected = await RunFfmpegIterationAsync(psi, channelId, channelName, linked, outputStream).ConfigureAwait(false);
                            if (cardDisconnected || linked.Token.IsCancellationRequested) return;
                            cumulativeTsOffsetSec = Math.Max(cumulativeTsOffsetSec + 1.0, (DateTime.UtcNow - streamEpoch).TotalSeconds);
                            continue;
                        }
                        string? imagePath = null;
                        try
                        {
                            imagePath = await _weatherMaps.GetSlideImageAsync(slide, linked.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) { throw; }
                        catch { /* skip slide below */ }

                        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
                        {
                            continue;
                        }

                        var label = string.IsNullOrWhiteSpace(slide.Label) ? "Weather Map" : slide.Label;
                        if (label.Contains("Aurora", StringComparison.OrdinalIgnoreCase))
                        {
                            var kp = await _weatherMaps.GetKpIndexAsync(linked.Token).ConfigureAwait(false);
                            if (!string.IsNullOrWhiteSpace(kp)) label = $"{label}  |  {kp}";
                        }
                        state.ProgramTitle = $"{header} — {label}";
                        var footer = currentLines.Count > 0 ? currentLines[0] : string.Empty;
                        var isGif = imagePath.EndsWith(".gif", StringComparison.OrdinalIgnoreCase);
                        var inputArgs = isGif
                            ? new[] { "-re", "-ignore_loop", "0", "-stream_loop", "-1", "-i", imagePath }
                            : new[] { "-re", "-loop", "1", "-framerate", "30", "-i", imagePath };
                        var filter =
                            $"scale={targetW}:{targetH}:force_original_aspect_ratio=decrease," +
                            $"pad={targetW}:{targetH}:(ow-iw)/2:(oh-ih)/2:color=0x0b1c2c,setsar=1,fps=30," +
                            $"drawtext=text='{EscapeDrawText(label)}':fontcolor=white:fontsize=34:x=32:y=24:box=1:boxcolor=black@0.55:boxborderw=12," +
                            (string.IsNullOrWhiteSpace(narrationFooter)
                                ? string.Empty
                                : $"drawtext=text='{EscapeDrawText(narrationFooter)}':fontcolor=white:fontsize=24:x=32:y=h-96:box=1:boxcolor=black@0.55:boxborderw=10,") +
                            $"drawtext=text='{EscapeDrawText(footer)}':fontcolor=#bfdbfe:fontsize=24:x=32:y=h-52:box=1:boxcolor=black@0.55:boxborderw=10," +
                            "format=yuv420p";
                        psi = BuildWeatherSegmentPsi(ffmpegPath, targetW, targetH, seconds, cumulativeTsOffsetSec, inputArgs, filter);
                    }

                    bool disconnected = await RunFfmpegIterationAsync(psi, channelId, channelName, linked, outputStream).ConfigureAwait(false);
                    if (disconnected || linked.Token.IsCancellationRequested)
                    {
                        return;
                    }

                    // Guard against an ffmpeg segment dying instantly (bad image):
                    // pace the loop so we never spin hot on a broken source.
                    var elapsed = DateTime.UtcNow - segmentStart;
                    if (elapsed < TimeSpan.FromSeconds(2))
                    {
                        await Task.Delay(1000, linked.Token).ConfigureAwait(false);
                    }
                    cumulativeTsOffsetSec = Math.Max(cumulativeTsOffsetSec + 1.0, (DateTime.UtcNow - streamEpoch).TotalSeconds);
                }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            RegisterClientStop(state, linked);
            EndStream(linked);
        }
    }


    /// <summary>
    /// Generic info-card slide deck (Morning Briefing channel): rotating
    /// header+lines cards and cached map-image slides, refreshed from
    /// <paramref name="deckProvider"/> each rotation. Same segment loop,
    /// silent AAC, and ts-offset continuity as StreamWeatherSlidesAsync.
    /// A failed deck build or image fetch skips that slide, never the stream.
    /// </summary>
    public async Task StreamSlideDeckAsync(
        string channelId,
        string channelName,
        string channelNumber,
        string header,
        string bgHex,
        Stream outputStream,
        CancellationToken clientCt,
        string? deviceKey,
        Func<CancellationToken, Task<IReadOnlyList<SlideCard>>> deckProvider,
        int defaultSlideSeconds = 12)
    {
        var linked = BeginExclusiveStream(channelId, clientCt, deviceKey);
        var state = RegisterClientStart(channelId, channelName, channelNumber, "slidedeck", header, null, "Info", linked);
        var cfg = Plugin.Instance?.Configuration;
        var ffmpegPath = string.IsNullOrWhiteSpace(cfg?.FfmpegPath) ? "/usr/lib/jellyfin-ffmpeg/ffmpeg" : cfg.FfmpegPath;
        var targetW = Math.Clamp(cfg?.NormalizeWidth ?? 1280, 640, 3840);
        var targetH = Math.Clamp(cfg?.NormalizeHeight ?? 720, 360, 2160);
        var defaultSeconds = Math.Clamp(defaultSlideSeconds, 4, 120);
        IReadOnlyList<SlideCard> deck = Array.Empty<SlideCard>();

        try
        {
            double cumulativeTsOffsetSec = 0.0;
            var streamEpoch = DateTime.UtcNow;

            while (!linked.Token.IsCancellationRequested)
            {
                try
                {
                    var fresh = await deckProvider(linked.Token).ConfigureAwait(false);
                    if (fresh.Count > 0) deck = fresh;
                }
                catch (OperationCanceledException) { throw; }
                catch { /* keep last good deck */ }

                if (deck.Count == 0)
                {
                    deck = new[]
                    {
                        new SlideCard { Header = header, Lines = new List<string> { "Briefing is updating..." } }
                    };
                }

                foreach (var card in deck)
                {
                    if (linked.Token.IsCancellationRequested) break;
                    var segmentStart = DateTime.UtcNow;
                    var seconds = card.Seconds > 0 ? Math.Clamp(card.Seconds, 4, 120) : defaultSeconds;
                    ProcessStartInfo psi;
                    state.ProgramTitle = string.IsNullOrWhiteSpace(card.Header) ? header : $"{header} — {card.Header}";

                    if (!string.IsNullOrWhiteSpace(card.ImageSlideUrl))
                    {
                        string? imagePath = null;
                        try
                        {
                            imagePath = await _weatherMaps.GetSlideImageAsync(
                                new Configuration.PwsMapSlideConfig
                                {
                                    Label = card.ImageSlideLabel,
                                    Url = card.ImageSlideUrl,
                                    CacheMinutes = card.ImageCacheMinutes
                                }, linked.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) { throw; }
                        catch { /* skip slide below */ }

                        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
                        {
                            continue;
                        }

                        var label = string.IsNullOrWhiteSpace(card.Header) ? "Weather Map" : card.Header;
                        var isGif = imagePath.EndsWith(".gif", StringComparison.OrdinalIgnoreCase);
                        var inputArgs = isGif
                            ? new[] { "-re", "-ignore_loop", "0", "-stream_loop", "-1", "-i", imagePath }
                            : new[] { "-re", "-loop", "1", "-framerate", "30", "-i", imagePath };
                        var filter =
                            $"scale={targetW}:{targetH}:force_original_aspect_ratio=decrease," +
                            $"pad={targetW}:{targetH}:(ow-iw)/2:(oh-ih)/2:color=0x0b1c2c,setsar=1,fps=30," +
                            $"drawtext=text='{EscapeDrawText(label)}':fontcolor=white:fontsize=34:x=32:y=24:box=1:boxcolor=black@0.55:boxborderw=12," +
                            (string.IsNullOrWhiteSpace(card.Footer)
                                ? string.Empty
                                : $"drawtext=text='{EscapeDrawText(card.Footer)}':fontcolor=#bfdbfe:fontsize=24:x=32:y=h-52:box=1:boxcolor=black@0.55:boxborderw=10,") +
                            "format=yuv420p";
                        psi = BuildWeatherSegmentPsi(ffmpegPath, targetW, targetH, seconds, cumulativeTsOffsetSec, inputArgs, filter);
                    }
                    else
                    {
                        psi = BuildWeatherSegmentPsi(ffmpegPath, targetW, targetH, seconds, cumulativeTsOffsetSec,
                            inputArgs: new[] { "-re", "-f", "lavfi", "-i", $"color=c={bgHex}:s={targetW}x{targetH}:r=30" },
                            videoFilter: BuildInfoCardFilter(
                                string.IsNullOrWhiteSpace(card.Header) ? header : card.Header, card.Lines));
                    }

                    bool disconnected = await RunFfmpegIterationAsync(psi, channelId, channelName, linked, outputStream).ConfigureAwait(false);
                    if (disconnected || linked.Token.IsCancellationRequested)
                    {
                        return;
                    }

                    if (DateTime.UtcNow - segmentStart < TimeSpan.FromSeconds(2))
                    {
                        await Task.Delay(1000, linked.Token).ConfigureAwait(false);
                    }
                    cumulativeTsOffsetSec = Math.Max(cumulativeTsOffsetSec + 1.0, (DateTime.UtcNow - streamEpoch).TotalSeconds);
                }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            RegisterClientStop(state, linked);
            EndStream(linked);
        }
    }

    private static string BuildInfoCardFilter(string header, IReadOnlyList<string> lines)
    {
        var filters = new List<string>
        {
            $"drawtext=text='{EscapeDrawText(header)}':fontcolor=#93c5fd:fontsize=44:x=64:y=56"
        };
        int y = 132;
        foreach (var raw in lines.Take(8))
        {
            var line = EscapeDrawText(raw);
            var color = raw.StartsWith("ALERT", StringComparison.OrdinalIgnoreCase)
                || raw.StartsWith("EXTREME", StringComparison.OrdinalIgnoreCase)
                ? "#fca5a5"
                : "white";
            filters.Add($"drawtext=text='{line}':fontcolor={color}:fontsize=26:x=64:y={y}");
            y += 62;
        }
        filters.Add("format=yuv420p");
        return string.Join(",", filters);
    }

    private static ProcessStartInfo BuildWeatherSegmentPsi(
        string ffmpegPath, int targetW, int targetH, int seconds,
        double cumulativeTsOffsetSec, string[] inputArgs, string videoFilter)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-nostats");
        psi.ArgumentList.Add("-loglevel");
        psi.ArgumentList.Add("warning");
        foreach (var arg in inputArgs) psi.ArgumentList.Add(arg);
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("lavfi");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add("anullsrc=r=48000:cl=stereo");
        psi.ArgumentList.Add("-t");
        psi.ArgumentList.Add(seconds.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("-vf");
        psi.ArgumentList.Add(videoFilter);
        psi.ArgumentList.Add("-c:v");
        psi.ArgumentList.Add("libx264");
        psi.ArgumentList.Add("-preset");
        psi.ArgumentList.Add("ultrafast");
        psi.ArgumentList.Add("-tune");
        psi.ArgumentList.Add("stillimage");
        psi.ArgumentList.Add("-g");
        psi.ArgumentList.Add("60");
        psi.ArgumentList.Add("-b:v");
        psi.ArgumentList.Add("1500k");
        psi.ArgumentList.Add("-c:a");
        psi.ArgumentList.Add("aac");
        psi.ArgumentList.Add("-b:a");
        psi.ArgumentList.Add("64k");
        psi.ArgumentList.Add("-ac");
        psi.ArgumentList.Add("2");
        psi.ArgumentList.Add("-ar");
        psi.ArgumentList.Add("48000");
        if (cumulativeTsOffsetSec > 0.0)
        {
            psi.ArgumentList.Add("-output_ts_offset");
            psi.ArgumentList.Add(cumulativeTsOffsetSec.ToString("F3", CultureInfo.InvariantCulture));
        }
        psi.ArgumentList.Add("-mpegts_flags");
        psi.ArgumentList.Add("+resend_headers");
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("mpegts");
        psi.ArgumentList.Add("pipe:1");
        return psi;
    }

    private async Task<bool> RunFfmpegIterationAsync(
        ProcessStartInfo psi,
        string channelId,
        string channelName,
        CancellationTokenSource linked,
        Stream outputStream)
    {
        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to start ffmpeg at '{psi.FileName}'.");

        var stderrTail = new Queue<string>(24);
        var stderrDrainTask = Task.Run(async () =>
        {
            try
            {
                string? line;
                while ((line = await process.StandardError.ReadLineAsync().ConfigureAwait(false)) != null)
                {
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        lock (stderrTail)
                        {
                            if (stderrTail.Count >= 20) stderrTail.Dequeue();
                            stderrTail.Enqueue(line);
                        }
                        _logger.LogDebug("DirectCastTV ffmpeg [{ChannelId}]: {Line}", channelId, line);
                    }
                }
            }
            catch { }
        });

        lock (_singleStreamLock)
        {
            if (ReferenceEquals(_activeStreamCts, linked))
            {
                _activeFfmpegProcess = process;
            }
        }

        using var reg = linked.Token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
        });

        bool disconnected = false;
        try
        {
            await process.StandardOutput.BaseStream.CopyToAsync(outputStream, 65536, linked.Token).ConfigureAwait(false);
            await outputStream.FlushAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { disconnected = true; }
        catch (IOException) { disconnected = true; }
        finally
        {
            if (!process.HasExited) { try { process.Kill(entireProcessTree: true); } catch { } }
            try { process.WaitForExit(150); } catch { }
            try { await Task.WhenAny(stderrDrainTask, Task.Delay(250)).ConfigureAwait(false); } catch { }
            if (!disconnected && !linked.Token.IsCancellationRequested && process.HasExited && process.ExitCode != 0)
            {
                string tailText;
                lock (stderrTail) { tailText = string.Join(" | ", stderrTail); }
                _logger.LogWarning("DirectCastTV: ffmpeg exited {Code} for {ChannelId} ({Name}). Tail: {Tail}", process.ExitCode, channelId, channelName, tailText);
            }
        }
        return disconnected;
    }

    private async Task RunSimpleFfmpegToOutputAsync(
        ProcessStartInfo psi,
        string channelId,
        string channelName,
        TrackedChannelState state,
        CancellationTokenSource linked,
        Stream outputStream)
    {
        try
        {
            using var process = Process.Start(psi)
                ?? throw new InvalidOperationException($"Failed to start ffmpeg at '{psi.FileName}'.");

            var stderrTail = new Queue<string>(24);
            var stderrDrainTask = Task.Run(async () =>
            {
                try
                {
                    string? line;
                    while ((line = await process.StandardError.ReadLineAsync().ConfigureAwait(false)) != null)
                    {
                        if (!string.IsNullOrWhiteSpace(line))
                        {
                            lock (stderrTail)
                            {
                                if (stderrTail.Count >= 20) stderrTail.Dequeue();
                                stderrTail.Enqueue(line);
                            }
                            _logger.LogDebug("DirectCastTV ffmpeg [{ChannelId}]: {Line}", channelId, line);
                        }
                    }
                }
                catch { }
            });

            lock (_singleStreamLock)
            {
                if (ReferenceEquals(_activeStreamCts, linked))
                {
                    _activeFfmpegProcess = process;
                }
            }

            using var reg = linked.Token.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            });

            try
            {
                await process.StandardOutput.BaseStream.CopyToAsync(outputStream, 65536, linked.Token).ConfigureAwait(false);
                await outputStream.FlushAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            finally
            {
                if (!process.HasExited) { try { process.Kill(entireProcessTree: true); } catch { } }
                try { process.WaitForExit(150); } catch { }
                try { await Task.WhenAny(stderrDrainTask, Task.Delay(250)).ConfigureAwait(false); } catch { }
                if (!linked.Token.IsCancellationRequested && process.HasExited && process.ExitCode != 0)
                {
                    string tailText;
                    lock (stderrTail) { tailText = string.Join(" | ", stderrTail); }
                    _logger.LogWarning("DirectCastTV: ffmpeg exited {Code} for {ChannelId} ({Name}). Tail: {Tail}", process.ExitCode, channelId, channelName, tailText);
                }
            }
        }
        finally
        {
            RegisterClientStop(state, linked);
            EndStream(linked);
        }
    }

    private static string EscapeDrawText(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        var clean = input.Replace("\\", "\\\\")
            .Replace("'", " ")
            .Replace(":", "\\:")
            .Replace("%", "\\%")
            .Replace("\\r", " ")
            .Replace("\\n", " ")
            .Replace("\r", " ")
            .Replace("\n", " ");
        return clean.Length > 72 ? clean[..69] + "..." : clean;
    }

    private sealed class TrackedChannelState
    {
        public string ChannelId { get; set; } = string.Empty;
        public string ChannelName { get; set; } = string.Empty;
        public string ChannelNumber { get; set; } = string.Empty;
        public string ChannelType { get; set; } = string.Empty;
        public string? ProgramTitle { get; set; }
        public string? ProgramSeries { get; set; }
        public string? ProgramGenre { get; set; }
        public DateTime StartedUtc { get; set; }
        public double TsOffsetSec;
        public int ClientCount;
        private readonly ConcurrentDictionary<CancellationTokenSource, byte> _tokens = new();

        public void AddCts(CancellationTokenSource cts) => _tokens[cts] = 0;
        public void RemoveCts(CancellationTokenSource cts) => _tokens.TryRemove(cts, out _);
        public void CancelAll()
        {
            foreach (var cts in _tokens.Keys.ToArray())
            {
                try { cts.Cancel(); } catch { }
            }
        }

        public ActiveRelayInfo ToInfo() => new()
        {
            ChannelId = ChannelId,
            ChannelName = ChannelName,
            ChannelNumber = ChannelNumber,
            ChannelType = ChannelType,
            ProgramTitle = ProgramTitle,
            ProgramSeries = ProgramSeries,
            ProgramGenre = ProgramGenre,
            ClientCount = Math.Max(0, Volatile.Read(ref ClientCount)),
            StartedUtc = StartedUtc,
            TsOffsetSec = TsOffsetSec
        };
    }

    private sealed class IptvBroadcastSession
    {
        private readonly ParsedM3uChannel _channel;
        public string SourceId => _channel.SourceId;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly HaWebhookService _haWebhook;
        private readonly ILogger _logger;
        private readonly Action<IptvBroadcastSession> _onEmpty;
        private readonly ConcurrentDictionary<ChannelReader<byte[]>, Channel<byte[]>> _subscribers = new();
        private readonly CancellationTokenSource _cts = new();
        private int _started;

        public IptvBroadcastSession(
            ParsedM3uChannel channel,
            IHttpClientFactory httpClientFactory,
            HaWebhookService haWebhook,
            ILogger logger,
            Action<IptvBroadcastSession> onEmpty)
        {
            _channel = channel;
            _httpClientFactory = httpClientFactory;
            _haWebhook = haWebhook;
            _logger = logger;
            _onEmpty = onEmpty;
        }

        public void ForceClose()
        {
            try { _cts.Cancel(); } catch { }
            foreach (var sub in _subscribers.Values)
            {
                sub.Writer.TryComplete();
            }
            _subscribers.Clear();
        }

        public ChannelReader<byte[]> Subscribe()
        {
            var ch = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(64)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = true
            });
            _subscribers[ch.Reader] = ch;

            if (Interlocked.Exchange(ref _started, 1) == 0)
            {
                _ = Task.Run(PumpUpstreamAsync);
            }

            return ch.Reader;
        }

        public void RemoveIfEmpty()
        {
            if (_subscribers.IsEmpty)
            {
                _onEmpty(this);
            }
        }

        public void Unsubscribe(ChannelReader<byte[]> reader)
        {
            if (_subscribers.TryRemove(reader, out var ch))
            {
                ch.Writer.TryComplete();
            }

            if (_subscribers.IsEmpty)
            {
                _cts.Cancel();
                _onEmpty(this);
            }
        }

        private async Task PumpUpstreamAsync()
        {
            const int maxRetries = 3;
            int attempt = 0;
            try
            {
                while (!_cts.IsCancellationRequested && !_subscribers.IsEmpty && attempt <= maxRetries)
            {
                try
                {
                    var client = _httpClientFactory.CreateClient("DirectCastTV");
                    var ua = Plugin.Instance?.Configuration.UserAgent ?? "DirectCastTV (Jellyfin)";
                    using var req = new HttpRequestMessage(HttpMethod.Get, _channel.StreamUrl);
                    req.Headers.TryAddWithoutValidation("User-Agent", ua);

                    using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, _cts.Token).ConfigureAwait(false);
                    resp.EnsureSuccessStatusCode();

                    await using var stream = await resp.Content.ReadAsStreamAsync(_cts.Token).ConfigureAwait(false);
                    var buffer = new byte[32768];
                    bool gotData = false;
                    while (!_cts.IsCancellationRequested)
                    {
                        int read = await stream.ReadAsync(buffer, _cts.Token).ConfigureAwait(false);
                        if (read <= 0)
                        {
                            break;
                        }

                        if (!gotData)
                        {
                            gotData = true;
                            attempt = 0; // reset retry counter once stream flows
                        }

                        var payload = new byte[read];
                        Buffer.BlockCopy(buffer, 0, payload, 0, read);
                        foreach (var sub in _subscribers.Values)
                        {
                            sub.Writer.TryWrite(payload);
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "DirectCastTV: Upstream relay error for {ChannelName} (attempt {Attempt}/{Max})", _channel.Name, attempt + 1, maxRetries + 1);
                    if (attempt >= maxRetries)
                    {
                        _haWebhook.RecordAndNotifyError("relay_error", _channel.Name, ex.Message);
                        break;
                    }
                }

                attempt++;
                if (!_cts.IsCancellationRequested && !_subscribers.IsEmpty && attempt <= maxRetries)
                {
                    try { await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt - 1)), _cts.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                }
            }
            }
            finally
            {
                foreach (var sub in _subscribers.Values)
                {
                    sub.Writer.TryComplete();
                }
                _onEmpty(this);
            }
        }
    }
}
