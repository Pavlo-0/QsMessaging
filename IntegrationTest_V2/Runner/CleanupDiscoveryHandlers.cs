using IntegrationTestV2.Contracts;
using QsMessaging.Public.Handler;

namespace IntegrationTestV2.Runner;

public sealed class RunnerCleanUpTransportMessageHandler : IQsMessageHandler<CleanUpTransportMessage>
{
    public Task Consumer(CleanUpTransportMessage message)
    {
        return Task.CompletedTask;
    }
}

public sealed class RunnerCleanUpTransportEventHandler : IQsEventHandler<CleanUpTransportEvent>
{
    public Task Consumer(CleanUpTransportEvent message)
    {
        return Task.CompletedTask;
    }
}

public sealed class RunnerCleanUpTransportRequestHandler
    : IQsRequestResponseHandler<CleanUpTransportRequest, CleanUpTransportResponse>
{
    public Task<CleanUpTransportResponse> Consumer(CleanUpTransportRequest request)
    {
        return Task.FromResult(new CleanUpTransportResponse(request.Id, "cleaned"));
    }
}

public sealed class RunnerFullCleanUpTransportMessageHandler : IQsMessageHandler<FullCleanUpTransportMessage>
{
    public Task Consumer(FullCleanUpTransportMessage message)
    {
        return Task.CompletedTask;
    }
}

public sealed class RunnerFullCleanUpTransportEventHandler : IQsEventHandler<FullCleanUpTransportEvent>
{
    public Task Consumer(FullCleanUpTransportEvent message)
    {
        return Task.CompletedTask;
    }
}

public sealed class RunnerFullCleanUpTransportRequestHandler
    : IQsRequestResponseHandler<FullCleanUpTransportRequest, FullCleanUpTransportResponse>
{
    public Task<FullCleanUpTransportResponse> Consumer(FullCleanUpTransportRequest request)
    {
        return Task.FromResult(new FullCleanUpTransportResponse(request.Id, "full-cleaned"));
    }
}
