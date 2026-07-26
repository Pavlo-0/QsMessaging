using IntegrationTestV2.Common;
using IntegrationTestV2.Contracts;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using QsMessaging.Public;

namespace IntegrationTestV2.Runner;

public sealed class IntegrationSuiteWorker(
    IQsMessaging messaging,
    IQsMessagingConnectionManager connectionManager,
    IQsMessagingTransportCleaner transportCleaner,
    IQsMessagingTransportFullCleaner transportFullCleaner,
    ITransportAdministration transportAdministration,
    SuiteState state,
    Dashboard dashboard,
    SenderResultInbox senderResultInbox,
    HandlerObservationInbox observationInbox,
    IssueLog issueLog,
    RunnerOptions options,
    IHostApplicationLifetime applicationLifetime,
    ILogger<IntegrationSuiteWorker> logger) : BackgroundService
{
    private static readonly TimeSpan ServiceHeartbeatMaxAge = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ScheduledDeliveryDelay = TimeSpan.FromSeconds(1);
    private readonly TimeSpan _scenarioTimeout = TimeSpan.FromSeconds(options.ScenarioTimeoutSeconds);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
        dashboard.Render();

        var scenarioNames = state.AllScenarioNames;
        var ready = await RunScenarioAsync(scenarioNames[0], "Waiting for sender-01, sender-02, receiver-01 and receiver-02 heartbeats", WaitForAgentsAsync, stoppingToken);

        if (ready)
        {
            await RunScenarioAsync(scenarioNames[1], "Sending one durable message", RunMessageOneAsync, stoppingToken);
            await RunScenarioAsync(scenarioNames[2], "Sending 10 durable messages one by one", RunMessage10Async, stoppingToken);
            await RunScenarioAsync(scenarioNames[3], "Sending 100 durable messages concurrently", RunMessage100Async, stoppingToken);
            await RunScenarioAsync(scenarioNames[4], "Sending 50 durable messages while one receiver reconnects", RunMessage50PausedAsync, stoppingToken);
            await RunScenarioAsync(scenarioNames[5], "Forcing a consumer exception and validating the failed-message wrapper", RunConsumerErrorAsync, stoppingToken);
            await RunScenarioAsync(scenarioNames[6], "Sending one targeted live event", RunEventOneAsync, stoppingToken);
            await RunScenarioAsync(scenarioNames[7], "Sending 50 targeted live events", RunEvent50Async, stoppingToken);
            await RunScenarioAsync(scenarioNames[8], "Broadcasting 100 live events to both receivers", RunEvent100Async, stoppingToken);
            await RunScenarioAsync(scenarioNames[9], "Sending 50 live events while the target receiver reconnects", RunEvent50PausedAsync, stoppingToken);
            await RunScenarioAsync(scenarioNames[10], "Sending one request directly from runner", RunOrdinaryRunnerRequestAsync, stoppingToken);
            await RunScenarioAsync(scenarioNames[11], "Sending 10 sequential requests from sender-01", RunSingleSenderSequentialAsync, stoppingToken);
            await RunScenarioAsync(scenarioNames[12], "Sending 20 concurrent requests from sender-01", RunSingleSenderConcurrentAsync, stoppingToken);
            await RunScenarioAsync(scenarioNames[13], "Sending 60 requests concurrently from two sender instances", RunTwoSenderScaleOutAsync, stoppingToken);
            await RunScenarioAsync(scenarioNames[14], "Combining 20 runner requests with 40 requests from two sender instances", RunMixedAsync, stoppingToken);
            await RunScenarioAsync(scenarioNames[15], "Sending one scheduled durable message", RunScheduledMessageAsync, stoppingToken);
            await RunScenarioAsync(scenarioNames[16], "Sending one scheduled targeted live event", RunScheduledEventAsync, stoppingToken);
            await RunScenarioAsync(scenarioNames[17], "Deleting QsMessaging-managed transport entities and leaving direct entities", RunCleanUpTransportationAsync, stoppingToken);
            await RunScenarioAsync(scenarioNames[18], "Deleting all Qs-prefixed transport entities", RunFullCleanUpTransportationAsync, stoppingToken);
        }
        else
        {
            state.SkipWaiting("Skipped because required agents are offline");
        }

        dashboard.Render(isFinal: true);
        Environment.ExitCode = state.HasFailures ? 1 : 0;

        if (options.ExitAfterRun)
        {
            applicationLifetime.StopApplication();
            return;
        }

        Console.WriteLine(" Test run finished. Press Ctrl+C to stop the runner.");
    }

    private async Task<bool> RunScenarioAsync(
        string name,
        string details,
        Func<CancellationToken, Task<string>> scenario,
        CancellationToken cancellationToken)
    {
        state.Start(name, details);
        dashboard.Render();

        try
        {
            var resultDetails = await scenario(cancellationToken);
            state.Pass(name, resultDetails);
            dashboard.Render();
            return true;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Integration scenario {ScenarioName} failed.", name);
            issueLog.Write(name, ex);
            state.Fail(name, ex.Message);
            dashboard.Render();
            return false;
        }
    }

    private async Task<string> WaitForAgentsAsync(CancellationToken cancellationToken)
    {
        var timeoutAt = DateTimeOffset.UtcNow.AddSeconds(options.AgentReadyTimeoutSeconds);

        while (DateTimeOffset.UtcNow < timeoutAt)
        {
            if (state.HaveLiveServices(ServiceIds.RequiredAgents, ServiceHeartbeatMaxAge))
            {
                return "All required service instances are online";
            }

            if (dashboard.IsInteractive)
            {
                dashboard.Render();
            }

            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
        }

        var missingServices = state.GetMissingServices(ServiceIds.RequiredAgents, ServiceHeartbeatMaxAge);
        throw new TimeoutException($"Timed out waiting for agents: {string.Join(", ", missingServices)}.");
    }

    private async Task<string> RunMessageOneAsync(CancellationToken cancellationToken)
    {
        var scenarioName = state.AllScenarioNames[1];
        var runId = PrepareObservationRun();
        await messaging.SendMessageAsync(new TestMessage(runId, scenarioName, 0));
        var observations = await observationInbox.WaitForCountAsync(runId, 1, _scenarioTimeout, cancellationToken);
        ValidateExactSequences(observations, "message-one", 1);
        observationInbox.CompleteRun(runId);
        return "One durable message was consumed";
    }

    private async Task<string> RunMessage10Async(CancellationToken cancellationToken)
    {
        var scenarioName = state.AllScenarioNames[2];
        var runId = PrepareObservationRun();

        for (var i = 0; i < 10; i++)
        {
            await messaging.SendMessageAsync(new TestMessage10(runId, scenarioName, i));
        }

        var observations = await observationInbox.WaitForCountAsync(runId, 10, _scenarioTimeout, cancellationToken);
        ValidateExactSequences(observations, "message-10", 10);
        observationInbox.CompleteRun(runId);
        return "10 durable messages were consumed in sequence";
    }

    private async Task<string> RunMessage100Async(CancellationToken cancellationToken)
    {
        var scenarioName = state.AllScenarioNames[3];
        var runId = PrepareObservationRun();

        await Task.WhenAll(Enumerable.Range(0, 100)
            .Select(sequence => messaging.SendMessageAsync(new TestMessage100(runId, scenarioName, sequence))));

        var observations = await observationInbox.WaitForCountAsync(runId, 100, _scenarioTimeout, cancellationToken);
        ValidateExactSequences(observations, "message-100", 100);
        observationInbox.CompleteRun(runId);
        return "100 concurrent durable messages were consumed";
    }

    private async Task<string> RunMessage50PausedAsync(CancellationToken cancellationToken)
    {
        var scenarioName = state.AllScenarioNames[4];
        var runId = PrepareObservationRun();

        for (var i = 0; i < 50; i++)
        {
            await messaging.SendMessageAsync(new TestMessage50Paused(runId, scenarioName, i));
            await Task.Delay(TimeSpan.FromMilliseconds(50), cancellationToken);
        }

        var observations = await observationInbox.WaitForCountAsync(runId, 50, TimeSpan.FromSeconds(35), cancellationToken);
        ValidateExactSequences(observations, "message-50-paused", 50);
        observationInbox.CompleteRun(runId);
        return "50 durable messages survived receiver reconnect";
    }

    private async Task<string> RunConsumerErrorAsync(CancellationToken cancellationToken)
    {
        var scenarioName = state.AllScenarioNames[5];
        var runId = PrepareObservationRun();
        await messaging.SendMessageAsync(new TestConsumerErrorMessage(runId, scenarioName, 0));
        var observations = await observationInbox.WaitForCountAsync(runId, 1, _scenarioTimeout, cancellationToken);
        var observation = ValidateExactSequences(observations, "message-consumer-error", 1).Single();

        if (!observation.IsSuccess)
        {
            throw new InvalidOperationException(observation.Details ?? "Consumer error handler did not receive failed-message details.");
        }

        observationInbox.CompleteRun(runId);
        return $"Consumer error handler observed failed-message wrapper: {observation.Details}";
    }

    private async Task<string> RunEventOneAsync(CancellationToken cancellationToken)
    {
        var scenarioName = state.AllScenarioNames[6];
        var runId = PrepareObservationRun();
        await messaging.SendEventAsync(new TestEvent(runId, scenarioName, 0, ServiceIds.Receiver01));
        var observations = await observationInbox.WaitForCountAsync(runId, 1, _scenarioTimeout, cancellationToken);
        ValidateExactSequences(observations, "event-one", 1);
        observationInbox.CompleteRun(runId);
        return "One live event was consumed by receiver-01";
    }

    private async Task<string> RunEvent50Async(CancellationToken cancellationToken)
    {
        var scenarioName = state.AllScenarioNames[7];
        var runId = PrepareObservationRun();

        await Task.WhenAll(Enumerable.Range(0, 50)
            .Select(sequence => messaging.SendEventAsync(new TestEvent50(runId, scenarioName, sequence, ServiceIds.Receiver01))));

        var observations = await observationInbox.WaitForCountAsync(runId, 50, _scenarioTimeout, cancellationToken);
        ValidateExactSequences(observations, "event-50", 50);
        observationInbox.CompleteRun(runId);
        return "50 targeted live events were consumed by receiver-01";
    }

    private async Task<string> RunEvent100Async(CancellationToken cancellationToken)
    {
        var scenarioName = state.AllScenarioNames[8];
        var runId = PrepareObservationRun();

        await Task.WhenAll(Enumerable.Range(0, 100)
            .Select(sequence => messaging.SendEventAsync(new TestEvent100(runId, scenarioName, sequence))));

        var observations = await observationInbox.WaitForCountAsync(runId, 200, _scenarioTimeout, cancellationToken);
        ValidateBroadcastSequences(observations, "event-100", 100);
        observationInbox.CompleteRun(runId);
        return "100 live events were broadcast to both receivers";
    }

    private async Task<string> RunEvent50PausedAsync(CancellationToken cancellationToken)
    {
        var scenarioName = state.AllScenarioNames[9];
        var runId = PrepareObservationRun();

        for (var i = 0; i < 50; i++)
        {
            await messaging.SendEventAsync(new TestEvent50Paused(runId, scenarioName, i, ServiceIds.Receiver01));
            await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
        }

        var observations = await observationInbox.CollectForAsync(runId, TimeSpan.FromSeconds(2), cancellationToken);
        var filtered = FilterKind(observations, "event-50-paused");
        if (filtered.Count == 0 || filtered.Count >= 50)
        {
            throw new InvalidOperationException($"Expected some live events to be lost during receiver reconnect; observed {filtered.Count} of 50.");
        }

        observationInbox.CompleteRun(runId);
        return $"Receiver reconnect dropped live events as expected; observed {filtered.Count}/50";
    }

    private async Task<string> RunOrdinaryRunnerRequestAsync(CancellationToken cancellationToken)
    {
        var observation = await SendRunnerRequestAsync(0, 10, cancellationToken);
        return $"Receiver {observation.ReceiverId} returned the expected sum {observation.ActualSum}";
    }

    private async Task<string> RunSingleSenderSequentialAsync(CancellationToken cancellationToken)
    {
        var results = await RunSenderCommandsAsync(
            state.AllScenarioNames[11],
            [new SenderCommand(ServiceIds.Sender01, 10, 1, 100)],
            cancellationToken);

        var observations = GetValidatedObservations(results, 10);
        return $"{observations.Count} responses validated from {ServiceIds.Sender01}";
    }

    private async Task<string> RunSingleSenderConcurrentAsync(CancellationToken cancellationToken)
    {
        var results = await RunSenderCommandsAsync(
            state.AllScenarioNames[12],
            [new SenderCommand(ServiceIds.Sender01, 20, 10, 1_000)],
            cancellationToken);

        var observations = GetValidatedObservations(results, 20);
        return $"{observations.Count} concurrent responses validated from {ServiceIds.Sender01}";
    }

    private async Task<string> RunTwoSenderScaleOutAsync(CancellationToken cancellationToken)
    {
        var results = await RunSenderCommandsAsync(
            state.AllScenarioNames[13],
            [
                new SenderCommand(ServiceIds.Sender01, 30, 10, 10_000),
                new SenderCommand(ServiceIds.Sender02, 30, 10, 20_000)
            ],
            cancellationToken);

        var observations = GetValidatedObservations(results, 60);
        ValidateSenders(observations, ServiceIds.Sender01, ServiceIds.Sender02);
        ValidateReceivers(observations);
        return "Both senders completed requests and both receivers processed responses";
    }

    private async Task<string> RunMixedAsync(CancellationToken cancellationToken)
    {
        var senderResultsTask = RunSenderCommandsAsync(
            state.AllScenarioNames[14],
            [
                new SenderCommand(ServiceIds.Sender01, 20, 10, 30_000),
                new SenderCommand(ServiceIds.Sender02, 20, 10, 40_000)
            ],
            cancellationToken);
        var runnerRequestsTask = Task.WhenAll(
            Enumerable.Range(0, 20)
                .Select(index => SendRunnerRequestAsync(index, 50_000, cancellationToken)));

        await Task.WhenAll(senderResultsTask, runnerRequestsTask);

        var senderObservations = GetValidatedObservations(await senderResultsTask, 40);
        var observations = senderObservations
            .Concat(await runnerRequestsTask)
            .ToArray();

        ValidateSenders(observations, ServiceIds.Runner, ServiceIds.Sender01, ServiceIds.Sender02);
        ValidateReceivers(observations);
        return "Runner and both senders received valid responses from both receivers";
    }

    private async Task<string> RunScheduledMessageAsync(CancellationToken cancellationToken)
    {
        var scenarioName = state.AllScenarioNames[15];
        var runId = PrepareObservationRun();
        await messaging.SendMessageAsync(
            new ScheduledTestMessage(
                runId,
                scenarioName,
                0,
                DateTimeOffset.UtcNow.Add(ScheduledDeliveryDelay)),
            new QsMessagingSendOptions
            {
                Delay = ScheduledDeliveryDelay
            });

        var observations = await observationInbox.WaitForCountAsync(runId, 1, _scenarioTimeout, cancellationToken);
        ValidateExactSequences(observations, "message-scheduled", 1);
        observationInbox.CompleteRun(runId);
        return "Scheduled durable message was consumed after the delay";
    }

    private async Task<string> RunScheduledEventAsync(CancellationToken cancellationToken)
    {
        var scenarioName = state.AllScenarioNames[16];
        var runId = PrepareObservationRun();
        await messaging.SendEventAsync(
            new ScheduledTestEvent(
                runId,
                scenarioName,
                0,
                DateTimeOffset.UtcNow.Add(ScheduledDeliveryDelay),
                ServiceIds.Receiver01),
            new QsMessagingSendOptions
            {
                Delay = ScheduledDeliveryDelay
            });

        var observations = await observationInbox.WaitForCountAsync(runId, 1, _scenarioTimeout, cancellationToken);
        ValidateExactSequences(observations, "event-scheduled", 1);
        observationInbox.CompleteRun(runId);
        return "Scheduled live event was consumed by receiver-01 after the delay";
    }

    private async Task<string> RunCleanUpTransportationAsync(CancellationToken cancellationToken)
    {
        var scenario = CleanupScenarioCatalog.CleanUpTransportation;
        await transportAdministration.CreateDirectEntitiesAsync(scenario, cancellationToken);

        var id = Guid.NewGuid();
        await messaging.SendMessageAsync(new CleanUpTransportMessage(id));
        await messaging.SendEventAsync(new CleanUpTransportEvent(id));
        var response = await messaging.RequestResponse<CleanUpTransportRequest, CleanUpTransportResponse>(new CleanUpTransportRequest(id), cancellationToken);
        if (response.Id != id || response.Status != "cleaned")
        {
            throw new InvalidOperationException("Cleanup request-response returned an unexpected response.");
        }

        await WaitForTransportStateAsync(
            scenario,
            snapshot => CleanupAssertions.HasCreatedState(snapshot, transportAdministration.Transport, scenario),
            "created state",
            cancellationToken);

        await connectionManager.Close(cancellationToken);
        await transportCleaner.CleanUp(cancellationToken);

        await WaitForTransportStateAsync(
            scenario,
            snapshot => CleanupAssertions.HasExpectedStateAfterCleanUp(snapshot, transportAdministration.Transport, scenario),
            "cleanup state",
            cancellationToken);

        return "Managed QsMessaging entities removed; direct entities remain";
    }

    private async Task<string> RunFullCleanUpTransportationAsync(CancellationToken cancellationToken)
    {
        var scenario = CleanupScenarioCatalog.FullCleanUpTransportation;
        await transportAdministration.PrepareScenarioAsync(scenario, cancellationToken);
        await transportAdministration.CreateDirectEntitiesAsync(scenario, cancellationToken);
        await transportAdministration.CreateManagedEntitiesDirectlyAsync(scenario, cancellationToken);

        await WaitForTransportStateAsync(
            scenario,
            snapshot => CleanupAssertions.HasCreatedState(snapshot, transportAdministration.Transport, scenario),
            "created state",
            cancellationToken);

        await transportFullCleaner.FullCleanUp(cancellationToken);

        await WaitForTransportStateAsync(
            scenario,
            snapshot => CleanupAssertions.HasExpectedStateAfterFullCleanUp(snapshot, transportAdministration.Transport, scenario),
            "full cleanup state",
            cancellationToken);

        return "All Qs-prefixed transport entities removed";
    }

    private async Task<IReadOnlyList<SenderScenarioCompletedMessage>> RunSenderCommandsAsync(
        string scenarioName,
        IReadOnlyList<SenderCommand> commands,
        CancellationToken cancellationToken)
    {
        var runId = Guid.NewGuid();

        foreach (var command in commands)
        {
            senderResultInbox.Prepare(runId, command.SenderId);
        }

        foreach (var command in commands)
        {
            await messaging.SendEventAsync(new SenderScenarioCommandEvent(
                runId,
                scenarioName,
                command.SenderId,
                command.RequestCount,
                command.MaxConcurrency,
                command.BaseValue));
        }

        return await Task.WhenAll(
            commands.Select(command =>
                senderResultInbox.WaitAsync(runId, command.SenderId, _scenarioTimeout, cancellationToken)));
    }

    private async Task<RequestObservation> SendRunnerRequestAsync(
        int index,
        int baseValue,
        CancellationToken cancellationToken)
    {
        var request = new ScaleRequest(
            Guid.NewGuid(),
            ServiceIds.Runner,
            baseValue + index,
            index + 1);
        var expectedSum = request.Number1 + request.Number2;
        var response = await messaging.RequestResponse<ScaleRequest, ScaleResponse>(request, cancellationToken);

        if (response.RequestId != request.RequestId ||
            !string.Equals(response.SenderId, ServiceIds.Runner, StringComparison.Ordinal) ||
            response.Sum != expectedSum)
        {
            throw new InvalidOperationException(
                $"Invalid response for runner request {request.RequestId}: expected sum {expectedSum}, received {response.Sum}.");
        }

        return new RequestObservation(
            response.RequestId,
            response.SenderId,
            response.ReceiverId,
            expectedSum,
            response.Sum);
    }

    private async Task WaitForTransportStateAsync(
        CleanupScenarioDefinition scenario,
        Func<TransportSnapshot, bool> predicate,
        string stageName,
        CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(60);

        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var snapshot = await transportAdministration.CaptureAsync(cancellationToken);
            if (predicate(snapshot))
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(300), cancellationToken);
        }

        throw new TimeoutException($"Cleanup scenario '{scenario.ScenarioKey}' did not reach {stageName}.");
    }

    private Guid PrepareObservationRun()
    {
        var runId = Guid.NewGuid();
        observationInbox.Prepare(runId);
        return runId;
    }

    private static IReadOnlyList<HandlerObservationMessage> ValidateExactSequences(
        IEnumerable<HandlerObservationMessage> observations,
        string expectedKind,
        int expectedCount)
    {
        var filtered = FilterKind(observations, expectedKind);
        if (filtered.Count != expectedCount)
        {
            throw new InvalidOperationException($"Expected {expectedCount} observations for {expectedKind}, received {filtered.Count}.");
        }

        var failed = filtered.FirstOrDefault(observation => !observation.IsSuccess);
        if (failed is not null)
        {
            throw new InvalidOperationException(failed.Details ?? $"{expectedKind} handler reported failure.");
        }

        var missingSequences = Enumerable.Range(0, expectedCount)
            .Except(filtered.Select(observation => observation.Sequence))
            .ToArray();
        if (missingSequences.Length > 0)
        {
            throw new InvalidOperationException($"Missing {expectedKind} sequences: {string.Join(", ", missingSequences)}.");
        }

        return filtered;
    }

    private static void ValidateBroadcastSequences(
        IEnumerable<HandlerObservationMessage> observations,
        string expectedKind,
        int expectedSequenceCount)
    {
        var filtered = FilterKind(observations, expectedKind);
        if (filtered.Count != expectedSequenceCount * 2)
        {
            throw new InvalidOperationException($"Expected {expectedSequenceCount * 2} broadcast observations for {expectedKind}, received {filtered.Count}.");
        }

        foreach (var sequence in Enumerable.Range(0, expectedSequenceCount))
        {
            var receivers = filtered
                .Where(observation => observation.Sequence == sequence)
                .Select(observation => observation.ReceiverId)
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            if (receivers.Length != 2)
            {
                throw new InvalidOperationException($"Event sequence {sequence} was not observed by both receivers.");
            }
        }
    }

    private static IReadOnlyList<HandlerObservationMessage> FilterKind(
        IEnumerable<HandlerObservationMessage> observations,
        string expectedKind)
    {
        return observations
            .Where(observation => string.Equals(observation.Kind, expectedKind, StringComparison.Ordinal))
            .ToArray();
    }

    private static IReadOnlyList<RequestObservation> GetValidatedObservations(
        IEnumerable<SenderScenarioCompletedMessage> results,
        int expectedObservationCount)
    {
        var materializedResults = results.ToArray();
        var failedResult = materializedResults.FirstOrDefault(result => !result.IsSuccess);
        if (failedResult is not null)
        {
            throw new InvalidOperationException(
                $"Sender {failedResult.SenderId} failed scenario {failedResult.ScenarioName}: {failedResult.Error}");
        }

        var observations = materializedResults.SelectMany(result => result.Observations).ToArray();
        if (observations.Length != expectedObservationCount)
        {
            throw new InvalidOperationException($"Expected {expectedObservationCount} observations, received {observations.Length}.");
        }

        return observations;
    }

    private static void ValidateSenders(IEnumerable<RequestObservation> observations, params string[] expectedSenders)
    {
        var actualSenders = observations
            .Select(observation => observation.SenderId)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(senderId => senderId)
            .ToArray();
        var missingSenders = expectedSenders.Except(actualSenders, StringComparer.Ordinal).ToArray();

        if (missingSenders.Length > 0)
        {
            throw new InvalidOperationException($"No responses were observed for senders: {string.Join(", ", missingSenders)}.");
        }
    }

    private static void ValidateReceivers(IEnumerable<RequestObservation> observations)
    {
        var actualReceivers = observations
            .Select(observation => observation.ReceiverId)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(receiverId => receiverId)
            .ToArray();
        var missingReceivers = new[] { ServiceIds.Receiver01, ServiceIds.Receiver02 }
            .Except(actualReceivers, StringComparer.Ordinal)
            .ToArray();

        if (missingReceivers.Length > 0)
        {
            throw new InvalidOperationException(
                $"Horizontal receiver distribution was not observed. Missing receivers: {string.Join(", ", missingReceivers)}.");
        }
    }

    private sealed record SenderCommand(
        string SenderId,
        int RequestCount,
        int MaxConcurrency,
        int BaseValue);
}
