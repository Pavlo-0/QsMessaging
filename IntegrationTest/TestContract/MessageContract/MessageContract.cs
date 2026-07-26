namespace TestContract.MessageContract
{
    public class MessageContract
    {
        public int MyMessageCount { get; set; }

        public DateTimeOffset? EarliestDeliveryUtc { get; set; }
    }
}
