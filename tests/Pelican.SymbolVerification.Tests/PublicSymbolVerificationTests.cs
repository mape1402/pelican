using System.Net;
using System.Net.Http.Headers;
using Pelican.DeliveryVerification;

namespace Pelican.SymbolVerification.Tests;

/// <summary>Exercises actual PE/PDB parsing, public-only request scope and fail-closed symbol outcomes.</summary>
public sealed class PublicSymbolVerificationTests
{
    private HttpResponseMessage Good(SymbolFixture fixture, HttpRequestMessage request)
    {
        var bytes = request.RequestUri.Host == "symbols.nuget.org" ? fixture.Symbol(request.RequestUri)
            : fixture.Package(request.RequestUri.AbsolutePath.Contains("pelican.testing/") ? "Pelican.Testing" : "Pelican.Mediator");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
    }

    /// <summary>Both packages and all framework records require real matching portable symbol payloads.</summary>
    [Fact]
    public async Task MatchingPortableSymbolsPassWithReadOnlyPublicRequests()
    {
        var fixture = new SymbolFixture();
        using var handler = new SymbolHttpHandler(request => Good(fixture, request));
        using var client = new HttpClient(handler);
        var result = await fixture.Verifier(client).VerifyAsync("1.2.3");
        Assert.Equal(6, result.Count);
        Assert.Equal(8, handler.Requests.Count);
        Assert.All(handler.Requests, request => { Assert.Equal("GET", request.Method); Assert.False(request.Authorization); Assert.Contains(request.Uri.Host, new[] { "api.nuget.org", "symbols.nuget.org" }); });
        Assert.All(handler.Requests.Where(request => request.Uri.Host == "symbols.nuget.org"), request =>
        { Assert.EndsWith("FFFFFFFF/" + request.Uri.Segments.Last(), request.Uri.AbsolutePath); Assert.StartsWith("SHA256:", request.Checksum); });
        Assert.Equal(2, result.Select(symbol => symbol.PackageId).Distinct().Count());
        Assert.All(result, symbol => Assert.Equal(64, symbol.NormalizedChecksum.Length));
    }

