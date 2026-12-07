namespace DropPilot.Core.Twitch;

/// <summary>The token was rejected: the user has to sign in again.</summary>
public sealed class TwitchAuthException : Exception
{
    public TwitchAuthException(string message)
        : base(message)
    {
    }

    public TwitchAuthException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Twitch gave no usable response after exhausting the retries (network down, 5xx...).</summary>
public sealed class TwitchUnavailableException : Exception
{
    public TwitchUnavailableException(string message)
        : base(message)
    {
    }

    public TwitchUnavailableException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>The GQL API returned an error that is not worth retrying.</summary>
public sealed class GqlException : Exception
{
    public GqlException(string message)
        : base(message)
    {
    }

    public GqlException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
