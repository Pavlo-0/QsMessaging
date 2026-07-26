using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Logging;
using QsMessaging.AzureServiceBus.Models.Enums;
using QsMessaging.AzureServiceBus.Services.Interfaces;
using QsMessaging.Public;
using QsMessaging.RabbitMq.Interfaces;
using QsMessaging.Shared;
using QsMessaging.Shared.Interface;
using QsMessaging.Shared.Models.Enums;
using QsMessaging.Shared.Services.Interfaces;
using Polly;
using Polly.Retry;
using System.Collections.Concurrent;
using System.Text.Json;

namespace QsMessaging.AzureServiceBus
{
    internal class AsbSender(
        ILogger<AsbSender> logger,
        IAsbConnectionService connectionService,
        IAsbTopicService topicService,
        IAsbQueueService queueService,
        IQsMessagingConfiguration configuration,
        IHandlerService handlerService,
        Lazy<ISubscriber> subscriber,
        IRequestResponseMessageStore requestResponseMessageStore) : ISender
    {
        private readonly ConcurrentDictionary<string, ServiceBusSender> senders = new();

        public async Task SendMessageAsync<TMessage>(TMessage model) where TMessage : class
        {
            await SendMessageAsync(model, null);
        }

        public async Task SendMessageAsync<TMessage>(TMessage model, QsMessagingSendOptions? options) where TMessage : class
        {
            var messageType = typeof(TMessage);
            var topicName = await topicService.GetOrCreateTopicAsync(messageType);
            var message = CreateMessage(model, messageType, MessageTypeEnum.Message, sendOptions: options);
            if (await SendToEntityAsync(
                    topicName,
                    message,
                    messageType,
                    token => RecreateTopicAsync(topicName, messageType, token)))
            {
                logger.LogInformation("Message has been published to Azure Service Bus topic {TopicName}", topicName);
            }
        }

        public async Task SendEventAsync<TEvent>(TEvent model) where TEvent : class
        {
            await SendEventAsync(model, null);
        }

        public async Task SendEventAsync<TEvent>(TEvent model, QsMessagingSendOptions? options) where TEvent : class
        {
            var eventType = typeof(TEvent);
            var topicName = await topicService.GetOrCreateTopicAsync(eventType);
            await SendToEntityRawWithRecoveryAsync(
                topicName,
                CreateMessage(model, eventType, MessageTypeEnum.Event, sendOptions: options),
                token => RecreateTopicAsync(topicName, eventType, token));
            logger.LogInformation("Event has been published to Azure Service Bus topic {TopicName}", topicName);
        }

        public async Task<TResponse> SendRequest<TRequest, TResponse>(TRequest model, CancellationToken cancellationToken)
            where TRequest : class
            where TResponse : class
        {
            var correlationId = Guid.NewGuid().ToString("N");
            var waitForResponse = requestResponseMessageStore.AddRequestMessageAsync(correlationId, model, cancellationToken);

            try
            {
                var (responseHandlerRecord, isNew) = handlerService.AddRRResponseHandler<TResponse>();
                if (isNew)
                {
                    await subscriber.Value.SubscribeHandlerAsync(responseHandlerRecord, cancellationToken);
                }

                //TODO: reconsidering  queue purpose type
                var requestType = typeof(TRequest);
                var responseType = typeof(TResponse);
                var requestQueueName = await queueService.GetOrCreateQueueAsync(requestType, AsbQueuePurpose.Request, cancellationToken);
                var responseQueueName = await queueService.GetOrCreateQueueAsync(responseType, AsbQueuePurpose.Response, cancellationToken);

                var requestMessage = CreateMessage(model, requestType, MessageTypeEnum.Message, correlationId, responseQueueName);
                await SendToEntityRawWithRecoveryAsync(
                    requestQueueName,
                    requestMessage,
                    token => RecreateQueueAsync(requestQueueName, requestType, AsbQueuePurpose.Request, token),
                    cancellationToken);

                await waitForResponse;

                return requestResponseMessageStore.GetRespondedMessage<TResponse>(correlationId);
            }
            finally
            {
                requestResponseMessageStore.RemoveMessage(correlationId);
            }
        }

        public async Task SendMessageCorrelatedAsync(
            object model,
            string correlationId,
            string replyTo,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(replyTo))
            {
                logger.LogWarning("ReplyTo queue is empty, so the Azure Service Bus response cannot be sent.");
                return;
            }

            try
            {
                await SendToEntityRawAsync(replyTo, CreateMessage(model, model.GetType(), MessageTypeEnum.Message, correlationId) , cancellationToken);
            }
            catch (ServiceBusException ex) when (ex.Reason == ServiceBusFailureReason.MessagingEntityNotFound)
            {
                //TODO: Make exception. Maybe should be called error handler.
                logger.LogInformation(
                    "Azure Service Bus reply destination {ReplyToQueue} no longer exists. The response with correlation {CorrelationId} was ignored.",
                    replyTo,
                    correlationId);
            }
        }

