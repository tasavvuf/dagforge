namespace Dagforge.Domain.Primitives;

/// <summary>
/// Classifies a domain error so that the presentation layer can map it to a
/// transport concern (HTTP 400/404/409, gRPC status code, etc.) without
/// inspecting error codes by hand.
/// </summary>
public enum ErrorType
{
    /// <summary>Input violated a domain invariant.</summary>
    Validation = 0,

    /// <summary>The requested aggregate does not exist.</summary>
    NotFound = 1,

    /// <summary>The request conflicts with the current aggregate state.</summary>
    Conflict = 2,

    /// <summary>The caller is not allowed to perform the operation.</summary>
    Forbidden = 3,

    /// <summary>An unexpected, non-domain failure occurred.</summary>
    Unexpected = 4,
}

/// <summary>
/// An immutable, transport-agnostic domain error.
/// </summary>
/// <param name="Code">Stable machine-readable code, e.g. <c>dag.cycle</c>.</param>
/// <param name="Message">Human-readable explanation suitable for logs and API responses.</param>
/// <param name="Type">Coarse error category used for transport mapping.</param>
public sealed record Error(string Code, string Message, ErrorType Type)
{
    /// <summary>Creates a validation error.</summary>
    public static Error Validation(string code, string message) => new(code, message, ErrorType.Validation);

    /// <summary>Creates a not-found error.</summary>
    public static Error NotFound(string code, string message) => new(code, message, ErrorType.NotFound);

    /// <summary>Creates a conflict error.</summary>
    public static Error Conflict(string code, string message) => new(code, message, ErrorType.Conflict);

    /// <summary>Creates a forbidden error.</summary>
    public static Error Forbidden(string code, string message) => new(code, message, ErrorType.Forbidden);

    /// <summary>Creates an unexpected error.</summary>
    public static Error Unexpected(string code, string message) => new(code, message, ErrorType.Unexpected);

    /// <inheritdoc />
    public override string ToString() => $"{Code}: {Message}";
}
