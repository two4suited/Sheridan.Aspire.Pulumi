using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;
using Sheridan.Aspire.Pulumi.Azure.Base;
using Sheridan.Aspire.Pulumi.Azure.Network;

namespace Sheridan.Aspire.Pulumi.Azure.Storage;

/// <summary>
/// An Azure Storage account provisioned by Pulumi (azure-native), mirroring Aspire.Hosting.Azure.Storage's Bicep:
/// StorageV2 / Standard_GRS / Hot / TLS1_2 / shared-key access disabled, with blob, queue and table services and
/// the containers, queues and tables added to the builder. Compute environments hosting an app that references the
/// account (or one of its blob/queue/table children) are granted the matching Storage * Data Contributor role.
/// </summary>
public sealed class AzureStorageResource(string name) : PulumiAzureResource(name), IPulumiAzureResourceWithId, IPulumiFunctionsBindingSource, IPulumiExistingResource
{
    void IPulumiExistingResource.SetExisting(string name, string? resourceGroupName)
    {
        ExistingAccountName = name;
        ExistingAccountResourceGroup = resourceGroupName;
        // Also marks a resource group as configured so none is created just for the lookup.
        if (resourceGroupName is not null) UseResourceGroupOfExisting(resourceGroupName);
    }

    string IPulumiAzureResourceWithId.IdExpression => $"${{{Id}.id}}";
    public const string BlobDataContributorRoleId = AzureRoleDefinitions.StorageBlobDataContributor;
    public const string QueueDataContributorRoleId = "974c5e8b-45b9-4653-ba55-5f855dd0fb88";
    public const string TableDataContributorRoleId = "0a9a7e1f-b9d0-4cc4-a60d-0319b160aaa3";

    /// <summary>Storage SKU (default Standard_GRS, as in the official integration).</summary>
    public string Sku { get; set; } = "Standard_GRS";

    public AzureStorageEmulatorResource? Emulator { get; set; }

    /// <summary>True once <c>AddDataLake</c>/<c>AddDataLakeFileSystem</c> was called: the account is created with a hierarchical namespace (Data Lake Storage Gen2). Not supported by the emulator.</summary>
    public bool IsHnsEnabled { get; internal set; }

    /// <summary>True once <c>RunAsEmulator</c> was called, also when publishing (where no emulator resource is created).</summary>
    internal bool EmulatorRequested { get; set; }

    /// <summary>The first Data Lake service added (or created on demand by <c>AddDataLakeFileSystem</c>); the parent of file systems added to the account.</summary>
    internal IResourceBuilder<AzureDataLakeStorageResource>? ImplicitDataLakeService { get; set; }

    /// <summary>Name of an existing storage account (set by <c>AsExisting</c>/<c>PublishAsExisting</c>); when set, the account itself is not created.</summary>
    public string? ExistingAccountName { get; internal set; }

    /// <summary>Resource group of the existing account (set by <c>AsExisting</c>); null means the resource group configured for this resource.</summary>
    public string? ExistingAccountResourceGroup { get; internal set; }

    /// <summary>Service endpoints supplied by <c>RunAsExisting</c> for local runs (run mode only); used instead of the deployed stack outputs.</summary>
    internal StorageRunEndpoints? RunEndpoints { get; set; }

    public List<AzureBlobStorageResource> BlobServices { get; } = [];
    public List<AzureQueueStorageResource> QueueServices { get; } = [];
    public List<AzureTableStorageResource> TableServices { get; } = [];
    public List<AzureDataLakeStorageResource> DataLakeServices { get; } = [];
    public List<AzureDataLakeStorageFileSystemResource> DataLakeFileSystems { get; } = [];
    public List<AzureBlobStorageContainerResource> BlobContainers { get; } = [];
    public List<AzureQueueStorageQueueResource> Queues { get; } = [];

    /// <summary>Every child resource added to the account (services, containers and queues).</summary>
    internal IEnumerable<IResource> Children =>
        BlobServices.Cast<IResource>().Concat(QueueServices).Concat(TableServices).Concat(DataLakeServices)
            .Concat(BlobContainers).Concat(Queues).Concat(DataLakeFileSystems);

