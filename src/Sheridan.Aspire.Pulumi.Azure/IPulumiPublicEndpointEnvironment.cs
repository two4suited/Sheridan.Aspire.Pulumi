using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;

namespace Sheridan.Aspire.Pulumi.Azure;

/// <summary>
/// A Pulumi-provisioned compute environment whose apps have a public host that other resources in the same program can
/// reference, e.g. as the upstream URL of a Web PubSub event handler.
/// </summary>
public interface IPulumiPublicEndpointEnvironment : IComputeEnvironmentResource
{
    /// <summary>
    /// A Pulumi expression for the public HTTPS host serving <paramref name="endpoint"/>. It reads the deployed app, so
    /// whatever uses it is created after the app. Only valid within the program that deploys the app.
    /// </summary>
    /// <exception cref="InvalidOperationException">The endpoint is not publicly reachable over HTTP(S).</exception>
    string GetPublicHostExpression(EndpointReference endpoint, DistributedApplicationModel model);
}
