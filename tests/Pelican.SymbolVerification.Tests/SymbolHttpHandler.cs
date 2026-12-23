using System.Net;

namespace Pelican.SymbolVerification.Tests;

/// <summary>Records read-only requests and returns controlled HTTP fixture results.</summary>
public sealed class SymbolHttpHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, HttpResponseMessage> _response;
    /// <summary>Observed target and headers, containing no credentials.</summary>
    public List<(Uri Uri, string Method, bool Authorization, string Checksum)> Requests { get; } = new();
    /// <summary>Installs the controlled response function.</summary>
    public SymbolHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> response) => _response = response;
    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add((request.RequestUri, request.Method.Method, request.Headers.Authorization is not null,
            request.Headers.TryGetValues("SymbolChecksum", out var values) ? values.Single() : null));
        return Task.FromResult(_response(request));
    }
    /// <summary>Returns an exact byte payload as a public HTTP response fixture.</summary>
    public HttpResponseMessage Bytes(byte[] data) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
}