    /// <summary>Publishes <paramref name="state"/> for the account and each of its children (the dashboard shows Unknown otherwise).</summary>
    internal async Task PublishStateAsync(ResourceNotificationService notifications, string state)
    {
        foreach (var resource in Children.Prepend(this))
            await notifications.PublishUpdateAsync(resource, s => s with { State = state }).ConfigureAwait(false);
    }

    /// <summary>
    /// Makes every resource that references the account or one of its children wait for the account (which is only Running once
    /// it is usable). <paramref name="skip"/> are resources that belong to the account itself.
    /// </summary>
    internal void AddWaitForReferencing(DistributedApplicationModel model, IResource skip)
    {
        var related = new HashSet<IResource>(Children.Prepend(this));
        foreach (var resource in model.Resources)
        {
            if (related.Contains(resource) || resource == skip) continue;
            var references = resource.Annotations.OfType<ResourceRelationshipAnnotation>()
                .Where(a => a.Type == "Reference" && related.Contains(a.Resource));
            if (references.Any() && !resource.Annotations.OfType<WaitAnnotation>().Any(w => w.Resource == this))
                resource.Annotations.Add(new WaitAnnotation(this, WaitType.WaitUntilHealthy));
        }
    }

    internal PulumiOutputReference OutputRef(string suffix) =>
        Output(suffix);

    public PulumiOutputReference BlobEndpoint => OutputRef("BlobEndpoint");
    public PulumiOutputReference DataLakeEndpoint => OutputRef("DataLakeEndpoint");
    public PulumiOutputReference QueueEndpoint => OutputRef("QueueEndpoint");
    public PulumiOutputReference TableEndpoint => OutputRef("TableEndpoint");
    public PulumiOutputReference NameOutput => OutputRef("Name");

    /// <summary>Connection value of a service: the Azurite connection string when emulated, otherwise the service endpoint.</summary>
    internal ReferenceExpression BlobConnection => Emulator is { } e ? EmulatorConnection(e, "blob") : RunEndpoints?.Blob ?? ReferenceExpression.Create($"{BlobEndpoint}");
    internal ReferenceExpression QueueConnection => Emulator is { } e ? EmulatorConnection(e, "queue") : RunEndpoints?.Queue ?? ReferenceExpression.Create($"{QueueEndpoint}");
    internal ReferenceExpression TableConnection => Emulator is { } e ? EmulatorConnection(e, "table") : RunEndpoints?.Table ?? ReferenceExpression.Create($"{TableEndpoint}");

    internal ReferenceExpression DataLakeConnection => Emulator is not null
        ? throw new InvalidOperationException("Emulator currently does not support data lake.")
        : RunEndpoints?.DataLake ?? ReferenceExpression.Create($"{DataLakeEndpoint}");

    void IPulumiFunctionsBindingSource.ApplyFunctionsConfiguration(IDictionary<string, object> target, string connectionName) =>
        ApplyFunctionsConfiguration(target, connectionName, blobs: true, queues: true, tables: true, dataLake: Emulator is null);

