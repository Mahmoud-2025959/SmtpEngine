using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmtpEngine.Application.Smtp;
using SmtpEngine.Infrastructure.Smtp.Protocol;

namespace SmtpEngine.Infrastructure.Smtp.Client;

public interface ISmtpConnectionPool : IAsyncDisposable
{
    /// <summary>
    /// Returns an open, authenticated session for the endpoint. Waits while the configuration (or the process)
    /// is at its connection limit. Throws <see cref="SmtpSessionOpenException"/> if a new session cannot be opened.
    /// </summary>
    Task<PooledSmtpClient> AcquireAsync(SmtpEndpoint endpoint, SmtpTranscript transcript, CancellationToken cancellationToken);

    PoolStatistics GetStatistics();
}

public sealed record PoolStatistics(int Configurations, int IdleConnections, int ConnectionsOpened, int ConnectionsReused, int ConnectionsDiscarded);

/// <summary>
/// Per-configuration connection pool.
/// <list type="bullet">
/// <item>A semaphore per configuration caps concurrent sessions at MaxConcurrentConnections (server connection limit),
/// and a process-wide semaphore caps the total.</item>
/// <item>Returned sessions are parked idle and reused for the next message (no new TCP + TLS + AUTH round trips).</item>
/// <item>Idle sessions expire after IdleConnectionTimeout; long-idle sessions get a NOOP health check before reuse;
/// sessions are retired after MaxMessagesPerConnection transactions.</item>
/// <item>When a configuration is edited its version changes and old sessions are drained instead of reused.</item>
/// </list>
/// </summary>
public sealed class SmtpConnectionPool : ISmtpConnectionPool
{
    private readonly ConcurrentDictionary<Guid, ConfigurationPool> _pools = new();
    private readonly ISmtpClientFactory _clientFactory;
    private readonly SmtpTransportOptions _options;
    private readonly TimeProvider _clock;
    private readonly ILogger<SmtpConnectionPool> _logger;
    private readonly SemaphoreSlim _globalSlots;
    private readonly ITimer _sweeper;
    private int _opened;
    private int _reused;
    private int _discarded;
    private bool _disposed;

    public SmtpConnectionPool(ISmtpClientFactory clientFactory, IOptions<SmtpTransportOptions> options, TimeProvider clock, ILogger<SmtpConnectionPool> logger)
    {
        _clientFactory = clientFactory;
        _options = options.Value;
        _clock = clock;
        _logger = logger;
        _globalSlots = new SemaphoreSlim(_options.MaxTotalConnections, _options.MaxTotalConnections);
        var sweepInterval = TimeSpan.FromSeconds(_options.IdleSweepIntervalSeconds);
        _sweeper = clock.CreateTimer(_ => _ = SweepIdleAsync(), null, sweepInterval, sweepInterval);
    }

    public async Task<PooledSmtpClient> AcquireAsync(SmtpEndpoint endpoint, SmtpTranscript transcript, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var pool = GetCurrentPool(endpoint);

        await pool.Slots.WaitAsync(cancellationToken);
        try
        {
            await _globalSlots.WaitAsync(cancellationToken);
        }
        catch
        {
            pool.Slots.Release();
            throw;
        }

        try
        {
            var reusable = await TryTakeIdleAsync(pool, endpoint, transcript, cancellationToken);
            if (reusable is not null)
            {
                Interlocked.Increment(ref _reused);
                return new PooledSmtpClient(this, pool, reusable, reused: true);
            }

            var client = _clientFactory.Create(endpoint, transcript);
            try
            {
                await client.OpenAsync(cancellationToken);
            }
            catch (SmtpSessionException ex)
            {
                var stage = client.Stage;
                await client.DisposeAsync();
                throw new SmtpSessionOpenException(stage, ex);
            }

            Interlocked.Increment(ref _opened);
            return new PooledSmtpClient(this, pool, client, reused: false);
        }
        catch
        {
            _globalSlots.Release();
            pool.Slots.Release();
            throw;
        }
    }

    public PoolStatistics GetStatistics() =>
        new(_pools.Count, _pools.Values.Sum(p => p.Idle.Count), _opened, _reused, _discarded);

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _sweeper.DisposeAsync();
        foreach (var pool in _pools.Values)
        {
            await DrainAsync(pool);
        }

