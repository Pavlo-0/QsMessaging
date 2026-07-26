using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using IntegrationTestV2.Contracts;
using Microsoft.Extensions.Configuration;
using QsMessaging.Public;
using RabbitMQ.Client;

namespace IntegrationTestV2.Common;

public interface ITransportAdministration
{
    QsMessagingTransport Transport { get; }

    Task PrepareScenarioAsync(CleanupScenarioDefinition scenario, CancellationToken cancellationToken = default);

    Task CreateDirectEntitiesAsync(CleanupScenarioDefinition scenario, CancellationToken cancellationToken = default);

    Task CreateManagedEntitiesDirectlyAsync(CleanupScenarioDefinition scenario, CancellationToken cancellationToken = default);

    Task<TransportSnapshot> CaptureAsync(CancellationToken cancellationToken = default);
}

public static class CleanupScenarioCatalog
{
    public static CleanupScenarioDefinition CleanUpTransportation { get; } = new(
        "cleanup-transportation",
        typeof(CleanUpTransportMessage),
        typeof(CleanUpTransportEvent),
        typeof(CleanUpTransportRequest),
        typeof(CleanUpTransportResponse));

    public static CleanupScenarioDefinition FullCleanUpTransportation { get; } = new(
        "full-cleanup-transportation",
        typeof(FullCleanUpTransportMessage),
        typeof(FullCleanUpTransportEvent),
        typeof(FullCleanUpTransportRequest),
        typeof(FullCleanUpTransportResponse));
}

public sealed record CleanupScenarioDefinition(
    string ScenarioKey,
    Type MessageContractType,
    Type EventContractType,
    Type RequestContractType,
    Type ResponseContractType)
{
    public string RabbitDirectQueueName => $"Qs:IntegrationTestV2:{ScenarioKey}:direct-queue";

    public string RabbitDirectExchangeName => $"Qs:IntegrationTestV2:{ScenarioKey}:direct-exchange";

    public string AzureDirectQueueName => $"Qs-IntegrationTestV2-{ScenarioKey}-direct-queue";

    public string AzureDirectTopicName => $"Qs-IntegrationTestV2-{ScenarioKey}-direct-topic";

    public string AzureDirectSubscriptionName => $"Qs_IntegrationTestV2_{ScenarioKey}_direct_subscription";
}

public sealed record TransportSnapshot(
    IReadOnlyCollection<string> QueueNames,
    IReadOnlyCollection<string> ExchangeNames,
    IReadOnlyCollection<string> TopicNames,
    IReadOnlyDictionary<string, IReadOnlyCollection<string>> SubscriptionsByTopic)
{
    public bool HasQueue(string queueName) => QueueNames.Contains(queueName, StringComparer.Ordinal);

    public bool AnyQueue(Func<string, bool> predicate) => QueueNames.Any(predicate);

    public bool HasExchange(string exchangeName) => ExchangeNames.Contains(exchangeName, StringComparer.Ordinal);

    public bool AnyExchange(Func<string, bool> predicate) => ExchangeNames.Any(predicate);

    public bool HasTopic(string topicName) => TopicNames.Contains(topicName, StringComparer.Ordinal);

    public bool HasSubscription(string topicName, string subscriptionName)
    {
        return SubscriptionsByTopic.TryGetValue(topicName, out var subscriptions)
            && subscriptions.Contains(subscriptionName, StringComparer.Ordinal);
    }

    public bool AnySubscription(string topicName, Func<string, bool> predicate)
    {
        return SubscriptionsByTopic.TryGetValue(topicName, out var subscriptions)
            && subscriptions.Any(predicate);
    }
}

public static class CleanupAssertions
{
    public static bool HasCreatedState(TransportSnapshot snapshot, QsMessagingTransport transport, CleanupScenarioDefinition scenario)
    {
        return transport switch
        {
            QsMessagingTransport.RabbitMq => HasRabbitManagedEntities(snapshot, scenario) && HasRabbitDirectEntities(snapshot, scenario),
            QsMessagingTransport.AzureServiceBus => HasAzureManagedEntities(snapshot, scenario) && HasAzureDirectEntities(snapshot, scenario),
            _ => throw new NotSupportedException($"Transport {transport} is not supported.")
        };
    }

