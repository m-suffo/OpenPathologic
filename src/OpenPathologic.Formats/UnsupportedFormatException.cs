namespace OpenPathologic.Formats;

/// <summary>The data is well formed but uses a variant or feature that is not supported yet.</summary>
public sealed class UnsupportedFormatException(string message, string? resourcePath = null, long? offset = null,
    Exception? innerException = null)
    : PathologicDataException(message, resourcePath, offset, innerException);
