using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Google.Apis.CustomSearchAPI.v1;
using Google.Apis.CustomSearchAPI.v1.Data;
using Google.Apis.Services;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using SmartReader;

namespace Simulacrum.AI.Web.Search
{
    

    /// <summary>
    /// Web search function using Google custom search API.
    /// Returns extracted page content verbatim (no LLM summarization).
    /// </summary>
    internal class GoogleSearchFunction : AIFunction, IDisposable
    {
        private const int MaxCustomSearchResults = 10;
        private const int DefaultResultCount = 5;
        private const int MaxConcurrentDownloads = 3;
        private const int MaxContentChars = 2500;
        private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(15);

        private readonly CustomSearchAPIService customSearchService;
        private readonly HttpClient httpClient;
        private readonly string searchEngineId;
        private readonly ILogger<GoogleSearchFunction>? logger;

        private readonly ConcurrentDictionary<QueryKey, CachedQuery> queryCache = new();
        private readonly ConcurrentDictionary<string, CachedPage> pageCache = new();

        /// <summary>
        /// Initializes a new instance of the GoogleSearchFunction class.
        /// </summary>
        /// <param name="searchEngineId">The Google Custom Search engine id.</param>
        /// <param name="apiKey">The Google Custom Search API key.</param>
        /// <param name="logger">The Logger instance.</param>
        public GoogleSearchFunction(string searchEngineId, string apiKey, ILogger<GoogleSearchFunction>? logger)
            : this(searchEngineId, new CustomSearchAPIService(new BaseClientService.Initializer { ApiKey = apiKey }), logger)
        {
        }

        /// <summary>
        /// Initializes a new instance of the GoogleSearchFunction class.
        /// </summary>
        /// <param name="searchEngineId">The Google Custom Search engine ID.</param>
        /// <param name="customSearchService">The service used to access the Custom Search API.</param>
        /// <param name="logger">The logger instance.</param>
        internal GoogleSearchFunction(string searchEngineId, CustomSearchAPIService customSearchService, ILogger<GoogleSearchFunction>? logger)
        {
            this.searchEngineId = searchEngineId;
            this.logger = logger;
            this.customSearchService = customSearchService;
            this.httpClient = CreateHttpClient();
        }

        /// <summary>
        /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
        /// </summary>
        public void Dispose()
        {
            this.customSearchService.Dispose();
            this.httpClient.Dispose();
        }

        /// <summary>
        /// Invokes the function and returns its result.
        /// </summary>
        protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            IDictionary<string, object?> searchArgs = GetArgumentValues(arguments);
            if (!searchArgs.TryGetValue("query", out object? value) || value is not string searchQuery || string.IsNullOrWhiteSpace(searchQuery))
            {
                throw new ArgumentException("Missing search query value.", nameof(arguments));
            }

            int pastDays = searchArgs.TryGetValue("pastDays", out object? pastDaysArg) && pastDaysArg is not null
                ? ConvertArgumentToInt32(pastDaysArg)
                : 0;

            string? sort = searchArgs.TryGetValue("sort", out object? sortArg) ? sortArg as string : null;

            int numResults = DefaultResultCount;
            if (searchArgs.TryGetValue("numResults", out object? numResultsArg) && numResultsArg is not null)
            {
                numResults = Math.Clamp(ConvertArgumentToInt32(numResultsArg), 1, MaxCustomSearchResults);
            }

