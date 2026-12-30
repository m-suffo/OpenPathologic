namespace OpenPathologic.Formats;

/// <summary>The data is corrupt, truncated or internally inconsistent.</summary>
public sealed class MalformedDataException(string message, string? resourcePath = null, long? offset = null,
    Exception? innerException = null)
    : PathologicDataException(message, resourcePath, offset, innerException);
