namespace TestContract.EventContract
{
    public class EventContract
    {
        public int MyEventCount { get; set; }

        public DateTimeOffset? EarliestDeliveryUtc { get; set; }
    }
}
