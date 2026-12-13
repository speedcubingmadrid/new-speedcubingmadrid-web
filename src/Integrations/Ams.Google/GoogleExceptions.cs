namespace Ams.Google;

/// <summary>A Google API call failed (network, 5xx, bad credentials). Messages never carry tokens or keys.</summary>
public sealed class GoogleApiException : Exception
{
    public GoogleApiException()
    {
    }

    public GoogleApiException(string message)
        : base(message)
    {
    }

    public GoogleApiException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
