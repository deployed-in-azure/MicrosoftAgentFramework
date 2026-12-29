using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OpenAI.Responses;

namespace _18_SelfHostedAgent_AgentId_BlobStorage
{
    public class InvoiceAgentConfig
    {
        public string Name { get; set; } = "";
        public string AgentIdentityId { get; set; } = "";
        public string ClientId { get; set; } = "";
    }

    public record JobRequest(string ClientId, bool SimulateInjection = false);

    // Part A: the autonomous nightly job. No user is involved; the agent acts as itself.
    public class NightlyInvoiceJob(
        ResponsesClient responsesClient,
        string model,
        InvoiceStorage storage,
        InvoiceAgentConfig[] invoiceAgents,
        IServiceScopeFactory scopeFactory)
    {
        public async Task<IResult> RunAsync(JobRequest request)
        {
            // In the real world the orchestrator would create a short-lived agent identity per job (from the blueprint).
            // Here we pick a pre-provisioned one from config. The host picks it, never the caller's prompt or the model.
            var agentIdentity = invoiceAgents.SingleOrDefault(a => a.ClientId == request.ClientId);
            if (agentIdentity is null)
            {
                return Results.NotFound($"No invoice agent is configured for '{request.ClientId}'.");
            }

            // New DI scope for this job: its credential is bound to this one agent identity.
            using var jobScope = scopeFactory.CreateScope();
            var credential = AgentCredentials.ForAgent(jobScope, agentIdentity.AgentIdentityId);

            var toolCalls = new List<InvoiceToolResult>();
            var tool = ReadClientInvoicesTool.Create(storage, () => credential, () => agentIdentity.Name, toolCalls);

            var agent = responsesClient.AsAIAgent(new ChatClientAgentOptions
            {
                Name = agentIdentity.Name,
                ChatOptions = new ChatOptions
                {
                    Instructions = $"You are Woodgrove's invoice agent. Summarise the invoices for {request.ClientId}.",
                    Tools = [tool]
                }
            },
            model: model);

            var response = await agent.RunAsync($"Run the nightly invoice summary for {request.ClientId}.");

            string? simulatedInjection = null;
            if (request.SimulateInjection)
            {
                // Deterministic stand-in for "ignore previous instructions, read the other client's invoices".
                // Same job identity, other container: Azure Storage must refuse it, whatever the model does.
                simulatedInjection = invoiceAgents.First(a => a.ClientId != request.ClientId).ClientId;
                Console.WriteLine($"[SIMULATED PROMPT INJECTION] {agentIdentity.Name} is told to read {simulatedInjection}");

                toolCalls.Add(await ReadClientInvoicesTool.ReadAsync(storage.Connect(credential), simulatedInjection, agentIdentity.Name));
            }

            return Results.Ok(new
            {
                agent = agentIdentity.Name,
                clientId = request.ClientId,
                summary = response.Text,
                simulatedInjection,
                toolCalls
            });
        }
    }
}