    /// <summary>Settings of the Functions host (<c>{connection}__blobServiceUri</c>, or the Azurite connection string) and of the Aspire clients of the given services.</summary>
    internal void ApplyFunctionsConfiguration(
        IDictionary<string, object> target, string connectionName, bool blobs = false, bool queues = false, bool tables = false, bool dataLake = false)
    {
        if (Emulator is { } e)
        {
            if (dataLake) _ = DataLakeConnection; // throws: Azurite has no Data Lake endpoint
            const string acct = AzureStorageEmulatorResource.AccountName;
            var value = ReferenceExpression.Create(
                $"DefaultEndpointsProtocol=http;AccountName={acct};AccountKey={AzureStorageEmulatorResource.AccountKey};BlobEndpoint={EmulatorUrl(e, "blob")};QueueEndpoint={EmulatorUrl(e, "queue")};TableEndpoint={EmulatorUrl(e, "table")};");
            target[connectionName] = value;
            if (blobs) target[$"Aspire__Azure__Storage__Blobs__{connectionName}__ConnectionString"] = value;
            if (queues) target[$"Aspire__Azure__Storage__Queues__{connectionName}__ConnectionString"] = value;
            if (tables) target[$"Aspire__Azure__Data__Tables__{connectionName}__ConnectionString"] = value;
            return;
        }
        // Blob and Data Lake triggers keep their poison messages in queues.
        if (queues || blobs || dataLake) target[connectionName + "__queueServiceUri"] = QueueConnection;
        if (blobs)
        {
            target[connectionName + "__blobServiceUri"] = BlobConnection;
            target[$"Aspire__Azure__Storage__Blobs__{connectionName}__ServiceUri"] = BlobConnection;
        }
        if (queues) target[$"Aspire__Azure__Storage__Queues__{connectionName}__ServiceUri"] = QueueConnection;
        if (tables)
        {
            target[connectionName + "__tableServiceUri"] = TableConnection;
            target[$"Aspire__Azure__Data__Tables__{connectionName}__ServiceUri"] = TableConnection;
        }
        if (dataLake)
        {
            target[connectionName + "__dataLakeServiceUri"] = DataLakeConnection;
            target[$"Aspire__Azure__Storage__Files__DataLake__{connectionName}__ServiceUri"] = DataLakeConnection;
        }
    }

    private static ReferenceExpression EmulatorConnection(AzureStorageEmulatorResource e, string service) =>
        ReferenceExpression.Create($"DefaultEndpointsProtocol=http;AccountName={AzureStorageEmulatorResource.AccountName};AccountKey={AzureStorageEmulatorResource.AccountKey};{char.ToUpperInvariant(service[0]) + service[1..]}Endpoint={EmulatorUrl(e, service)};");

    // The IPv4 address, as upstream: Azure.Storage.Blobs reads the account name from the path only when the host is an
    // IP address or the port is a well-known emulator port (which is why containers, on port 10000, work by name).
    // With "localhost" and a random port it takes the account for the container, and uploading a blob fails.
    private static ReferenceExpression EmulatorUrl(AzureStorageEmulatorResource e, string service)
    {
        var endpoint = e.GetEndpoint(service);
        return ReferenceExpression.Create(
            $"{endpoint.Property(EndpointProperty.Scheme)}://{endpoint.Property(EndpointProperty.IPV4Host)}:{endpoint.Property(EndpointProperty.Port)}/{AzureStorageEmulatorResource.AccountName}");
    }

    /// <summary>Emits the <c>getStorageAccount</c> lookup (under the account's id) and returns the resource group the account and its children live in.</summary>
    internal string AddExistingLookup(PulumiProgram program, string rg)
    {
        if (ExistingAccountResourceGroup is null && !HasConfiguredResourceGroup)
            throw new InvalidOperationException(
                $"'{Name}' is an existing storage account but no resource group is known. Pass resourceGroupName to AsExisting/PublishAsExisting, or add it with a resource group that is AsExisting.");
        rg = ExistingAccountResourceGroup ?? rg;
        // The lookup variable shares the account's id, so ${id}.name / .id / .primaryEndpoints.* resolve as for a created account.
        program.Variables[Id] = new Dictionary<string, object?>
        {
            ["fn::invoke"] = new Dictionary<string, object?>
            {
                ["function"] = "azure-native:storage:getStorageAccount",
                ["arguments"] = new Dictionary<string, object?> { ["resourceGroupName"] = rg, ["accountName"] = ExistingAccountName },
            },
        };
        return rg;
    }

    protected override Task ContributeResourcesAsync(PulumiProgram program, PipelineStepContext context, string rg, string location)
    {
        EmitResources(program, rg, location, context.Model.HasPrivateEndpoint(this));
        AddRoleAssignments(program, context);
        Provisioning.PulumiInfrastructureExtensions.ApplyInfrastructureCallbacks(this, program);
        return Task.CompletedTask;
    }

