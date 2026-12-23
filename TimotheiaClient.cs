using System;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Timotheia
{
    /// <summary>
    /// Raised when the Timotheia API returns a non-success response, when a
    /// response body cannot be parsed as JSON, or when the request itself
    /// fails before a response arrives.
    ///
    /// API errors use the shape
    /// <c>{ "error": { "code", "message", "retryable", "retryAfterMs", "fix" } }</c>.
    /// The <c>fix</c> field is a string on some endpoints and an object with a
    /// <c>next</c> field on others; <see cref="Fix"/> normalizes both to text.
    /// </summary>
    public sealed class TimotheiaException : Exception
    {
        public TimotheiaException(
            int statusCode,
            string? code,
            string message,
            bool retryable = false,
            long? retryAfterMs = null,
            string? fix = null,
            string? responseBody = null,
            Exception? innerException = null)
            : base(message, innerException)
        {
            StatusCode = statusCode;
            Code = code;
            Retryable = retryable;
            RetryAfterMs = retryAfterMs;
            Fix = fix;
            ResponseBody = responseBody;
        }

        /// <summary>HTTP status code, or 0 when no response was received.</summary>
        public int StatusCode { get; }

        /// <summary>Machine-readable error code from the API, when present.</summary>
        public string? Code { get; }

        /// <summary>Whether the API says the request may be retried.</summary>
        public bool Retryable { get; }

        /// <summary>Suggested wait before retrying, in milliseconds, when given.</summary>
        public long? RetryAfterMs { get; }

        /// <summary>Human-readable guidance on how to fix the request, when given.</summary>
        public string? Fix { get; }

        /// <summary>Raw response body, when one was received.</summary>
        public string? ResponseBody { get; }
    }

    /// <summary>
    /// Minimal Timotheia API client for .NET 6+, built only on the standard
    /// library (<see cref="HttpClient"/> and System.Text.Json).
    ///
    /// It reads deals and plans them: fetching agreements, listing them,
    /// previewing a new agreement (always with <c>dryRun: true</c>, so a
    /// preview never creates anything and moves no funds), asking for a
    /// settle plan, and reading templates / status / recipes. Generic
    /// <see cref="GetAsync"/> / <see cref="PostAsync(string, JsonNode, CancellationToken)"/>
    /// passthroughs cover every other endpoint.
    ///
    /// Responses are returned as <see cref="JsonNode"/> so callers can read
    /// whatever fields they need without a generated model per endpoint:
    /// <code>
    /// using var client = new TimotheiaClient();
    /// JsonNode agreement = await client.GetAgreementAsync("1", "base");
    /// Console.WriteLine(agreement["status"]);
    /// </code>
    /// </summary>
    public sealed class TimotheiaClient : IDisposable
    {
        public const string DefaultBaseUrl = "https://api.timotheia.com";

        private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

        private readonly HttpClient _httpClient;
        private readonly bool _ownsHttpClient;
        private bool _disposed;

        /// <param name="baseUrl">
        /// API base URL. Defaults to <see cref="DefaultBaseUrl"/>.
        /// A trailing slash is optional.
        /// </param>
        /// <param name="timeout">
        /// Per-request timeout. Defaults to 30 seconds. When an
        /// <paramref name="httpClient"/> is supplied and has already sent a
        /// request, its timeout can no longer be changed and the supplied
        /// value is only reflected in <see cref="Timeout"/>.
        /// </param>
        /// <param name="httpClient">
        /// Optional pre-configured <see cref="HttpClient"/> (for example from
        /// IHttpClientFactory or a test handler). The client does not dispose
        /// an instance it did not create.
        /// </param>
        public TimotheiaClient(
            string baseUrl = DefaultBaseUrl,
            TimeSpan? timeout = null,
            HttpClient? httpClient = null)
        {
            if (string.IsNullOrWhiteSpace(baseUrl))
            {
                throw new ArgumentException("Base URL must not be empty.", nameof(baseUrl));
            }

            string trimmed = baseUrl.Trim().TrimEnd('/');
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? parsed)
                || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
            {
                throw new ArgumentException(
                    "Base URL must be an absolute http(s) URL, got: " + baseUrl,
                    nameof(baseUrl));
            }

            BaseUrl = trimmed;
            Timeout = timeout ?? DefaultTimeout;
            if (Timeout <= TimeSpan.Zero && Timeout != System.Threading.Timeout.InfiniteTimeSpan)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(timeout), "Timeout must be positive.");
            }

            _ownsHttpClient = httpClient == null;
            _httpClient = httpClient ?? new HttpClient();
            try
            {
                _httpClient.Timeout = Timeout;
            }
            catch (InvalidOperationException)
            {
                // An injected HttpClient that has already started a request
                // rejects timeout changes; keep using it as configured.
                if (_ownsHttpClient)
                {
                    throw;
                }
            }

            if (!_httpClient.DefaultRequestHeaders.Accept.Contains(
                    new MediaTypeWithQualityHeaderValue("application/json")))
            {
                _httpClient.DefaultRequestHeaders.Accept.Add(
                    new MediaTypeWithQualityHeaderValue("application/json"));
            }

            _httpClient.DefaultRequestHeaders.TryAddWithoutValidation(
                "User-Agent", "timotheia-dotnet/0.1.0");
        }

        /// <summary>Configured API base URL, without a trailing slash.</summary>
        public string BaseUrl { get; }

        /// <summary>Configured per-request timeout.</summary>
        public TimeSpan Timeout { get; }

        // -----------------------------------------------------------------
        // Agreements: read a deal, list deals, preview a new deal.
        // -----------------------------------------------------------------

        /// <summary>
        /// GET /api/v1/agreements/{id}?chain={chain}
        /// The response carries id, status, payer, payee, asset, amount,
        /// expiresAt, ready, waitingOn, termsHash, conditions and owed.
        /// </summary>
        public Task<JsonNode> GetAgreementAsync(
            string id,
            string chain = "base",
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new ArgumentException("Agreement id must not be empty.", nameof(id));
            }

            if (string.IsNullOrWhiteSpace(chain))
            {
                throw new ArgumentException("Chain must not be empty.", nameof(chain));
            }

            string path = "/api/v1/agreements/" + Uri.EscapeDataString(id.Trim())
                + "?chain=" + Uri.EscapeDataString(chain.Trim());
            return GetAsync(path, cancellationToken);
        }

        /// <summary>Numeric-id overload of <see cref="GetAgreementAsync(string, string, CancellationToken)"/>.</summary>
        public Task<JsonNode> GetAgreementAsync(
            long id,
            string chain = "base",
            CancellationToken cancellationToken = default)
        {
            return GetAgreementAsync(
                id.ToString(CultureInfo.InvariantCulture), chain, cancellationToken);
        }

        /// <summary>
        /// GET /api/v1/agreements — newest first. Pass a chain key
        /// (for example "base") to filter, or null for the default listing.
        /// </summary>
        public Task<JsonNode> ListAgreementsAsync(
            string? chain = null,
            CancellationToken cancellationToken = default)
        {
            return GetAsync(WithQuery("/api/v1/agreements", "chain", chain), cancellationToken);
        }

        /// <summary>
        /// POST /api/v1/agreements with <c>dryRun</c> forced to true.
        ///
        /// The caller's node is cloned before <c>dryRun</c> is set, so the
        /// original body is never mutated, and there is no way to turn a
        /// preview into a real creation through this method: a preview has
        /// no side effects and returns the steps a real creation would need.
        /// </summary>
        public Task<JsonNode> PreviewAgreementAsync(
            JsonNode body,
            CancellationToken cancellationToken = default)
        {
            if (body == null)
            {
                throw new ArgumentNullException(nameof(body));
            }

            // Clone through a serialize/parse round-trip so the caller's
            // node is left untouched.
            JsonNode? clone = JsonNode.Parse(body.ToJsonString());
            if (clone is not JsonObject preview)
            {
                throw new ArgumentException(
                    "Preview body must be a JSON object.", nameof(body));
            }

            preview["dryRun"] = JsonValue.Create(true);
            return PostAsync("/api/v1/agreements", preview, cancellationToken);
        }

        /// <summary>
        /// Convenience preview for the common shape:
        /// <c>{ dryRun: true, chain, payer, payee, amount, asset, conditions }</c>.
        /// When <paramref name="conditions"/> is null it defaults to a single
        /// attest condition by the payer. Amount is a whole-unit string such
        /// as "1" or "0.25", matching the API.
        /// </summary>
        public Task<JsonNode> PreviewAgreementAsync(
            string chain,
            string payer,
            string payee,
            string amount,
            string asset,
            JsonNode? conditions = null,
            CancellationToken cancellationToken = default)
        {
            RequireText(chain, nameof(chain));
            RequireText(payer, nameof(payer));
            RequireText(payee, nameof(payee));
            RequireText(amount, nameof(amount));
            RequireText(asset, nameof(asset));

            JsonNode effectiveConditions = conditions ?? new JsonArray
            {
                new JsonObject
                {
                    ["type"] = JsonValue.Create("attest"),
                    ["by"] = JsonValue.Create(payer),
                },
            };

            var body = new JsonObject
            {
                ["chain"] = JsonValue.Create(chain),
                ["payer"] = JsonValue.Create(payer),
                ["payee"] = JsonValue.Create(payee),
                ["amount"] = JsonValue.Create(amount),
                ["asset"] = JsonValue.Create(asset),
                // Clone so a caller-owned conditions node is not reparented.
                ["conditions"] = JsonNode.Parse(effectiveConditions.ToJsonString()),
            };

            return PreviewAgreementAsync(body, cancellationToken);
        }

        // -----------------------------------------------------------------
        // Planning and discovery.
        // -----------------------------------------------------------------

        /// <summary>
        /// POST /api/v1/settle-plan — plan how a payment would settle for the
        /// given request body (buyer, seller, amounts, chains, ...). This
        /// only plans; it does not settle anything.
        /// </summary>
        public Task<JsonNode> PlanSettleAsync(
            JsonNode body,
            CancellationToken cancellationToken = default)
        {
            if (body == null)
            {
                throw new ArgumentNullException(nameof(body));
            }

            return PostAsync("/api/v1/settle-plan", body, cancellationToken);
        }

        /// <summary>GET /api/v1/templates, optionally filtered by chain.</summary>
        public Task<JsonNode> TemplatesAsync(
            string? chain = null,
            CancellationToken cancellationToken = default)
        {
            return GetAsync(WithQuery("/api/v1/templates", "chain", chain), cancellationToken);
        }

        /// <summary>GET /api/v1/status — API and per-chain health.</summary>
        public Task<JsonNode> StatusAsync(CancellationToken cancellationToken = default)
        {
            return GetAsync("/api/v1/status", cancellationToken);
        }

        /// <summary>
        /// GET /api/v1/recipes, or GET /api/v1/recipes?id={id} for one recipe.
        /// </summary>
        public Task<JsonNode> RecipesAsync(
            string? id = null,
            CancellationToken cancellationToken = default)
        {
            return GetAsync(WithQuery("/api/v1/recipes", "id", id), cancellationToken);
        }

        // -----------------------------------------------------------------
        // Generic passthroughs for every other endpoint.
        // -----------------------------------------------------------------

        /// <summary>
        /// GET any API path, for example <c>GetAsync("/api/v1")</c> or
        /// <c>GetAsync("/api/v1/agreements/1?chain=base")</c>. A path may also
        /// be an absolute http(s) URL. Segment and query values interpolated
        /// by the caller should be escaped with
        /// <see cref="Uri.EscapeDataString(string)"/>; the typed methods
        /// above already do that.
        /// </summary>
        public Task<JsonNode> GetAsync(
            string path,
            CancellationToken cancellationToken = default)
        {
            return SendAsync(HttpMethod.Get, path, null, cancellationToken);
        }

        /// <summary>POST a JSON node to any API path.</summary>
        public Task<JsonNode> PostAsync(
            string path,
            JsonNode? body,
            CancellationToken cancellationToken = default)
        {
            return SendAsync(
                HttpMethod.Post, path, body?.ToJsonString(), cancellationToken);
        }

        /// <summary>POST a raw JSON string to any API path.</summary>
        public Task<JsonNode> PostAsync(
            string path,
            string jsonBody,
            CancellationToken cancellationToken = default)
        {
            if (jsonBody == null)
            {
                throw new ArgumentNullException(nameof(jsonBody));
            }

            return SendAsync(HttpMethod.Post, path, jsonBody, cancellationToken);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_ownsHttpClient)
            {
                _httpClient.Dispose();
            }
        }

        // -----------------------------------------------------------------
        // Internals.
        // -----------------------------------------------------------------

        private async Task<JsonNode> SendAsync(
            HttpMethod method,
            string path,
            string? jsonBody,
            CancellationToken cancellationToken)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(TimotheiaClient));
            }

            string url = BuildUrl(path);

            using var request = new HttpRequestMessage(method, url);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (jsonBody != null)
            {
                request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
            }

            HttpResponseMessage response;
            try
            {
                response = await _httpClient
                    .SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimotheiaException(
                    0,
                    "timeout",
                    "Timotheia API request timed out after "
                        + Timeout.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)
                        + "s: " + method.Method + " " + url,
                    retryable: true);
            }
            catch (HttpRequestException ex)
            {
                throw new TimotheiaException(
                    0,
                    "network_error",
                    "Timotheia API request failed: " + ex.Message,
                    retryable: true,
                    innerException: ex);
            }

            using (response)
            {
                string text = response.Content == null
                    ? string.Empty
                    : await response.Content.ReadAsStringAsync(cancellationToken)
                        .ConfigureAwait(false);

                if (response.IsSuccessStatusCode)
                {
                    if (string.IsNullOrWhiteSpace(text))
                    {
                        return new JsonObject();
                    }

                    try
                    {
                        return JsonNode.Parse(text) ?? new JsonObject();
                    }
                    catch (JsonException ex)
                    {
                        throw new TimotheiaException(
                            (int)response.StatusCode,
                            "invalid_json",
                            "Timotheia API returned a non-JSON success body.",
                            retryable: false,
                            responseBody: text,
                            innerException: ex);
                    }
                }

                throw ToException(response, text);
            }
        }

        private string BuildUrl(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("Path must not be empty.", nameof(path));
            }

            string trimmed = path.Trim();
            if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed;
            }

            if (!trimmed.StartsWith("/", StringComparison.Ordinal))
            {
                trimmed = "/" + trimmed;
            }

            return BaseUrl + trimmed;
        }

        private static string WithQuery(string path, string name, string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return path;
            }

            return path + "?" + Uri.EscapeDataString(name)
                + "=" + Uri.EscapeDataString(value.Trim());
        }

        private static void RequireText(string value, string paramName)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException("Value must not be empty.", paramName);
            }
        }

        private static TimotheiaException ToException(HttpResponseMessage response, string text)
        {
            int statusCode = (int)response.StatusCode;
            string? code = null;
            string? message = null;
            string? fix = null;
            bool retryable = false;
            long? retryAfterMs = null;

            if (!string.IsNullOrWhiteSpace(text))
            {
                try
                {
                    if (JsonNode.Parse(text) is JsonObject root
                        && root["error"] is JsonObject error)
                    {
                        code = AsString(error["code"]);
                        message = AsString(error["message"]);
                        retryable = AsBool(error["retryable"]) ?? false;
                        retryAfterMs = AsLong(error["retryAfterMs"]);
                        fix = ExtractFix(error["fix"]);
                    }
                }
                catch (JsonException)
                {
                    // Fall through to the status-based message below; the raw
                    // body is still attached to the exception.
                }
            }

            if (retryAfterMs == null && response.Headers.RetryAfter?.Delta is TimeSpan delta)
            {
                retryAfterMs = (long)delta.TotalMilliseconds;
            }

            if (string.IsNullOrWhiteSpace(message))
            {
                message = "Timotheia API request failed with HTTP "
                    + statusCode.ToString(CultureInfo.InvariantCulture)
                    + (string.IsNullOrWhiteSpace(response.ReasonPhrase)
                        ? "."
                        : " (" + response.ReasonPhrase + ").");
            }

            return new TimotheiaException(
                statusCode,
                code,
                message,
                retryable,
                retryAfterMs,
                fix,
                string.IsNullOrEmpty(text) ? null : text);
        }

        private static string? ExtractFix(JsonNode? fixNode)
        {
            if (fixNode == null)
            {
                return null;
            }

            // Some endpoints send fix as a plain string, others as an object
            // like { "action": "fix_request", "next": "...", ... }.
            string? asText = AsString(fixNode);
            if (asText != null)
            {
                return asText;
            }

            if (fixNode is JsonObject fixObject)
            {
                return AsString(fixObject["next"]) ?? fixObject.ToJsonString();
            }

            return fixNode.ToJsonString();
        }

        private static string? AsString(JsonNode? node)
        {
            if (node is JsonValue value && value.TryGetValue(out string? text))
            {
                return text;
            }

            return null;
        }

        private static bool? AsBool(JsonNode? node)
        {
            if (node is JsonValue value && value.TryGetValue(out bool flag))
            {
                return flag;
            }

            return null;
        }

        private static long? AsLong(JsonNode? node)
        {
            if (node is JsonValue value)
            {
                if (value.TryGetValue(out long whole))
                {
                    return whole;
                }

                if (value.TryGetValue(out double fractional))
                {
                    return (long)fractional;
                }
            }

            return null;
        }
    }
}
