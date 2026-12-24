using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Azure.ApiManagement;
using Sheridan.Aspire.Pulumi.Azure.CosmosDB;
using Sheridan.Aspire.Pulumi.Azure.Redis;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>Secrets held by infrastructure resources stay out of <c>Pulumi.yaml</c>, or are marked secret so Pulumi encrypts them in its state.</summary>
public sealed class SecretInfrastructureTests
{
    private const string Secret = "s3cr3t-${Value}-42";

    private static async Task<string> PublishAsync(Action<IDistributedApplicationBuilder> model)
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        var builder = DistributedApplication.CreateBuilder(new DistributedApplicationOptions
        {
            Args = ["--operation", "publish", "--step", "publish", "--output-path", dir],
        });
        builder.Configuration["Parameters:key"] = Secret;
        builder.AddPulumiStack("app", "dev");
        model(builder);
        using var app = builder.Build();
        await app.RunAsync();
        return string.Concat(Directory.GetFiles(dir, "Pulumi*.yaml", SearchOption.AllDirectories).Select(File.ReadAllText));
    }

    private static IResourceBuilder<AzureApiManagementResource> AddApim(IDistributedApplicationBuilder builder) =>
        builder.AddPulumiAzureApiManagement("apim", builder.Rg("apim"), new AzureApiManagementOptions { PublisherEmail = "a@b.c", PublisherName = "p" });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_secret_named_value_is_passed_as_secret_config(bool fromParameter)
    {
        var yaml = await PublishAsync(builder =>
        {
            var apim = AddApim(builder);
            _ = fromParameter
                ? apim.AddSecretNamedValue("backend-key", builder.AddParameter("key", secret: true))
                : apim.AddNamedValue("backend-key", Secret.Replace("${", "$${"), secret: true);
        });

        Assert.DoesNotContain("s3cr3t", yaml);
        Assert.Matches(@"value: ""?\$\{aspireSecretapimNv\w+\}""?", yaml);
        Assert.Contains("secret: true", yaml);
    }

    [Fact]
    public void A_secret_named_value_keeps_its_exact_value_in_the_secret_config()
    {
        var apim = AddApim(DistributedApplication.CreateBuilder()).PublishAsExisting("shared-apim", "shared-rg");
        apim.AddNamedValue("backend-key", Secret.Replace("${", "$${"), secret: true);
        var program = new PulumiProgram();
        apim.Resource.Contribute(program, "shared-rg", "westus");

        Assert.Equal(Secret, Assert.Single(program.SecretValues).Value);
    }

    /// <summary>The program must give the value Pulumi gives the same string: '$$' is '$', read left to right.</summary>
    [Theory]
    [InlineData("pa$$word", "pa$word")]
    [InlineData("a$${x}b", "a${x}b")]
    [InlineData("$$$${x}", "$${x}")]
    [InlineData("a$$${apim.name}b", "a$|${apim.name}|b")]
    [InlineData("${apim.name}", "${apim.name}")]
    [InlineData("a${apim.tags[\"k}x\"]}b", "a|${apim.tags[\"k}x\"]}|b")]
    [InlineData("same${apim.name}same", "same|${apim.name}|same")]
    [InlineData("open${end", "open${end")]
    [InlineData("S${x\"y}SECRET\"z}", "S|${x\"y}|SECRET\"z}")]
    [InlineData("a${apim.list[0].x}b", "a|${apim.list[0].x}|b")]
    public void A_secret_literal_is_read_as_Pulumi_reads_a_string(string literal, string expected)
    {
        var apim = AddApim(DistributedApplication.CreateBuilder()).AsExisting("shared-apim", "shared-rg");
        apim.AddNamedValue("k", literal, secret: true);
        var program = new PulumiProgram();
        apim.Resource.Contribute(program, "shared-rg", "westus");

        var resource = program.Resources.Values.OfType<Dictionary<string, object?>>().Single(r => (string?)r["type"] == "azure-native:apimanagement:NamedValue");
        var value = ((Dictionary<string, object?>)resource["properties"]!)["value"];
        var content = (string)(value is Dictionary<string, object?> wrapped ? wrapped["fn::secret"]! : value!);
        // Shows each config reference as its text, with '|' between the parts.
        foreach (var (key, text) in program.SecretValues) content = content.Replace($"${{{key}}}", $"|{text}|");
        Assert.Equal(expected, content.Trim('|'));
    }

    [Fact]
    public async Task An_expression_in_a_secret_named_value_is_still_evaluated_and_the_text_around_it_is_config()
    {
        var yaml = await PublishAsync(builder =>
            AddApim(builder).AddNamedValue("backend-key", "s3cr3t-prefix-${apim.gatewayUrl}", secret: true));

        Assert.DoesNotContain("s3cr3t", yaml);
        Assert.Matches(@"fn::secret: ""?\$\{aspireSecretapimNv\w+\}\$\{apim\.gatewayUrl\}""?", yaml);
    }

    [Fact]
    public async Task AddSecretNamedValue_sets_the_display_name_apart_from_the_identifier()
    {
        var yaml = await PublishAsync(builder => AddApim(builder).AddSecretNamedValue(
            "backend-key", builder.AddParameter("key", secret: true), displayName: "BackendKey"));

        Assert.Matches(@"displayName: ""?BackendKey""?", yaml);
        Assert.Matches(@"namedValueId: ""?backend-key""?", yaml);
    }

    [Fact]
    public async Task Other_named_values_stay_plain()
    {
        var yaml = await PublishAsync(builder => AddApim(builder).AddNamedValue("region", "visible-setting"));

        Assert.Contains("visible-setting", yaml);
        Assert.DoesNotContain("aspireSecret", yaml);
    }

    [Fact]
    public void AddSecretNamedValue_rejects_a_parameter_that_is_not_secret()
    {
        var builder = DistributedApplication.CreateBuilder();
        Assert.Throws<ArgumentException>(() => AddApim(builder).AddSecretNamedValue("k", builder.AddParameter("plain")));
    }

    public enum Store { CosmosDB, Redis, ManagedRedis }

    [Theory]
    [InlineData(Store.CosmosDB)]
    [InlineData(Store.Redis)]
    [InlineData(Store.ManagedRedis)]
    public async Task Access_keys_written_to_a_key_vault_are_marked_secret(Store store)
    {
        var yaml = await PublishAsync(builder =>
        {
            switch (store)
            {
                case Store.CosmosDB:
                    var cosmos = builder.AddPulumiCosmosDB("store", builder.Rg("store")).WithAccessKeyAuthentication();
                    cosmos.AddCosmosDatabase("db");
                    break;
                case Store.Redis:
                    builder.AddPulumiAzureRedis("store", builder.Rg("store")).WithAccessKeyAuthentication();
                    break;
                default:
                    builder.AddPulumiAzureManagedRedis("store", builder.Rg("store")).WithAccessKeyAuthentication();
                    break;
            }
        });

        // Every use of a key from a list...Keys result is directly under fn::secret.
        var uses = yaml.Split('\n').Where(l => l.Contains(".primaryKey}") || l.Contains(".primaryMasterKey}")).ToList();
        Assert.NotEmpty(uses);
        Assert.All(uses, l => Assert.StartsWith("fn::secret:", l.Trim()));
    }
}
