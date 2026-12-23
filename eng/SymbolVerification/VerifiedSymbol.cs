namespace Pelican.DeliveryVerification;

/// <summary>Read-only symbol availability evidence, not publication or release authority.</summary>
public sealed record VerifiedSymbol(string PackageId, string Framework, string FileName, string Key, string NormalizedChecksum);
