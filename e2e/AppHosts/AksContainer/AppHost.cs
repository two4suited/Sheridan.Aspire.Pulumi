#pragma warning disable ASPIREPROBES001 // probes are experimental in Aspire
using Sheridan.Aspire.Pulumi;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.Kubernetes;

// A prebuilt container on AKS between two projects, with service discovery in both directions (#454).
var builder = DistributedApplication.CreateBuilder(args);

var stack = builder.AddPulumiStack("e2e-akscontainer", "dev");

// Some Azure names are shared by everyone. Set E2E__UniqueName to something of your own to deploy.
if (builder.Configuration["E2E:UniqueName"] is { Length: > 0 } uniqueName)
{
    stack.WithUniqueNames(uniqueName);
}

if (builder.Configuration["E2E:Location"] is { Length: > 0 } location)
{
    stack.WithConfig("location", location);
}

var group = builder.AddPulumiAzureResourceGroup("shared");

// E2E__VmSize when the subscription has no quota for the default node size.
var aks = builder.AddPulumiKubernetes("aks", group);
if (builder.Configuration["E2E:VmSize"] is { Length: > 0 } vmSize)
{
    aks.WithSystemNodePool(vmSize);
    aks.AddNodePool("apps", vmSize);
}

// Images are built under the projects' names: set E2E__Suffix when another copy is deployed from the same machine.
var suffix = builder.Configuration["E2E:Suffix"] ?? "";

var api = builder.AddDotnetProject($"api{suffix}", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithHttpProbe(ProbeType.Readiness, "/")
    .WithComputeEnvironment(aks);

// A prebuilt image that nothing is built or pushed for. It gets the projects' addresses from service discovery and
// forwards to them: / and /env/ to api (from WithReference and from GetEndpoint), /back to web, which calls it.
// printenv and backticks, since the names can have hyphens and Kubernetes reads $(...) in arguments itself.
var relay = builder.AddContainer($"relay{suffix}", "docker.io/library/nginx", "1.29-alpine")
    .WithHttpEndpoint(targetPort: 80)
    .WithHttpProbe(ProbeType.Readiness, "/healthz")
    .WithReference(api)
    .WithEnvironment("API_URL", api.GetEndpoint("http"))
    .WithEntrypoint("sh")
    .WithArgs("-c", """
        BY_REFERENCE=`printenv services__APINAME__http__0`
        BACK=`printenv services__WEBNAME__http__0`
        cat > /etc/nginx/conf.d/default.conf <<CONF
        server {
          listen 80;
          location = /healthz { return 200; }
          location = / { proxy_pass $BY_REFERENCE/echo/from-relay; }
          location = /env { proxy_pass $API_URL/echo/from-relay-env; }
          location = /back { proxy_pass $BACK/echo/back-to-web; }
        }
        CONF
        exec nginx -g 'daemon off;'
        """.ReplaceLineEndings("\n").Replace("APINAME", $"api{suffix}").Replace("WEBNAME", $"web{suffix}"))
    .WithComputeEnvironment(aks);

var web = builder.AddDotnetProject($"web{suffix}", "../../TestApi/TestApi.csproj")
    .WithHttpEndpoint()
    .WithHttpProbe(ProbeType.Readiness, "/")
    .WithReference(relay.GetEndpoint("http"))
    // /verify gets the relay's /, so it passes only if web reaches the container and the container reaches api.
    .WithEnvironment("E2E__Calls", $"relay{suffix}")
    .WithComputeEnvironment(aks);

relay.WithReference(web.GetEndpoint("http"));

builder.Build().Run();

/// <summary>Names this AppHost for the local run tests.</summary>
public sealed class AksContainerAppHost;
