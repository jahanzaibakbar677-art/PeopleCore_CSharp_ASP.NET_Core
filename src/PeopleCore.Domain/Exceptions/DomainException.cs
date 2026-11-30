namespace PeopleCore.Domain.Exceptions;

/// <summary>Thrown when a business rule is violated (e.g. clock-out without clock-in,
/// approving an already-approved leave request). Mapped to HTTP 422 by the API.</summary>
public class DomainException : Exception
{
    public string Code { get; }

    public DomainException(string code, string message) : base(message)
    {
        Code = code;
    }
}

/// <summary>Thrown when an entity is moved to a status that is not reachable from its current status.</summary>
public sealed class InvalidStatusTransitionException : DomainException
{
    public InvalidStatusTransitionException(string entity, string from, string to)
        : base("invalid_status_transition", $"{entity} cannot move from '{from}' to '{to}'.")
    {
    }
}