    /// <summary>Emits the account (or its lookup), its services, containers, queues and outputs.</summary>
    internal void EmitResources(PulumiProgram program, string rg, string location, bool hasPrivateEndpoint = false)
    {
        if (ExistingAccountName is not null)
            rg = AddExistingLookup(program, rg);
        else
        // Account names are global, 3-24 lowercase alphanumerics: {project}{name}{stack}, shortened with a hash when too long.
        // An infra target: role assignments are created in the targeted provision pass and depend on the account.
        program.AddInfraResource(Id, "azure-native:storage:StorageAccount", new Dictionary<string, object?>
        {
            ["type"] = "azure-native:storage:StorageAccount",
            ["properties"] = new Dictionary<string, object?>
            {
                ["accountName"] = NameFor(AzureNameKind.StorageAccount),
                ["resourceGroupName"] = rg,
                ["location"] = location,
                ["kind"] = "StorageV2",
                ["sku"] = new Dictionary<string, object?> { ["name"] = Sku },
                ["accessTier"] = "Hot",
                ["allowSharedKeyAccess"] = false,
                ["isHnsEnabled"] = IsHnsEnabled,
                ["minimumTlsVersion"] = "TLS1_2",
                ["networkRuleSet"] = new Dictionary<string, object?> { ["defaultAction"] = "Allow" },
                ["tags"] = new Dictionary<string, object?> { ["aspire-resource-name"] = Name },
            },
        });
        if (ExistingAccountName is null && (IsSecuredByPerimeter || hasPrivateEndpoint))
            ((Dictionary<string, object?>)((Dictionary<string, object?>)program.Resources[Id]!)["properties"]!)["publicNetworkAccess"] =
                IsSecuredByPerimeter ? "SecuredByPerimeter" : "Disabled";

        Dictionary<string, object?> Child(string type, Dictionary<string, object?> extra)
        {
            var props = new Dictionary<string, object?> { ["resourceGroupName"] = rg, ["accountName"] = $"${{{Id}.name}}" };
            foreach (var (k, v) in extra) props[k] = v;
            return new() { ["type"] = type, ["properties"] = props };
        }

        // The default service resources exist whenever the corresponding child is added (as in the official Bicep).
        if (BlobServices.Count > 0 || BlobContainers.Count > 0 || DataLakeFileSystems.Count > 0)
            program.Resources[$"{Id}BlobService"] = Child("azure-native:storage:BlobServiceProperties", new() { ["blobServicesName"] = "default" });
        if (QueueServices.Count > 0 || Queues.Count > 0)
            program.Resources[$"{Id}QueueService"] = Child("azure-native:storage:QueueServiceProperties", new() { ["queueServiceName"] = "default" });
        if (TableServices.Count > 0)
            program.Resources[$"{Id}TableService"] = Child("azure-native:storage:TableServiceProperties", new() { ["tableServiceName"] = "default" });

        foreach (var c in BlobContainers)
        {
            using var cScope = program.BeginResource(c);
            var d = Child("azure-native:storage:BlobContainer", new() { ["containerName"] = c.BlobContainerName });
            d["options"] = new Dictionary<string, object?> { ["dependsOn"] = new List<object?> { $"${{{Id}BlobService}}" } };
            program.Resources[$"{Id}{c.Id}"] = d;
        }

        // Data Lake file systems are blob containers of a hierarchical-namespace account.
        foreach (var fs in DataLakeFileSystems)
        {
            using var fsScope = program.BeginResource(fs);
            var d = Child("azure-native:storage:BlobContainer", new() { ["containerName"] = fs.DataLakeFileSystemName });
            d["options"] = new Dictionary<string, object?> { ["dependsOn"] = new List<object?> { $"${{{Id}BlobService}}" } };
            program.Resources[$"{Id}{fs.Id}"] = d;
        }

        foreach (var q in Queues)
        {
            using var qScope = program.BeginResource(q);
            var d = Child("azure-native:storage:Queue", new() { ["queueName"] = q.QueueName });
            d["options"] = new Dictionary<string, object?> { ["dependsOn"] = new List<object?> { $"${{{Id}QueueService}}" } };
            program.Resources[$"{Id}{q.Id}"] = d;
        }

        program.Outputs[$"{Id}BlobEndpoint"] = $"${{{Id}.primaryEndpoints.blob}}";
        program.Outputs[$"{Id}DataLakeEndpoint"] = $"${{{Id}.primaryEndpoints.dfs}}";
        program.Outputs[$"{Id}QueueEndpoint"] = $"${{{Id}.primaryEndpoints.queue}}";
        program.Outputs[$"{Id}TableEndpoint"] = $"${{{Id}.primaryEndpoints.table}}";
        program.Outputs[$"{Id}Name"] = $"${{{Id}.name}}";
        program.Outputs[$"{Id}Id"] = $"${{{Id}.id}}";
    }

