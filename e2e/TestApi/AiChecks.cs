using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Azure.AI.OpenAI;
using Azure.Core;
using Azure.Identity;
using Azure.Search.Documents.Indexes;
using Azure.Search.Documents.Indexes.Models;
using Azure.Storage.Blobs;

namespace TestApi;

/// <summary>Search, Data Explorer, Azure OpenAI, Foundry and the sandbox checks.</summary>
internal static class AiChecks
{
    private static readonly TokenCredential Credential = new DefaultAzureCredential();
    private static readonly HttpClient Http = new();

    public static void Register(WebApplicationBuilder builder, string name)
    {
        switch (name)
        {
            case "search":
                builder.AddKeyedAzureSearchClient(name);
                break;
            case "kustodb" or "llm" or "embed" or "agent":
                break;
            case "noidentity":
                builder.AddKeyedAzureBlobServiceClient("blobs");
                break;
            case "egress":
                break;
            default:
                throw new InvalidOperationException($"E2E:Checks names '{name}', which has no check.");
        }
    }

    public static Task RunAsync(IServiceProvider services, string name, CancellationToken cancellationToken)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        return name switch
        {
            "search" => SearchAsync(services.GetRequiredKeyedService<SearchIndexClient>(name), cancellationToken),
            "kustodb" => KustoAsync(configuration.GetConnectionString(name)!, cancellationToken),
            "llm" => ChatAsync(configuration.GetConnectionString(name)!, cancellationToken),
            "embed" => EmbedAsync(configuration.GetConnectionString(name)!, cancellationToken),
            "agent" => AgentAsync(configuration.GetConnectionString(name)!, configuration["E2E:Agent"]!, cancellationToken),
            "noidentity" => NoIdentityAsync(services.GetRequiredKeyedService<BlobServiceClient>("blobs"), cancellationToken),
            "egress" => EgressAsync(cancellationToken),
            _ => throw new InvalidOperationException($"No check for '{name}'."),
        };
    }

    private static string Part(string connection, string key) =>
        connection.Split(';').Single(part => part.StartsWith($"{key}=", StringComparison.OrdinalIgnoreCase))[(key.Length + 1)..];

    private static async Task SearchAsync(SearchIndexClient client, CancellationToken cancellationToken)
    {
        var id = $"e2e{Guid.NewGuid():N}";
        await client.CreateIndexAsync(new SearchIndex(id, [new SimpleField("id", SearchFieldDataType.String) { IsKey = true }, new SearchableField("text")]), cancellationToken);
        await Cleanup.ThenDeleteAsync(
            async () =>
            {
                var search = client.GetSearchClient(id);
                await search.UploadDocumentsAsync([new Dictionary<string, object> { ["id"] = "1", ["text"] = id }], cancellationToken: cancellationToken);
                // Indexing takes a moment.
                while (true)
                {
                    var results = await search.SearchAsync<Dictionary<string, object>>(id, cancellationToken: cancellationToken);
                    await foreach (var result in results.Value.GetResultsAsync())
                    {
                        if (result.Document["text"].ToString() == id)
                        {
                            return;
                        }
                    }

                    await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
                }
            },
            token => client.DeleteIndexAsync(id, token));
    }

    private static async Task<JsonDocument> PostAsync(string url, string scope, object body, CancellationToken cancellationToken)
    {
        var token = await Credential.GetTokenAsync(new TokenRequestContext([scope]), cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        using var response = await Http.SendAsync(request, cancellationToken);
        var content = await response.Content.ReadAsStringAsync(cancellationToken);
        return response.IsSuccessStatusCode
            ? JsonDocument.Parse(content)
            : throw new InvalidOperationException($"{(int)response.StatusCode} from {new Uri(url).AbsolutePath}: {content.ReplaceLineEndings(" ")[..Math.Min(400, content.ReplaceLineEndings(" ").Length)]}");
    }

    /// <summary>Reads the table of the creation script, then ingests into a table of its own and queries it.</summary>
    private static async Task KustoAsync(string connection, CancellationToken cancellationToken)
    {
        var cluster = Part(connection, "Data Source").TrimEnd('/');
        var database = Part(connection, "Initial Catalog");
        var id = $"e2e{Guid.NewGuid():N}";

        async Task<JsonDocument> Run(string kind, string command) =>
            await PostAsync($"{cluster}/v1/rest/{kind}", $"{cluster}/.default", new { db = database, csl = command }, cancellationToken);

        static long Count(JsonDocument result) => result.RootElement.GetProperty("Tables")[0].GetProperty("Rows")[0][0].GetInt64();

        (await Run("query", "Seeded | count")).Dispose();
        (await Run("mgmt", $".create table {id} (Id:string)")).Dispose();
        await Cleanup.ThenDeleteAsync(
            async () =>
            {
                (await Run("mgmt", $".ingest inline into table {id} <|\n{id}")).Dispose();
                while (true)
                {
                    using var result = await Run("query", $"{id} | where Id == '{id}' | count");
                    if (Count(result) == 1)
                    {
                        return;
                    }

                    await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
                }
            },
            async token => (await Run("mgmt", $".drop table {id}")).Dispose());
    }

    private static AzureOpenAIClient OpenAI(string connection) => new(new Uri(Part(connection, "Endpoint")), Credential);

    private static async Task ChatAsync(string connection, CancellationToken cancellationToken)
    {
        var chat = OpenAI(connection).GetChatClient(Part(connection, "Deployment"));
        var answer = await chat.CompleteChatAsync([new global::OpenAI.Chat.UserChatMessage("Reply with the word pong.")], cancellationToken: cancellationToken);
        if (!answer.Value.Content[0].Text.Contains("pong", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"The model answered '{answer.Value.Content[0].Text}'.");
        }
    }

    private static async Task EmbedAsync(string connection, CancellationToken cancellationToken)
    {
        var embeddings = OpenAI(connection).GetEmbeddingClient(Part(connection, "Deployment"));
        var vector = await embeddings.GenerateEmbeddingAsync("round trip", cancellationToken: cancellationToken);
        if (vector.Value.ToFloats().Length == 0)
        {
            throw new InvalidOperationException("The embedding is empty.");
        }
    }

    /// <summary>Asks the deployed prompt agent, on the project endpoint of the connection, to run code.</summary>
    private static async Task AgentAsync(string connection, string agent, CancellationToken cancellationToken)
    {
        using var response = await PostAsync(
            $"{Part(connection, "Endpoint").TrimEnd('/')}/openai/v1/responses",
            "https://ai.azure.com/.default",
            new { input = "Use the code interpreter to compute 1234 * 5678 and reply with the number only.", agent_reference = new { type = "agent_reference", name = agent } },
            cancellationToken);
        var text = response.RootElement.GetRawText();
        if (!text.Contains("7006652", StringComparison.Ordinal) && !text.Contains("7,006,652", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Unexpected answer: {text[..Math.Min(400, text.Length)]}");
        }

        if (!text.Contains("code_interpreter_call", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The agent answered without running its code interpreter.");
        }
    }

    // A sandbox without WithSandboxIdentity: the storage host is open to it, but it has nothing to sign in with.
    private static async Task NoIdentityAsync(BlobServiceClient blobs, CancellationToken cancellationToken)
    {
        try
        {
            await blobs.GetPropertiesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is AuthenticationFailedException or CredentialUnavailableException)
        {
            return;
        }

        throw new InvalidOperationException("The app signed in to storage without an identity of its own.");
    }

    // A host that the app does not reference must be blocked.
    private static async Task EgressAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            using var response = await Http.GetAsync("https://example.com/", timeout.Token);
            if (response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException("example.com was reachable.");
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
        }
    }
}
