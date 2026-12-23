using System.IO.Compression;
using System.Net;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Pelican.DeliveryVerification;

/// <summary>Verifies public primary-package metadata and matching portable PDB bytes without executing assemblies.</summary>
public sealed class PublicSymbolVerifier
{
    private readonly HttpClient _client;
    private const int MaximumBytes = 32 * 1024 * 1024;
    private readonly string[] _packages = ["Pelican.Mediator", "Pelican.Testing"];
    private readonly string[] _frameworks = ["net8.0", "net9.0", "net10.0"];

    /// <summary>Accepts a read-only transport; the CLI supplies an unauthenticated public client with automatic redirects disabled.</summary>
    public PublicSymbolVerifier(HttpClient client)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        if (client.DefaultRequestHeaders.Authorization is not null)
            throw new InvalidOperationException("Public-only verification cannot use authorization headers.");
    }

    /// <summary>Requires each exact stable public package and all supported framework symbol payloads.</summary>
    public async Task<IReadOnlyList<VerifiedSymbol>> VerifyAsync(string version, CancellationToken cancellationToken = default)
    {
        if (!Regex.IsMatch(version ?? "", @"\A(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\z"))
            throw new InvalidOperationException("An exact stable public version is required.");
        var result = new List<VerifiedSymbol>();
        foreach (var package in _packages)
        {
            var lower = package.ToLowerInvariant();
            var uri = new Uri($"https://api.nuget.org/v3-flatcontainer/{lower}/{version}/{lower}.{version}.nupkg");
            var bytes = await DownloadAsync(uri, null, cancellationToken);
            using var stream = new MemoryStream(bytes, writable: false);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            var nuspecs = archive.Entries.Where(entry => entry.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (nuspecs.Length != 1) throw new InvalidDataException("Exactly one primary package specification is required.");
            var document = XDocument.Load(new MemoryStream(ReadEntry(nuspecs[0])));
            var metadata = document.Root?.Elements().SingleOrDefault(element => element.Name.LocalName == "metadata");
            var identity = metadata?.Elements().SingleOrDefault(element => element.Name.LocalName == "id")?.Value;
            var actualVersion = metadata?.Elements().SingleOrDefault(element => element.Name.LocalName == "version")?.Value;
            if (identity != package || actualVersion != version)
                throw new InvalidDataException("Public package ID or version differs from the requested release.");
            foreach (var framework in _frameworks)
            {
                var path = $"lib/{framework}/{package}.dll";
                var entries = archive.Entries.Where(entry => entry.FullName == path).ToArray();
                if (entries.Length != 1) throw new InvalidDataException("Every reviewed framework requires one public library assembly.");
                var expected = ReadIdentity(package, framework, ReadEntry(entries[0]));
                var pdb = await DownloadAsync(expected.PublicUri, expected.Checksum, cancellationToken);
                result.Add(VerifyPayload(expected, pdb));
            }
        }
        return result;
    }

    /// <summary>Reads managed PE debug metadata; downloaded library code is never loaded or executed.</summary>
    public SymbolIdentity ReadIdentity(string package, string framework, byte[] assembly)
    {
        using var stream = new MemoryStream(assembly, writable: false);
        using var pe = new PEReader(stream);
        var reader = pe.GetMetadataReader();
        if (reader.GetString(reader.GetAssemblyDefinition().Name) != package)
            throw new InvalidDataException("Assembly name differs from the evaluated package.");
        var entries = pe.ReadDebugDirectory();
        var codeViews = entries.Where(entry => entry.Type == DebugDirectoryEntryType.CodeView).ToArray();
        var checksums = entries.Where(entry => entry.Type == DebugDirectoryEntryType.PdbChecksum).ToArray();
        if (codeViews.Length != 1 || !codeViews[0].IsPortableCodeView || checksums.Length != 1)
            throw new InvalidDataException("One portable CodeView record and one PDB checksum are required.");
        var cv = pe.ReadCodeViewDebugDirectoryData(codeViews[0]);
        var checksum = pe.ReadPdbChecksumDebugDirectoryData(checksums[0]);
        var name = cv.Path.Replace('\\', '/').Split('/').Last();
        if (cv.Age != 1 || name != package + ".pdb" || checksum.AlgorithmName != "SHA256" || checksum.Checksum.Length != 32)
            throw new InvalidDataException("Unsupported or mismatched portable PDB metadata.");
        return new SymbolIdentity(package, framework, name, cv.Guid, codeViews[0].Stamp, checksum.Checksum.ToArray());
    }

    /// <summary>Checks actual portable metadata identity and the compiler's normalized content checksum.</summary>
    public VerifiedSymbol VerifyPayload(SymbolIdentity expected, byte[] pdb)
    {
        if (pdb.Length > MaximumBytes) throw new InvalidDataException("Symbol payload exceeds the verification limit.");
        using var stream = new MemoryStream(pdb, writable: false);
        using var provider = MetadataReaderProvider.FromPortablePdbStream(stream);
        var header = provider.GetMetadataReader().DebugMetadataHeader;
        if (header is null || header.Id.Length != 20 || new Guid(header.Id.Take(16).ToArray()) != expected.Guid ||
            System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(header.Id.AsSpan(16, 4)) != expected.Stamp)
            throw new InvalidDataException("Public PDB identity differs from the library assembly.");
        var normalized = pdb.ToArray();
        // Portable PDB checksums cover the serialized file with its 20-byte content ID zeroed.
        // This is format interoperability; a raw-file checksum is a different value.
        if (header.IdStartOffset < 0 || header.IdStartOffset > normalized.Length - 20)
            throw new InvalidDataException("Portable PDB content-ID position is invalid.");
        Array.Clear(normalized, header.IdStartOffset, 20);
        var digest = SHA256.HashData(normalized);
        if (!digest.SequenceEqual(expected.Checksum))
            throw new InvalidDataException("Public PDB content differs from the assembly's advertised checksum.");
        return new VerifiedSymbol(expected.PackageId, expected.Framework, expected.FileName, expected.Key, Convert.ToHexString(digest));
    }

    private byte[] ReadEntry(ZipArchiveEntry entry)
    {
        if (entry.Length > MaximumBytes) throw new InvalidDataException("Package entry exceeds the verification limit.");
        using var stream = entry.Open();
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (output.Length + read > MaximumBytes) throw new InvalidDataException("Expanded package entry exceeds the verification limit.");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    private async Task<byte[]> DownloadAsync(Uri uri, byte[] checksum, CancellationToken cancellationToken, bool symbolStorage = false)
    {
        if (uri.Scheme != "https" || uri.Port != 443 || !string.IsNullOrEmpty(uri.UserInfo) ||
            (symbolStorage ? !Regex.IsMatch(uri.Host, @"\A(?:gbsvs|5dkvs|4vyvs)blobprod[a-z0-9]+\.blob\.core\.windows\.net\z") ||
                !Regex.IsMatch(uri.AbsolutePath, @"\A/b-[a-f0-9]{32}/[a-fA-F0-9]{64}(?:00)?\.blob\z")
                : uri.Host is not ("api.nuget.org" or "symbols.nuget.org")))
            throw new InvalidOperationException("Only the public NuGet package and symbol origins are allowed.");
        if (_client.DefaultRequestHeaders.Authorization is not null)
            throw new InvalidOperationException("Public-only verification cannot use authorization headers.");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (checksum is not null) request.Headers.TryAddWithoutValidation("SymbolChecksum", "SHA256:" + Convert.ToHexString(checksum));
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Found && uri.Host == "symbols.nuget.org" && !symbolStorage)
        {
            var location = response.Headers.Location;
            if (location is null || !location.IsAbsoluteUri)
                throw new HttpRequestException("Public symbol storage redirect is missing or invalid.");
            // The public NuGet symbol service returns an ephemeral storage URL. Never log its query.
            return await DownloadAsync(location, checksum, cancellationToken, symbolStorage: true);
        }
        if (response.StatusCode != HttpStatusCode.OK)
            throw new HttpRequestException($"Public {uri.Host} verification returned {(int)response.StatusCode}; availability remains unverified.");
        if (response.Content.Headers.ContentLength > MaximumBytes) throw new InvalidDataException("Public response exceeds the verification limit.");
        using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (output.Length + read > MaximumBytes) throw new InvalidDataException("Public response exceeds the verification limit.");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }
}