    /// <summary>Stable release selection rejects missing, prerelease, malformed and normalized-away variants before HTTP.</summary>
    [Theory]
    [InlineData("")] [InlineData("1.2")] [InlineData("01.2.3")] [InlineData("1.2.3-preview")] [InlineData("1.2.3+build")]
    public async Task NonStableVersionsFailBeforeNetwork(string version)
    {
        using var handler = new SymbolHttpHandler(_ => throw new InvalidOperationException("Unexpected HTTP"));
        using var client = new HttpClient(handler);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new PublicSymbolVerifier(client).VerifyAsync(version));
        Assert.Empty(handler.Requests);
    }

    /// <summary>Redirects, absence, authorization failures and server errors never become symbol availability.</summary>
    [Theory]
    [InlineData(302)] [InlineData(404)] [InlineData(401)] [InlineData(503)]
    public async Task NonSuccessSymbolResponsesFail(int status)
    {
        var fixture = new SymbolFixture();
        using var handler = new SymbolHttpHandler(request => request.RequestUri.Host == "symbols.nuget.org"
            ? new HttpResponseMessage((HttpStatusCode)status) : Good(fixture, request));
        using var client = new HttpClient(handler);
        await Assert.ThrowsAsync<HttpRequestException>(() => fixture.Verifier(client).VerifyAsync("1.2.3"));
    }

    /// <summary>Malformed or substituted public symbol data fails even when HTTP succeeds.</summary>
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task WrongOrCorruptSymbolBytesFail(bool corrupt)
    {
        var fixture = new SymbolFixture();
        using var handler = new SymbolHttpHandler(request =>
        {
            if (request.RequestUri.Host != "symbols.nuget.org") return Good(fixture, request);
            var bytes = fixture.Symbol(corrupt ? request.RequestUri : new Uri("https://symbols.nuget.org/download/symbols/Pelican.Testing.pdb/fixture/Pelican.Testing.pdb"));
            if (corrupt) bytes[^1] ^= 1;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        });
        using var client = new HttpClient(handler);
        await Assert.ThrowsAnyAsync<Exception>(() => fixture.Verifier(client).VerifyAsync("1.2.3"));
    }

    /// <summary>Missing frameworks, duplicate assembly entries and substituted package identity are rejected.</summary>
    [Theory]
    [InlineData("framework")] [InlineData("duplicate")] [InlineData("identity")] [InlineData("version")]
    public async Task IncompleteOrSubstitutedPackageMetadataFails(string kind)
    {
        var fixture = new SymbolFixture();
        using var handler = new SymbolHttpHandler(request => request.RequestUri.Host == "symbols.nuget.org" ? Good(fixture, request)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(fixture.Package("Pelican.Mediator", kind == "version" ? "1.2.4" : "1.2.3", kind == "framework", kind == "identity", kind == "duplicate")) });
        using var client = new HttpClient(handler);
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Verifier(client).VerifyAsync("1.2.3"));
    }

    /// <summary>Credential-bearing clients are forbidden before public requests.</summary>
    [Fact]
    public void AuthorizationHeaderIsRejected()
    {
        using var client = new HttpClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "synthetic-not-a-secret");
        Assert.Throws<InvalidOperationException>(() => new PublicSymbolVerifier(client));
    }

    /// <summary>Actual matching metadata passes, while checksum or identity substitutions fail.</summary>
    [Fact]
    public void PdbIdentityAndContentAreBothRequired()
    {
        var fixture = new SymbolFixture(); using var client = new HttpClient();var verifier = fixture.Verifier(client);
        var expected = verifier.ReadIdentity("Pelican.Mediator", "net8.0", fixture.Assembly("Pelican.Mediator"));
        var bytes = fixture.Symbol(new Uri("https://symbols.nuget.org/a/Pelican.Mediator.pdb"));
        Assert.NotNull(verifier.VerifyPayload(expected, bytes));
        Assert.Throws<InvalidDataException>(() => verifier.VerifyPayload(expected with { Checksum = new byte[32] }, bytes));
        Assert.Throws<InvalidDataException>(() => verifier.VerifyPayload(expected with { Guid = Guid.Empty }, bytes));
        Assert.Throws<InvalidDataException>(() => verifier.ReadIdentity("Another.Package", "net8.0", fixture.Assembly("Pelican.Mediator")));
    }
    /// <summary>The public NuGet service's bounded storage redirect preserves actual payload verification.</summary>
    [Theory]
    [InlineData("", "gbsvs")] [InlineData("00", "gbsvs")] [InlineData("00", "5dkvs")] [InlineData("00", "4vyvs")]
    public async Task NugetStorageRedirectPassesWithoutAuthorization(string suffix, string storagePrefix)
    {
        var fixture = new SymbolFixture();
        Uri pending = null;
        using var handler = new SymbolHttpHandler(request =>
        {
            if (request.RequestUri.Host == "symbols.nuget.org")
            {
                pending = request.RequestUri;
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://" + storagePrefix + "blobprodcus365.blob.core.windows.net/b-" + new string('a', 32) + "/" + new string('B', 64) + suffix + ".blob?synthetic=fixture");
                return redirect;
            }
            if (request.RequestUri.Host.EndsWith(".blob.core.windows.net"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(fixture.Symbol(pending)) };
            return Good(fixture, request);
        });
        using var client = new HttpClient(handler);
        Assert.Equal(6, (await fixture.Verifier(client).VerifyAsync("1.2.3")).Count);
        Assert.Equal(14, handler.Requests.Count);
        Assert.All(handler.Requests, request => Assert.False(request.Authorization));
    }

    /// <summary>Untrusted origins, downgrade, credentials, nonstandard ports and redirect loops fail closed.</summary>
    [Theory]
    [InlineData("https://example.com/a")]
    [InlineData("https://unrelated.blob.core.windows.net/a")]
    [InlineData("http://gbsvsblobprodcus365.blob.core.windows.net/a")]
    [InlineData("https://user:synthetic@gbsvsblobprodcus365.blob.core.windows.net/a")]
    [InlineData("https://gbsvsblobprodcus365.blob.core.windows.net:444/a")]
    [InlineData("https://symbols.nuget.org/download/symbols/loop")]
    public async Task UnsafeStorageRedirectIsRejectedBeforeFollowing(string target)
    {
        var fixture = new SymbolFixture();
        using var handler = new SymbolHttpHandler(request =>
        {
            if (request.RequestUri.Host != "symbols.nuget.org") return Good(fixture, request);
            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.Location = new Uri(target);
            return redirect;
        });
        using var client = new HttpClient(handler);
        await Assert.ThrowsAnyAsync<Exception>(() => fixture.Verifier(client).VerifyAsync("1.2.3"));
        Assert.Equal(2, handler.Requests.Count);
    }

    /// <summary>Valid symbol paths do not authorize unrelated accounts or lookalike storage hosts.</summary>
    [Theory]
    [InlineData("unrelated.blob.core.windows.net")]
    [InlineData("4vyvsevilblobprodcus361.blob.core.windows.net")]
    [InlineData("4vyvsblobprodcus361.blob.core.windows.net.evil.example")]
    public async Task UntrustedOriginWithValidSymbolPathIsNotFollowed(string host)
    {
        var fixture = new SymbolFixture();
        using var handler = new SymbolHttpHandler(request =>
        {
            if (request.RequestUri.Host != "symbols.nuget.org") return Good(fixture, request);
            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.Location = new Uri("https://" + host + "/b-" + new string('a', 32) + "/" + new string('B', 64) + "00.blob?synthetic=fixture");
            return redirect;
        });
        using var client = new HttpClient(handler);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Verifier(client).VerifyAsync("1.2.3"));
        Assert.Equal(2, handler.Requests.Count);
    }

}
