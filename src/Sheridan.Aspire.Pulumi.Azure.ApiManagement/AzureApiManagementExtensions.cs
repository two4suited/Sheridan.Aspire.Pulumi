using Sheridan.Aspire.Pulumi.Azure.Base;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Sheridan.Aspire.Pulumi.Provisioning;

namespace Sheridan.Aspire.Pulumi.Azure.ApiManagement;

/// <summary>Pulumi equivalents of the Aspire.Hosting.Azure.ApiManagement extension methods.</summary>
public static class AzureApiManagementExtensions
{
    /// <summary>Adds an Azure API Management service provisioned by the Pulumi stack (the equivalent of AddAzureApiManagement).</summary>
    public static IResourceBuilder<AzureApiManagementResource> AddPulumiAzureApiManagement(
        this IDistributedApplicationBuilder builder, string name, IResourceBuilder<PulumiAzureResourceGroupResource> resourceGroup, AzureApiManagementOptions options)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrEmpty(options.PublisherEmail);
        ArgumentException.ThrowIfNullOrEmpty(options.PublisherName);
        if (options.PublisherEmail.Length > 100) throw new ArgumentException("The publisher email address cannot exceed 100 characters.", nameof(options));
        if (options.PublisherName.Length > 100) throw new ArgumentException("The publisher name cannot exceed 100 characters.", nameof(options));
        ValidateCapacity(options.Sku, options.Capacity);
        return builder.AddPulumiAzureResource(new AzureApiManagementResource(name, options), resourceGroup).ExcludeFromManifest();
    }

    /// <summary>
    /// Adds an Azure API Management service without options, for a service that already exists: follow with
    /// <see cref="AsExisting"/>. Provisioning throws unless <c>AsExisting</c> is called.
    /// </summary>
    public static IResourceBuilder<AzureApiManagementResource> AddPulumiAzureApiManagement(
        this IDistributedApplicationBuilder builder, string name, IResourceBuilder<PulumiAzureResourceGroupResource> resourceGroup)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(name);
        return builder.AddPulumiAzureResource(new AzureApiManagementResource(name), resourceGroup).ExcludeFromManifest();
    }

    /// <summary>Alias of <see cref="AddPulumiAzureApiManagement(IDistributedApplicationBuilder, string, IResourceBuilder{PulumiAzureResourceGroupResource}, AzureApiManagementOptions)"/>.</summary>
    public static IResourceBuilder<AzureApiManagementResource> AddPulumiApiManagement(
        this IDistributedApplicationBuilder builder, string name, IResourceBuilder<PulumiAzureResourceGroupResource> resourceGroup, AzureApiManagementOptions options) =>
        builder.AddPulumiAzureApiManagement(name, resourceGroup, options);

    /// <summary>Alias of <see cref="AddPulumiAzureApiManagement(IDistributedApplicationBuilder, string, IResourceBuilder{PulumiAzureResourceGroupResource})"/>.</summary>
    public static IResourceBuilder<AzureApiManagementResource> AddPulumiApiManagement(
        this IDistributedApplicationBuilder builder, string name, IResourceBuilder<PulumiAzureResourceGroupResource> resourceGroup) =>
        builder.AddPulumiAzureApiManagement(name, resourceGroup);

    /// <summary>
    /// Uses an existing API Management service instead of creating one: it is looked up by name and resource group and never
    /// created or modified (publisher and SKU options are not needed); the APIs, backends, products, named values and
    /// policies declared here are created beneath it. Outputs (gateway URL, name, id) resolve from the existing service. Mirrors <c>PublishAsExisting</c>.
    /// </summary>
    /// <param name="existingResourceName">Name of the existing API Management service.</param>
    /// <param name="resourceGroupName">Resource group of the service; when omitted, the group given when the resource was added.</param>
    public static IResourceBuilder<AzureApiManagementResource> PublishAsExisting(
        this IResourceBuilder<AzureApiManagementResource> builder, string existingResourceName, string? resourceGroupName = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(existingResourceName);
        if (resourceGroupName is not null) ArgumentException.ThrowIfNullOrEmpty(resourceGroupName);
        builder.Resource.ExistingServiceName = existingResourceName;
        builder.Resource.ExistingServiceResourceGroup = resourceGroupName;
        // Also marks a resource group as configured so none is created just for the lookup.
        if (resourceGroupName is not null) builder.Resource.UseResourceGroupOfExisting(resourceGroupName);
        return builder;
    }

    /// <summary>Alias of <see cref="PublishAsExisting"/> (this resource has no local run mode). Mirrors <c>AsExisting</c>.</summary>
    public static IResourceBuilder<AzureApiManagementResource> AsExisting(
        this IResourceBuilder<AzureApiManagementResource> builder, string existingResourceName, string? resourceGroupName = null) =>
        builder.PublishAsExisting(existingResourceName, resourceGroupName);

    /// <summary>Adds an API published under <paramref name="path"/> (the equivalent of <c>AddApi(name, path)</c>).</summary>
    public static IResourceBuilder<AzureApiManagementApiResource> AddApi(
        this IResourceBuilder<AzureApiManagementResource> builder, string name, string path,
        string? displayName = null, bool subscriptionRequired = true, string? apiName = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(path);
        var parent = builder.Resource;
        var resolved = apiName ?? name;
        if (parent.Apis.Any(a => string.Equals(a.ApiName, resolved, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"API Management '{parent.Name}' already has an API named '{resolved}'.");
        var api = new AzureApiManagementApiResource(name, resolved, path.Trim('/'), displayName ?? name, subscriptionRequired, parent);
        parent.Apis.Add(api);
        return builder.ApplicationBuilder.AddResource(api).ExcludeFromManifest();
    }

    /// <summary>
    /// Adds an API published under <paramref name="path"/> that routes to <paramref name="compute"/> (a project or container on an
    /// Azure Container Apps environment in the same stack). Shorthand for <c>AddBackend(name + "-backend", compute)</c>,
    /// <c>AddApi(name, path)</c> and <c>WithBackend</c>; the backend resource is named <c>{name}-backend</c>. <paramref name="backendUrl"/> overrides the derived backend URL (see <c>WithUrl</c>).
    /// </summary>
    public static IResourceBuilder<AzureApiManagementApiResource> AddApi<T>(
        this IResourceBuilder<AzureApiManagementResource> builder, string name, string path, IResourceBuilder<T> compute,
        string? displayName = null, bool subscriptionRequired = true, string? apiName = null, string? backendUrl = null)
        where T : IComputeResource, IResourceWithEndpoints
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(compute);
        if (backendUrl is not null) ArgumentException.ThrowIfNullOrWhiteSpace(backendUrl);
        // Validate the backend side first so a collision doesn't leave a half-added API behind.
        var backendName = $"{name}-backend";
        if (builder.Resource.Backends.Any(x => string.Equals(x.BackendName, backendName, StringComparison.OrdinalIgnoreCase)) ||
            builder.ApplicationBuilder.Resources.Any(r => string.Equals(r.Name, backendName, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"A resource or backend named '{backendName}' already exists; use AddApi, AddBackend and WithBackend separately.");
        var api = builder.AddApi(name, path, displayName, subscriptionRequired, apiName);
        var backend = builder.AddBackend($"{name}-backend", compute);
        if (backendUrl is not null) backend.WithUrl(backendUrl);  // validated here, before the API is added
        return api.WithBackend(backend);
    }

    /// <summary>Adds a backend service API Management can forward requests to (the equivalent of <c>AddBackend</c>).</summary>
    public static IResourceBuilder<AzureApiManagementBackendResource> AddBackend(
        this IResourceBuilder<AzureApiManagementResource> builder, string name, string url,
        string protocol = "http", bool validateCertificateChain = true, string? backendName = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new ArgumentException($"'{url}' is not an absolute http(s) URL.", nameof(url));
        return AddBackendCore(builder, name, protocol, validateCertificateChain, backendName, (resolved, parent) =>
            new AzureApiManagementBackendResource(name, resolved, url, parent));
    }

    /// <summary>
    /// Adds a backend whose URL is <c>https://&lt;ingress FQDN&gt;</c> of a project or container deployed to an Azure Container Apps
    /// environment (<c>AddPulumiAzureContainerAppEnvironment</c>) in the same Pulumi stack. The FQDN is a Pulumi output of the
    /// container app, so the backend is created after the app. The resource needs an http/https endpoint.
    /// </summary>
    public static IResourceBuilder<AzureApiManagementBackendResource> AddBackend<T>(
        this IResourceBuilder<AzureApiManagementResource> builder, string name, IResourceBuilder<T> compute,
        string protocol = "http", bool validateCertificateChain = true, string? backendName = null)
        where T : IComputeResource, IResourceWithEndpoints
    {
        ArgumentNullException.ThrowIfNull(compute);
        return AddBackendCore(builder, name, protocol, validateCertificateChain, backendName, (resolved, parent) =>
            new AzureApiManagementBackendResource(name, resolved, null, parent) { Compute = compute.Resource });
    }

    /// <summary>
    /// Overrides the backend URL, replacing the <c>https://&lt;ingress FQDN&gt;</c> derived from a compute resource. Use it when the
    /// gateway cannot reach the public FQDN (an emulator, an internal-only app, a custom domain). Only valid on a backend created from
    /// a compute resource (a literal-URL backend already has its URL). The value is written as-is and may contain a Pulumi expression
    /// for a resource in the same program, such as <c>http://${peopleApiApp.configuration.ingress.fqdn}</c>; a literal URL must be an
    /// absolute http(s) URL. All compute checks (environment, endpoint, stack) are skipped.
    /// </summary>
    public static IResourceBuilder<AzureApiManagementBackendResource> WithUrl(
        this IResourceBuilder<AzureApiManagementBackendResource> builder, string url)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        if (builder.Resource.Compute is null)
            throw new InvalidOperationException($"Backend '{builder.Resource.Name}' already has a literal URL; WithUrl only overrides the URL of a backend created from a compute resource.");
        if (!url.Contains("${", StringComparison.Ordinal) && (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")))
            throw new ArgumentException($"'{url}' is not an absolute http(s) URL.", nameof(url));
        builder.Resource.UrlOverride = url;
        return builder;
    }

    private static IResourceBuilder<AzureApiManagementBackendResource> AddBackendCore(
        IResourceBuilder<AzureApiManagementResource> builder, string name, string protocol, bool validateCertificateChain, string? backendName,
        Func<string, AzureApiManagementResource, AzureApiManagementBackendResource> create)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (protocol is not ("http" or "soap")) throw new ArgumentException("The protocol must be 'http' or 'soap'.", nameof(protocol));
        var parent = builder.Resource;
        var resolved = backendName ?? name;
        if (parent.Backends.Any(b => string.Equals(b.BackendName, resolved, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"API Management '{parent.Name}' already has a backend named '{resolved}'.");
        var backend = create(resolved, parent);
        backend.Protocol = protocol;
        backend.ValidateCertificateChain = validateCertificateChain;
        parent.Backends.Add(backend);
        return builder.ApplicationBuilder.AddResource(backend).ExcludeFromManifest();
    }

    /// <summary>Routes the API's requests to <paramref name="backend"/> (a <c>set-backend-service</c> inbound policy and, unless operations are modeled or imported from OpenAPI, a wildcard proxy for every method).</summary>
    public static IResourceBuilder<AzureApiManagementApiResource> WithBackend(
        this IResourceBuilder<AzureApiManagementApiResource> builder, IResourceBuilder<AzureApiManagementBackendResource> backend)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(backend);
        if (backend.Resource.Parent != builder.Resource.Parent)
            throw new InvalidOperationException("The backend and the API must belong to the same API Management service.");
        builder.Resource.Backend = backend.Resource;
        return builder;
    }

    /// <summary>
    /// Imports the API's operations from an OpenAPI document on disk. The file is read when the Pulumi program is generated
    /// (so it may be produced by a build step); a relative path is resolved against the AppHost directory. The format (JSON or YAML)
    /// is taken from the extension, or from the content for other extensions.
    /// </summary>
    public static IResourceBuilder<AzureApiManagementApiResource> WithOpenApi(
        this IResourceBuilder<AzureApiManagementApiResource> builder, string path)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        builder.Resource.OpenApi = AzureApiManagementOpenApiSource.FromFile(path, builder.ApplicationBuilder.AppHostDirectory);
        return builder;
    }

    /// <summary>Imports the API's operations from an OpenAPI document that API Management downloads from <paramref name="url"/> (<c>openapi-link</c>).</summary>
    public static IResourceBuilder<AzureApiManagementApiResource> WithOpenApi(
        this IResourceBuilder<AzureApiManagementApiResource> builder, Uri url)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(url);
        if (!url.IsAbsoluteUri || url.Scheme is not ("http" or "https"))
            throw new ArgumentException($"'{url}' is not an absolute http(s) URL.", nameof(url));
        builder.Resource.OpenApi = AzureApiManagementOpenApiSource.FromUrl(url.AbsoluteUri);
        return builder;
    }

    /// <summary>Imports the API's operations from inline OpenAPI document content.</summary>
    public static IResourceBuilder<AzureApiManagementApiResource> WithOpenApi(
        this IResourceBuilder<AzureApiManagementApiResource> builder, string content, AzureApiManagementOpenApiFormat format)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(content);
        builder.Resource.OpenApi = AzureApiManagementOpenApiSource.FromContent(content, format);
        return builder;
    }

    /// <summary>Adds an explicitly modeled operation to the API.</summary>
    public static IResourceBuilder<AzureApiManagementOperationResource> AddOperation(
        this IResourceBuilder<AzureApiManagementApiResource> builder, string name, string method, string urlTemplate,
        string? displayName = null, string? operationName = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentException.ThrowIfNullOrEmpty(method);
        ArgumentException.ThrowIfNullOrEmpty(urlTemplate);
        var api = builder.Resource;
        var resolved = operationName ?? name;
        if (api.Operations.Any(o => string.Equals(o.OperationName, resolved, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"API '{api.Name}' already has an operation named '{resolved}'.");
        var op = new AzureApiManagementOperationResource(name, resolved, method.ToUpperInvariant(), urlTemplate, displayName ?? name, api);
        api.Operations.Add(op);
        return builder.ApplicationBuilder.AddResource(op).ExcludeFromManifest();
    }

    /// <summary>Adds a product grouping APIs for consumers.</summary>
    public static IResourceBuilder<AzureApiManagementProductResource> AddProduct(
        this IResourceBuilder<AzureApiManagementResource> builder, string name, string displayName,
        bool subscriptionRequired = true, bool approvalRequired = false, bool published = true, int? subscriptionsLimit = null, string? productName = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentException.ThrowIfNullOrEmpty(displayName);
        if (displayName.Length > 300) throw new ArgumentException("The product display name cannot exceed 300 characters.", nameof(displayName));
        var parent = builder.Resource;
        var product = new AzureApiManagementProductResource(name, productName ?? name, displayName, parent)
        {
            SubscriptionRequired = subscriptionRequired,
            ApprovalRequired = approvalRequired,
            State = published ? "published" : "notPublished",
            SubscriptionsLimit = subscriptionsLimit,
        };
        parent.Products.Add(product);
        return builder.ApplicationBuilder.AddResource(product).ExcludeFromManifest();
    }

    /// <summary>Associates an API with the product.</summary>
    public static IResourceBuilder<AzureApiManagementProductResource> WithApi(
        this IResourceBuilder<AzureApiManagementProductResource> builder, IResourceBuilder<AzureApiManagementApiResource> api)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(api);
        if (api.Resource.Parent != builder.Resource.Parent)
            throw new InvalidOperationException("The product and the API must belong to the same API Management service.");
        if (!builder.Resource.Apis.Contains(api.Resource)) builder.Resource.Apis.Add(api.Resource);
        return builder;
    }

    /// <summary>
    /// Adds a named value usable in policies as <c>{{name}}</c>. Marked secret, API Management stores it encrypted and hidden, and it
    /// is passed to Pulumi as encrypted stack config instead of being written to <c>Pulumi.yaml</c>. As in any value, a Pulumi
    /// expression (<c>${...}</c>) is evaluated; write <c>$$</c> for a literal <c>$</c>.
    /// </summary>
    /// <remarks>To keep the secret out of the AppHost's source as well, use <see cref="AddSecretNamedValue"/>.</remarks>
    public static IResourceBuilder<AzureApiManagementNamedValueResource> AddNamedValue(
        this IResourceBuilder<AzureApiManagementResource> builder, string name, string value, bool secret = false, string? namedValueName = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(value);
        var parent = builder.Resource;
        var nv = new AzureApiManagementNamedValueResource(name, namedValueName ?? name, value, secret, parent);
        parent.NamedValues.Add(nv);
        return builder.ApplicationBuilder.AddResource(nv).ExcludeFromManifest();
    }

    /// <summary>
    /// Adds a secret parameter as a named value usable in policies as <c>{{displayName}}</c>. The value is passed to Pulumi as encrypted
    /// stack config instead of being written to <c>Pulumi.yaml</c>, and is always taken literally.
    /// </summary>
    /// <param name="builder">The API Management service.</param>
    /// <param name="name">The Aspire resource name, and the default for the other names.</param>
    /// <param name="value">The secret parameter that holds the value.</param>
    /// <param name="displayName">The name policies use. Defaults to <paramref name="name"/>.</param>
    /// <param name="namedValueName">The named value's identifier in API Management. Defaults to <paramref name="name"/>.</param>
    public static IResourceBuilder<AzureApiManagementNamedValueResource> AddSecretNamedValue(
        this IResourceBuilder<AzureApiManagementResource> builder, string name, IResourceBuilder<ParameterResource> value,
        string? displayName = null, string? namedValueName = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(value);
        var parent = builder.Resource;
        var parameter = value.Resource;
        if (!parameter.Secret) throw new ArgumentException($"Parameter '{parameter.Name}' is not secret.", nameof(value));
        var nv = new AzureApiManagementNamedValueResource(name, namedValueName ?? name, parameter.ValueExpression, secret: true, parent)
        {
            DisplayName = displayName ?? name,
            Parameter = parameter,
        };
        parent.NamedValues.Add(nv);
        return builder.ApplicationBuilder.AddResource(nv).ExcludeFromManifest();
    }

    /// <summary>Adds inbound policy statements (well-formed XML elements, without a <c>policies</c> envelope) at service scope.</summary>
    public static IResourceBuilder<AzureApiManagementResource> WithInboundPolicy(this IResourceBuilder<AzureApiManagementResource> builder, string policyXml)
    {
        ArgumentNullException.ThrowIfNull(builder);
        AzureApiManagementResource.ValidateFragment(policyXml, nameof(policyXml));
        if (builder.Resource.PolicyXml is not null) throw new InvalidOperationException("A complete policy is already set; it cannot be combined with inbound statements.");
        builder.Resource.InboundStatements.Add(policyXml);
        return builder;
    }

    /// <summary>Sets the complete service-scope policy document (a <c>policies</c> element).</summary>
    public static IResourceBuilder<AzureApiManagementResource> WithPolicy(this IResourceBuilder<AzureApiManagementResource> builder, string policyXml)
    {
        ArgumentNullException.ThrowIfNull(builder);
        AzureApiManagementResource.ValidateFragment(policyXml, nameof(policyXml));
        if (builder.Resource.InboundStatements.Count > 0) throw new InvalidOperationException("Inbound statements are already set; they cannot be combined with a complete policy.");
        builder.Resource.PolicyXml = policyXml;
        return builder;
    }

    /// <summary>Adds inbound policy statements at API scope.</summary>
    public static IResourceBuilder<AzureApiManagementApiResource> WithInboundPolicy(this IResourceBuilder<AzureApiManagementApiResource> builder, string policyXml)
    {
        ArgumentNullException.ThrowIfNull(builder);
        AzureApiManagementResource.ValidateFragment(policyXml, nameof(policyXml));
        if (builder.Resource.PolicyXml is not null) throw new InvalidOperationException("A complete policy is already set; it cannot be combined with inbound statements.");
        builder.Resource.InboundStatements.Add(policyXml);
        return builder;
    }

    /// <summary>Sets the complete API-scope policy document.</summary>
    public static IResourceBuilder<AzureApiManagementApiResource> WithPolicy(this IResourceBuilder<AzureApiManagementApiResource> builder, string policyXml)
    {
        ArgumentNullException.ThrowIfNull(builder);
        AzureApiManagementResource.ValidateFragment(policyXml, nameof(policyXml));
        if (builder.Resource.InboundStatements.Count > 0 || builder.Resource.Backend is not null)
            throw new InvalidOperationException("Inbound statements or a backend are already set; a complete policy replaces them. Include set-backend-service in the policy instead.");
        builder.Resource.PolicyXml = policyXml;
        return builder;
    }

    /// <summary>Adds inbound policy statements at operation scope.</summary>
    public static IResourceBuilder<AzureApiManagementOperationResource> WithInboundPolicy(this IResourceBuilder<AzureApiManagementOperationResource> builder, string policyXml)
    {
        ArgumentNullException.ThrowIfNull(builder);
        AzureApiManagementResource.ValidateFragment(policyXml, nameof(policyXml));
        if (builder.Resource.PolicyXml is not null) throw new InvalidOperationException("A complete policy is already set; it cannot be combined with inbound statements.");
        builder.Resource.InboundStatements.Add(policyXml);
        return builder;
    }

    /// <summary>Pulumi equivalent of <c>ConfigureInfrastructure</c>: customize the API Management service before the program is emitted.</summary>
    public static IResourceBuilder<AzureApiManagementResource> ConfigureInfrastructure(
        this IResourceBuilder<AzureApiManagementResource> builder, Action<PulumiApiManagementInfrastructure> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var owner = builder.Resource;
        return PulumiInfrastructureExtensions.ConfigureInfrastructure(builder, infra => configure(new PulumiApiManagementInfrastructure(infra, owner)));
    }

    private static void ValidateCapacity(AzureApiManagementSku sku, int capacity)
    {
        var (min, max) = sku switch
        {
            AzureApiManagementSku.Consumption => (0, 0),
            AzureApiManagementSku.Developer => (1, 1),
            AzureApiManagementSku.Basic => (1, 2),
            AzureApiManagementSku.BasicV2 => (1, 10),
            AzureApiManagementSku.Standard => (1, 4),
            AzureApiManagementSku.StandardV2 => (1, 10),
            AzureApiManagementSku.Premium => (1, 12),
            AzureApiManagementSku.PremiumV2 => (1, 30),
            _ => throw new ArgumentOutOfRangeException(nameof(sku)),
        };
        if (capacity < min || capacity > max)
            throw new ArgumentException($"The {sku} tier supports a capacity of {(min == max ? min.ToString() : $"{min} to {max}")}, not {capacity}.", "options");
    }
}