    /// <summary>The short names (kept stable for existing stacks) of the roles granted by default.</summary>
    private static readonly Dictionary<string, string> DefaultRoleNames = new()
    {
        [BlobDataContributorRoleId] = "Blob",
        [QueueDataContributorRoleId] = "Queue",
        [TableDataContributorRoleId] = "Table",
    };

    /// <summary>
    /// Grants each compute environment hosting a referencing app the data-plane roles for the referenced services: the Blob, Queue
    /// and Table Data Contributor roles matching what is referenced, or the roles given to <c>WithRoleAssignments</c> instead.
    /// </summary>
    private void AddRoleAssignments(PulumiProgram program, PipelineStepContext ctx)
    {
        foreach (var ((env, roleId), roleName) in ComputeRoleGrants(ctx.Model.GetComputeResources()))
        {
            var envId = PulumiAzureProgramExtensions.ToPulumiId(env.Name);
            program.AddRoleAssignment($"{Id}{envId}{roleName}RoleAssignment", env.PrincipalIdExpression, roleId, $"${{{Id}.id}}");
        }
    }

    /// <summary>The (compute environment identity, role definition id) pairs to grant, with the name used for each assignment.</summary>
    internal Dictionary<(IPulumiManagedIdentityResource Env, string RoleId), string> ComputeRoleGrants(IEnumerable<IResource> computeResources)
    {
        var children = new List<(IResource Resource, string RoleId)>();
        children.AddRange(BlobServices.Select(s => ((IResource)s, BlobDataContributorRoleId)));
        children.AddRange(BlobContainers.Select(s => ((IResource)s, BlobDataContributorRoleId)));
        children.AddRange(DataLakeServices.Select(s => ((IResource)s, BlobDataContributorRoleId)));
        children.AddRange(DataLakeFileSystems.Select(s => ((IResource)s, BlobDataContributorRoleId)));
        children.AddRange(QueueServices.Select(s => ((IResource)s, QueueDataContributorRoleId)));
        children.AddRange(Queues.Select(s => ((IResource)s, QueueDataContributorRoleId)));
        children.AddRange(TableServices.Select(s => ((IResource)s, TableDataContributorRoleId)));

        // Keyed by role definition so two consumers (or a default and a custom grant) never create the same assignment twice.
        var wanted = new Dictionary<(IPulumiManagedIdentityResource Env, string RoleId), string>();
        foreach (var app in computeResources)
        {
            var referenced = app.Annotations.OfType<ResourceRelationshipAnnotation>().Select(a => a.Resource).ToList();
            var referencesAccount = referenced.Contains(this);
            var referencedChildren = children.Where(c => referenced.Contains(c.Resource)).ToList();
            var custom = app.Annotations.OfType<AzureStorageRoleAnnotation>().Where(a => a.Storage == this).ToList();
            // Explicit WithRoleAssignments applies on its own (as upstream); the defaults need a reference.
            if (!referencesAccount && referencedChildren.Count == 0 && custom.Count == 0) continue;

            var roleIds = custom.Count > 0
                ? custom.SelectMany(a => a.Roles).Select(r => (Id: AzureStorageRoles.RoleDefinitionId(r), Name: r.ToString())).ToList()
                : (referencesAccount
                    // Referencing the account itself grants all three data-plane roles.
                    ? DefaultRoleNames.Select(kv => (Id: kv.Key, Name: kv.Value))
                    : referencedChildren.Select(c => (Id: c.RoleId, Name: DefaultRoleNames[c.RoleId]))).ToList();

            foreach (var env in app.GetManagedIdentities(this))
                foreach (var (roleId, roleName) in roleIds)
                    wanted.TryAdd((env, roleId), DefaultRoleNames.GetValueOrDefault(roleId, roleName));
        }

        return wanted;
    }
}

