using System.Net;
using System.Text.Json;
using Pelican.DeliveryVerification;

var output = Environment.GetEnvironmentVariable("DELIVERY_OUTPUT");
var version = Environment.GetEnvironmentVariable("PUBLIC_VERSION");
if (Environment.GetEnvironmentVariable("PUBLIC_FEED_ONLY") != "true" || string.IsNullOrWhiteSpace(output))
    throw new InvalidOperationException("Public-only verification context and a fresh evidence output are required.");
Directory.CreateDirectory(output);
var receipt = Path.Combine(output, "public-symbols.json");
if (File.Exists(receipt)) throw new InvalidOperationException("Fresh symbol verification evidence is required.");
try
{
    using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseDefaultCredentials = false, UseCookies = false,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate };
    using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
    client.DefaultRequestHeaders.UserAgent.ParseAdd("Pelican-PublicSymbols/1.0");
    var symbols = await new PublicSymbolVerifier(client).VerifyAsync(version);
    var data = JsonSerializer.Serialize(new { status = "passed", version, source = "public NuGet only", symbols }, new JsonSerializerOptions { WriteIndented = true });
    File.WriteAllText(receipt, data + "\n");
    Console.WriteLine(data);
}
catch (Exception error)
{
    File.WriteAllText(receipt, JsonSerializer.Serialize(new { status = "failed", version, errorType = error.GetType().Name, error = error is InvalidDataException or InvalidOperationException ? error.Message : "Public transport failed; availability remains unverified." }) + "\n");
    Console.Error.WriteLine("Public symbol verification failed; publication availability remains unverified.");
    Environment.ExitCode = 1;
}
