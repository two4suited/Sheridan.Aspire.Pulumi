using Aspire.Hosting.ApplicationModel;

namespace Sheridan.Aspire.Pulumi.Azure;

/// <summary>
/// A resource that Azure Functions triggers and bindings can connect to. The Functions host reads the settings of an identity-based
/// connection from <c>{connection}__{property}</c> instead of a connection string. The counterpart of <c>IResourceWithAzureFunctionsConfig</c>.
/// </summary>
public interface IPulumiFunctionsBindingSource : IResource
{
    /// <summary>Adds the settings of the connection, for the Functions host and for the Aspire client integrations, to the app's environment variables.</summary>
    void ApplyFunctionsConfiguration(IDictionary<string, object> target, string connectionName);
}
