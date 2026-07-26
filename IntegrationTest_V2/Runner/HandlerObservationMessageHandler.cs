using IntegrationTestV2.Contracts;
using QsMessaging.Public.Handler;

namespace IntegrationTestV2.Runner;

public sealed class HandlerObservationMessageHandler(HandlerObservationInbox inbox)
    : IQsMessageHandler<HandlerObservationMessage>
{
    public Task Consumer(HandlerObservationMessage observation)
    {
        inbox.Complete(observation);
        return Task.CompletedTask;
    }
}