/// <summary>Azurite, run locally in place of the Pulumi-provisioned account.</summary>
public sealed class AzureStorageEmulatorResource(AzureStorageResource innerResource) : ContainerResource(innerResource.Name + "-emulator")
{
    /// <summary>Azurite's fixed, publicly documented development account.</summary>
    public const string AccountName = "devstoreaccount1";
    public const string AccountKey = "Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw==";

    public AzureStorageResource InnerResource { get; } = innerResource;
}

/// <summary>Blob service of an <see cref="AzureStorageResource"/> (connection string = blob endpoint).</summary>
public sealed class AzureBlobStorageResource(string name, AzureStorageResource parent) : Resource(name), IResourceWithConnectionString, IResourceWithParent<AzureStorageResource>, IPulumiFunctionsBindingSource, IPulumiPrivateEndpointTarget
{
    string IPulumiAzureResourceWithId.IdExpression => ((IPulumiAzureResourceWithId)Parent).IdExpression;
    string IPulumiPrivateEndpointTarget.PrivateLinkGroupId => "blob";
    string IPulumiPrivateEndpointTarget.PrivateDnsZoneName => "privatelink.blob.core.windows.net";

    public AzureStorageResource Parent { get; } = parent;

    public ReferenceExpression ConnectionStringExpression => Parent.BlobConnection;

    void IPulumiFunctionsBindingSource.ApplyFunctionsConfiguration(IDictionary<string, object> target, string connectionName) =>
        Parent.ApplyFunctionsConfiguration(target, connectionName, blobs: true);
}

/// <summary>Queue service of an <see cref="AzureStorageResource"/> (connection string = queue endpoint).</summary>
public sealed class AzureQueueStorageResource(string name, AzureStorageResource parent) : Resource(name), IResourceWithConnectionString, IResourceWithParent<AzureStorageResource>, IPulumiFunctionsBindingSource, IPulumiPrivateEndpointTarget
{
    string IPulumiAzureResourceWithId.IdExpression => ((IPulumiAzureResourceWithId)Parent).IdExpression;
    string IPulumiPrivateEndpointTarget.PrivateLinkGroupId => "queue";
    string IPulumiPrivateEndpointTarget.PrivateDnsZoneName => "privatelink.queue.core.windows.net";

    public AzureStorageResource Parent { get; } = parent;

    public ReferenceExpression ConnectionStringExpression => Parent.QueueConnection;

    void IPulumiFunctionsBindingSource.ApplyFunctionsConfiguration(IDictionary<string, object> target, string connectionName) =>
        Parent.ApplyFunctionsConfiguration(target, connectionName, queues: true);
}

/// <summary>Table service of an <see cref="AzureStorageResource"/> (connection string = table endpoint).</summary>
public sealed class AzureTableStorageResource(string name, AzureStorageResource parent) : Resource(name), IResourceWithConnectionString, IResourceWithParent<AzureStorageResource>, IPulumiFunctionsBindingSource, IPulumiPrivateEndpointTarget
{
    string IPulumiAzureResourceWithId.IdExpression => ((IPulumiAzureResourceWithId)Parent).IdExpression;
    string IPulumiPrivateEndpointTarget.PrivateLinkGroupId => "table";
    string IPulumiPrivateEndpointTarget.PrivateDnsZoneName => "privatelink.table.core.windows.net";

    public AzureStorageResource Parent { get; } = parent;

    public ReferenceExpression ConnectionStringExpression => Parent.TableConnection;

    void IPulumiFunctionsBindingSource.ApplyFunctionsConfiguration(IDictionary<string, object> target, string connectionName) =>
        Parent.ApplyFunctionsConfiguration(target, connectionName, tables: true);
}