            return await this.SearchWebAsync(searchQuery.Trim(), pastDays, sort, numResults, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Searches the web asynchronously.
        /// </summary>
        public async Task<List<WebContent>> SearchWebAsync(string searchQuery, int pastDays, string? sort, int maxResults, CancellationToken cancellationToken)
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            QueryKey key = new QueryKey(searchQuery, pastDays, sort ?? string.Empty, maxResults);

            if (this.queryCache.TryGetValue(key, out CachedQuery? cached) && !cached.IsExpired)
            {
                this.logger?.LogInformation(
                    "web_search cache hit | query='{Query}' pastDays={PastDays} sort='{Sort}' results={Count} elapsedMs={Elapsed}",
                    searchQuery, pastDays, sort, cached.Content.Count, stopwatch.ElapsedMilliseconds);
                return cached.Content;
            }

            List<Result> searchResults = await this.SearchWeb(searchQuery, pastDays, sort, maxResults, cancellationToken).ConfigureAwait(false);

            using SemaphoreSlim semaphore = new SemaphoreSlim(MaxConcurrentDownloads);
            Task<WebContent?>[] tasks = searchResults
                .Select(result => this.ProcessSearchResultAsync(result, semaphore, cancellationToken))
                .ToArray();
            WebContent?[] results = await Task.WhenAll(tasks).ConfigureAwait(false);

            List<WebContent> webContents = results.Where(r => r is not null).Cast<WebContent>().ToList();

            this.queryCache[key] = new CachedQuery(webContents);

            int totalChars = webContents.Sum(c => c.Content.Length);
            int snippetFallbacks = webContents.Count(c => string.IsNullOrEmpty(c.Content) && !string.IsNullOrEmpty(c.Snippet));
            this.logger?.LogInformation(
                "web_search completed | query='{Query}' pastDays={PastDays} sort='{Sort}' results={Count} contentChars={Chars} snippetFallbacks={Fallbacks} elapsedMs={Elapsed}",
                searchQuery, pastDays, sort, webContents.Count, totalChars, snippetFallbacks, stopwatch.ElapsedMilliseconds);

            return webContents;
        }

        /// <summary>
        /// Processes a single search result with semaphore-bounded concurrency.
        /// </summary>
        private async Task<WebContent?> ProcessSearchResultAsync(Result result, SemaphoreSlim semaphore, CancellationToken cancellationToken)
        {
            await semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                string content = await this.GetPageContentAsync(result, cancellationToken).ConfigureAwait(false);
                return new WebContent
                {
                    Uri = result.Link,
                    Title = result.Title ?? string.Empty,
                    Snippet = result.Snippet ?? string.Empty,
                    Content = content,
                };
            }
            catch (Exception ex)
            {
                this.logger?.LogWarning(ex, "Error extracting page content. Page link: {Link}.", result.Link);

                // Still return the snippet so the caller has something useful.
                return new WebContent
                {
                    Uri = result.Link,
                    Title = result.Title ?? string.Empty,
                    Snippet = result.Snippet ?? string.Empty,
                    Content = string.Empty,
                };
            }
            finally
            {
                semaphore.Release();
            }
        }

        /// <summary>
        /// Searches web using Google custom search API.
        /// </summary>
        private async Task<List<Result>> SearchWeb(string searchQuery, int pastDays, string? sort, int maxResults, CancellationToken cancellationToken)
        {
            CseResource.ListRequest listRequest = this.CreateSearchRequest(searchQuery, pastDays, sort, maxResults);

            Google.Apis.CustomSearchAPI.v1.Data.Search? response = await listRequest.ExecuteAsync(cancellationToken).ConfigureAwait(false);
            IList<Result>? items = response?.Items;
            if (items is null)
            {
                return new List<Result>();
            }

            return items.Take(maxResults).ToList();
        }

        /// <summary>
        /// Gets extracted, truncated page content. Consults per-URL cache.
        /// </summary>
        private async Task<string> GetPageContentAsync(Result searchResult, CancellationToken cancellationToken)
        {
            string url = searchResult.Link;

            if (this.pageCache.TryGetValue(url, out CachedPage? cached) && !cached.IsExpired)
            {
                return cached.Content;
            }

            string html = await this.GetRawPageContentWithRetryAsync(searchResult, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrEmpty(html))
            {
                return string.Empty;
            }

            string text;
            try
            {
                Article article = Reader.ParseArticle(url, html, userAgent: null);
                if ((article.IsReadable || article.Completed) && !string.IsNullOrEmpty(article.TextContent))
                {
                    text = article.TextContent;
                }
                else
                {
                    text = HtmlUtil.HtmlToText(html);
                }
            }
            catch (Exception ex)
            {
                this.logger?.LogDebug(ex, "SmartReader failed for '{Link}', falling back to HtmlUtil.", url);
                text = HtmlUtil.HtmlToText(html);
            }

            string truncated = TruncateAtBoundary(text, MaxContentChars);
            this.pageCache[url] = new CachedPage(truncated);
            return truncated;
        }

