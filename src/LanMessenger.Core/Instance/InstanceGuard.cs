using System.Net;
using System.Net.Sockets;
using System.Text.Json.Serialization;

namespace LanMessenger.Core.Instance;

/// <summary>What the user chose when told that LAN Messenger is already running.</summary>
public enum InstanceAction
{
    Show,
    Restart,
    Cancel
}

public sealed record RunningInstance(string Version, int ProcessId);

/// <summary>
/// The outcome of the single-instance guard. <see cref="Lock"/> is set when this process may start
/// the messenger; otherwise <see cref="Action"/> says what the user asked for and
/// <see cref="Message"/> explains anything that went wrong.
/// </summary>
public sealed record InstanceGuardResult(InstanceLock? Lock, InstanceAction? Action, string? Message)
{
    public bool ShouldStart => Lock is not null;
}

public static class InstanceGuard
{
    /// <summary>
    /// Takes the single-instance lock. When another instance already holds it, asks the user
    /// through <paramref name="ask"/> whether to show it, restart it or cancel.
    /// </summary>
    public static async Task<InstanceGuardResult> AcquireAsync(
        string dataDirectory,
        string version,
        Func<RunningInstance, Task<InstanceAction>> ask,
        int? port = null,
        TimeSpan? releaseTimeout = null,
        TimeProvider? clock = null,
        CancellationToken ct = default)
    {
        var now = clock ?? TimeProvider.System;
        var info = new InstanceInfo(Environment.ProcessId, version, now.GetUtcNow());

        var held = InstanceLock.TryAcquire(dataDirectory, info);
        if (held is not null)
            return new InstanceGuardResult(held, null, null);

        // The lock is held. A launching instance may hold it before its channel is listening.
        var reply = await PingAsync(dataDirectory, version, now, ct).ConfigureAwait(false);
        if (reply is null)
        {
            return new InstanceGuardResult(null, InstanceAction.Cancel,
                "LAN Messenger is already starting in another process but is not answering yet. Try again in a moment.");
        }

        var action = await ask(new RunningInstance(reply.Version ?? "unknown", reply.ProcessId ?? 0))
            .ConfigureAwait(false);

        switch (action)
        {
            case InstanceAction.Show:
                await InstanceClient.SendAsync(dataDirectory, InstanceCommand.Show, version, TimeSpan.FromSeconds(3), ct)
                    .ConfigureAwait(false);
                return new InstanceGuardResult(null, InstanceAction.Show, null);

            case InstanceAction.Restart:
                await InstanceClient.SendAsync(dataDirectory, InstanceCommand.Shutdown, version, TimeSpan.FromSeconds(3), ct)
                    .ConfigureAwait(false);
                return await WaitForReleaseAsync(dataDirectory, info, port,
                        releaseTimeout ?? TimeSpan.FromSeconds(20), now, ct)
                    .ConfigureAwait(false)
                    ?? new InstanceGuardResult(null, InstanceAction.Cancel,
                        "The running instance did not shut down in time. Close it and start LAN Messenger again.");

            default:
                return new InstanceGuardResult(null, InstanceAction.Cancel, null);
        }
    }

    private static async Task<InstanceReply?> PingAsync(
        string dataDirectory, string version, TimeProvider now, CancellationToken ct)
    {
        var deadline = now.GetUtcNow() + TimeSpan.FromSeconds(3);
        while (true)
        {
            var reply = await InstanceClient
                .SendAsync(dataDirectory, InstanceCommand.Ping, version, TimeSpan.FromSeconds(2), ct)
                .ConfigureAwait(false);
            if (reply is not null)
                return reply;
            if (now.GetUtcNow() >= deadline)
                return null;
            await Task.Delay(150, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Polls until the old instance has let go of both the lock and the hub port, then takes the lock.
    /// </summary>
    private static async Task<InstanceGuardResult?> WaitForReleaseAsync(
        string dataDirectory,
        InstanceInfo info,
        int? port,
        TimeSpan timeout,
        TimeProvider now,
        CancellationToken ct)
    {
        var deadline = now.GetUtcNow() + timeout;
        while (now.GetUtcNow() < deadline)
        {
            var acquired = InstanceLock.TryAcquire(dataDirectory, info);
            if (acquired is not null)
            {
                if (port is null || IsPortFree(port.Value))
                    return new InstanceGuardResult(acquired, null, null);
                acquired.Dispose();
            }
            await Task.Delay(200, ct).ConfigureAwait(false);
        }
        return null;
    }

    public static bool IsPortFree(int port)
    {
        try
        {
            var listener = new TcpListener(IPAddress.IPv6Any, port);
            try
            {
                listener.Server.DualMode = true;
            }
            catch (NotSupportedException)
            {
                listener.Stop();
                listener = new TcpListener(IPAddress.Any, port);
            }
            try
            {
                listener.Start();
            }
            finally
            {
                listener.Stop();
            }
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }
}
