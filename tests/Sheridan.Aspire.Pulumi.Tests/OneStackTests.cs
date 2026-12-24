using Aspire.Hosting;
using Sheridan.Aspire.Pulumi.Azure.AppContainers;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.Sql;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

public class OneStackTests
{
    [Fact]
    public async Task A_sql_database_in_another_stack_than_its_app_fails_at_publish_and_says_what_to_move()
    {
        var (_, error) = await PublishRunner.PublishAsync(builder =>
        {
            var data = builder.AddPulumiStack("data", "dev");
            var app = builder.AddPulumiStack("app", "dev").DependsOnStack(data);
            var db = builder.AddPulumiSql("sql", builder.AddPulumiAzureResourceGroup("data-group").WithPulumiStack(data))
                .WithPulumiStack(data).AddDatabase("db");
            var environment = builder.AddPulumiAzureContainerAppEnvironment("env", builder.AddPulumiAzureResourceGroup("app-group").WithPulumiStack(app))
                .WithPulumiStack(app);
            builder.AddContainer("api", "nginx").WithHttpEndpoint(targetPort: 80).WithComputeEnvironment(environment).WithReference(db);
        });

        Assert.Contains("reads resources of other Pulumi stacks", error?.ToString());
        Assert.Contains("same stack", error?.ToString());
    }
}
