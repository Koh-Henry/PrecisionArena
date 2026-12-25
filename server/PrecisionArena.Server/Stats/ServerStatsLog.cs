using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace PrecisionArena.Server;

/// <summary>
/// Logs the <see cref="ServerStats"/> counts every <see cref="RankedServerOptions.StatsIntervalMs"/>. The line holds
/// counts only. It keeps running through the shutdown drain, and stopping the host ends it at once.
/// </summary>
internal sealed class ServerStatsLog : BackgroundService
{
    private readonly ServerStats _stats;
    private readonly ConnectionRegistry<PlayerConnection> _registry;
    private readonly RankedServerOptions _options;
    private readonly ILogger<ServerStatsLog> _logger;

    public ServerStatsLog(
        ServerStats stats, ConnectionRegistry<PlayerConnection> registry, RankedServerOptions options, ILogger<ServerStatsLog> logger)
    {
        _stats = stats;
        _registry = registry;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_options.StatsIntervalMs));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                ServerStatsSnapshot s = _stats.TakeSnapshot(_registry.OpenConnections);
                _logger.LogInformation(
                    "Stats: {Connections} connections, {ConnectionsRefused} refused, {SignInFailures} sign-in failures, {RoundsStarted} rounds started, {RoundsCompleted} completed, {RoundsAborted} aborted, {LateRejections} late rejections, RTT p50 {RttP50Ms} ms, p95 {RttP95Ms} ms, {SaveFailures} save failures",
                    s.Connections, s.ConnectionsRefused, s.SignInFailures, s.RoundsStarted, s.RoundsCompleted, s.RoundsAborted, s.LateRejections, s.RttP50Ms, s.RttP95Ms, s.SaveFailures);
            }
        }
        catch (OperationCanceledException)
        {
            // The host is stopping.
        }
    }
}
