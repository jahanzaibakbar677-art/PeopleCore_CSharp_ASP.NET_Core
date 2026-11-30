namespace PeopleCore.Application.Common.Exceptions;

/// <summary>Resource does not exist — or exists in another tenant (never reveal which). HTTP 404.</summary>
public sealed class NotFoundException(string entity, object key)
    : Exception($"{entity} '{key}' was not found.")
{
}

/// <summary>Caller is authenticated but not allowed to perform the operation. HTTP 403.</summary>
public sealed class ForbiddenAccessException(string message = "You do not have permission to perform this action.")
    : Exception(message)
{
}

/// <summary>Authentication failed (bad credentials, invalid refresh token). HTTP 401.</summary>
public sealed class UnauthorizedException(string message = "Invalid credentials.") : Exception(message)
{
}

/// <summary>Uniqueness or concurrency conflict. HTTP 409.</summary>
public sealed class ConflictException(string message) : Exception(message)
{
}

/// <summary>Request validation failed. HTTP 400 with per-field errors.</summary>
public sealed class AppValidationException : Exception
{
    public IReadOnlyDictionary<string, string[]> Errors { get; }

    public AppValidationException(IReadOnlyDictionary<string, string[]> errors)
        : base("One or more validation errors occurred.")
    {
        Errors = errors;
    }

    public AppValidationException(string field, string message)
        : this(new Dictionary<string, string[]> { [field] = [message] })
    {
    }
}