    public static bool HasExpectedStateAfterCleanUp(TransportSnapshot snapshot, QsMessagingTransport transport, CleanupScenarioDefinition scenario)
    {
        return transport switch
        {
            QsMessagingTransport.RabbitMq => !HasRabbitManagedEntities(snapshot, scenario) && HasRabbitDirectEntities(snapshot, scenario),
            QsMessagingTransport.AzureServiceBus => !HasAzureManagedEntities(snapshot, scenario) && HasAzureDirectEntities(snapshot, scenario),
            _ => throw new NotSupportedException($"Transport {transport} is not supported.")
        };
    }

    public static bool HasExpectedStateAfterFullCleanUp(TransportSnapshot snapshot, QsMessagingTransport transport, CleanupScenarioDefinition scenario)
    {
        return transport switch
        {
            QsMessagingTransport.RabbitMq => !HasRabbitManagedEntities(snapshot, scenario) && !HasRabbitDirectEntities(snapshot, scenario),
            QsMessagingTransport.AzureServiceBus => !HasAzureManagedEntities(snapshot, scenario) && !HasAzureDirectEntities(snapshot, scenario),
            _ => throw new NotSupportedException($"Transport {transport} is not supported.")
        };
    }

    public static bool IsRabbitManagedQueue(string queueName, CleanupScenarioDefinition scenario)
    {
        return queueName == CleanupNaming.GetRabbitPermanentQueueName(scenario.MessageContractType)
            || queueName == CleanupNaming.GetRabbitSingleTemporaryQueueName(scenario.RequestContractType)
            || queueName.StartsWith(CleanupNaming.GetRabbitTypePrefix(scenario.EventContractType), StringComparison.Ordinal)
            || queueName.StartsWith(CleanupNaming.GetRabbitResponseQueuePrefix(scenario.ResponseContractType), StringComparison.Ordinal);
    }

    public static bool IsRabbitManagedExchange(string exchangeName, CleanupScenarioDefinition scenario)
    {
        return exchangeName == CleanupNaming.GetRabbitExchangeName(scenario.MessageContractType)
            || exchangeName == CleanupNaming.GetRabbitExchangeName(scenario.EventContractType)
            || exchangeName == CleanupNaming.GetRabbitExchangeName(scenario.RequestContractType)
            || exchangeName.StartsWith(CleanupNaming.GetRabbitResponseExchangePrefix(scenario.ResponseContractType), StringComparison.Ordinal);
    }

    public static bool IsAzureManagedQueue(string queueName, CleanupScenarioDefinition scenario)
    {
        return queueName == CleanupNaming.GetAzureRequestQueueName(scenario.RequestContractType)
            || CleanupNaming.IsAzureResponseQueueName(queueName, scenario.ResponseContractType);
    }

    public static bool IsAzureManagedTopic(string topicName, CleanupScenarioDefinition scenario)
    {
        return topicName == CleanupNaming.GetAzureTopicName(scenario.MessageContractType)
            || topicName == CleanupNaming.GetAzureTopicName(scenario.EventContractType);
    }

    private static bool HasRabbitManagedEntities(TransportSnapshot snapshot, CleanupScenarioDefinition scenario)
    {
        return snapshot.HasQueue(CleanupNaming.GetRabbitPermanentQueueName(scenario.MessageContractType))
            && snapshot.HasExchange(CleanupNaming.GetRabbitExchangeName(scenario.MessageContractType))
            && snapshot.AnyQueue(queueName => queueName.StartsWith(CleanupNaming.GetRabbitTypePrefix(scenario.EventContractType), StringComparison.Ordinal))
            && snapshot.HasExchange(CleanupNaming.GetRabbitExchangeName(scenario.EventContractType))
            && snapshot.HasQueue(CleanupNaming.GetRabbitSingleTemporaryQueueName(scenario.RequestContractType))
            && snapshot.HasExchange(CleanupNaming.GetRabbitExchangeName(scenario.RequestContractType));
    }

    private static bool HasRabbitDirectEntities(TransportSnapshot snapshot, CleanupScenarioDefinition scenario)
    {
        return snapshot.HasQueue(scenario.RabbitDirectQueueName)
            && snapshot.HasExchange(scenario.RabbitDirectExchangeName);
    }

