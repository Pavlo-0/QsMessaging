using QsMessaging.Public.Handler;
using TestContract.EventContract;

namespace AssertInstance01.MessageAssert
{
    internal class EventHandler : IQsEventHandler<EventContract>
    {
        public Task Consumer(EventContract contractModel)
        {
            if (contractModel.MyEventCount == 0)
            {
                CollectionTestResults.PassTest(TestScenariousEnum.OneEvent);
            }

            if (contractModel.MyEventCount == -10)
            {
                CompleteScheduledScenario(contractModel.EarliestDeliveryUtc, TestScenariousEnum.ScheduledEvent);
            }

            return Task.CompletedTask;
        }

        private static void CompleteScheduledScenario(DateTimeOffset? earliestDeliveryUtc, TestScenariousEnum scenario)
        {
            if (earliestDeliveryUtc is not null && DateTimeOffset.UtcNow >= earliestDeliveryUtc.Value.AddMilliseconds(-250))
            {
                CollectionTestResults.PassTest(scenario);
                return;
            }

            CollectionTestResults.FailTest(scenario);
        }
    }
}
