using System.Collections.Concurrent;
using IntegrationTestV2.Common;
using IntegrationTestV2.Contracts;
using Microsoft.Extensions.Logging;
using QsMessaging.Public;
using QsMessaging.Public.Handler;

namespace IntegrationTestV2.Receiver;

public sealed class TestMessageHandler(HandlerObservationPublisher publisher)
    : IQsMessageHandler<TestMessage>
{
    public Task Consumer(TestMessage message)
    {
        return publisher.PublishAsync(message.RunId, message.ScenarioName, "message-one", message.Sequence);
    }
}

public sealed class TestMessage10Handler(HandlerObservationPublisher publisher)
    : IQsMessageHandler<TestMessage10>
{
    public Task Consumer(TestMessage10 message)
    {
        return publisher.PublishAsync(message.RunId, message.ScenarioName, "message-10", message.Sequence);
    }
}

public sealed class TestMessage100Handler(HandlerObservationPublisher publisher)
    : IQsMessageHandler<TestMessage100>
{
    public Task Consumer(TestMessage100 message)
    {
        return publisher.PublishAsync(message.RunId, message.ScenarioName, "message-100", message.Sequence);
    }
}

public sealed class TestMessage50PausedHandler(
    HandlerObservationPublisher publisher,
    IQsMessagingConnectionManager connectionManager,
    ILogger<TestMessage50PausedHandler> logger) : IQsMessageHandler<TestMessage50Paused>
{
    private static readonly ConcurrentDictionary<Guid, byte> PauseTriggeredRuns = new();

    public async Task Consumer(TestMessage50Paused message)
    {
        if (message.Sequence == 30 && PauseTriggeredRuns.TryAdd(message.RunId, 0))
        {
            try
            {
                await connectionManager.Close();
                await Task.Delay(TimeSpan.FromSeconds(1));
                await connectionManager.Open();
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to pause and reopen receiver connection for run {RunId}.", message.RunId);
                throw;
            }
        }

        await publisher.PublishAsync(message.RunId, message.ScenarioName, "message-50-paused", message.Sequence);
    }
}

public sealed class TestEventHandler(HandlerObservationPublisher publisher)
    : IQsEventHandler<TestEvent>
{
    public Task Consumer(TestEvent message)
    {
        return publisher.PublishTargetedAsync(message.RunId, message.ScenarioName, "event-one", message.Sequence, message.TargetReceiverId);
    }
}

public sealed class TestEvent50Handler(HandlerObservationPublisher publisher)
    : IQsEventHandler<TestEvent50>
{
    public Task Consumer(TestEvent50 message)
    {
        return publisher.PublishTargetedAsync(message.RunId, message.ScenarioName, "event-50", message.Sequence, message.TargetReceiverId);
    }
}

public sealed class TestEvent100Handler(HandlerObservationPublisher publisher)
    : IQsEventHandler<TestEvent100>
{
    public Task Consumer(TestEvent100 message)
    {
        return publisher.PublishTargetedAsync(message.RunId, message.ScenarioName, "event-100", message.Sequence, message.TargetReceiverId);
    }
}

public sealed class TestEvent50PausedHandler(
    HandlerObservationPublisher publisher,
    IQsMessagingConnectionManager connectionManager,
    ServiceIdentity identity,
    ILogger<TestEvent50PausedHandler> logger) : IQsEventHandler<TestEvent50Paused>
{
    private static readonly ConcurrentDictionary<Guid, byte> PauseTriggeredRuns = new();

    public async Task Consumer(TestEvent50Paused message)
    {
        if (!publisher.IsTarget(message.TargetReceiverId))
        {
            return;
        }

        if (message.Sequence == 10 && PauseTriggeredRuns.TryAdd(message.RunId, 0))
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await connectionManager.Close();
                    await Task.Delay(TimeSpan.FromSeconds(1));
                    await connectionManager.Open();
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Failed to pause and reopen receiver {ReceiverId} for event run {RunId}.", identity.ServiceId, message.RunId);
                }
            });
        }

        await publisher.PublishAsync(message.RunId, message.ScenarioName, "event-50-paused", message.Sequence);
    }
}

