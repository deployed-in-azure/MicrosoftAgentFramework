using Azure.Core;
using Microsoft.Identity.Web;

namespace _18_SelfHostedAgent_AgentId_BlobStorage
{
    // The two token paths. Both return a TokenCredential for the Azure SDK,
    // so ReadClientInvoices runs the same code in both modes. Only the token differs.
    public static class AgentCredentials
    {
        // Part A: autonomous. The agent acts as ITSELF (app-only token for the agent identity).
        // Storage sees the agent identity as the principal: RBAC + ABAC on the agent decide.
        // One DI scope per agent operation: the credential's options are mutable,
        // so never share it (or a client built on it) across agents.
        public static TokenCredential ForAgent(IServiceScope agentScope, string agentIdentityId)
        {
            var credential = agentScope.ServiceProvider.GetRequiredService<MicrosoftIdentityTokenCredential>();
            credential.Options.RequestAppToken = true;
            credential.Options.WithAgentIdentity(agentIdentityId);
            return credential;
        }

        // Part B: on behalf of the signed-in user. OBO token: the user is the subject, the agent identity is the actor.
        // Storage sees the USER as the principal: RBAC + ABAC on the user decide.
        // Uses the request's DI scope; Microsoft.Identity.Web takes the incoming user token from HttpContext as the OBO assertion.
        public static TokenCredential ForAgentOnBehalfOfUser(HttpContext httpContext, string agentIdentityId)
        {
            var credential = httpContext.RequestServices.GetRequiredService<MicrosoftIdentityTokenCredential>();
            credential.Options.RequestAppToken = false; // OBO: never request an app token here
            credential.Options.WithAgentIdentity(agentIdentityId);
            return credential;
        }
    }
}
