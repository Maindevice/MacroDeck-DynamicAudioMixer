using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace DynamicAudioMixer.Audio;

internal sealed class MixerOutputChangedException : InvalidOperationException
{
    internal MixerOutputChangedException() : base("Output changed during adjustment.") { }
}

// One serialized reader per LiveSession. No COM wrapper crosses the worker boundary.
[SupportedOSPlatform("windows")]
internal sealed class MixerPollingReader : IAsyncDisposable
{
    private sealed record Job(Request? Edit, TaskCompletionSource<OutputSnapshot> Done, CancellationToken Token);
    private readonly BlockingCollection<Job> requests = new(1);
    private readonly Task worker;
    private MMDeviceEnumerator? devices;
    private MMDevice? current;
    private string currentId = "";
    private readonly ILogger logger;
    private int disposed;

    public MixerPollingReader(ILogger logger)
    {
        this.logger = logger;
        worker = Task.Factory.StartNew(Run, CancellationToken.None,
            TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
    }

    // The worker never hands out live audio objects. Only reads return their snapshot.
    public Task<OutputSnapshot> ReadAsync(CancellationToken ct) => Enqueue(null, ct);
    public Task ApplyAsync(Request work, CancellationToken ct) => Enqueue(work, ct);

    private Task<OutputSnapshot> Enqueue(Request? work, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var item = new TaskCompletionSource<OutputSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!requests.TryAdd(new Job(work, item, ct))) throw new InvalidOperationException("Concurrent mixer polls.");
        return item.Task;
    }

    private void Run()
    {
        try
        {
            foreach (var item in requests.GetConsumingEnumerable())
            {
                try
                {
                    item.Token.ThrowIfCancellationRequested();
                    var before = Poll();
                    if (item.Edit is { } edit)
                        ApplyChecked(edit, before, item.Token);
                    item.Done.TrySetResult(before);
                }
                catch (OperationCanceledException) when (item.Token.IsCancellationRequested)
                {
                    item.Done.TrySetCanceled(item.Token);
                }
                catch (InvalidOperationException ex) when (item.Edit is not null)
                {
                    item.Done.TrySetException(ex);
                }
                catch (Exception ex)
                {
                    try { Reset(); }
                    catch (Exception cleanup)
                    {
                        logger.Warning("Audio cleanup failed ({ErrorType})", cleanup.GetType().Name);
                    }
                    item.Done.TrySetException(ex);
                }
            }
        }
        finally { Reset(); }
    }

    private void ApplyChecked(Request work, OutputSnapshot before, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var target = work.Target;
        if (!string.Equals(currentId, target.OutputId, StringComparison.Ordinal))
            throw new MixerOutputChangedException();
        var changes = target.Plan(before, work.Edit, work.Percent);
        var endpointSource = devices ?? throw new InvalidOperationException("No enumerator.");
        var output = current ?? throw new InvalidOperationException("No output.");
        output.AudioSessionManager.RefreshSessions();
        var sessions = output.AudioSessionManager.Sessions;
        int count = sessions.Count;
        var handles = new List<AudioSessionControl>(count);
        var targets = new Dictionary<string, SimpleAudioVolume>(StringComparer.Ordinal);
        try
        {
            for (int i = 0; i < count; i++)
            {
                var session = sessions[i];
                handles.Add(session);
                if (session.State == AudioSessionState.AudioSessionStateExpired || session.IsSystemSoundsSession)
                {
                    continue;
                }

                string id = session.GetSessionInstanceIdentifier;
                if (string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }

                var change = Array.Find(changes, c => c.InstanceId == id);
                if (change is null)
                {
                    continue;
                }

                using var process = Process.GetProcessById(change.ProcessId);
                if (session.GetProcessID != (uint)change.ProcessId ||
                    !string.Equals(process.ProcessName, target.Name, StringComparison.OrdinalIgnoreCase) ||
                    session.SimpleAudioVolume is not { } level || !targets.TryAdd(id, level))
                {
                    throw new InvalidOperationException("Target session is no longer available.");
                }
            }

            if (targets.Count != changes.Length)
            {
                throw new InvalidOperationException("Missing one or more target sessions.");
            }

            // Confirm the system default again just before touching any volume.
            using var lastCheck = endpointSource.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            if (!string.Equals(lastCheck.ID, target.OutputId, StringComparison.Ordinal))
                throw new MixerOutputChangedException();
            ct.ThrowIfCancellationRequested();
            if (Environment.TickCount64 - work.Created > 1500)
                throw new InvalidOperationException("Expired mixer command.");
            foreach (var change in changes)
            {
                var level = targets[change.InstanceId];
                if (change.Muted is true && !level.Mute)
                {
                    level.Mute = true;
                }

                if (change.Volume is float value && Math.Abs(level.Volume - value) > 0.0001f)
                {
                    level.Volume = value;
                }

                if (change.Muted is false && level.Mute)
                {
                    level.Mute = false;
                }
            }

            foreach (var change in changes)
            {
                var level = targets[change.InstanceId];
                if ((change.Muted is bool expectedMute && level.Mute != expectedMute)
                    || (change.Volume is float expected && Math.Abs(level.Volume - expected) > 0.001f))
                {
                    throw new InvalidOperationException("Core Audio did not confirm the requested settings.");
                }
            }
        }
        finally
        {
            foreach (var handle in handles)
            {
                try { handle.Dispose(); }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    logger.Warning("Audio session cleanup failed ({ErrorType})", ex.GetType().Name);
                }
            }
        }
    }

    private void Reset()
    {
        var old = current;
        var oldDevices = devices;
        current = null;
        devices = null;
        currentId = "";
        try { old?.Dispose(); }
        finally { oldDevices?.Dispose(); }
    }

    private OutputSnapshot Poll()
    {
        devices ??= new MMDeviceEnumerator();
        MMDevice? probe = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        try
        {
            var id = probe.ID;
            if (current is null || !string.Equals(id, currentId, StringComparison.Ordinal))
            {
                var previous = current;
                current = probe;
                probe = null;
                previous?.Dispose();
                currentId = id;
                // NAudio 2.2.1 populates Sessions when creating the manager.
            }
            else
            {
                current.AudioSessionManager.RefreshSessions();
            }
            return WindowsSessionReader.Snapshot(current, currentId);
        }
        finally { probe?.Dispose(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        requests.CompleteAdding();
        try { await worker.ConfigureAwait(false); }
        finally { requests.Dispose(); }
    }
}
