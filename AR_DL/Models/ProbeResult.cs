namespace AR_DL.Models;

public sealed class ProbeResult
{
    public bool Success { get; set; }
    public string FinalUrl { get; set; } = string.Empty;
    public string SuggestedFileName { get; set; } = "download.bin";
    public long ContentLength { get; set; } = -1;
    public bool SupportsRange { get; set; }
    public string? ETag { get; set; }
    public string? LastModified { get; set; }
    public string? ContentType { get; set; }
    public int HttpStatusCode { get; set; }
    public string? ErrorMessage { get; set; }
}
