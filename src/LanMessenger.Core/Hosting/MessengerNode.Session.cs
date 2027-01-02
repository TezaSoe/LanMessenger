using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using LanMessenger.Core.Hubs;
using LanMessenger.Core.Instance;
using LanMessenger.Core.Peers;
using LanMessenger.Core.Security;
using LanMessenger.Core.Session;
using LanMessenger.Core.Transfers;

namespace LanMessenger.Core.Hosting;

/// <summary>
/// Switch user: the ports belong to the whole computer, and the apps of the first account go on
/// running. While another account is in front this node says goodbye, closes its ports and stays in
/// memory; when its own user is back it opens them again.
/// </summary>
public sealed partial class MessengerNode
{
    private static readonly TimeSpan SessionCheckInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan PortRetryInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>A switch must free the port before the other account's app gives up waiting for it.</summary>
    private static readonly TimeSpan SwitchStopTimeout = TimeSpan.FromSeconds(2);

    /// <summary>After this many failed checks the user is told why everybody is still offline.</summary>
    private const int FailuresBeforeNotice = 5;

    private readonly CancellationTokenSource _sessionCts = new();
    private Task? _sessionLoop;
    private int _onlineFailures;

    /// <summary>The host that owns the port: <c>_app</c>, or a later one, because a host starts only once.</summary>
    private WebApplication _hubHost;

    /// <summary>True while another user account is in front and this node has closed its ports.</summary>
    public bool IsAway { get; private set; }

    /// <summary>A sentence for the status line; empty takes the last one back.</summary>
    public event EventHandler<string>? ConnectionNotice;

    private void StartSessionWatcher()
    {
        if (Options.SessionSource is { } source)
            _sessionLoop = Task.Run(() => SessionLoopAsync(source, _sessionCts.Token));
    }

