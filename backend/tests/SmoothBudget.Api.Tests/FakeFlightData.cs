using System.Collections.Concurrent;
using System.Net;
using System.Text;

namespace SmoothBudget.Api.Tests;

/// <summary>
/// Answers flight-data and position-feed calls from made-up recorded responses (L7): the first rule whose text is in the
/// request's path and query answers; anything else gets an empty list. Every request is kept for the tests to look at.
/// </summary>
public sealed class FakeFlightData : HttpMessageHandler
{
    public ConcurrentDictionary<string, string> Rules { get; } = new();
    public ConcurrentQueue<HttpRequestMessage> Requests { get; } = new();
    public string Empty { get; set; } = """{"flights":[],"ac":[]}""";

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Enqueue(request);
        var path = request.RequestUri!.PathAndQuery;
        var body = Rules.Where(r => path.Contains(r.Key, StringComparison.Ordinal)).OrderByDescending(r => r.Key.Length).Select(r => r.Value).FirstOrDefault() ?? Empty;
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }

    public int Count(string contains) => Requests.Count(r => r.RequestUri!.PathAndQuery.Contains(contains, StringComparison.Ordinal));
}
