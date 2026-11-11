namespace FreeSpace.Domain.Common;

/// <summary>Base type for every rule violation raised by the domain model.</summary>
public class DomainException : Exception
{
    public DomainException(string message) : base(message) { }
    public DomainException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>An argument or field value violates a domain invariant.</summary>
public sealed class DomainValidationException : DomainException
{
    public DomainValidationException(string parameterName, string message) : base(message)
        => ParameterName = parameterName;

    /// <summary>Name of the offending field, suitable for returning to API clients.</summary>
    public string ParameterName { get; }
}

/// <summary>An operation is not allowed in the entity's current state.</summary>
public class InvalidStateException : DomainException
{
    public InvalidStateException(string message) : base(message) { }
}

/// <summary>A room cannot be claimed because it is already occupied (UC-3 alternative flow 3a).</summary>
public sealed class RoomNotAvailableException : InvalidStateException
{
    public RoomNotAvailableException(Guid roomId) : base($"Room {roomId} is already occupied.")
        => RoomId = roomId;

    public Guid RoomId { get; }
}
