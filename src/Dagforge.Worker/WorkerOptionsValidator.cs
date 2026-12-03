using Microsoft.Extensions.Options;

namespace Dagforge.Worker;

/// <summary>Surfaces <see cref="WorkerOptions.Validate"/> failures at startup.</summary>
internal sealed class WorkerOptionsValidator : IValidateOptions<WorkerOptions>
{
    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, WorkerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        try
        {
            options.Validate();
            return ValidateOptionsResult.Success;
        }
        catch (ArgumentOutOfRangeException exception)
        {
            return ValidateOptionsResult.Fail(exception.Message);
        }
    }
}
