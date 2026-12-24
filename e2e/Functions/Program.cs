using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

var builder = FunctionsApplication.CreateBuilder(args);
builder.ConfigureFunctionsWebApplication();

builder.AddAzureBlobServiceClient("blobs");
builder.AddAzureQueueServiceClient("queues");
builder.AddAzureServiceBusClient("messaging");
builder.AddAzureCosmosClient("cosmos");
builder.AddAzureNpgsqlDataSource("appdb");

// Azure SQL and Event Hubs have no local stand-in here, so they are only referenced when deployed.
if (builder.Configuration.GetConnectionString("sqldb") is not null)
{
    builder.AddSqlServerClient("sqldb");
}

// A hub referenced by a function app arrives as these settings, not as a connection string.
if (builder.Configuration["Aspire:Azure:Messaging:EventHubs:EventHubProducerClient:telemetry:FullyQualifiedNamespace"] is not null)
{
    builder.AddAzureEventHubProducerClient("telemetry");
}

builder.Build().Run();
