namespace QsMessaging.Public
{
    /// <summary>
    /// Optional send parameters shared by messages and events.
    /// </summary>
    public sealed class QsMessagingSendOptions
    {
        /// <summary>
        /// Postpones delivery by the configured amount of time.
        /// RabbitMQ uses a transport delay queue with TTL and dead-letter routing.
        /// Azure Service Bus uses scheduled enqueue time.
        /// </summary>
        public TimeSpan? Delay { get; set; }

        internal bool HasDelay => Delay.GetValueOrDefault() > TimeSpan.Zero;
    }
}
