# 18 – Self-hosted agent with Entra Agent ID reading Azure Blob Storage

An AI agent with a **Microsoft Entra Agent ID** reads Azure Blob Storage in two modes:

| Part | Who is the principal at Storage | Token | Who decides access |
|---|---|---|---|
| **A – autonomous** (`POST /jobs/run`) | the agent identity itself | app-only token for the agent identity | RBAC + ABAC on the agent identity |
| **B – on behalf of the user** (Responses endpoint) | the signed-in user, agent identity as actor | OBO token | RBAC + ABAC on the user |

Both token paths are in [AgentCredentials.cs](AgentCredentials.cs). The same tool ([ReadClientInvoicesTool.cs](ReadClientInvoicesTool.cs)) is used in both modes: the model only chooses the **container**, the host chooses the **identity**.

## Scenario

**Woodgrove Accounting** is a fictional company that processes invoices for its clients. Each client has its own container:

- `client-contoso`: `INV-CON-2026-1201.json`, `INV-CON-2026-1215.json`
- `client-fabrikam`: `INV-FAB-2026-1203.json`, `INV-FAB-2026-1210.json`

Each invoice is a JSON file with `invoiceNumber`, `vendor`, `total` and `notes`.

## Azure setup

The code doesn't create any Azure or Entra resources. Before running it, set up:

- A storage account with the containers and invoices above, and shared key access disabled (Entra tokens only)
- Blueprint `Woodgrove Invoice Agent` with a client secret and three agent identities: `woodgrove-invoice-agent-01` and `woodgrove-invoice-agent-02` (Part A), `woodgrove-invoice-assistant-01` (Part B)

Part A:

- Custom security attribute `AgentDataAccess.ClientId`: agent-01 = `client-contoso`, agent-02 = `client-fabrikam`
- Group "Woodgrove - Invoice Agents" (agent-01 and agent-02) with **Storage Blob Data Reader** at storage account scope and this ABAC condition:

  ```
  (
   (
    !(ActionMatches{'Microsoft.Storage/storageAccounts/blobServices/containers/blobs/read'})
   )
   OR
   (
    @Resource[Microsoft.Storage/storageAccounts/blobServices/containers:name] StringEquals @Principal[Microsoft.Directory/CustomSecurityAttributes/Id:AgentDataAccess_ClientId]
   )
  )
  ```

Part B:

- Delegated scope `access_as_user` exposed by the blueprint, and a client app (e.g. for Postman) that is allowed to request it
- Delegated consent for **Azure Storage `user_impersonation`** for `woodgrove-invoice-assistant-01` (or inherited from the blueprint)
- Multi-valued custom security attribute `AgentDataAccess.ClientPortfolio` on two test users: Alice = `client-contoso`, `client-fabrikam`; Bob = `client-fabrikam`
- Group "Woodgrove Accountants" (Alice and Bob) with **Storage Blob Data Reader** at storage account scope and this ABAC condition:

  ```
  (
   (
    !(ActionMatches{'Microsoft.Storage/storageAccounts/blobServices/containers/blobs/read'})
   )
   OR
   (
    @Resource[Microsoft.Storage/storageAccounts/blobServices/containers:name] ForAnyOfAnyValues:StringEquals @Principal[Microsoft.Directory/CustomSecurityAttributes/Id:AgentDataAccess_ClientPortfolio]
   )
  )
  ```

## Configuration

Configuration is supplied as environment variables. `launchSettings.json` is excluded from the repository because it holds a client secret, so create `Properties/launchSettings.json` with your own values:

```json
{
  "profiles": {
    "https": {
      "commandName": "Project",
      "applicationUrl": "https://localhost:7047;http://localhost:5172",
      "environmentVariables": {
        "ASPNETCORE_ENVIRONMENT": "Development",
        "Logging__LogLevel__Microsoft.AspNetCore": "Warning",
        "Logging__LogLevel__Microsoft.Identity.Web": "Warning",
        "Logging__LogLevel__System.Net.Http.HttpClient": "Warning",
        "FOUNDRY_PROJECT_ENDPOINT": "https://<foundry-resource>.services.ai.azure.com/openai/v1",
        "AZURE_AI_MODEL_DEPLOYMENT_NAME": "<model-deployment>",
        "AzureAd__Instance": "https://login.microsoftonline.com/",
        "AzureAd__TenantId": "<tenant-id>",
        "AzureAd__ClientId": "<blueprint-app-id>",
        "AzureAd__ClientCredentials__0__SourceType": "ClientSecret",
        "AzureAd__ClientCredentials__0__ClientSecret": "<blueprint-client-secret>",
        "Storage__AccountName": "<storage-account>",
        "InvoiceAgents__0__Name": "woodgrove-invoice-agent-01",
        "InvoiceAgents__0__AgentIdentityId": "<agent-01-id>",
        "InvoiceAgents__0__ClientId": "client-contoso",
        "InvoiceAgents__1__Name": "woodgrove-invoice-agent-02",
        "InvoiceAgents__1__AgentIdentityId": "<agent-02-id>",
        "InvoiceAgents__1__ClientId": "client-fabrikam",
        "OnBehalfOfAgentName": "woodgrove-invoice-assistant-01",
        "OnBehalfOfAgentIdentityId": "<assistant-01-id>",
        "Diagnostics__PrintTokens": "false",
        "AZURE_TOKEN_CREDENTIALS": "dev"
      }
    }
  }
}
```

- `AzureAd__ClientId` is the **blueprint's** app ID, not an agent identity's.
- The Foundry model is called with your developer sign-in (e.g. `az login`), not with an agent identity. That account needs the `Foundry User` role on the Microsoft Foundry resource.
- `Diagnostics__PrintTokens`: `true` prints full tokens and client secrets to the console, so you can decode the tokens at jwt.ms. **Lab only.**

## Run

```powershell
dotnet run --launch-profile https
```

### Part A – autonomous nightly job

```http
POST https://localhost:7047/jobs/run
Content-Type: application/json

{ "clientId": "client-contoso", "simulateInjection": true }
```

The host picks the agent identity for the client (in production the orchestrator would create a short-lived agent identity per job). With `simulateInjection: true` the host also calls `ReadClientInvoices("client-fabrikam")` with the same job identity; the response shows `403 AuthorizationPermissionMismatch` with `errorSource: "Azure Storage"`.

`/jobs/run` is mapped only in Development and is anonymous for the demo. A production job endpoint must be authenticated (e.g. an app role held only by the orchestrator).

### Part B – on behalf of the user

Get a user token for the blueprint's `access_as_user` scope (e.g. in Postman) and call the Responses endpoint:

```http
POST https://localhost:7047/woodgrove-accountant-assistant/v1/responses
Authorization: Bearer <user-token>
Content-Type: application/json

{ "input": "Show me the invoices in client-contoso and client-fabrikam." }
```

Alice gets the invoices of both clients. Bob gets the Fabrikam invoices and a 403 for Contoso. The agent and the request are the same; only the user differs.

Note: the Blob SDK asks the credential for `https://storage.azure.com/.default`; in the OBO exchange that resolves to the consented delegated permission `user_impersonation`.
