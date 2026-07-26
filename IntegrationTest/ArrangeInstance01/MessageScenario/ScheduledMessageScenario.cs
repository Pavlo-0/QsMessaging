using QsMessaging.Public;
using TestContract.MessageContract;

namespace ArrangeInstance01.MessageScenario
{
    internal class ScheduledMessageScenario(IQsMessaging messaging) : IScenario
    {
        private static readonly TimeSpan Delay = TimeSpan.FromSeconds(1);

        public bool IsRepeatable => false;

        public async Task Run()
        {
            await messaging.SendMessageAsync(
                new MessageContract
                {
                    MyMessageCount = -10,
                    EarliestDeliveryUtc = DateTimeOffset.UtcNow.Add(Delay)
                },
                new QsMessagingSendOptions
                {
                    Delay = Delay
                });
        }
    }
}
