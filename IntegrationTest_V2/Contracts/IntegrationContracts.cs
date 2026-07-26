namespace IntegrationTestV2.Contracts;

public static class ServiceIds
{
    public const string Runner = "runner";
    public const string Sender01 = "sender-01";
    public const string Sender02 = "sender-02";
    public const string Receiver01 = "receiver-01";
    public const string Receiver02 = "receiver-02";

    public static readonly string[] RequiredAgents =
    [
        Sender01,
        Sender02,
        Receiver01,
        Receiver02
    ];
}

public sealed record ServiceHeartbeatEvent(
    string ServiceId,
    string Role,
    DateTimeOffset SentUtc);

public sealed record SenderScenarioCommandEvent(
    Guid RunId,
    string ScenarioName,
    string TargetSenderId,
    int RequestCount,
    int MaxConcurrency,
    int BaseValue);

public sealed record ScaleRequest(
    Guid RequestId,
    string SenderId,
    int Number1,
    int Number2);

public sealed record ScaleResponse(
    Guid RequestId,
    string SenderId,
    string ReceiverId,
    int Sum);

public sealed record RequestObservation(
    Guid RequestId,
    string SenderId,
    string ReceiverId,
    int ExpectedSum,
    int ActualSum);

public sealed record SenderScenarioCompletedMessage(
    Guid RunId,
    string ScenarioName,
    string SenderId,
    bool IsSuccess,
    IReadOnlyList<RequestObservation> Observations,
    string? Error);

public sealed record TestMessage(
    Guid RunId,
    string ScenarioName,
    int Sequence);

public sealed record TestMessage10(
    Guid RunId,
    string ScenarioName,
    int Sequence);

public sealed record TestMessage100(
    Guid RunId,
    string ScenarioName,
    int Sequence);

public sealed record TestMessage50Paused(
    Guid RunId,
    string ScenarioName,
    int Sequence);

public sealed record TestConsumerErrorMessage(
    Guid RunId,
    string ScenarioName,
    int Sequence);

public sealed record ScheduledTestMessage(
    Guid RunId,
    string ScenarioName,
    int Sequence,
    DateTimeOffset EarliestDeliveryUtc);

public sealed record TestEvent(
    Guid RunId,
    string ScenarioName,
    int Sequence,
    string? TargetReceiverId = null);

public sealed record TestEvent50(
    Guid RunId,
    string ScenarioName,
    int Sequence,
    string? TargetReceiverId = null);

public sealed record TestEvent100(
    Guid RunId,
    string ScenarioName,
    int Sequence,
    string? TargetReceiverId = null);

public sealed record TestEvent50Paused(
    Guid RunId,
    string ScenarioName,
    int Sequence,
    string? TargetReceiverId = null);

public sealed record ScheduledTestEvent(
    Guid RunId,
    string ScenarioName,
    int Sequence,
    DateTimeOffset EarliestDeliveryUtc,
    string? TargetReceiverId = null);

public sealed record HandlerObservationMessage(
    Guid RunId,
    string ScenarioName,
    string Kind,
    string ReceiverId,
    int Sequence,
    bool IsSuccess,
    string? Details);

public sealed record CleanUpTransportMessage(Guid Id);

public sealed record CleanUpTransportEvent(Guid Id);

public sealed record CleanUpTransportRequest(Guid Id);

public sealed record CleanUpTransportResponse(Guid Id, string Status);

public sealed record FullCleanUpTransportMessage(Guid Id);

public sealed record FullCleanUpTransportEvent(Guid Id);

public sealed record FullCleanUpTransportRequest(Guid Id);

public sealed record FullCleanUpTransportResponse(Guid Id, string Status);
