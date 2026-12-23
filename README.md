# timotheia-dotnet

A small C# / .NET client for the [Timotheia](https://timotheia.com) API
(`https://api.timotheia.com`), built only on the .NET standard library —
`HttpClient` plus `System.Text.Json` (`JsonNode`). No NuGet packages.

It **reads deals and plans them**:

- fetch one agreement (status, payer, payee, asset, amount, expiry,
  readiness, conditions, amounts owed),
- list agreements,
- **preview** a new agreement — always with `dryRun: true`, so a preview
  creates nothing, signs nothing and moves no funds; it returns the steps a
  real creation would need,
- ask for a settle plan,
- read templates, API/chain status and recipes,
- generic `GetAsync` / `PostAsync` passthroughs for every other endpoint.

Responses come back as `JsonNode`, so you read the fields you need without a
generated model per endpoint. API errors are thrown as `TimotheiaException`
with the API's `code`, `message`, `retryable`, `retryAfterMs` and `fix`
fields preserved.

## Requirements

- .NET SDK 6.0 or later (`dotnet --version`)

## Build and run the example

```sh
dotnet build
dotnet run
```

The example reads agreement `1` on Base, prints its fields, then previews a
1 USDC agreement on Base between two placeholder wallets and prints the
planned steps. Because the preview forces `dryRun: true`, running it has no
side effects.

Optional arguments and environment:

```sh
dotnet run -- 2 base                                   # agreement 2 on base
TIMOTHEIA_BASE_URL=https://api.timotheia.com dotnet run
```

## Use the client

Copy `TimotheiaClient.cs` into your project, or reference this project.
Everything lives in the `Timotheia` namespace.

```csharp
using System;
using System.Text.Json.Nodes;
using Timotheia;

using var client = new TimotheiaClient();          // default base URL, 30s timeout
// using var client = new TimotheiaClient("https://api.timotheia.com", TimeSpan.FromSeconds(10));

// Read a deal: GET /api/v1/agreements/1?chain=base
JsonNode agreement = await client.GetAgreementAsync("1", "base");
Console.WriteLine(agreement["status"]);            // e.g. "released"
Console.WriteLine(agreement["payer"]);
Console.WriteLine(agreement["owed"]);

// List deals: GET /api/v1/agreements
JsonNode agreements = await client.ListAgreementsAsync();

// Preview a new deal: POST /api/v1/agreements with dryRun forced to true.
// The returned node carries the planned "steps"; nothing is created.
JsonNode preview = await client.PreviewAgreementAsync(
    chain: "base",
    payer: "0x0000000000000000000000000000000000000001",
    payee: "0x0000000000000000000000000000000000000002",
    amount: "1",
    asset: "usdc");
Console.WriteLine(preview["steps"]);

// The same preview from a raw body. dryRun is forced even if the body
// says otherwise, and the caller's node is never mutated.
var body = new JsonObject
{
    ["chain"] = "base",
    ["payer"] = "0x0000000000000000000000000000000000000001",
    ["payee"] = "0x0000000000000000000000000000000000000002",
    ["amount"] = "1",
    ["asset"] = "usdc",
    ["conditions"] = new JsonArray
    {
        new JsonObject
        {
            ["type"] = "attest",
            ["by"] = "0x0000000000000000000000000000000000000001",
        },
    },
};
JsonNode preview2 = await client.PreviewAgreementAsync(body);

// Plan settlement: POST /api/v1/settle-plan (plans only, settles nothing)
JsonNode plan = await client.PlanSettleAsync(new JsonObject
{
    ["buyer"] = "0x0000000000000000000000000000000000000001",
    // ...seller, amounts and chains per GET /api/v1/templates / recipes
});

// Discovery
JsonNode templates = await client.TemplatesAsync();        // GET /api/v1/templates
JsonNode status = await client.StatusAsync();              // GET /api/v1/status
JsonNode recipes = await client.RecipesAsync();            // GET /api/v1/recipes
JsonNode recipe = await client.RecipesAsync("pay-unknown-agent");

// Generic passthrough for anything else
JsonNode root = await client.GetAsync("/api/v1");
JsonNode posted = await client.PostAsync("/api/v1/settle-plan", body);
```

Every method accepts an optional `CancellationToken`. Ids, chain keys and
query values are URL-encoded by the typed methods.

## Configuration

```csharp
new TimotheiaClient(
    baseUrl: "https://api.timotheia.com",   // default; trailing slash optional
    timeout: TimeSpan.FromSeconds(30),      // default
    httpClient: null);                      // or bring your own HttpClient
```

Pass your own `HttpClient` to plug in `IHttpClientFactory`, a proxy, or a
test handler. The client only disposes an `HttpClient` it created itself.

## Errors

Non-success responses throw `TimotheiaException`. The API error shape is
`{ "error": { "code", "message", "retryable", "retryAfterMs", "fix" } }`;
`fix` arrives as a string on some endpoints and as an object with a `next`
field on others — the exception normalizes both to text.

```csharp
try
{
    JsonNode agreement = await client.GetAgreementAsync("not-a-number", "base");
}
catch (TimotheiaException ex)
{
    Console.WriteLine(ex.StatusCode);    // 400
    Console.WriteLine(ex.Code);          // "bad_request"
    Console.WriteLine(ex.Message);       // "id must be a number."
    Console.WriteLine(ex.Fix);           // how to correct the request
    Console.WriteLine(ex.Retryable);     // false
    Console.WriteLine(ex.RetryAfterMs);  // null when not given
    Console.WriteLine(ex.ResponseBody);  // raw body, for debugging
}
```

Network failures and timeouts also surface as `TimotheiaException` with
`StatusCode` 0 and codes `network_error` / `timeout`, both retryable.
Cancelling through your own `CancellationToken` still throws
`OperationCanceledException`, as usual.

## Layout

| File | What |
| --- | --- |
| `TimotheiaClient.cs` | `TimotheiaClient` and `TimotheiaException` — the whole library |
| `Program.cs` | Runnable example: agreement 1 on Base + a dry-run preview |
| `timotheia-dotnet.csproj` | .NET 6 console project, zero package references |

## Safety

This client is read-and-plan only. The one write-shaped call,
`PreviewAgreementAsync`, forces `dryRun: true` on a cloned body, so it
cannot create an agreement. There is no signing, no wallet handling and no
fund movement anywhere in the code. The generic `PostAsync` passthrough
will send whatever body you give it, so treat real (non-preview) writes as
your own responsibility.
