using Xunit;
using Sheridan.Aspire.Pulumi.Azure.Base;

namespace Sheridan.Aspire.Pulumi.Tests;

public class UniqueNameTests
{
    private static string Name(AzureNameKind kind, string? seed, string project = "my-app") =>
        AzureNaming.Compose(kind, project, "cosmos", "dev", null, seed);

    [Fact]
    public void A_seed_changes_only_names_that_are_shared()
    {
        Assert.StartsWith("my-app-cosmos-dev-", Name(AzureNameKind.CosmosDbAccount, "contoso"));
        Assert.NotEqual(Name(AzureNameKind.CosmosDbAccount, "contoso"), Name(AzureNameKind.CosmosDbAccount, "fabrikam"));
        Assert.Equal(Name(AzureNameKind.ResourceGroup, null), Name(AzureNameKind.ResourceGroup, "contoso"));
        Assert.Equal("my-app-cosmos-dev", Name(AzureNameKind.CosmosDbAccount, null));
    }

    [Theory]
    [MemberData(nameof(SharedKinds))]
    public void The_unique_segment_survives_shortening(AzureNameKind kind)
    {
        const string project = "a-project-with-a-very-long-name-that-never-fits-anywhere-at-all";

        var one = Name(kind, "contoso", project);
        var other = Name(kind, "fabrikam", project);

        Assert.Empty(AzureNaming.Validate(kind, one));
        Assert.NotEqual(one, other);
    }

    public static TheoryData<AzureNameKind> SharedKinds() => new(AzureNaming.Rules.Values
        .Where(r => r.Scope is AzureNameScope.Global or AzureNameScope.Region).Select(r => r.Kind));

    [Theory]
    [InlineData("error: Code=\"StorageAccountAlreadyTaken\" Message=\"The storage account named x is already taken.\"", true)]
    [InlineData("error: VaultAlreadyExists: The vault name 'x' is already in use.", true)]
    [InlineData("error: AlreadyInUse: The registry DNS name x.azurecr.io is already in use.", true)]
    [InlineData("error: Conflict: Website with given name my-app-api-dev already exists.", true)]
    [InlineData("error: Code=\"NameAlreadyExists\" Message=\"The name 'x' already exists.\"", true)]
    [InlineData("error: ServerNameAlreadyExists: Specified server name is already used.", true)]
    [InlineData("error: ServiceAlreadyExists: Api service already exists: x", true)]
    [InlineData("error: The model name 'gpt' version 'x' is not available in this region", false)]
    [InlineData("error: a resource with the ID already exists", false)]
    [InlineData("    + azure-native:storage:StorageAccount name created", false)]
    public void Name_taken_errors_are_recognised(string line, bool taken) => Assert.Equal(taken, PulumiCli.IsNameTaken(line));
}