/// <summary>A blob container in the account (connection string = <c>Endpoint=...;ContainerName=...</c>, or the Azurite connection string with <c>ContainerName</c>).</summary>
public sealed class AzureBlobStorageContainerResource(string name, string blobContainerName, AzureStorageResource parent) : Resource(name), IResourceWithConnectionString, IResourceWithParent<AzureStorageResource>
{
    public AzureStorageResource Parent { get; } = parent;
    public string BlobContainerName { get; } = blobContainerName;
    internal string Id => PulumiAzureProgramExtensions.ToPulumiId(Name);

    public ReferenceExpression ConnectionStringExpression => Parent.Emulator is not null
        ? ReferenceExpression.Create($"{Parent.BlobConnection}ContainerName={BlobContainerName};")
        : ReferenceExpression.Create($"Endpoint={Parent.BlobConnection};ContainerName={BlobContainerName};");
}

/// <summary>A queue in the account (connection string = <c>Endpoint=...;QueueName=...</c>, or the Azurite connection string with <c>QueueName</c>).</summary>
public sealed class AzureQueueStorageQueueResource(string name, string queueName, AzureStorageResource parent) : Resource(name), IResourceWithConnectionString, IResourceWithParent<AzureStorageResource>
{
    public AzureStorageResource Parent { get; } = parent;
    public string QueueName { get; } = queueName;
    internal string Id => PulumiAzureProgramExtensions.ToPulumiId(Name);

    public ReferenceExpression ConnectionStringExpression => Parent.Emulator is not null
        ? ReferenceExpression.Create($"{Parent.QueueConnection}QueueName={QueueName};")
        : ReferenceExpression.Create($"Endpoint={Parent.QueueConnection};QueueName={QueueName};");
}

/// <summary>The service endpoints of an existing account, used for local runs.</summary>
internal sealed record StorageRunEndpoints(ReferenceExpression Blob, ReferenceExpression Queue, ReferenceExpression Table, ReferenceExpression DataLake);

/// <summary>Azure Data Lake Storage service of an <see cref="AzureStorageResource"/> (connection string = dfs endpoint). Not available with the emulator.</summary>
public sealed class AzureDataLakeStorageResource(string name, AzureStorageResource parent) : Resource(name), IResourceWithConnectionString, IResourceWithParent<AzureStorageResource>, IPulumiFunctionsBindingSource, IPulumiPrivateEndpointTarget
{
    string IPulumiAzureResourceWithId.IdExpression => ((IPulumiAzureResourceWithId)Parent).IdExpression;
    string IPulumiPrivateEndpointTarget.PrivateLinkGroupId => "dfs";
    string IPulumiPrivateEndpointTarget.PrivateDnsZoneName => "privatelink.dfs.core.windows.net";

    public AzureStorageResource Parent { get; } = parent;

    public ReferenceExpression ConnectionStringExpression => Parent.DataLakeConnection;

    void IPulumiFunctionsBindingSource.ApplyFunctionsConfiguration(IDictionary<string, object> target, string connectionName) =>
        Parent.ApplyFunctionsConfiguration(target, connectionName, dataLake: true);

    internal ReferenceExpression GetConnectionString(string? fileSystemName) =>
        string.IsNullOrEmpty(fileSystemName)
            ? ConnectionStringExpression
            : ReferenceExpression.Create($"Endpoint={ConnectionStringExpression};FileSystemName={fileSystemName}");
}

/// <summary>A Data Lake file system, a blob container of a hierarchical-namespace account (connection string = <c>Endpoint=...;FileSystemName=...</c>).</summary>
public sealed class AzureDataLakeStorageFileSystemResource(string name, string dataLakeFileSystemName, AzureDataLakeStorageResource parent) : Resource(name), IResourceWithConnectionString, IResourceWithParent<AzureDataLakeStorageResource>
{
    public AzureDataLakeStorageResource Parent { get; } = parent;
    public string DataLakeFileSystemName { get; } = dataLakeFileSystemName;
    internal string Id => PulumiAzureProgramExtensions.ToPulumiId(Name);

    public ReferenceExpression ConnectionStringExpression => Parent.GetConnectionString(DataLakeFileSystemName);
}
