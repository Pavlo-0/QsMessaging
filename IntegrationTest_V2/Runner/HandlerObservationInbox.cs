using System.Collections.Concurrent;
using IntegrationTestV2.Contracts;

namespace IntegrationTestV2.Runner;

public sealed class HandlerObservationInbox
{
    private readonly ConcurrentDictionary<Guid, ConcurrentBag<HandlerObservationMessage>> _observations = new();

    public void Prepare(Guid runId)
    {
        _observations[runId] = new ConcurrentBag<HandlerObservationMessage>();
    }

    public void Complete(HandlerObservationMessage observation)
    {
        var observations = _observations.GetOrAdd(observation.RunId, _ => new ConcurrentBag<HandlerObservationMessage>());
        observations.Add(observation);
    }

    public async Task<IReadOnlyList<HandlerObservationMessage>> WaitForCountAsync(
        Guid runId,
        int expectedCount,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;

        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var observations = Get(runId);
            if (observations.Count >= expectedCount)
            {
                return observations;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
        }

        throw new TimeoutException($"Expected {expectedCount} handler observations for run {runId}, received {Get(runId).Count}.");
    }

    public async Task<IReadOnlyList<HandlerObservationMessage>> CollectForAsync(
        Guid runId,
        TimeSpan duration,
        CancellationToken cancellationToken)
    {
        await Task.Delay(duration, cancellationToken);
        return Get(runId);
    }

    public void CompleteRun(Guid runId)
    {
        _observations.TryRemove(runId, out _);
    }

    private IReadOnlyList<HandlerObservationMessage> Get(Guid runId)
    {
        return _observations.TryGetValue(runId, out var observations)
            ? observations.ToArray()
            : Array.Empty<HandlerObservationMessage>();
    }
}
