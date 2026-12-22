using Aspire.Hosting.ApplicationModel;

namespace Sheridan.Aspire.Pulumi.Azure;

/// <summary>A compute environment whose workloads each run as an identity of their own, instead of sharing the environment's.</summary>
public interface IPulumiWorkloadIdentityEnvironment : IComputeEnvironmentResource
{
    /// <summary>
    /// The identity that <paramref name="workload"/> runs as and that can be granted roles on <paramref name="target"/>; null when it has
    /// none, or one that the Pulumi program of <paramref name="target"/> can't refer to because it is in another stack.
    /// </summary>
    IPulumiManagedIdentityResource? GetWorkloadIdentity(IResource workload, IPulumiProgramContributor target);
}

/// <summary>Finds the identities to grant roles to.</summary>
public static class PulumiManagedIdentityExtensions
{
    /// <summary>The managed identities that a compute resource runs as in the environments it is deployed to: its own, or the environment's shared one.</summary>
    public static IEnumerable<IPulumiManagedIdentityResource> GetManagedIdentities(this IResource workload, IPulumiProgramContributor target)
    {
        ArgumentNullException.ThrowIfNull(workload);
        ArgumentNullException.ThrowIfNull(target);
        return workload.Annotations.OfType<DeploymentTargetAnnotation>()
            .Select(a => a.ComputeEnvironment is IPulumiWorkloadIdentityEnvironment environment
                ? environment.GetWorkloadIdentity(workload, target)
                : a.ComputeEnvironment as IPulumiManagedIdentityResource)
            .OfType<IPulumiManagedIdentityResource>()
            .Distinct();
    }
}
