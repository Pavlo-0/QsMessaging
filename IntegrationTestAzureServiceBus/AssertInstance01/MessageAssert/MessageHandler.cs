using QsMessaging.Public.Handler;
using TestContract.MessageContract;

namespace AssertInstance01.MessageAssert
{
    internal class MessageHandler : IQsMessageHandler<MessageContract>
    {
        public Task Consumer(MessageContract contractModel)
        {
            if (contractModel.MyMessageCount == 0)
            {
                CollectionTestResults.PassTest(TestScenariousEnum.OneMessage);
            }

            if (contractModel.MyMessageCount == -10)
            {
                CompleteScheduledScenario(contractModel.EarliestDeliveryUtc, TestScenariousEnum.ScheduledMessage);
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
