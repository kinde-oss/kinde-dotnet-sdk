using System.Net;
using System.Text;

namespace Kinde.Api.Test.Mocks
{
    /// <summary>
    /// Builds a fresh response for every request and records what was sent.
    /// </summary>
    public class RoutingHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;

        public List<(Uri Uri, string Authorization)> Requests { get; } = new();

        public RoutingHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        {
            _respond = respond;
        }

        public static HttpResponseMessage Json(string json)
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.RequestUri, request.Headers.Authorization?.ToString()));
            return Task.FromResult(_respond(request));
        }
    }
}
