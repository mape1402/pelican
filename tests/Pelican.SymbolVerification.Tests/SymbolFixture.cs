using System.IO.Compression;
using System.Xml.Linq;
using Pelican.DeliveryVerification;

namespace Pelican.SymbolVerification.Tests;

/// <summary>Synthetic package transport envelopes containing real compiled PE/PDB fixture pairs.</summary>
public sealed class SymbolFixture
{
    private readonly Dictionary<string, (byte[] Assembly, byte[] Pdb)> _files = new();
    /// <summary>Reads the actual project-reference build outputs without executing downloaded binaries.</summary>
    public SymbolFixture()
    {
        foreach (var assembly in new[] { typeof(Pelican.Mediator.IMediator).Assembly, typeof(Pelican.Testing.IPelicanTesting).Assembly })
        {
            var name = assembly.GetName().Name;
            _files[name] = (File.ReadAllBytes(assembly.Location), File.ReadAllBytes(Path.ChangeExtension(assembly.Location, ".pdb")));
        }
    }
    /// <summary>Returns one actual assembly for malformed-metadata tests.</summary>
    public byte[] Assembly(string id) => _files[id].Assembly;
    /// <summary>Finds the actual PDB for a symbol request and its normalized identity.</summary>
    public byte[] Symbol(Uri uri)
    {
        var id = Uri.UnescapeDataString(uri.Segments.Last()).Replace(".pdb", "");
        return _files[id].Pdb.ToArray();
    }
    /// <summary>Builds data-only package fixtures; the version is synthetic test metadata, not a published release.</summary>
    public byte[] Package(string id, string version = "1.2.3", bool omitFramework = false, bool wrongIdentity = false, bool duplicate = false)
    {
        using var data = new MemoryStream();
        using (var zip = new ZipArchive(data, ZipArchiveMode.Create, leaveOpen: true))
        {
            var spec = zip.CreateEntry(id + ".nuspec");
            using (var stream = spec.Open()) new XDocument(new XElement("package", new XElement("metadata",
                new XElement("id", wrongIdentity ? "Another.Package" : id), new XElement("version", version)))).Save(stream);
            foreach (var tfm in new[] { "net8.0", "net9.0", "net10.0" })
            {
                if (omitFramework && tfm == "net9.0") continue;
                var name = $"lib/{tfm}/{id}.dll";
                using (var stream = zip.CreateEntry(name).Open()) stream.Write(_files[id].Assembly);
                if (duplicate && tfm == "net8.0") using (var stream = zip.CreateEntry(name).Open()) stream.Write(_files[id].Assembly);
            }
        }
        return data.ToArray();
    }
    /// <summary>Creates a verifier with a fixture transport, never a live public release claim.</summary>
    public PublicSymbolVerifier Verifier(HttpClient client) => new(client);
}