        private async Task<bool> SendToEntityAsync(
            string queueOrTopicName,
            ServiceBusMessage message,
            Type contractType,
            Func<CancellationToken, Task>? recoverMissingEntityAsync = null,
            CancellationToken cancellationToken = default)
        {
            var resilience = configuration.Resilience;

            try
            {
                if (resilience.MaxRetryAttempts == 0)
                {
                    await SendToEntityRawAsync(queueOrTopicName, message, cancellationToken);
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
                                return ValueTask.FromResult(
                                    args.Outcome.Exception is ServiceBusException
                                    {
                                        Reason: ServiceBusFailureReason.MessagingEntityNotFound
                                    });
                            }
                        })
                        .Build();

                    await retryPipeline.ExecuteAsync(
                        async token => await SendToEntityRawAsync(queueOrTopicName, message, token),
                        cancellationToken);
                }

                return true;
            }
            catch (ServiceBusException ex) when (ex.Reason == ServiceBusFailureReason.MessagingEntityNotFound)
            {
                var exceptionToLog = ex;
                if (recoverMissingEntityAsync is not null)
                {
                    RemoveSender(queueOrTopicName);
                    try
                    {
                        await recoverMissingEntityAsync(cancellationToken);
                        await SendToEntityRawAsync(queueOrTopicName, message, cancellationToken);
                        return true;
                    }
                    catch (ServiceBusException retryException) when (retryException.Reason == ServiceBusFailureReason.MessagingEntityNotFound)
                    {
                        exceptionToLog = retryException;
                    }
                }

                logger.LogWarning(
                    exceptionToLog,
                    "Azure Service Bus destination {EntityName} for message {MessageType} was not found after {RetryAttempts} retry attempts. The message was not published.",
                    queueOrTopicName,
                    contractType.FullName,
                    resilience.MaxRetryAttempts);

                return false;
            }
        }

        private async Task SendToEntityRawWithRecoveryAsync(
            string queueOrTopicName,
            ServiceBusMessage message,
            Func<CancellationToken, Task> recoverMissingEntityAsync,
            CancellationToken cancellationToken = default)
        {
            try
            {
                await SendToEntityRawAsync(queueOrTopicName, message, cancellationToken);
            }
            catch (ServiceBusException ex) when (ex.Reason == ServiceBusFailureReason.MessagingEntityNotFound)
            {
                RemoveSender(queueOrTopicName);
                await recoverMissingEntityAsync(cancellationToken);
                await SendToEntityRawAsync(queueOrTopicName, message, cancellationToken);
            }
        }

        private async Task SendToEntityRawAsync(string queueOrTopicName, ServiceBusMessage message, CancellationToken cancellationToken = default)
        {
            var client = await connectionService.GetOrCreateConnectionAsync(cancellationToken);
            var sender = senders.GetOrAdd(queueOrTopicName, client.CreateSender);
            await sender.SendMessageAsync(message, cancellationToken);
        }

        private async Task RecreateTopicAsync(string topicName, Type contractType, CancellationToken cancellationToken)
        {
            topicService.InvalidateTopic(topicName);
            await topicService.GetOrCreateTopicAsync(contractType, cancellationToken);
        }

        private async Task RecreateQueueAsync(string queueName, Type contractType, AsbQueuePurpose queuePurpose, CancellationToken cancellationToken)
        {
            queueService.InvalidateQueue(queueName);
            await queueService.GetOrCreateQueueAsync(contractType, queuePurpose, cancellationToken);
        }

        private void RemoveSender(string queueOrTopicName)
        {
            senders.TryRemove(queueOrTopicName, out _);
        }

        private ServiceBusMessage CreateMessage(
            object model,
            Type contractType,
            MessageTypeEnum messageType,
            string? correlationId = null,
            string? replyTo = null,
            QsMessagingSendOptions? sendOptions = null)
        {
            var message = new ServiceBusMessage(BinaryData.FromString(JsonSerializer.Serialize(
                model,
                SerializationMetadata.GetJsonSerializerOptions(configuration))))
            {
                ContentType = SerializationMetadata.GetContentType(configuration),
                Subject = contractType.FullName, //TODO: Can be type of message for queue topic event or message and etc
                TimeToLive = messageType == MessageTypeEnum.Message ? TimeSpan.FromDays(14) : TimeSpan.FromSeconds(60),
                CorrelationId = correlationId,
                ReplyTo = replyTo
            };

            if (sendOptions?.HasDelay == true)
            {
                message.ScheduledEnqueueTime = DateTimeOffset.UtcNow.Add(sendOptions.Delay!.Value);
            }

            message.ApplicationProperties[SerializationMetadata.ContractVersionHeader] = SerializationMetadata.GetContractVersion(configuration);
            message.ApplicationProperties[SerializationMetadata.ContractTypeHeader] = contractType.FullName;
            message.ApplicationProperties[SerializationMetadata.ContentEncodingHeader] = SerializationMetadata.GetContentEncoding(configuration);

            return message;
        }
    }
}
