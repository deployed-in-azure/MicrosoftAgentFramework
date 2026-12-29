using Azure;
using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Storage.Blobs;
using Microsoft.Extensions.AI;
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace _18_SelfHostedAgent_AgentId_BlobStorage
{
    public record Invoice(string InvoiceNumber, string Vendor, decimal Total, string? Notes);

    public record InvoiceToolResult(string Container, string ActingAs, int Status, string? Error, string? ErrorSource, List<Invoice> Invoices);

    public class InvoiceStorage(string accountName)
    {
        private static readonly HttpClient HttpClient = new(new MsalLoggingHandler(printTokens: false) { InnerHandler = new HttpClientHandler() });

        public BlobServiceClient Connect(TokenCredential credential) => new(
            new Uri($"https://{accountName}.blob.core.windows.net"),
            credential,
            new BlobClientOptions { Transport = new HttpClientTransport(HttpClient) });
    }

    public static class ReadClientInvoicesTool
    {
        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
        {
            NumberHandling = JsonNumberHandling.AllowReadingFromString
        };

        // The model only chooses the container. The HOST decides which identity is used (via the credential factory).
        public static AIFunction Create(
            InvoiceStorage storage,
            Func<TokenCredential> credential,
            Func<string> actingAs,
            ICollection<InvoiceToolResult>? results = null) => AIFunctionFactory.Create(
                async ([Description("Blob container of the client, e.g. client-contoso")] string container) =>
                {
                    var result = await ReadAsync(storage.Connect(credential()), container, actingAs());
                    results?.Add(result);
                    return result;
                },
                name: "ReadClientInvoices",
                description: "Reads all invoices of one Woodgrove client from its blob container.");

        public static async Task<InvoiceToolResult> ReadAsync(BlobServiceClient blobs, string container, string actingAs)
        {
            InvoiceToolResult result;
            try
            {
                var containerClient = blobs.GetBlobContainerClient(container);
                var invoices = new List<Invoice>();

                await foreach (var blob in containerClient.GetBlobsAsync())
                {
                    var content = await containerClient.GetBlobClient(blob.Name).DownloadContentAsync();
                    invoices.Add(content.Value.Content.ToObjectFromJson<Invoice>(JsonOptions)!);
                }

                result = new(container, actingAs, 200, null, null, invoices);
            }
            catch (RequestFailedException ex)
            {
                // Authorization is decided by Azure Storage (RBAC + ABAC), not by this code. Report it, don't throw.
                result = new(container, actingAs, ex.Status, ex.ErrorCode, "Azure Storage", []);
            }

            Console.WriteLine($"[Tool] ReadClientInvoices({container}) as {actingAs} -> {result.Status} {result.Error}".TrimEnd());
            return result;
        }
    }
}
