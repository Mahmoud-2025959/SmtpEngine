namespace SmtpEngine.Application.Common;

/// <summary>Request is invalid; carries every problem found, not only the first one.</summary>
public sealed class RequestValidationException : Exception
{
    public RequestValidationException(IReadOnlyList<string> errors)
        : base("The request is invalid: " + string.Join(" ", errors))
    {
        Errors = errors;
    }

    public RequestValidationException(string error)
        : this(new[] { error })
    {
    }

    public RequestValidationException()
        : this(Array.Empty<string>())
    {
    }

    public RequestValidationException(string message, Exception innerException)
        : base(message, innerException)
    {
        Errors = [message];
    }

    public IReadOnlyList<string> Errors { get; } = [];
}

public sealed class NotFoundException : Exception
{
    public NotFoundException(string resource, Guid id)
        : base($"{resource} '{id}' was not found.")
    {
    }

    public NotFoundException(string message)
        : base(message)
    {
    }

    public NotFoundException()
    {
    }

    public NotFoundException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public sealed class ConflictException : Exception
{
    public ConflictException(string message)
        : base(message)
    {
    }

    public ConflictException()
    {
    }

    public ConflictException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
