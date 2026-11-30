namespace Dagforge.Domain.Primitives;

/// <summary>
/// Outcome of a domain operation that can fail for expected, business reasons.
/// </summary>
/// <remarks>
/// The domain never throws for control flow. Exceptions are reserved for
/// programmer errors (for example reading <see cref="Result{T}.Value"/> from a
/// failed result) and for truly exceptional infrastructure faults.
/// </remarks>
public class Result
{
    /// <summary>Creates a result. Prefer the static factory methods.</summary>
    /// <param name="isSuccess">Whether the operation succeeded.</param>
    /// <param name="error">The error when <paramref name="isSuccess"/> is <see langword="false"/>.</param>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the success flag and error payload are inconsistent, which
    /// can only happen through a programming mistake.
    /// </exception>
    protected Result(bool isSuccess, Error? error)
    {
        if (isSuccess && error is not null)
        {
            throw new InvalidOperationException("A successful result cannot carry an error.");
        }

        if (!isSuccess && error is null)
        {
            throw new InvalidOperationException("A failed result must carry an error.");
        }

        IsSuccess = isSuccess;
        Error = error;
    }

    /// <summary>Gets a value indicating whether the operation succeeded.</summary>
    public bool IsSuccess { get; }

    /// <summary>Gets a value indicating whether the operation failed.</summary>
    public bool IsFailure => !IsSuccess;

    /// <summary>Gets the error, or <see langword="null"/> when the result is successful.</summary>
    public Error? Error { get; }

    /// <summary>Creates a successful result without a value.</summary>
    public static Result Success() => new(true, null);

    /// <summary>Creates a failed result.</summary>
    /// <param name="error">The domain error.</param>
    public static Result Failure(Error error) => new(false, error);

    /// <summary>Creates a successful result carrying a value.</summary>
    /// <typeparam name="T">Value type.</typeparam>
    /// <param name="value">The value.</param>
    public static Result<T> Success<T>(T value) => new(value);

    /// <summary>Creates a failed result carrying a value type.</summary>
    /// <typeparam name="T">Value type.</typeparam>
    /// <param name="error">The domain error.</param>
    public static Result<T> Failure<T>(Error error) => new(error);

    /// <summary>Projects the result into a single value.</summary>
    /// <typeparam name="TOut">Projected type.</typeparam>
    /// <param name="onSuccess">Invoked when the result is successful.</param>
    /// <param name="onFailure">Invoked when the result failed.</param>
    public TOut Match<TOut>(Func<TOut> onSuccess, Func<Error, TOut> onFailure)
    {
        ArgumentNullException.ThrowIfNull(onSuccess);
        ArgumentNullException.ThrowIfNull(onFailure);

        return IsSuccess ? onSuccess() : onFailure(Error!);
    }

    /// <summary>Executes one of two side effects depending on the outcome.</summary>
    /// <param name="onSuccess">Invoked when the result is successful.</param>
    /// <param name="onFailure">Invoked when the result failed.</param>
    public void Match(Action onSuccess, Action<Error> onFailure)
    {
        ArgumentNullException.ThrowIfNull(onSuccess);
        ArgumentNullException.ThrowIfNull(onFailure);

        if (IsSuccess)
        {
            onSuccess();
        }
        else
        {
            onFailure(Error!);
        }
    }
}

/// <summary>
/// Outcome of a domain operation that yields a value on success.
/// </summary>
/// <typeparam name="T">Type of the success value.</typeparam>
public sealed class Result<T> : Result
{
    private readonly T? _value;

    /// <summary>Creates a successful result.</summary>
    internal Result(T value)
        : base(true, null) => _value = value;

    /// <summary>Creates a failed result.</summary>
    internal Result(Error error)
        : base(false, error) => _value = default;

    /// <summary>
    /// Gets the success value.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown when accessed on a failed result. Always check <see cref="Result.IsSuccess"/>
    /// or use <see cref="Match{TOut}(Func{T,TOut},Func{Error,TOut})"/>.
    /// </exception>
    public T Value => IsSuccess
        ? _value!
        : throw new InvalidOperationException($"Cannot read Value of a failed result ({Error}).");

    /// <summary>Converts a bare value into a successful result.</summary>
    /// <param name="value">The value.</param>
    public static implicit operator Result<T>(T value) => new(value);

    /// <summary>Projects the result into a single value.</summary>
    /// <typeparam name="TOut">Projected type.</typeparam>
    /// <param name="onSuccess">Invoked with the value when successful.</param>
    /// <param name="onFailure">Invoked with the error when failed.</param>
    public TOut Match<TOut>(Func<T, TOut> onSuccess, Func<Error, TOut> onFailure)
    {
        ArgumentNullException.ThrowIfNull(onSuccess);
        ArgumentNullException.ThrowIfNull(onFailure);

        return IsSuccess ? onSuccess(Value) : onFailure(Error!);
    }

    /// <summary>Transforms the success value, propagating failure untouched.</summary>
    /// <typeparam name="TOut">Projected type.</typeparam>
    /// <param name="mapper">Value transformation.</param>
    public Result<TOut> Map<TOut>(Func<T, TOut> mapper)
    {
        ArgumentNullException.ThrowIfNull(mapper);

        return IsSuccess ? Result.Success(mapper(Value)) : Result.Failure<TOut>(Error!);
    }

    /// <summary>Chains another fallible operation, propagating failure untouched.</summary>
    /// <typeparam name="TOut">Projected type.</typeparam>
    /// <param name="binder">Next fallible operation.</param>
    public Result<TOut> Bind<TOut>(Func<T, Result<TOut>> binder)
    {
        ArgumentNullException.ThrowIfNull(binder);

        return IsSuccess ? binder(Value) : Result.Failure<TOut>(Error!);
    }
}
