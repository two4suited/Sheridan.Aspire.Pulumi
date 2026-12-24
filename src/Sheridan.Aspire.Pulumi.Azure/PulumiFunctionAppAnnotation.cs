using Aspire.Hosting.ApplicationModel;

namespace Sheridan.Aspire.Pulumi.Azure;

/// <summary>Marks a compute resource that is an Azure Functions app, for compute environments that create those differently.</summary>
public sealed class PulumiFunctionAppAnnotation : IResourceAnnotation;
