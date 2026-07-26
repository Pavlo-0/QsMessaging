using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using QsMessaging.Public;

namespace IntegrationTestV2.Common;

public static class IntegrationTestV2MessagingRegistration
{
    public static IServiceCollection AddIntegrationTestV2Messaging(
        this IServiceCollection services,
        IConfiguration configuration,
        Assembly handlerAssembly)
    {
        var settings = new IntegrationTestV2MessagingSettings();
        configuration.GetSection("QsMessaging").Bind(settings);

        services.AddQsMessaging(options =>
        {
            options.Transport = settings.Transport;
            options.AssembliesToScan.Add(handlerAssembly);
            options.RequestResponseTimeout = settings.RequestResponseTimeoutMilliseconds;
            options.AllowDangerousFullCleanup = settings.AllowDangerousFullCleanup;

            options.RabbitMQ.Host = settings.RabbitMQ.Host;
            options.RabbitMQ.UserName = settings.RabbitMQ.UserName;
            options.RabbitMQ.Password = settings.RabbitMQ.Password;
            options.RabbitMQ.Port = settings.RabbitMQ.Port;
            options.RabbitMQ.VirtualHost = settings.RabbitMQ.VirtualHost;
            options.RabbitMQ.ManagementScheme = settings.RabbitMQ.ManagementScheme;
            options.RabbitMQ.ManagementPort = settings.RabbitMQ.ManagementPort;
            options.RabbitMQ.ManagementApiBaseAddress = settings.RabbitMQ.ManagementApiBaseAddress;
            options.RabbitMQ.ManagementUserName = settings.RabbitMQ.ManagementUserName;
            options.RabbitMQ.ManagementPassword = settings.RabbitMQ.ManagementPassword;

            options.AzureServiceBus.ConnectionString = settings.AzureServiceBus.ConnectionString;
            options.AzureServiceBus.AdministrationConnectionString = settings.AzureServiceBus.AdministrationConnectionString;
            options.AzureServiceBus.EmulatorAmqpPort = settings.AzureServiceBus.EmulatorAmqpPort;
            options.AzureServiceBus.EmulatorManagementPort = settings.AzureServiceBus.EmulatorManagementPort;

            options.HandlerResilience.MaxRetryAttempts = settings.HandlerResilience.MaxRetryAttempts;
            options.HandlerResilience.Delay = settings.HandlerResilience.Delay;
            options.HandlerResilience.BackoffType = settings.HandlerResilience.BackoffType;
            options.HandlerResilience.UseJitter = settings.HandlerResilience.UseJitter;

            options.FailedMessageHandling.SendToErrorQueue = settings.FailedMessageHandling.SendToErrorQueue;
            options.FailedMessageHandling.CallErrorHandlers = settings.FailedMessageHandling.CallErrorHandlers;
        });

        return services;
    }
}

internal sealed class IntegrationTestV2MessagingSettings
{
    public QsMessagingTransport Transport { get; set; } = QsMessagingTransport.RabbitMq;

    public int RequestResponseTimeoutMilliseconds { get; set; } = 15_000;

    public bool AllowDangerousFullCleanup { get; set; }

    public IntegrationTestV2RabbitMqSettings RabbitMQ { get; set; } = new();

    public IntegrationTestV2AzureServiceBusSettings AzureServiceBus { get; set; } = new();

    public QsMessageHandlerRetryConfiguration HandlerResilience { get; set; } = new()
    {
        MaxRetryAttempts = 1,
        Delay = TimeSpan.Zero
    };

    public QsFailedMessageHandlingConfiguration FailedMessageHandling { get; set; } = new()
    {
        SendToErrorQueue = true,
        CallErrorHandlers = true
    };
}

internal sealed class IntegrationTestV2RabbitMqSettings
{
    public string Host { get; set; } = "localhost";

    public string UserName { get; set; } = "guest";

    public string Password { get; set; } = "guest";

    public int Port { get; set; } = 5672;

    public string VirtualHost { get; set; } = "/";

    public string ManagementScheme { get; set; } = "http";

    public int ManagementPort { get; set; } = 15672;

    public string? ManagementApiBaseAddress { get; set; }

    public string? ManagementUserName { get; set; }

    public string? ManagementPassword { get; set; }
}

internal sealed class IntegrationTestV2AzureServiceBusSettings
{
    public string ConnectionString { get; set; }
        = "Endpoint=sb://your-namespace.servicebus.windows.net/;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=YOUR_KEY;";

    public string? AdministrationConnectionString { get; set; }

    public int EmulatorAmqpPort { get; set; } = 5673;

    public int EmulatorManagementPort { get; set; } = 5300;
}
