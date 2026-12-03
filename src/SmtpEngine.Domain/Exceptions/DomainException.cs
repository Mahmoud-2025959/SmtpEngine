namespace SmtpEngine.Domain.Exceptions;

/// <summary>Raised when a domain invariant is violated (invalid value, missing data).</summary>
public class DomainException : Exception
{
    public DomainException(string message)
        : base(message)
    {
    }

    public DomainException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public DomainException()
    {
    }
}

/// <summary>Raised when an operation is not allowed in the entity's current state (e.g. cancelling a message being sent).</summary>
public sealed class InvalidStateException : DomainException
{
    public InvalidStateException(string message)
        : base(message)
    {
    }

    public InvalidStateException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public InvalidStateException()
    {
    }
}
