using IntegrationTestV2.Contracts;
using QsMessaging.Public.Handler;

namespace IntegrationTestV2.Receiver;

public sealed class CleanUpTransportMessageHandler : IQsMessageHandler<CleanUpTransportMessage>
{
    public Task Consumer(CleanUpTransportMessage message)
    {
        return Task.CompletedTask;
    }
}

public sealed class CleanUpTransportEventHandler : IQsEventHandler<CleanUpTransportEvent>
{
    public Task Consumer(CleanUpTransportEvent message)
    {
        return Task.CompletedTask;
    }
}

public sealed class CleanUpTransportRequestHandler
    : IQsRequestResponseHandler<CleanUpTransportRequest, CleanUpTransportResponse>
{
    public Task<CleanUpTransportResponse> Consumer(CleanUpTransportRequest request)
    {
        return Task.FromResult(new CleanUpTransportResponse(request.Id, "cleaned"));
    }
}

public sealed class FullCleanUpTransportMessageHandler : IQsMessageHandler<FullCleanUpTransportMessage>
{
    public Task Consumer(FullCleanUpTransportMessage message)
    {
        return Task.CompletedTask;
    }
}

public sealed class FullCleanUpTransportEventHandler : IQsEventHandler<FullCleanUpTransportEvent>
{
    public Task Consumer(FullCleanUpTransportEvent message)
    {
        return Task.CompletedTask;
    }
}

public sealed class FullCleanUpTransportRequestHandler
    : IQsRequestResponseHandler<FullCleanUpTransportRequest, FullCleanUpTransportResponse>
{
    public Task<FullCleanUpTransportResponse> Consumer(FullCleanUpTransportRequest request)
    {
        return Task.FromResult(new FullCleanUpTransportResponse(request.Id, "full-cleaned"));
    }
}
