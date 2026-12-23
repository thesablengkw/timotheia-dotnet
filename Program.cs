using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Timotheia
{
    /// <summary>
    /// Example: read agreement 1 on Base, then preview (dry-run) a new
    /// agreement. The preview forces dryRun=true, so running this program
    /// creates nothing, signs nothing and moves no funds.
    ///
    /// Usage:
    ///   dotnet run                 agreement 1 on base
    ///   dotnet run -- 2 base       agreement 2 on base
    ///   TIMOTHEIA_BASE_URL=https://api.timotheia.com dotnet run
    /// </summary>
    internal static class Program
    {
        private static readonly JsonSerializerOptions Pretty = new JsonSerializerOptions
        {
            WriteIndented = true,
        };

        private static async Task<int> Main(string[] args)
        {
            string id = args.Length > 0 ? args[0] : "1";
            string chain = args.Length > 1 ? args[1] : "base";
            string baseUrl = Environment.GetEnvironmentVariable("TIMOTHEIA_BASE_URL")
                ?? TimotheiaClient.DefaultBaseUrl;

            using var client = new TimotheiaClient(baseUrl, TimeSpan.FromSeconds(30));

            try
            {
                Console.WriteLine("== Agreement " + id + " on " + chain + " ==");
                JsonNode agreement = await client.GetAgreementAsync(id, chain);
                PrintField(agreement, "id");
                PrintField(agreement, "status");
                PrintField(agreement, "payer");
                PrintField(agreement, "payee");
                PrintField(agreement, "asset");
                PrintField(agreement, "amount");
                PrintField(agreement, "expiresAt");
                PrintField(agreement, "ready");
                PrintField(agreement, "waitingOn");
                PrintField(agreement, "termsHash");
                PrintField(agreement, "conditions");
                PrintField(agreement, "owed");

                Console.WriteLine();
                Console.WriteLine("== Preview a new agreement (dryRun, no side effects) ==");
                JsonNode preview = await client.PreviewAgreementAsync(
                    chain: "base",
                    payer: "0x0000000000000000000000000000000000000001",
                    payee: "0x0000000000000000000000000000000000000002",
                    amount: "1",
                    asset: "usdc");

                PrintField(preview, "chain");
                PrintField(preview, "chainId");
                PrintField(preview, "agreement");
                PrintField(preview, "feeUsd");
                PrintField(preview, "expiresAt");
                PrintField(preview, "sideEffects");

                if (preview["steps"] is JsonArray steps)
                {
                    Console.WriteLine("steps: " + steps.Count);
                    foreach (JsonNode? step in steps)
                    {
                        JsonNode? name = step?["name"];
                        Console.WriteLine("  - " + (name?.ToJsonString() ?? "(unnamed step)"));
                    }
                }
                else
                {
                    Console.WriteLine(preview.ToJsonString(Pretty));
                }

                return 0;
            }
            catch (TimotheiaException ex)
            {
                Console.Error.WriteLine(
                    "Timotheia API error (HTTP " + ex.StatusCode
                    + (ex.Code == null ? "" : ", code " + ex.Code) + "): " + ex.Message);
                if (ex.Fix != null)
                {
                    Console.Error.WriteLine("Fix: " + ex.Fix);
                }

                if (ex.Retryable)
                {
                    Console.Error.WriteLine(
                        "Retryable" + (ex.RetryAfterMs == null
                            ? "."
                            : " after " + ex.RetryAfterMs.Value + " ms."));
                }

                return 1;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Failed: " + ex.Message);
                return 1;
            }
        }

        private static void PrintField(JsonNode node, string field)
        {
            JsonNode? value = node[field];
            Console.WriteLine(
                field + ": " + (value == null ? "(absent)" : value.ToJsonString(Pretty)));
        }
    }
}
