// Portable source metadata used by the shared Windows subscription downloader.
sealed record Source(string Name, string Url, string Body, DateTime Updated)
{
    public SubscriptionRequest Request { get; init; } = new();
    public string AutomaticTitle { get; init; } = "";
    public string DetectedAgent { get; init; } = "";
    public string Usage { get; init; } = "";
    public double? RemainingPercent { get; init; }
    public DateTimeOffset? Expires { get; init; }
}

namespace HiProx.PhaseOne
{
    public sealed record RemoteSubscriptionOptions(string Mode = "auto", string UserAgent = "",
        Dictionary<string, string> Headers = null, bool CrossOrigin = false);

    public sealed record RemoteSubscription(string Name, string Url, string Body, DateTime Updated,
        string Agent, string Usage, double? RemainingPercent, DateTimeOffset? Expires, string AutomaticTitle);

    public static class RemoteSubscriptions
    {
        public static RemoteSubscriptionOptions Validate(RemoteSubscriptionOptions options)
        {
            var request = Request(options).Validate();
            return new RemoteSubscriptionOptions(request.Mode, request.UserAgent, request.Headers, request.CrossOrigin);
        }

        public static async Task<RemoteSubscription> FetchAsync(string url, RemoteSubscriptionOptions options, int localPort,
            string detectedAgent, CancellationToken token, Func<int, HttpMessageHandler> handlerFactory = null, string name = "", string title = "")
        {
            var candidate = new Source(name, url, "", default) { AutomaticTitle = title, Request = Request(options), DetectedAgent = detectedAgent ?? "" };
            var result = await SubscriptionDownload.Fetch(candidate, localPort, handlerFactory: handlerFactory, cancellation: token)
                .ConfigureAwait(false);
            return new RemoteSubscription(result.Name, result.Url, result.Body, result.Updated, result.DetectedAgent,
                result.Usage, result.RemainingPercent, result.Expires, result.AutomaticTitle);
        }

        private static SubscriptionRequest Request(RemoteSubscriptionOptions options) => new()
        {
            Mode = options.Mode, UserAgent = options.UserAgent,
            Headers = options.Headers ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), CrossOrigin = options.CrossOrigin
        };
    }
}
