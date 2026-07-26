using QsMessaging.Public;
using TestContract.EventContract;

namespace ArrangeInstance01.MessageScenario
{
    internal class ScheduledEventScenario(IQsMessaging messaging) : IScenario
    {
        private static readonly TimeSpan Delay = TimeSpan.FromSeconds(1);

        public bool IsRepeatable => false;

        public async Task Run()
        {
            await messaging.SendEventAsync(
                new EventContract
                {
                    MyEventCount = -10,
                    EarliestDeliveryUtc = DateTimeOffset.UtcNow.Add(Delay)
                },
                new QsMessagingSendOptions
                {
                    Delay = Delay
                });
        }
    }
}
