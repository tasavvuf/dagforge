using System.Globalization;
using System.Text.Json;

namespace Dagforge.Worker.Simulation;

/// <summary>Task flavours understood by the simulated worker.</summary>
public enum SimulatedTaskKind
{
    /// <summary>A shell command that is simulated rather than executed.</summary>
    Shell,

    /// <summary>An HTTP webhook that is simulated rather than sent.</summary>
    Webhook,

    /// <summary>Immediate no-op, useful for tests and smoke runs.</summary>
    Noop,
}

/// <summary>
/// Simulation settings extracted from a job's command payload.
/// </summary>
/// <remarks>
/// Dagforge does not execute arbitrary commands. The worker only simulates
/// them so the orchestration loop (leasing, heartbeats, logs, retries) can be
/// exercised end to end. Payload keys are optional and unknown keys are
/// ignored:
/// <code>
/// {
///   "type": "shell",
///   "command": "echo ok",
///   "duration_seconds": 5,
///   "failure_rate": 0.25
/// }
/// </code>
/// </remarks>
/// <param name="Kind">Task flavour, used for log output.</param>
/// <param name="Command">Command or URL shown in logs.</param>
/// <param name="Duration">Simulated wall-clock duration.</param>
/// <param name="FailureRate">Probability in [0,1] that the attempt fails.</param>
/// <param name="Timeout">Hard execution budget after which the attempt fails.</param>
public sealed record JobSimulationPlan(
    SimulatedTaskKind Kind,
    string Command,
    TimeSpan Duration,
    double FailureRate,
    TimeSpan Timeout)
{
    private const double MaxDurationSeconds = 3_600;

    /// <summary>Parses a job payload, falling back to defaults for malformed input.</summary>
    /// <param name="commandPayload">JSON object stored on the job definition.</param>
    /// <param name="timeout">Timeout reported by the control plane.</param>
    /// <param name="defaultDuration">Duration used when the payload omits one.</param>
    /// <returns>A plan that is always safe to execute.</returns>
    public static JobSimulationPlan Parse(
        string? commandPayload,
        TimeSpan timeout,
        TimeSpan defaultDuration)
    {
        var effectiveTimeout = timeout > TimeSpan.Zero ? timeout : TimeSpan.FromSeconds(60);
        var duration = defaultDuration < TimeSpan.Zero ? TimeSpan.Zero : defaultDuration;
        var kind = SimulatedTaskKind.Shell;
        var command = "(no command payload)";
        var failureRate = 0d;

        if (!string.IsNullOrWhiteSpace(commandPayload))
        {
            try
            {
                using var document = JsonDocument.Parse(commandPayload);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    var root = document.RootElement;

                    kind = ParseKind(ReadString(root, "type", "task_type"));
                    command = ReadString(root, "command", "url", "webhook_url") ?? command;
                    duration = TimeSpan.FromSeconds(ReadNumber(
                        root,
                        "duration_seconds",
                        "simulated_duration_seconds",
                        "delay_seconds") ?? duration.TotalSeconds);
                    failureRate = ReadNumber(root, "failure_rate", "simulate_failure_rate") ?? 0d;
                }
            }
            catch (JsonException)
            {
                command = "(unparseable command payload)";
            }
        }

        return new JobSimulationPlan(
            kind,
            command,
            ClampDuration(duration),
            Math.Clamp(failureRate, 0d, 1d),
            effectiveTimeout);
    }

    /// <summary>Decides whether the attempt fails for a given random roll.</summary>
    /// <param name="roll">Uniform random value in [0,1).</param>
    /// <returns><see langword="true"/> when the roll falls below the failure rate.</returns>
    public bool ShouldFail(double roll) => roll < FailureRate;

    /// <summary>Human-readable one-line summary used in execution logs.</summary>
    public string Describe() => Kind switch
    {
        SimulatedTaskKind.Webhook => $"webhook POST {Command}",
        SimulatedTaskKind.Noop => "no-op",
        _ => $"shell: {Command}",
    };

    private static string? ReadString(JsonElement root, params string[] names)
    {
        foreach (var name in names)
        {
            if (root.TryGetProperty(name, out var value)
                && value.ValueKind == JsonValueKind.String)
            {
                var text = value.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    return text.Trim();
                }
            }
        }

        return null;
    }

    private static double? ReadNumber(JsonElement root, params string[] names)
    {
        foreach (var name in names)
        {
            if (!root.TryGetProperty(name, out var value))
            {
                continue;
            }

            if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number))
            {
                return number;
            }

            if (value.ValueKind == JsonValueKind.String
                && double.TryParse(
                    value.GetString(),
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out var parsed))
            {
                return parsed;
            }
        }

        return null;
    }

    private static SimulatedTaskKind ParseKind(string? value) => value?.ToLowerInvariant() switch
    {
        "webhook" => SimulatedTaskKind.Webhook,
        "noop" or "none" => SimulatedTaskKind.Noop,
        _ => SimulatedTaskKind.Shell,
    };

    private static TimeSpan ClampDuration(TimeSpan duration) =>
        duration < TimeSpan.Zero
            ? TimeSpan.Zero
            : duration > TimeSpan.FromSeconds(MaxDurationSeconds)
                ? TimeSpan.FromSeconds(MaxDurationSeconds)
                : duration;
}