        /// <summary>
        /// Truncates text at a sentence/paragraph boundary at or before <paramref name="maxLength"/>.
        /// </summary>
        private static string TruncateAtBoundary(string text, int maxLength)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= maxLength)
            {
                return text ?? string.Empty;
            }

            ReadOnlySpan<char> window = text.AsSpan(0, maxLength);

            int paragraph = window.LastIndexOf('\n');
            if (paragraph >= maxLength / 2)
            {
                return text[..paragraph].TrimEnd();
            }

            int sentence = -1;
            for (int i = window.Length - 1; i >= maxLength / 2; --i)
            {
                char c = window[i];
                if ((c == '.' || c == '!' || c == '?') && (i + 1 == window.Length || char.IsWhiteSpace(window[i + 1])))
                {
                    sentence = i + 1;
                    break;
                }
            }

            if (sentence > 0)
            {
                return text[..sentence].TrimEnd();
            }

            int space = window.LastIndexOf(' ');
            int cut = space > maxLength / 2 ? space : maxLength;
            return text[..cut].TrimEnd() + "\u2026";
        }

        /// <summary>
        /// Gets page HTML with retry on transient errors. Falls back to included snippet on 403.
        /// </summary>
        private async Task<string> GetRawPageContentWithRetryAsync(Result searchResult, CancellationToken cancellationToken)
        {
            int[] retryDelaysMs = [1000, 3000];
            HttpResponseMessage? response = null;

            for (int attempt = 0; attempt <= retryDelaysMs.Length; ++attempt)
            {
                response = await this.httpClient.GetAsync(new Uri(searchResult.Link), cancellationToken).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                }

                // On 403, fall back to the search snippet instead of retrying
                if (response.StatusCode == HttpStatusCode.Forbidden)
                {
                    this.logger?.LogDebug("403 Forbidden for '{Link}', falling back to snippet.", searchResult.Link);
                    return searchResult.Snippet ?? string.Empty;
                }

                bool isRetryable = response.StatusCode == HttpStatusCode.TooManyRequests || response.StatusCode == HttpStatusCode.ServiceUnavailable;
                if (isRetryable && attempt < retryDelaysMs.Length)
                {
                    this.logger?.LogDebug("HTTP {StatusCode} for '{Link}', retrying in {Delay}ms...",
                        (int)response.StatusCode, searchResult.Link, retryDelaysMs[attempt]);
                    await Task.Delay(retryDelaysMs[attempt], cancellationToken).ConfigureAwait(false);
                    continue;
                }

                break;
            }

            // Rather than throwing (which drops all context), fall back to the CSE snippet.
            this.logger?.LogDebug("HTTP {StatusCode} for '{Link}', returning snippet as content.",
                (int?)response?.StatusCode ?? 0, searchResult.Link);
            return searchResult.Snippet ?? string.Empty;
        }

        /// <summary>
        /// Creates CSE search request.
        /// </summary>
        private CseResource.ListRequest CreateSearchRequest(string query, int pastDays, string? sort, int maxResults)
        {
            CseResource.ListRequest? listRequest = this.customSearchService.Cse.List();
            if (listRequest is null)
            {
                throw new WebToolException(nameof(GoogleSearchFunction), "Failed to create CSE list request.");
            }

            listRequest.Cx = this.searchEngineId;
            listRequest.Q = query;
            listRequest.C2coff = "1";
            listRequest.Num = Math.Clamp(maxResults, 1, MaxCustomSearchResults);
            listRequest.Safe = CseResource.ListRequest.SafeEnum.Off;

            if (pastDays > 0)
            {
                listRequest.DateRestrict = PastDaysToDateRestrictExpression(pastDays);
            }

            if (!string.IsNullOrEmpty(sort))
            {
                listRequest.Sort = sort;
            }

            this.logger?.LogDebug(
                "CSE request | query='{Query}' dateRestrict='{DateRestrict}' sort='{Sort}' num={Num}",
                listRequest.Q, listRequest.DateRestrict, listRequest.Sort, listRequest.Num);

            return listRequest;
        }

        /// <summary>
        /// Converts past days into date restrict expression.
        /// </summary>
        private static string PastDaysToDateRestrictExpression(int pastDays)
        {
            if (pastDays >= 365)
            {
                int years = (int)(pastDays / 365.0);
                return $"y{years}";
            }

            if (pastDays >= 30)
            {
                int months = (int)(pastDays / 30.0);
                return $"m{months}";
            }

            if (pastDays >= 7)
            {
                int weeks = (int)(pastDays / 7.0);
                return $"w{weeks}";
            }

            return $"d{pastDays}";
        }

        /// <summary>
        /// Converts a numeric JSON element or CLR argument value into an integer.
        /// </summary>
        private static int ConvertArgumentToInt32(object value)
        {
            return value is JsonElement { ValueKind: JsonValueKind.Number } element
                ? element.GetInt32()
                : Convert.ToInt32(value);
        }

        /// <summary>
        /// Extracts function's argument values.
        /// </summary>
        private static IDictionary<string, object?> GetArgumentValues(AIFunctionArguments arguments)
        {
            Dictionary<string, object?> ret = new Dictionary<string, object?>();
            foreach (string key in arguments.Keys)
            {
                ret[key] = arguments[key];
            }

            return ret;
        }

        /// <summary>
        /// Creates HTTP client instance.
        /// </summary>
        private static HttpClient CreateHttpClient()
        {
            HttpClientHandler handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
                UseCookies = true
            };

            HttpClient client = new HttpClient(handler, disposeHandler: true)
            {
                Timeout = TimeSpan.FromSeconds(30)
            };

            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
            client.DefaultRequestHeaders.AcceptEncoding.Add(new StringWithQualityHeaderValue("gzip"));
            client.DefaultRequestHeaders.AcceptEncoding.Add(new StringWithQualityHeaderValue("deflate"));
            client.DefaultRequestHeaders.AcceptEncoding.Add(new StringWithQualityHeaderValue("br"));
            client.DefaultRequestHeaders.Add("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,image/webp,*/*;q=0.8");
            client.DefaultRequestHeaders.Add("Accept-Language", "en-US,en;q=0.9");
            client.DefaultRequestHeaders.Add("DNT", "1");
            client.DefaultRequestHeaders.Add("Upgrade-Insecure-Requests", "1");
            client.DefaultRequestHeaders.Add("Sec-Fetch-Dest", "document");
            client.DefaultRequestHeaders.Add("Sec-Fetch-Mode", "navigate");
            client.DefaultRequestHeaders.Add("Sec-Fetch-Site", "none");
            client.DefaultRequestHeaders.Add("Sec-Fetch-User", "?1");
            return client;
        }

        /// <summary>
        /// Identifies a cached search by its query, date restriction, sort order, and result limit.
        /// </summary>
        /// <param name="Query">The search query.</param>
        /// <param name="PastDays">The date restriction in days, or zero for no restriction.</param>
        /// <param name="Sort">The sort expression, or an empty string for relevance ordering.</param>
        /// <param name="MaxResults">The maximum number of results.</param>
        private readonly record struct QueryKey(string Query, int PastDays, string Sort, int MaxResults);

        /// <summary>
        /// Stores search results with an insertion time for cache expiration.
        /// </summary>
        /// <param name="Content">The cached search results and their extracted page content.</param>
        private sealed record CachedQuery(List<WebContent> Content)
        {
            private readonly DateTime insertedAt = DateTime.UtcNow;

            /// <summary>
            /// Gets whether the cached search results have exceeded the cache lifetime.
            /// </summary>
            public bool IsExpired => DateTime.UtcNow - this.insertedAt > CacheTtl;
        }

        /// <summary>
        /// Stores extracted page text with an insertion time for cache expiration.
        /// </summary>
        /// <param name="Content">The cached, truncated page text.</param>
        private sealed record CachedPage(string Content)
        {
            private readonly DateTime insertedAt = DateTime.UtcNow;

            /// <summary>
            /// Gets whether the cached page text has exceeded the cache lifetime.
            /// </summary>
            public bool IsExpired => DateTime.UtcNow - this.insertedAt > CacheTtl;
        }
    }
}
