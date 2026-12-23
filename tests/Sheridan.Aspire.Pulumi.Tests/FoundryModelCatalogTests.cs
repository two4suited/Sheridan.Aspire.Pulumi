using System.Reflection;
using Xunit;
using Ours = Sheridan.Aspire.Pulumi.Azure.Foundry.FoundryModel;

namespace Sheridan.Aspire.Pulumi.Tests;

/// <summary>
/// Compares the model catalog with that of the official Aspire.Hosting.Foundry package the test project downloads, so that
/// raising <c>OfficialFoundryVersion</c> there shows what has to change in FoundryModel.cs.
/// </summary>
public sealed class FoundryModelCatalogTests
{
    // Entries the official catalog no longer has, kept so that code using them still compiles.
    private static readonly string[] OnlyOurs = ["Meta.MuseSpark Muse-Spark 1 Meta"];

    [Fact]
    public void Catalog_matches_the_official_one()
    {
        var assembly = Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, "official", "Aspire.Hosting.Foundry.dll"));
        var official = Entries(assembly.GetType("Aspire.Hosting.Foundry.FoundryModel", throwOnError: true)!);
        var ours = Entries(typeof(Ours));

        Assert.NotEmpty(official);
        Assert.Empty(official.Except(ours));
        Assert.Equal(OnlyOurs, ours.Except(official));
    }

    // "Publisher.Field name version format", without the models that only run in Foundry Local.
    private static List<string> Entries(Type catalog) =>
        catalog.GetNestedTypes()
            .Where(publisher => publisher.Name != "Local")
            .SelectMany(publisher => publisher.GetFields(BindingFlags.Public | BindingFlags.Static)
                .Select(field => $"{publisher.Name}.{field.Name} {Describe(field.GetValue(null)!)}"))
            .Order(StringComparer.Ordinal)
            .ToList();

    private static string Describe(object model) =>
        string.Join(' ', new[] { "Name", "Version", "Format" }.Select(p => model.GetType().GetProperty(p)!.GetValue(model)));
}
