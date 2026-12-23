namespace Pelican.DeliveryVerification;

/// <summary>Public assembly identity and the exact portable-symbol checksum advertised by its PE metadata.</summary>
public sealed record SymbolIdentity(string PackageId, string Framework, string FileName, Guid Guid, uint Stamp, byte[] Checksum)
{
    /// <summary>Portable PDB symbol-store identity, as specified by Microsoft's SymbolStore key generator.</summary>
    public string Key => Guid.ToString("N") + "FFFFFFFF";
    /// <summary>Public NuGet symbol-server endpoint; no credential or arbitrary origin is accepted.</summary>
    public Uri PublicUri => new($"https://symbols.nuget.org/download/symbols/{Uri.EscapeDataString(FileName)}/{Key}/{Uri.EscapeDataString(FileName)}");
}
