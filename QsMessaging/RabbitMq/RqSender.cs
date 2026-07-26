using Microsoft.Extensions.Logging;
using QsMessaging.Public;
using QsMessaging.RabbitMq.Interfaces;
using QsMessaging.RabbitMq.Models.Enums;
using QsMessaging.RabbitMq.Services;
using QsMessaging.RabbitMq.Services.Interfaces;
using QsMessaging.Shared;
using QsMessaging.Shared.Interface;
using QsMessaging.Shared.Models.Enums;
using QsMessaging.Shared.Services.Interfaces;
using Polly;
using Polly.Retry;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace QsMessaging.RabbitMq
{
    internal class RqSender(
        ILogger<RqSender> logger,
        IRqConnectionService connectionService,
        IRqChannelService channelService,
        IRqExchangeService queuesService,
        IQsMessagingConfiguration configuration,

        IHandlerService handlerService,
        Lazy<ISubscriber> subscriber,

        IRequestResponseMessageStore requestResponseMessageStore) : ISender
    {
        public async Task SendMessageAsync<TMessage>(TMessage model) where TMessage : class
        {
            await SendMessageAsync(model, null);
        }

        public async Task SendMessageAsync<TMessage>(TMessage model, QsMessagingSendOptions? options) where TMessage : class
        {
            logger.LogInformation("Sending message");
            logger.LogDebug("{Type}", typeof(TMessage).FullName);

            var props = new BasicProperties();
            props.DeliveryMode = DeliveryModes.Persistent;
            await Send(model, typeof(TMessage), props, MessageTypeEnum.Message, sendOptions: options);
        }

        /// <summary>
        /// ISender interface. Used for internal purpose.
        /// Answer for RequestResponse strategy
        /// </summary>
        /// <param name="model"></param>
        /// <param name="correlationId"></param>
        /// <returns></returns>
        public async Task SendMessageCorrelatedAsync(
            object model,
            string correlationId,
            string replyTo,
            CancellationToken cancellationToken = default)
        {
            logger.LogInformation("Sending message with Correlation ID {CorrelationId} as an internal response to a request.", correlationId);

            var props = new BasicProperties();
            props.DeliveryMode = DeliveryModes.Persistent;
            props.CorrelationId = correlationId;
            await Send(model, model.GetType(), props, MessageTypeEnum.Message, replyTo, cancellationToken);
        }

        public async Task SendEventAsync<TEvent>(TEvent model) where TEvent : class
        {
            await SendEventAsync(model, null);
        }

        public async Task SendEventAsync<TEvent>(TEvent model, QsMessagingSendOptions? options) where TEvent : class
        {
            logger.LogInformation("Sending event");
            logger.LogDebug("{Type}", typeof(TEvent).FullName);

            var props = new BasicProperties();
            props.DeliveryMode = DeliveryModes.Transient;

            await Send(model, typeof(TEvent), props, MessageTypeEnum.Event, sendOptions: options);
        }

        public async Task<TResponse> SendRequest<TRequest, TResponse>(TRequest model, CancellationToken cancellationToken = default)
            where TRequest : class
            where TResponse : class
        {
            logger.LogInformation("Sending request");

            var props = new BasicProperties();
            props.DeliveryMode = DeliveryModes.Persistent;
            props.CorrelationId = Guid.NewGuid().ToString();

            var correlationId = props.CorrelationId;

            logger.LogDebug("{CorrelationId}:{Type}", correlationId, typeof(TRequest).FullName);

            var responseAsync = requestResponseMessageStore.AddRequestMessageAsync(correlationId, model, cancellationToken);

            try
            {
                var (handlerRecord, isNew) = handlerService.AddRRResponseHandler<TResponse>();
                if (isNew)
                {
                    await subscriber.Value.SubscribeHandlerAsync(handlerRecord, cancellationToken);
                }

                var channelPurpose = HardConfiguration.GetChannelPurpose(handlerRecord.supportedInterfacesType);
                var exchangePurpose = HardConfiguration.GetExchangePurpose(handlerRecord.supportedInterfacesType);
  /*          string exchangeName = await RqChannelPurposeSynchronization.RunExclusiveAsync(
                channelPurpose,
                async () =>
                {
                    var connection = await connectionService.GetOrCreateConnectionAsync(cancellationToken);
                    var channel = await channelService.GetOrCreateChannelAsync(connection, channelPurpose, cancellationToken);
                    return await queuesService.GetOrCreateExchangeAsync(channel, typeof(TResponse), exchangePurpose);
                },
                cancellationToken);
*/
                var connection = await connectionService.GetOrCreateConnectionAsync(cancellationToken);
                var channel = await channelService.GetOrCreateChannelAsync(channelPurpose, cancellationToken);
                var exchangeName = await queuesService.GetOrCreateExchangeAsync(channel, typeof(TResponse), exchangePurpose, cancellationToken);

                props.ReplyTo = exchangeName;

                await Send(model, typeof(TRequest), props, MessageTypeEnum.Message, true, cancellationToken);

                await responseAsync;

                logger.LogDebug("Get response message: {CorrelationId}", correlationId);

                return requestResponseMessageStore.GetRespondedMessage<TResponse>(correlationId);
            }
            finally
            {
                requestResponseMessageStore.RemoveMessage(correlationId);
            }

        }

        //TODO: join two Send methods into one with optional exchangeName parameter. If exchangeName is null, get or create exchange as before, if not null - use it
        private async Task Send(
            object model,
            Type type,
            BasicProperties props,
            MessageTypeEnum messageType,
            bool isLiveTime = false,
            CancellationToken cancellationToken = default,
            QsMessagingSendOptions? sendOptions = null)
        {
            if (model == null)
                throw new ArgumentNullException(nameof(model), "You can not send NULL data. You model is null");

            ApplySerializationMetadata(props, type);
            var body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
                model,
                SerializationMetadata.GetJsonSerializerOptions(configuration)));
            var channelPurpose = messageType == MessageTypeEnum.Message ? RqChannelPurpose.MessagePublish : RqChannelPurpose.EventPublish;

            var connection = await connectionService.GetOrCreateConnectionAsync(cancellationToken);
            var channel = await channelService.GetOrCreateChannelAsync(channelPurpose, cancellationToken);
            var exchangeName = await queuesService.GetOrCreateExchangeAsync(
                channel,
                type,
                messageType == MessageTypeEnum.Message && !isLiveTime ? RqExchangePurpose.Permanent : RqExchangePurpose.Temporary,
                cancellationToken);


            var published = await PublishAsync(channel, exchangeName, props, body, type, messageType, !isLiveTime, sendOptions, cancellationToken);
            if (!published)
            {
                return;
            }

            logger.LogInformation("Message has been published");
            logger.LogDebug("{type}", type.FullName);
        }

        private async Task Send(
            object model,
            Type type,
            BasicProperties props,
            MessageTypeEnum messageType,
            string exchangeName,
            CancellationToken cancellationToken = default)
        {
            if (model == null)
                throw new ArgumentNullException(nameof(model), "You can not send NULL data. You model is null");

            ApplySerializationMetadata(props, type);
            var body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
                model,
                SerializationMetadata.GetJsonSerializerOptions(configuration)));
            var channelPurpose = messageType == MessageTypeEnum.Message ? RqChannelPurpose.MessagePublish : RqChannelPurpose.EventPublish;

            var connection = await connectionService.GetOrCreateConnectionAsync(cancellationToken);
            var channel = await channelService.GetOrCreateChannelAsync(channelPurpose, cancellationToken);

            var published = await PublishAsync(channel, exchangeName, props, body, type, messageType, false, null, cancellationToken);
            if (!published)
            {
                return;
            }

            logger.LogInformation("Message has been published");
            logger.LogDebug("{type}", type.FullName);
        }

        private async Task<bool> PublishAsync(
            IChannel channel,
            string exchangeName,
            BasicProperties props,
            ReadOnlyMemory<byte> body,
            Type type,
            MessageTypeEnum messageType,
            bool swallowMissingReceiver,
            QsMessagingSendOptions? sendOptions,
            CancellationToken cancellationToken)
        {
            if (!swallowMissingReceiver)
            {
                await PublishRawAsync(channel, exchangeName, props, body, messageType, sendOptions, cancellationToken);
                return true;
            }

            var resilience = configuration.Resilience;

            try
            {
                if (resilience.MaxRetryAttempts == 0)
                {
                    await PublishRawAsync(channel, exchangeName, props, body, messageType, sendOptions, cancellationToken);
                }
                else
                {
                    var retryPipeline = new ResiliencePipelineBuilder()
                        .AddRetry(new RetryStrategyOptions
                        {
                            MaxRetryAttempts = resilience.MaxRetryAttempts,
                            Delay = resilience.Delay,
                            BackoffType = resilience.BackoffType,
                            UseJitter = resilience.UseJitter,
                            ShouldHandle = args =>
                            {
                                return ValueTask.FromResult(args.Outcome.Exception is PublishException { IsReturn: true });
                            }
                        })
                        .Build();

                    await retryPipeline.ExecuteAsync(
                        async token => await PublishRawAsync(channel, exchangeName, props, body, messageType, sendOptions, token),
                        cancellationToken);
                }

                return true;
            }
            catch (PublishException ex) when (ex.IsReturn)
            {
                logger.LogWarning(
                    ex,
                    "RabbitMQ returned message {MessageType} from exchange {ExchangeName} after {RetryAttempts} retry attempts. The message was not published.",
                    type.FullName,
                    exchangeName,
                    resilience.MaxRetryAttempts);

                return false;
            }
        }

        private void ApplySerializationMetadata(BasicProperties props, Type contractType)
        {
            props.ContentType = SerializationMetadata.GetContentType(configuration);
            props.ContentEncoding = SerializationMetadata.GetContentEncoding(configuration);
            props.Type = contractType.FullName;
            props.Headers ??= new Dictionary<string, object?>();
            props.Headers[SerializationMetadata.ContractVersionHeader] = SerializationMetadata.GetContractVersion(configuration);
            props.Headers[SerializationMetadata.ContractTypeHeader] = contractType.FullName;
        }

        private static async ValueTask PublishRawAsync(
            IChannel channel,
            string exchangeName,
            BasicProperties props,
            ReadOnlyMemory<byte> body,
            MessageTypeEnum messageType,
            QsMessagingSendOptions? sendOptions,
            CancellationToken cancellationToken)
        {
            if (sendOptions?.HasDelay == true)
            {
                await PublishDelayedRawAsync(channel, exchangeName, props, body, sendOptions, cancellationToken);
                return;
            }

            await RqChannelExecutor.ExecuteAsync(
                channel,
                async token => await channel.BasicPublishAsync(
                        exchange: exchangeName,
                        routingKey: string.Empty,
                        mandatory: messageType == MessageTypeEnum.Message,
                        body: body,
                        basicProperties: props,
                        cancellationToken: token),
                cancellationToken);
        }

        private static async ValueTask PublishDelayedRawAsync(
            IChannel channel,
            string targetExchangeName,
            BasicProperties props,
            ReadOnlyMemory<byte> body,
            QsMessagingSendOptions sendOptions,
            CancellationToken cancellationToken)
        {
            var delayMilliseconds = GetRabbitMqDelayMilliseconds(sendOptions.Delay!.Value);
            var delayQueueName = GetDelayQueueName(targetExchangeName, delayMilliseconds);
            var arguments = new Dictionary<string, object?>
            {
                ["x-message-ttl"] = delayMilliseconds,
                ["x-dead-letter-exchange"] = targetExchangeName,
                ["x-dead-letter-routing-key"] = string.Empty
            };

            var expiresMilliseconds = GetDelayQueueExpiresMilliseconds(delayMilliseconds);
            if (expiresMilliseconds is not null)
            {
                arguments["x-expires"] = expiresMilliseconds.Value;
            }

            await RqChannelExecutor.ExecuteAsync(
                channel,
                async token =>
                {
                    await channel.QueueDeclareAsync(
                        queue: delayQueueName,
                        durable: true,
                        exclusive: false,
                        autoDelete: false,
                        arguments: arguments,
                        cancellationToken: token);

                    await channel.BasicPublishAsync(
                        exchange: string.Empty,
                        routingKey: delayQueueName,
                        mandatory: true,
                        body: body,
                        basicProperties: props,
                        cancellationToken: token);
                },
                cancellationToken);
        }

        private static int GetRabbitMqDelayMilliseconds(TimeSpan delay)
        {
            if (delay < TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(delay), "Delay can not be negative.");
            }

            var milliseconds = (long)Math.Ceiling(delay.TotalMilliseconds);
            if (milliseconds == 0)
            {
                return 1;
            }

            if (milliseconds > int.MaxValue)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(delay),
                    delay,
                    $"RabbitMQ delay can not exceed {TimeSpan.FromMilliseconds(int.MaxValue)}.");
            }

            return (int)milliseconds;
        }

        private static int? GetDelayQueueExpiresMilliseconds(int delayMilliseconds)
        {
            const int CleanupGraceMilliseconds = 60_000;

            if (delayMilliseconds > int.MaxValue - CleanupGraceMilliseconds)
            {
                return null;
            }

            return delayMilliseconds + CleanupGraceMilliseconds;
        }

        private static string GetDelayQueueName(string targetExchangeName, int delayMilliseconds)
        {
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(targetExchangeName)))
                .ToLowerInvariant()[..16];
            return $"Qs:delay:{hash}:{delayMilliseconds}";
        }
    }
}
