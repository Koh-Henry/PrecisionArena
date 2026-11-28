namespace PrecisionArena.Server;

/// <summary>The "Ranked" configuration section.</summary>
public sealed class RankedServerOptions
{
    public string ListenAddress { get; set; } = "0.0.0.0";
    public int Port { get; set; } = 7443;
    public string CertificatePath { get; set; } = "";
    public string? CertificatePassword { get; set; }
    public int HelloTimeoutMs { get; set; } = 5000;
    public int VerifyTimeoutMs { get; set; } = 10000;
    public int PongTimeoutMs { get; set; } = 3000;
    public int OutboxCapacity { get; set; } = 256;
}
