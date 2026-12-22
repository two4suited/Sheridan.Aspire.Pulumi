using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary><see cref="SchemaCheck"/> finds what a deployment would reject.</summary>
public sealed class SchemaCheckTests
{
    private const string Vault = """
        config:
          location: { type: string }
        variables:
          client:
            fn::invoke: { function: "azure-native:authorization:getClientConfig", arguments: {} }
        resources:
          rg:
            type: "azure-native:resources:ResourceGroup"
          task:
            type: "azure-native:containerregistry:Task"
            properties:
              resourceGroupName: "group"
              registryName: "registry"
              step: { type: "EncodedTask", encodedTaskContent: "x" }
            options:
              dependsOn: [ "${vault}" ]
          vault:
            type: "azure-native:keyvault:Vault"
            properties:
              resourceGroupName: "${rg.name}"
              location: "${location}"
              properties:
                tenantId: "${client.tenantId}"
                enableRbacAuthorization: true
                sku: { family: "A", name: "standard" }
                accessPolicies: [ { tenantId: "t", objectId: "o", permissions: { secrets: [ "get" ] } } ]
        outputs:
          uri: "${vault.properties.vaultUri}"
          text: "$${not.a.reference}"
        """;

    [Fact]
    public void A_valid_program_has_no_problems() => Assert.Empty(SchemaCheck.Problems(Vault));

    [Theory]
    [InlineData("keyvault:Vault", "keyvault:Vaults", "the type is not in azure-native.json")]
    [InlineData("resourceGroupName:", "resourceGroup:", "resourceGroup: no such property")]
    [InlineData("resourceGroupName:", "resourceGroup:", "the required property 'resourceGroupName' is missing")]
    [InlineData("enableRbacAuthorization:", "rbac:", "properties.rbac: no such property")]
    [InlineData("Authorization: true", "Authorization: yes", "'yes' is not a valid boolean")]
    [InlineData("Authorization: true", "Authorization: \"true\"", "'true' is not a valid boolean")]
    [InlineData("Authorization: true", "Authorization: \"${rg.name}\"", "${rg.name} is of type string, not a valid boolean")]
    [InlineData("Authorization: true", "Authorization: \"${rg.id}\"", "${rg.id} is of type string, not a valid boolean")]
    [InlineData("{ family: \"A\", name: \"standard\" }", "\"${rg.name}\"", "${rg.name} is of type string")]
    [InlineData("\"A\"", "[ \"A\" ]", "sku.family: should be string, not a list")]
    [InlineData("\"${rg.name}\"", "\"${rg.name\"", "malformed reference")]
    [InlineData("Authorization: true", "Authorization: \"x${rg.name}\"", "is of type string, not a valid boolean")]
    [InlineData("Authorization: true", "Authorization: \"${rg}\"", "is of type object, not a valid boolean")]
    [InlineData("\"standard\" }", "\"${task.step}\" }", "is of type object, not a valid")]
    [InlineData("client.tenantId", "client.tenantId.x", "reads an output that does not exist")]
    [InlineData("dependsOn", "dependOn", "no such resource option: dependOn")]
    [InlineData("encodedTaskContent", "content", "step.content: no such property")]
    [InlineData("EncodedTask", "Encoded", "'Encoded' is not a valid type")]
    [InlineData("objectId:", "object:", "accessPolicies[0].object: no such property")]
    [InlineData("[ \"get\" ]", "\"get\"", "'get' is not a valid []")]
    [InlineData("vault.properties.vaultUri", "vault.vaultUri", "reads an output that does not exist")]
    [InlineData("vault.properties.vaultUri", "vault.properties.uri", "reads an output that does not exist")]
    [InlineData("client.tenantId", "client.tenant", "reads an output that does not exist")]
    [InlineData("client.tenantId", "clients.tenantId", "which the program does not define")]
    [InlineData("getClientConfig", "getClient", "is not in azure-native.json")]
    public void A_wrong_name_is_found(string valid, string wrong, string problem) =>
        Assert.Contains(SchemaCheck.Problems(Vault.Replace(valid, wrong)), p => p.Contains(problem));
}