        _globalSlots.Dispose();
    }

    internal async ValueTask ReleaseAsync(ConfigurationPool pool, ISmtpClient client, bool reusable)
    {
        try
        {
            var keep = reusable
                && _options.EnableConnectionReuse
                && !_disposed
                && client.IsUsable
                && client.TransactionsCompleted < pool.MaxMessagesPerConnection
                && _pools.TryGetValue(pool.ConfigurationId, out var current) && ReferenceEquals(current, pool);

            if (keep)
            {
                pool.Idle.Push(new IdleClient(client, _clock.GetUtcNow()));
            }
            else
            {
                await CloseAsync(client);
            }
        }
        finally
        {
            _globalSlots.Release();
            pool.Slots.Release();
        }
    }

    private ConfigurationPool GetCurrentPool(SmtpEndpoint endpoint)
    {
        while (true)
        {
            var pool = _pools.GetOrAdd(endpoint.ConfigurationId, _ => new ConfigurationPool(endpoint));
            if (pool.Version == endpoint.ConfigurationVersion)
            {
                return pool;
            }

            // The configuration was edited: start a fresh pool and drain the old one in the background.
            var replacement = new ConfigurationPool(endpoint);
            if (_pools.TryUpdate(endpoint.ConfigurationId, replacement, pool))
            {
                _logger.LogInformation("SMTP configuration {ConfigurationId} changed; draining {Idle} idle connection(s).", endpoint.ConfigurationId, pool.Idle.Count);
                _ = DrainAsync(pool);
                return replacement;
            }
        }
    }

    private async Task<ISmtpClient?> TryTakeIdleAsync(ConfigurationPool pool, SmtpEndpoint endpoint, SmtpTranscript transcript, CancellationToken cancellationToken)
    {
        while (pool.Idle.TryPop(out var idle))
        {
            var idleFor = _clock.GetUtcNow() - idle.ReturnedAt;
            if (idleFor > endpoint.IdleConnectionTimeout || !idle.Client.IsUsable)
            {
                await CloseAsync(idle.Client);
                continue;
            }

            idle.Client.Transcript = transcript;
            transcript.Info($"Reusing pooled connection (idle {idleFor.TotalSeconds:0.0}s, {idle.Client.TransactionsCompleted} transaction(s) so far, TLS: {idle.Client.TlsProtocol ?? "none"})");
            if (idleFor > TimeSpan.FromSeconds(_options.HealthCheckAfterIdleSeconds) && !await idle.Client.NoopAsync(cancellationToken))
            {
                transcript.Info("Pooled connection failed the NOOP health check; opening a new one.");
                await CloseAsync(idle.Client);
                continue;
            }

            return idle.Client;
        }

        return null;
    }

    private async Task SweepIdleAsync()
    {
        foreach (var pool in _pools.Values)
        {
            var keep = new List<IdleClient>();
            while (pool.Idle.TryPop(out var idle))
            {
                if (_clock.GetUtcNow() - idle.ReturnedAt > pool.IdleTimeout || !idle.Client.IsUsable)
                {
                    await CloseAsync(idle.Client);
                }
                else
                {
                    keep.Add(idle);
                }
            }

            for (var i = keep.Count - 1; i >= 0; i--)
            {
                pool.Idle.Push(keep[i]);
            }
        }
    }

    private async Task DrainAsync(ConfigurationPool pool)
    {
        while (pool.Idle.TryPop(out var idle))
        {
            await CloseAsync(idle.Client);
        }
    }

    private async Task CloseAsync(ISmtpClient client)
    {
        Interlocked.Increment(ref _discarded);
        try
        {
            using var quitTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(_options.IdleSweepIntervalSeconds));
            await client.QuitAsync(quitTimeout.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or SmtpSessionException)
        {
            _logger.LogDebug(ex, "QUIT failed while closing a pooled connection.");
        }
        finally
        {
            await client.DisposeAsync();
        }
    }

    internal sealed class ConfigurationPool
    {
        public ConfigurationPool(SmtpEndpoint endpoint)
        {
            ConfigurationId = endpoint.ConfigurationId;
            Version = endpoint.ConfigurationVersion;
            MaxMessagesPerConnection = endpoint.MaxMessagesPerConnection;
            IdleTimeout = endpoint.IdleConnectionTimeout;
            Slots = new SemaphoreSlim(endpoint.MaxConcurrentConnections, endpoint.MaxConcurrentConnections);
        }

        public Guid ConfigurationId { get; }

        public long Version { get; }

        public int MaxMessagesPerConnection { get; }

        public TimeSpan IdleTimeout { get; }

        public SemaphoreSlim Slots { get; }

        public ConcurrentStack<IdleClient> Idle { get; } = new();
    }

    internal sealed record IdleClient(ISmtpClient Client, DateTimeOffset ReturnedAt);
}

/// <summary>A leased session. Dispose returns it to the pool (or closes it when it is not reusable).</summary>
public sealed class PooledSmtpClient : IAsyncDisposable
{
    private readonly SmtpConnectionPool _pool;
    private readonly SmtpConnectionPool.ConfigurationPool _configurationPool;
    private bool _released;

    internal PooledSmtpClient(SmtpConnectionPool pool, SmtpConnectionPool.ConfigurationPool configurationPool, ISmtpClient client, bool reused)
    {
        _pool = pool;
        _configurationPool = configurationPool;
        Client = client;
        Reused = reused;
    }

    public ISmtpClient Client { get; }

    public bool Reused { get; }

    /// <summary>Set to true only when the session is in a clean state (transaction finished or reset).</summary>
    public bool Reusable { get; set; }

    public async ValueTask DisposeAsync()
    {
        if (_released)
        {
            return;
        }

        _released = true;
        await _pool.ReleaseAsync(_configurationPool, Client, Reusable);
    }
}
