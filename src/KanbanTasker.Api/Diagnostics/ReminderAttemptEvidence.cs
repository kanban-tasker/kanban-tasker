using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using KanbanTasker.Application.Notifications;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Diagnostics;

public sealed class ReminderAttemptEvidenceOptions
{
    public const string SectionName = "Diagnostics:ReminderAttempts";
    public bool Enabled { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
}

/// <summary>Passive bounded snapshots, never authority to kill a process or proof of provider acceptance.</summary>
public sealed class ReminderAttemptEvidence : BackgroundService, IReminderAttemptObserver
{
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };
    private readonly Channel<SequencedObservation> pending = Channel.CreateBounded<SequencedObservation>(
        new BoundedChannelOptions(256) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });
    private readonly object gate = new();
    private readonly TimeProvider clock;
    private readonly DateTimeOffset? expiresAt;
    private readonly ReminderProcessIdentity? identity;
    private readonly Action<byte[]> write;
    private readonly Dictionary<string, AttemptState> active = new(StringComparer.Ordinal);
    private readonly Queue<AttemptState> ended = new();
    private readonly string evidenceId = Guid.NewGuid().ToString("N");
    private long offered, observed, dropped, writeFailures, endedEvicted;
    private bool incomplete;

    public ReminderAttemptEvidence(IOptions<ReminderAttemptEvidenceOptions> options, TimeProvider clock)
        : this(options.Value, clock, ReminderProcessIdentity.Read, new ReminderObservationFile().Write) { }

    internal ReminderAttemptEvidence(ReminderAttemptEvidenceOptions options, TimeProvider clock,
        Func<ReminderProcessIdentity?> identify, Action<byte[]> write)
    {
        this.clock = clock;
        this.write = write;
        try
        {
            if (!options.Enabled || options.ExpiresAt is not { } expiry) return;
            var now = clock.GetUtcNow();
            if (expiry <= now || expiry > now.AddHours(6)) return;
            identity = identify();
            if (identity is not null) expiresAt = expiry;
        }
        catch { incomplete = true; }
    }

    public bool IsEnabled => identity is not null && expiresAt > clock.GetUtcNow();

    public void Observe(ReminderAttemptObservation observation)
    {
        try
        {
            if (!IsEnabled) return;
            lock (gate)
            {
                offered++;
                if (!Valid(observation) || !pending.Writer.TryWrite(new(offered, observation)))
                {
                    dropped++;
                    incomplete = true;
                }
            }
        }
        catch { lock (gate) { incomplete = true; dropped++; } }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (identity is null) return;
        try
        {
            while (!stoppingToken.IsCancellationRequested && IsEnabled)
            {
                DrainAndWrite();
                await Task.Delay(TimeSpan.FromMilliseconds(250), clock, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch { lock (gate) { incomplete = true; } }
        finally
        {
            lock (gate) { incomplete = true; }
            DrainAndWrite();
        }
    }

    internal void DrainAndWrite()
    {
        if (identity is null) return;
        try
        {
            for (var count = 0; count < 256 && pending.Reader.TryRead(out var next); count++) Apply(next);
            byte[] snapshot;
            lock (gate)
            {
                snapshot = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    SchemaVersion = 1, Scope = "current-process-active-attempts", EvidenceId = evidenceId,
                    Identity = identity, WrittenAt = clock.GetUtcNow(), ExpiresAt = expiresAt,
                    Complete = !incomplete && observed == offered && IsEnabled,
                    OfferedSequence = offered, ObservedSequence = observed, Dropped = dropped,
                    WriteFailures = writeFailures, EvictedTerminalObservations = endedEvicted,
                    Active = active.Values.ToArray(), RecentTerminal = ended.ToArray()
                }, Json);
            }
            if (snapshot.Length > ReminderObservationFile.MaximumBytes)
                throw new InvalidOperationException("Worker observation exceeds its fixed bound.");
            write(snapshot);
        }
        catch { lock (gate) { incomplete = true; writeFailures++; } }
    }

    private void Apply(SequencedObservation next)
    {
        lock (gate)
        {
            if (next.Sequence != observed + 1) incomplete = true;
            observed = next.Sequence;
            var observation = next.Observation;
            var key = observation.AttemptDigest;
            active.TryGetValue(key, out var prior);
            if (prior is not null && prior.Observation.ReminderId != observation.ReminderId) incomplete = true;
            if (observation.Phase != ReminderAttemptPhase.Claimed && prior is null &&
                observation.Phase != ReminderAttemptPhase.AttemptEnded) incomplete = true;
            var state = new AttemptState(prior?.ClaimedAt ?? observation.ObservedAt, next.Sequence,
                prior?.LeaseLost == true || observation.Phase == ReminderAttemptPhase.LeaseLost, observation);
            if (observation.Phase == ReminderAttemptPhase.AttemptEnded)
            {
                active.Remove(key);
                if (ended.Count == 64) { ended.Dequeue(); endedEvicted++; }
                ended.Enqueue(state);
            }
            else if (prior is not null || active.Count < 64) active[key] = state;
            else { incomplete = true; dropped++; }
        }
    }

    private static bool Valid(ReminderAttemptObservation value) => value.ReminderId > 0 &&
        value.AttemptDigest is { Length: 64 } && value.AttemptDigest.All(char.IsAsciiHexDigit) &&
        Enum.IsDefined(value.Phase) && value.ObservedAt.Offset == TimeSpan.Zero &&
        value.ClaimedLeaseExpiresAt.Offset == TimeSpan.Zero;

    private sealed record SequencedObservation(long Sequence, ReminderAttemptObservation Observation);
    private sealed record AttemptState(DateTimeOffset ClaimedAt, long Sequence, bool LeaseLost, ReminderAttemptObservation Observation);
}

public static class ReminderAttemptEvidenceRegistration
{
    public static IServiceCollection AddReminderAttemptEvidence(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<ReminderAttemptEvidenceOptions>(configuration.GetSection(ReminderAttemptEvidenceOptions.SectionName));
        services.AddSingleton<ReminderAttemptEvidence>();
        services.AddSingleton<IReminderAttemptObserver>(provider => provider.GetRequiredService<ReminderAttemptEvidence>());
        services.AddHostedService(provider => provider.GetRequiredService<ReminderAttemptEvidence>());
        return services;
    }
}
