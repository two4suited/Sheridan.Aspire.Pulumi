using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Provisioning;
using Xunit;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>Issue #336: with both namespaces imported, each extension call has one meaning.</summary>
public class ProgramHelperTests
{
    [Fact]
    public void Extension_calls_bind_to_the_Azure_Base_helpers()
    {
        var program = new PulumiProgram();

        program.AddClientConfig();
        program.AddUserAssignedIdentity("id", "${rg.name}", "${location}");
        program.AddRoleAssignment("assignment", "${id.principalId}", "role", "${id.id}");

        Assert.Contains("resourceGroupName: ${rg.name}", program.ToYaml("p", "d").Replace("\"", ""));
    }
}
