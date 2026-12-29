using Azure.Identity;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Hosting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Http;
using Microsoft.Identity.Web;
using OpenAI;
using OpenAI.Responses;
using System.ClientModel.Primitives;

namespace _18_SelfHostedAgent_AgentId_BlobStorage
{
    public class Program
    {
        private const string ALLOWED_SCOPE = "access_as_user";

        public static async Task Main(string[] args)
        {
            var builder = WebApplication.CreateBuilder(args);
            builder.Services
                .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                .AddMicrosoftIdentityWebApi(builder.Configuration)
                .EnableTokenAcquisitionToCallDownstreamApi()
                .AddInMemoryTokenCaches();

            builder.Services.AddAgentIdentities();
            builder.Services.AddMicrosoftIdentityAzureTokenCredential();

            // Trace token requests (MSAL uses IHttpClientFactory). Diagnostics:PrintTokens is LAB ONLY, default false.
            var printTokens = builder.Configuration.GetValue<bool>("Diagnostics:PrintTokens");
            builder.Services.AddTransient(_ => new MsalLoggingHandler(printTokens));
            builder.Services.ConfigureAll<HttpClientFactoryOptions>(options =>
            {
                options.HttpMessageHandlerBuilderActions.Add(b =>
                {
                    b.AdditionalHandlers.Add(b.Services.GetRequiredService<MsalLoggingHandler>());
                });
            });

            var storage = new InvoiceStorage(builder.Configuration["Storage:AccountName"]
                ?? throw new InvalidOperationException("Storage:AccountName is not set."));
            var invoiceAgents = builder.Configuration.GetSection("InvoiceAgents").Get<InvoiceAgentConfig[]>()
                ?? throw new InvalidOperationException("InvoiceAgents is not set.");

            var openAiClient = new OpenAIClient(
                new BearerTokenPolicy(new DefaultAzureCredential(), "https://ai.azure.com/.default"),
                new OpenAIClientOptions
                {
                    Endpoint = new Uri(Environment.GetEnvironmentVariable("FOUNDRY_PROJECT_ENDPOINT")!)
                });

            var responsesClient = openAiClient.GetResponsesClient();
            var model = Environment.GetEnvironmentVariable("AZURE_AI_MODEL_DEPLOYMENT_NAME")!;

            // Part B: on behalf of the signed-in user (Responses endpoint, user token with access_as_user).
            var onBehalfOfAgentIdentityId = builder.Configuration["OnBehalfOfAgentIdentityId"]
                ?? throw new InvalidOperationException("OnBehalfOfAgentIdentityId is not set.");
            var onBehalfOfAgentName = builder.Configuration["OnBehalfOfAgentName"]
                ?? throw new InvalidOperationException("OnBehalfOfAgentName is not set.");

            var httpContextAccessor = new HttpContextAccessor();
            builder.Services.AddSingleton<IHttpContextAccessor>(httpContextAccessor);

            var onBehalfOfTool = ReadClientInvoicesTool.Create(
                storage,
                credential: () => AgentCredentials.ForAgentOnBehalfOfUser(GetHttpContext(httpContextAccessor), onBehalfOfAgentIdentityId),
                actingAs: () => $"{onBehalfOfAgentName} on behalf of {GetHttpContext(httpContextAccessor).User.GetDisplayName()}");

            var accountantAgent = responsesClient.AsAIAgent(new ChatClientAgentOptions
            {
                Name = "woodgrove-accountant-assistant",
                ChatOptions = new ChatOptions
                {
                    Instructions = "You help Woodgrove accountants read client invoices. Use ReadClientInvoices with the container the user asks for.",
                    Tools = [onBehalfOfTool]
                }
            },
            model: model);

            var hostedAgentBuilder = builder.AddAIAgent(accountantAgent.Name!, (_, _) => accountantAgent);

            builder.Services.AddAuthorizationBuilder()
                .SetFallbackPolicy(new AuthorizationPolicyBuilder()
                    .RequireAuthenticatedUser()
                    .RequireScope(ALLOWED_SCOPE)
                    .Build());

            var app = builder.Build();

            app.UseAuthentication();
            app.UseAuthorization();

            app.MapOpenAIResponses(hostedAgentBuilder);

            // Part A: autonomous nightly job (the agent acts as itself).
            if (app.Environment.IsDevelopment())
            {
                // Local demo only, hence anonymous. A production job endpoint must be authenticated,
                // e.g. require an app role that only the orchestrator holds.
                var job = new NightlyInvoiceJob(responsesClient, model, storage, invoiceAgents, app.Services.GetRequiredService<IServiceScopeFactory>());
                app.MapPost("/jobs/run", (JobRequest request) => job.RunAsync(request)).AllowAnonymous();
            }

            app.MapGet("/", () => "Up and running!").AllowAnonymous();

            await app.RunAsync();
        }

        private static HttpContext GetHttpContext(IHttpContextAccessor httpContextAccessor) =>
            httpContextAccessor.HttpContext
                ?? throw new InvalidOperationException("No active HTTP context is available to perform the On-Behalf-Of exchange.");
    }
}