public sealed class TestConsumerErrorHandler : IQsMessageHandler<TestConsumerErrorMessage>
{
    public Task Consumer(TestConsumerErrorMessage message)
    {
        throw new TestConsumerErrorException(message.RunId, message.ScenarioName, message.Sequence);
    }
}

public sealed class TestConsumerErrorReporter(HandlerObservationPublisher publisher)
    : IQsMessagingConsumerErrorHandler
{
    public Task HandleErrorAsync(Exception exception, ErrorConsumerDetail details)
    {
        if (exception is not TestConsumerErrorException error)
        {
            return Task.CompletedTask;
        }

        var failedMessage = details.FailedMessage;
        var wrapperDetails = failedMessage is null
            ? "error handler called without failed-message wrapper"
            : $"{failedMessage.TransportName}; attempts={failedMessage.HandlerAttempts}; errorQueue={failedMessage.ErrorQueueName}";

        return publisher.PublishAsync(
            error.RunId,
            error.ScenarioName,
            "message-consumer-error",
            error.Sequence,
            isSuccess: failedMessage is not null,
            details: wrapperDetails);
    }
}

public sealed class TestConsumerErrorException(
    Guid runId,
    string scenarioName,
    int sequence) : Exception("IntegrationTest_V2 consumer error")
{
    public Guid RunId { get; } = runId;

    public string ScenarioName { get; } = scenarioName;

    public int Sequence { get; } = sequence;
}

public sealed class ScheduledTestMessageHandler(HandlerObservationPublisher publisher)
    : IQsMessageHandler<ScheduledTestMessage>
{
    public Task Consumer(ScheduledTestMessage message)
    {
        return publisher.PublishAsync(
            message.RunId,
            message.ScenarioName,
            "message-scheduled",
            message.Sequence,
            isSuccess: ScheduledDeliveryAssertions.IsOnTime(message.EarliestDeliveryUtc),
            details: $"earliest={message.EarliestDeliveryUtc:O}; actual={DateTimeOffset.UtcNow:O}");
    }
}

public sealed class ScheduledTestEventHandler(HandlerObservationPublisher publisher)
    : IQsEventHandler<ScheduledTestEvent>
{
    public Task Consumer(ScheduledTestEvent message)
    {
        return publisher.IsTarget(message.TargetReceiverId)
            ? publisher.PublishAsync(
                message.RunId,
                message.ScenarioName,
                "event-scheduled",
                message.Sequence,
                isSuccess: ScheduledDeliveryAssertions.IsOnTime(message.EarliestDeliveryUtc),
                details: $"earliest={message.EarliestDeliveryUtc:O}; actual={DateTimeOffset.UtcNow:O}")
            : Task.CompletedTask;
    }
}

public sealed class HandlerObservationPublisher(
    ServiceIdentity identity,
    IQsMessaging messaging)
{
    public bool IsTarget(string? targetReceiverId)
    {
        return string.IsNullOrWhiteSpace(targetReceiverId)
            || string.Equals(targetReceiverId, identity.ServiceId, StringComparison.Ordinal);
    }

    public Task PublishTargetedAsync(
        Guid runId,
        string scenarioName,
        string kind,
        int sequence,
        string? targetReceiverId)
    {
        return IsTarget(targetReceiverId)
            ? PublishAsync(runId, scenarioName, kind, sequence)
            : Task.CompletedTask;
    }

    public Task PublishAsync(
        Guid runId,
        string scenarioName,
        string kind,
        int sequence,
        bool isSuccess = true,
        string? details = null)
    {
        return messaging.SendMessageAsync(new HandlerObservationMessage(
            runId,
            scenarioName,
            kind,
            identity.ServiceId,
            sequence,
            isSuccess,
            details));
    }
}

file static class ScheduledDeliveryAssertions
{
    public static bool IsOnTime(DateTimeOffset earliestDeliveryUtc)
    {
        return DateTimeOffset.UtcNow >= earliestDeliveryUtc.AddMilliseconds(-250);
    }
}
