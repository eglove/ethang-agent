namespace eThangAgent.LlamaCpp.ACL;

/// <summary>How far one model download has got.</summary>
/// <param name="BytesReceived">The bytes written so far.</param>
/// <param name="TotalBytes">The file's total size, or zero when the server did not state it.</param>
public sealed record ModelDownloadProgress(long BytesReceived, long TotalBytes);