    private static bool HasAzureManagedEntities(TransportSnapshot snapshot, CleanupScenarioDefinition scenario)
    {
        var messageTopicName = CleanupNaming.GetAzureTopicName(scenario.MessageContractType);
        var eventTopicName = CleanupNaming.GetAzureTopicName(scenario.EventContractType);

        return snapshot.HasTopic(messageTopicName)
            && snapshot.HasSubscription(messageTopicName, CleanupNaming.GetAzurePermanentSubscriptionName(scenario.MessageContractType))
            && snapshot.HasTopic(eventTopicName)
            && snapshot.AnySubscription(eventTopicName, CleanupNaming.IsAzureTemporarySubscriptionName)
            && snapshot.HasQueue(CleanupNaming.GetAzureRequestQueueName(scenario.RequestContractType));
    }

    private static bool HasAzureDirectEntities(TransportSnapshot snapshot, CleanupScenarioDefinition scenario)
    {
        return snapshot.HasQueue(scenario.AzureDirectQueueName)
            && snapshot.HasTopic(scenario.AzureDirectTopicName)
            && snapshot.HasSubscription(scenario.AzureDirectTopicName, scenario.AzureDirectSubscriptionName);
    }
}

public sealed class TransportAdministration(IConfiguration configuration) : ITransportAdministration
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly IntegrationTestV2MessagingSettings _settings = BindSettings(configuration);

    public QsMessagingTransport Transport => _settings.Transport;

    public Task PrepareScenarioAsync(CleanupScenarioDefinition scenario, CancellationToken cancellationToken = default)
    {
        return Transport switch
        {
            QsMessagingTransport.RabbitMq => PrepareRabbitScenarioAsync(scenario, cancellationToken),
            QsMessagingTransport.AzureServiceBus => PrepareAzureScenarioAsync(scenario, cancellationToken),
            _ => throw new NotSupportedException($"Transport {Transport} is not supported.")
        };
    }

    public Task CreateDirectEntitiesAsync(CleanupScenarioDefinition scenario, CancellationToken cancellationToken = default)
    {
        return Transport switch
        {
            QsMessagingTransport.RabbitMq => CreateRabbitDirectEntitiesAsync(scenario, cancellationToken),
            QsMessagingTransport.AzureServiceBus => CreateAzureDirectEntitiesAsync(scenario, cancellationToken),
            _ => throw new NotSupportedException($"Transport {Transport} is not supported.")
        };
    }

    public Task CreateManagedEntitiesDirectlyAsync(CleanupScenarioDefinition scenario, CancellationToken cancellationToken = default)
    {
        return Transport switch
        {
            QsMessagingTransport.RabbitMq => CreateRabbitManagedEntitiesDirectlyAsync(scenario, cancellationToken),
            QsMessagingTransport.AzureServiceBus => CreateAzureManagedEntitiesDirectlyAsync(scenario, cancellationToken),
            _ => throw new NotSupportedException($"Transport {Transport} is not supported.")
        };
    }

    public Task<TransportSnapshot> CaptureAsync(CancellationToken cancellationToken = default)
    {
        return Transport switch
        {
            QsMessagingTransport.RabbitMq => CaptureRabbitSnapshotAsync(cancellationToken),
            QsMessagingTransport.AzureServiceBus => CaptureAzureSnapshotAsync(cancellationToken),
            _ => throw new NotSupportedException($"Transport {Transport} is not supported.")
        };
    }

    private async Task PrepareRabbitScenarioAsync(CleanupScenarioDefinition scenario, CancellationToken cancellationToken)
    {
        var snapshot = await CaptureRabbitSnapshotAsync(cancellationToken);
        var queueNames = snapshot.QueueNames
            .Where(queueName => queueName == scenario.RabbitDirectQueueName || CleanupAssertions.IsRabbitManagedQueue(queueName, scenario))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var exchangeNames = snapshot.ExchangeNames
            .Where(exchangeName => queueNameSafe(exchangeName, scenario.RabbitDirectExchangeName) || CleanupAssertions.IsRabbitManagedExchange(exchangeName, scenario))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        foreach (var queueName in queueNames)
        {
            await DeleteRabbitQueueAsync(queueName, cancellationToken);
        }

        foreach (var exchangeName in exchangeNames)
        {
            await DeleteRabbitExchangeAsync(exchangeName, cancellationToken);
        }

        static bool queueNameSafe(string value, string expected) => string.Equals(value, expected, StringComparison.Ordinal);
    }

    private async Task PrepareAzureScenarioAsync(CleanupScenarioDefinition scenario, CancellationToken cancellationToken)
    {
        var client = CreateAzureAdministrationClient();
        var snapshot = await CaptureAzureSnapshotAsync(cancellationToken);

        foreach (var topicName in snapshot.TopicNames
                     .Where(topicName => topicName == scenario.AzureDirectTopicName || CleanupAssertions.IsAzureManagedTopic(topicName, scenario))
                     .Distinct(StringComparer.Ordinal))
        {
            await DeleteAzureTopicAsync(client, topicName, cancellationToken);
        }

        foreach (var queueName in snapshot.QueueNames
                     .Where(queueName => queueName == scenario.AzureDirectQueueName || CleanupAssertions.IsAzureManagedQueue(queueName, scenario))
                     .Distinct(StringComparer.Ordinal))
        {
            await DeleteAzureQueueAsync(client, queueName, cancellationToken);
        }
    }

    private async Task CreateRabbitDirectEntitiesAsync(CleanupScenarioDefinition scenario, CancellationToken cancellationToken)
    {
        await using var connection = await CreateRabbitConnectionAsync(cancellationToken);
        await using var channel = await connection.CreateChannelAsync(options: null, cancellationToken);

        await channel.ExchangeDeclareAsync(scenario.RabbitDirectExchangeName, ExchangeType.Fanout, durable: true, autoDelete: false, cancellationToken: cancellationToken);
        await channel.QueueDeclareAsync(scenario.RabbitDirectQueueName, durable: true, exclusive: false, autoDelete: false, cancellationToken: cancellationToken);
        await channel.QueueBindAsync(scenario.RabbitDirectQueueName, scenario.RabbitDirectExchangeName, string.Empty, cancellationToken: cancellationToken);
    }

    private async Task CreateRabbitManagedEntitiesDirectlyAsync(CleanupScenarioDefinition scenario, CancellationToken cancellationToken)
    {
        await using var connection = await CreateRabbitConnectionAsync(cancellationToken);
        await using var channel = await connection.CreateChannelAsync(options: null, cancellationToken);

        foreach (var exchangeName in new[]
                 {
                     CleanupNaming.GetRabbitExchangeName(scenario.MessageContractType),
                     CleanupNaming.GetRabbitExchangeName(scenario.EventContractType),
                     CleanupNaming.GetRabbitExchangeName(scenario.RequestContractType)
                 })
        {
            await channel.ExchangeDeclareAsync(exchangeName, ExchangeType.Fanout, durable: true, autoDelete: false, cancellationToken: cancellationToken);
        }

        await channel.QueueDeclareAsync(CleanupNaming.GetRabbitPermanentQueueName(scenario.MessageContractType), durable: true, exclusive: false, autoDelete: false, cancellationToken: cancellationToken);
        await channel.QueueBindAsync(CleanupNaming.GetRabbitPermanentQueueName(scenario.MessageContractType), CleanupNaming.GetRabbitExchangeName(scenario.MessageContractType), string.Empty, cancellationToken: cancellationToken);

        var eventQueueName = CleanupNaming.GetRabbitTypePrefix(scenario.EventContractType) + "direct-temporary";
        await channel.QueueDeclareAsync(eventQueueName, durable: false, exclusive: false, autoDelete: true, cancellationToken: cancellationToken);
        await channel.QueueBindAsync(eventQueueName, CleanupNaming.GetRabbitExchangeName(scenario.EventContractType), string.Empty, cancellationToken: cancellationToken);

        await channel.QueueDeclareAsync(CleanupNaming.GetRabbitSingleTemporaryQueueName(scenario.RequestContractType), durable: true, exclusive: false, autoDelete: true, cancellationToken: cancellationToken);
        await channel.QueueBindAsync(CleanupNaming.GetRabbitSingleTemporaryQueueName(scenario.RequestContractType), CleanupNaming.GetRabbitExchangeName(scenario.RequestContractType), string.Empty, cancellationToken: cancellationToken);
    }

    private async Task CreateAzureDirectEntitiesAsync(CleanupScenarioDefinition scenario, CancellationToken cancellationToken)
    {
        var client = CreateAzureAdministrationClient();

        if (!await client.QueueExistsAsync(scenario.AzureDirectQueueName, cancellationToken))
        {
            await client.CreateQueueAsync(new CreateQueueOptions(scenario.AzureDirectQueueName), cancellationToken);
        }

        if (!await client.TopicExistsAsync(scenario.AzureDirectTopicName, cancellationToken))
        {
            await client.CreateTopicAsync(new CreateTopicOptions(scenario.AzureDirectTopicName), cancellationToken);
        }

        if (!await client.SubscriptionExistsAsync(scenario.AzureDirectTopicName, scenario.AzureDirectSubscriptionName, cancellationToken))
        {
            await client.CreateSubscriptionAsync(
                new CreateSubscriptionOptions(scenario.AzureDirectTopicName, scenario.AzureDirectSubscriptionName),
                cancellationToken);
        }
    }

    private async Task CreateAzureManagedEntitiesDirectlyAsync(CleanupScenarioDefinition scenario, CancellationToken cancellationToken)
    {
        var client = CreateAzureAdministrationClient();
        var messageTopicName = CleanupNaming.GetAzureTopicName(scenario.MessageContractType);
        var eventTopicName = CleanupNaming.GetAzureTopicName(scenario.EventContractType);
        var requestQueueName = CleanupNaming.GetAzureRequestQueueName(scenario.RequestContractType);

        if (!await client.TopicExistsAsync(messageTopicName, cancellationToken))
        {
            await client.CreateTopicAsync(new CreateTopicOptions(messageTopicName), cancellationToken);
        }

        var messageSubscriptionName = CleanupNaming.GetAzurePermanentSubscriptionName(scenario.MessageContractType);
        if (!await client.SubscriptionExistsAsync(messageTopicName, messageSubscriptionName, cancellationToken))
        {
            await client.CreateSubscriptionAsync(new CreateSubscriptionOptions(messageTopicName, messageSubscriptionName), cancellationToken);
        }

        if (!await client.TopicExistsAsync(eventTopicName, cancellationToken))
        {
            await client.CreateTopicAsync(new CreateTopicOptions(eventTopicName), cancellationToken);
        }

        var eventSubscriptionName = "Qs_T_IntegrationTestV2_direct_temporary";
        if (!await client.SubscriptionExistsAsync(eventTopicName, eventSubscriptionName, cancellationToken))
        {
            await client.CreateSubscriptionAsync(new CreateSubscriptionOptions(eventTopicName, eventSubscriptionName), cancellationToken);
        }

        if (!await client.QueueExistsAsync(requestQueueName, cancellationToken))
        {
            await client.CreateQueueAsync(new CreateQueueOptions(requestQueueName), cancellationToken);
        }
    }

    private async Task<TransportSnapshot> CaptureRabbitSnapshotAsync(CancellationToken cancellationToken)
    {
        var queueNames = await GetRabbitEntityNamesAsync($"api/queues/{GetEncodedRabbitVirtualHost()}?columns=name&disable_stats=true", cancellationToken);
        var exchangeNames = await GetRabbitEntityNamesAsync($"api/exchanges/{GetEncodedRabbitVirtualHost()}?columns=name&disable_stats=true", cancellationToken);

        return new TransportSnapshot(queueNames, exchangeNames, Array.Empty<string>(), new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal));
    }

    private async Task<TransportSnapshot> CaptureAzureSnapshotAsync(CancellationToken cancellationToken)
    {
        var client = CreateAzureAdministrationClient();
        var queueNames = new List<string>();
        var topicNames = new List<string>();
        var subscriptionsByTopic = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal);

        await foreach (var queue in client.GetQueuesAsync(cancellationToken))
        {
            queueNames.Add(queue.Name);
        }

        await foreach (var topic in client.GetTopicsAsync(cancellationToken))
        {
            topicNames.Add(topic.Name);
            var subscriptions = new List<string>();
            await foreach (var subscription in client.GetSubscriptionsAsync(topic.Name, cancellationToken))
            {
                subscriptions.Add(subscription.SubscriptionName);
            }

            subscriptionsByTopic[topic.Name] = subscriptions;
        }

        return new TransportSnapshot(queueNames, Array.Empty<string>(), topicNames, subscriptionsByTopic);
    }

    private async Task<IReadOnlyCollection<string>> GetRabbitEntityNamesAsync(string relativeUrl, CancellationToken cancellationToken)
    {
        using var client = CreateRabbitManagementClient();
        using var response = await client.GetAsync(relativeUrl, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"RabbitMQ management API request to '{relativeUrl}' failed with status code {(int)response.StatusCode}.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var entities = await JsonSerializer.DeserializeAsync<List<RabbitManagementEntity>>(stream, JsonOptions, cancellationToken)
            ?? new List<RabbitManagementEntity>();

        return entities
            .Select(entity => entity.Name)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    private async Task DeleteRabbitQueueAsync(string queueName, CancellationToken cancellationToken)
    {
        using var client = CreateRabbitManagementClient();
        using var response = await client.DeleteAsync($"api/queues/{GetEncodedRabbitVirtualHost()}/{Uri.EscapeDataString(queueName)}", cancellationToken);

        if (response.StatusCode != HttpStatusCode.NotFound && !response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"RabbitMQ management API failed to delete queue '{queueName}' with status code {(int)response.StatusCode}.");
        }
    }

    private async Task DeleteRabbitExchangeAsync(string exchangeName, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(exchangeName) || exchangeName.StartsWith("amq.", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        using var client = CreateRabbitManagementClient();
        using var response = await client.DeleteAsync($"api/exchanges/{GetEncodedRabbitVirtualHost()}/{Uri.EscapeDataString(exchangeName)}", cancellationToken);

        if (response.StatusCode != HttpStatusCode.NotFound && !response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"RabbitMQ management API failed to delete exchange '{exchangeName}' with status code {(int)response.StatusCode}.");
        }
    }

    private static async Task DeleteAzureTopicAsync(ServiceBusAdministrationClient client, string topicName, CancellationToken cancellationToken)
    {
        try
        {
            await client.DeleteTopicAsync(topicName, cancellationToken);
        }
        catch (ServiceBusException ex) when (ex.Reason == ServiceBusFailureReason.MessagingEntityNotFound)
        {
        }
    }

    private static async Task DeleteAzureQueueAsync(ServiceBusAdministrationClient client, string queueName, CancellationToken cancellationToken)
    {
        try
        {
            await client.DeleteQueueAsync(queueName, cancellationToken);
        }
        catch (ServiceBusException ex) when (ex.Reason == ServiceBusFailureReason.MessagingEntityNotFound)
        {
        }
    }

    private async Task<IConnection> CreateRabbitConnectionAsync(CancellationToken cancellationToken)
    {
        var factory = new ConnectionFactory
        {
            HostName = _settings.RabbitMQ.Host,
            UserName = _settings.RabbitMQ.UserName,
            Password = _settings.RabbitMQ.Password,
            Port = _settings.RabbitMQ.Port,
            VirtualHost = _settings.RabbitMQ.VirtualHost
        };

        return await factory.CreateConnectionAsync("integration-test-v2-cleanup", cancellationToken);
    }

    private HttpClient CreateRabbitManagementClient()
    {
        var client = new HttpClient
        {
            BaseAddress = BuildRabbitManagementBaseAddress()
        };

        var userName = string.IsNullOrWhiteSpace(_settings.RabbitMQ.ManagementUserName)
            ? _settings.RabbitMQ.UserName
            : _settings.RabbitMQ.ManagementUserName;
        var password = string.IsNullOrWhiteSpace(_settings.RabbitMQ.ManagementPassword)
            ? _settings.RabbitMQ.Password
            : _settings.RabbitMQ.ManagementPassword;
        var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{userName}:{password}"));

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", credentials);
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }

    private Uri BuildRabbitManagementBaseAddress()
    {
        if (!string.IsNullOrWhiteSpace(_settings.RabbitMQ.ManagementApiBaseAddress))
        {
            var url = _settings.RabbitMQ.ManagementApiBaseAddress!;
            return new Uri(url.EndsWith("/", StringComparison.Ordinal) ? url : url + "/", UriKind.Absolute);
        }

        return new UriBuilder(_settings.RabbitMQ.ManagementScheme, _settings.RabbitMQ.Host, _settings.RabbitMQ.ManagementPort)
        {
            Path = "/"
        }.Uri;
    }

    private string GetEncodedRabbitVirtualHost()
    {
        return Uri.EscapeDataString(_settings.RabbitMQ.VirtualHost);
    }

    private ServiceBusAdministrationClient CreateAzureAdministrationClient()
    {
        return new ServiceBusAdministrationClient(GetAzureAdministrationConnectionString());
    }

    private string GetAzureAdministrationConnectionString()
    {
        if (!string.IsNullOrWhiteSpace(_settings.AzureServiceBus.AdministrationConnectionString))
        {
            return ApplyAzureEndpointPortIfNeeded(_settings.AzureServiceBus.AdministrationConnectionString!, _settings.AzureServiceBus.EmulatorManagementPort, overwriteExplicitPort: false);
        }

        return ApplyAzureEndpointPortIfNeeded(_settings.AzureServiceBus.ConnectionString, _settings.AzureServiceBus.EmulatorManagementPort, overwriteExplicitPort: true);
    }

    private static string ApplyAzureEndpointPortIfNeeded(string connectionString, int port, bool overwriteExplicitPort)
    {
        if (!connectionString.Contains("UseDevelopmentEmulator=true", StringComparison.OrdinalIgnoreCase))
        {
            return connectionString;
        }

        var segments = connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();
        for (var index = 0; index < segments.Count; index++)
        {
            if (!segments[index].StartsWith("Endpoint=", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var endpointValue = segments[index]["Endpoint=".Length..];
            var endpointUri = new Uri(endpointValue);
            if (!overwriteExplicitPort && endpointUri.IsDefaultPort is false)
            {
                return connectionString;
            }

            var builder = new UriBuilder(endpointUri)
            {
                Port = port
            };

            segments[index] = "Endpoint=" + builder.Uri.GetLeftPart(UriPartial.Authority).TrimEnd('/');
            return string.Join(';', segments) + ";";
        }

        return connectionString;
    }

    private static IntegrationTestV2MessagingSettings BindSettings(IConfiguration configuration)
    {
        var settings = new IntegrationTestV2MessagingSettings();
        configuration.GetSection("QsMessaging").Bind(settings);
        return settings;
    }

    private sealed record RabbitManagementEntity(string Name);
}

public static class CleanupNaming
{
    public static string GetRabbitTypePrefix(Type contractType) => $"Qs:{GetSafeTypePart(contractType)}:";

    public static string GetRabbitPermanentQueueName(Type contractType) => $"{GetRabbitTypePrefix(contractType)}permanent";

    public static string GetRabbitSingleTemporaryQueueName(Type contractType) => $"{GetRabbitTypePrefix(contractType)}livetime";

    public static string GetRabbitExchangeName(Type contractType) => $"{GetRabbitTypePrefix(contractType)}ex";

    public static string GetRabbitResponseQueuePrefix(Type contractType) => $"{GetRabbitTypePrefix(contractType)}livetime:";

    public static string GetRabbitResponseExchangePrefix(Type contractType) => $"{GetRabbitTypePrefix(contractType)}ex:livetime:";

    public static string GetAzureTopicName(Type contractType) => $"Qs-Topic-{GetSafeTypePart(contractType)}";

    public static string GetAzureRequestQueueName(Type contractType) => $"Qs-Q-Request-{GetSafeTypePart(contractType)}";

    public static bool IsAzureResponseQueueName(string queueName, Type contractType)
    {
        return queueName.StartsWith("Qs-Q-Response-", StringComparison.Ordinal)
            && queueName.EndsWith($"-{GetSafeTypePart(contractType)}", StringComparison.Ordinal);
    }

    public static string GetAzurePermanentSubscriptionName(Type contractType)
    {
        return $"Qs_P_{HashString($"{contractType.FullName}_", 42)}";
    }

    public static bool IsAzureTemporarySubscriptionName(string subscriptionName)
    {
        return subscriptionName.StartsWith("Qs_T_", StringComparison.Ordinal);
    }

    public static string GetSafeTypePart(Type contractType)
    {
        var fullName = contractType.FullName ?? "unknownType";
        return fullName.Length > 200 ? HashString(fullName) : fullName;
    }

    private static string HashString(string input, int maxLength = 200)
    {
        using var sha256 = SHA256.Create();
        var inputBytes = Encoding.UTF8.GetBytes(input);
        var hashBytes = sha256.ComputeHash(inputBytes);
        var hashString = BitConverter.ToString(hashBytes).Replace("-", string.Empty).ToLowerInvariant();

        return hashString.Length > maxLength ? hashString[..maxLength] : hashString;
    }
}
