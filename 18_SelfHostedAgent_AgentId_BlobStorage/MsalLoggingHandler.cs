using System.Web;

namespace _18_SelfHostedAgent_AgentId_BlobStorage
{
    // Traces token endpoint requests/responses and every other call as [HttpTrace] METHOD URL -> STATUS.
    // printTokens: LAB ONLY. Prints full bearer tokens and client secrets/assertions so you can decode them at jwt.ms.
    // Never turn it on outside a lab tenant.
    public class MsalLoggingHandler(bool printTokens) : DelegatingHandler
    {
        private static readonly string[] SecretParameters = ["client_secret", "client_assertion", "assertion"];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var isTokenEndpoint = request.RequestUri != null && request.RequestUri.AbsolutePath.EndsWith("/oauth2/v2.0/token");

            if (isTokenEndpoint && request.Content != null)
            {
                var requestBody = await request.Content.ReadAsStringAsync(cancellationToken);
                var parameters = requestBody.Split('&').Select(p => FormatParameter(HttpUtility.UrlDecode(p)));

                Console.WriteLine("\n=== TOKEN REQUEST ===");
                Console.WriteLine($"URL: {request.RequestUri}");
                Console.WriteLine("BODY:");
                Console.WriteLine(string.Join("\n", parameters));
                Console.WriteLine("=====================\n");
            }
            else
            {
                Console.WriteLine($"[HttpTrace] {request.Method} {request.RequestUri}");
            }

            HttpResponseMessage response;
            try
            {
                response = await base.SendAsync(request, cancellationToken);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[HttpTrace] Request to {request.RequestUri} threw: {ex}");
                throw;
            }

            if (!isTokenEndpoint)
            {
                Console.WriteLine($"[HttpTrace] {request.Method} {request.RequestUri} -> {(int)response.StatusCode}");
            }
            else if (response.IsSuccessStatusCode)
            {
                Console.WriteLine($"=== TOKEN RESPONSE {(int)response.StatusCode} ===");
                if (printTokens)
                {
                    var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
                    var bearerToken = System.Text.Json.JsonDocument.Parse(responseBody).RootElement.GetProperty("access_token").GetString();
                    Console.WriteLine("BEARER TOKEN:");
                    Console.WriteLine(bearerToken);
                }
                Console.WriteLine("========================\n");
            }
            else
            {
                var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
                Console.WriteLine("\n=== TOKEN REQUEST FAILED ===");
                Console.WriteLine($"URL: {request.RequestUri}");
                Console.WriteLine($"STATUS: {(int)response.StatusCode}");
                Console.WriteLine($"BODY: {errorBody}");
                Console.WriteLine("============================\n");
            }

            return response;
        }

        private string FormatParameter(string parameter)
        {
            var name = parameter.Split('=', 2)[0];
            return !printTokens && SecretParameters.Contains(name) ? $"{name}=<redacted, set Diagnostics:PrintTokens=true>" : parameter;
        }
    }
}