    private async Task SessionLoopAsync(ISessionSource source, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(SessionCheckInterval, Options.TimeProvider);
        try
        {
            do
            {
                try { await FollowSessionAsync(source, ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _app.Logger.LogWarning(ex, "Session: check failed");
                }
            } while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException) { /* quitting */ }
    }

    private async Task FollowSessionAsync(ISessionSource source, CancellationToken ct)
    {
        SessionFront front;
        try { front = source.Read(); }
        catch { front = SessionFront.Unknown; }

        switch (front)
        {
            case SessionFront.OtherUser when !IsAway:
                await GoAwayAsync().ConfigureAwait(false);
                break;
            // Not known counts as in front: never stay offline by mistake.
            case SessionFront.Own or SessionFront.Unknown when IsAway:
                await ComeBackAsync(ct).ConfigureAwait(false);
                break;
            // Nobody in front: whoever has the ports keeps them.
        }
    }

    internal async Task GoAwayAsync()
    {
        var log = _app.Logger;
        log.LogInformation("Session: another user account is in front; going offline and closing the ports");
        IsAway = true;
        _onlineFailures = 0;

        // While the peers can still be reached, so that the senders hear of it.
        try { await Transfers.PauseDownloadsAsync(SwitchStopTimeout / 2).ConfigureAwait(false); }
        catch (Exception ex) { log.LogWarning(ex, "Session: downloads could not be paused"); }

        try { await Discovery.PauseAsync().ConfigureAwait(false); }
        catch (Exception ex) { log.LogWarning(ex, "Session: discovery could not be paused"); }

        await StopHostAsync(_hubHost).ConfigureAwait(false);
        log.LogInformation("Session: offline, ports closed");
    }

    internal async Task ComeBackAsync(CancellationToken ct)
    {
        var log = _app.Logger;
        WebApplication? host = null;
        try
        {
            host = await StartNewHostAsync(_app.Services, Options, ct).ConfigureAwait(false);
            await Discovery.StartAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (host is not null)
                await StopHostAsync(host).ConfigureAwait(false);
            if (ex is OperationCanceledException)
                throw;
            // The other account's app needs a moment to let go of the port: the next check tries again.
            _onlineFailures++;
            log.LogInformation("Session: not online yet (attempt {Attempt}): {Reason}", _onlineFailures, ex.Message);
            if (_onlineFailures == FailuresBeforeNotice)
                ConnectionNotice?.Invoke(this, StartupError.IsAddressInUse(ex)
                    ? $"Offline: port {Options.HubPort} is used by another program or user account. Trying again…"
                    : $"Offline: {ex.Message} Trying again…");
            return;
        }

        _hubHost = host;
        IsAway = false;
        log.LogInformation("Session: this user is back; online again");
        if (_onlineFailures >= FailuresBeforeNotice)
            ConnectionNotice?.Invoke(this, "");
        _onlineFailures = 0;
    }

    private async Task StopHostAsync(WebApplication host)
    {
        try
        {
            using var timeout = new CancellationTokenSource(SwitchStopTimeout);
            await host.StopAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _app.Logger.LogInformation("Session: open connections were cut after {Timeout}", SwitchStopTimeout);
        }
        catch (Exception ex)
        {
            _app.Logger.LogWarning(ex, "Session: hub host stop failed");
        }

        // The first host also holds the services, so it lives until the node is disposed.
        if (!ReferenceEquals(host, _app))
            await host.DisposeAsync().ConfigureAwait(false);
    }

    private async Task StopSessionWatcherAsync()
    {
        await _sessionCts.CancelAsync().ConfigureAwait(false);
        if (_sessionLoop is not null)
            await _sessionLoop.ConfigureAwait(false);
    }

    /// <summary>
    /// Starts the first host. When the port is taken it waits up to <see cref="MessengerOptions.HubPortWait"/>,
    /// because the app of the account that was in front before may be closing it right now.
    /// </summary>
    private static async Task<WebApplication> StartFirstHostAsync(WebApplication app, MessengerOptions options,
        CancellationToken ct)
    {
        var deadline = options.TimeProvider.GetUtcNow() + options.HubPortWait;
        bool MayRetry(Exception ex) =>
            StartupError.IsAddressInUse(ex) && options.TimeProvider.GetUtcNow() < deadline;

        try
        {
            await app.StartAsync(ct).ConfigureAwait(false);
            return app;
        }
        catch (Exception ex) when (MayRetry(ex))
        {
            app.Logger.LogInformation("Port {Port} is in use; waiting up to {Wait} for it", options.HubPort, options.HubPortWait);
        }

        while (true)
        {
            await Task.Delay(PortRetryInterval, options.TimeProvider, ct).ConfigureAwait(false);
            try
            {
                return await StartNewHostAsync(app.Services, options, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (MayRetry(ex))
            {
                // Still taken.
            }
        }
    }

    /// <summary>A fresh web host around the services of the first one.</summary>
    private static async Task<WebApplication> StartNewHostAsync(IServiceProvider services, MessengerOptions options,
        CancellationToken ct)
    {
        var builder = WebApplication.CreateSlimBuilder(HostOptions(options));
        ConfigureHub(builder, options, services.GetRequiredService<SecureConnector>());

        // Given as instances, so disposing this host leaves them alone.
        builder.Services.AddSingleton(services.GetRequiredService<ILoggerFactory>());
        builder.Services.AddSingleton(services.GetRequiredService<NodeIdentity>());
        builder.Services.AddSingleton(services.GetRequiredService<SecureConnector>());
        builder.Services.AddSingleton(services.GetRequiredService<NodeEvents>());
        builder.Services.AddSingleton(services.GetRequiredService<PeerRegistry>());
        builder.Services.AddSingleton(services.GetRequiredService<FileTransferService>());

        var host = builder.Build();
        try
        {
            MapHub(host, services.GetRequiredService<NodeIdentity>(), options);
            await host.StartAsync(ct).ConfigureAwait(false);
            return host;
        }
        catch
        {
            await host.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static WebApplicationOptions HostOptions(MessengerOptions options) => new()
    {
        ApplicationName = "LanMessenger.Core",
        ContentRootPath = options.DataDirectory
    };

    private static void ConfigureHub(WebApplicationBuilder builder, MessengerOptions options, SecureConnector connector)
    {
        builder.WebHost.UseKestrelHttpsConfiguration();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.ListenAnyIP(options.HubPort, listen =>
        {
            listen.Protocols = HttpProtocols.Http1;
            listen.UseHttps(connector.ServerOptions());
            var log = listen.ApplicationServices.GetRequiredService<ILoggerFactory>().CreateLogger<SecureConnector>();
            // Inside TLS and before the HTTP parser: a refused connection never becomes a request.
            listen.Use(next => async connection =>
            {
                try
                {
                    connection.Features.Set(await connector.AcceptAsync(connection).ConfigureAwait(false));
                }
                catch (Exception ex)
                {
                    log.LogWarning("Refused connection from {Address}: {Reason}", connection.RemoteEndPoint,
                        ex is PeerRefusedException refused ? $"{refused.Reason}: {ex.Message}" : ex.Message);
                    return;
                }
                await next(connection).ConfigureAwait(false);
            });
        }));
        builder.Services.AddSignalR(hub => hub.MaximumReceiveMessageSize = 4 * 1024 * 1024);
    }

    private static void MapHub(WebApplication app, NodeIdentity identity, MessengerOptions options)
    {
        app.MapHub<MessengerHub>("/hub", hub => hub.Transports = HttpTransportType.WebSockets);
        app.MapGet("/health", () => Results.Json(new { nodeId = identity.NodeId, name = options.UserName }));
        app.MapGet("/files/{transferId:guid}/{fileId}", async (Guid transferId, string fileId, HttpContext http,
            FileTransferService transfers) => await transfers.ServeFileAsync(http, transferId, fileId));
    }
}
