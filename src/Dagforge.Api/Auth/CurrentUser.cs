using System.Security.Claims;

namespace Dagforge.Api.Auth;

/// <summary>
/// Reads identity claims from the authenticated <see cref="ClaimsPrincipal"/>.
/// </summary>
public static class CurrentUser
{
    /// <summary>
    /// Returns the stable owner identity (the JWT <c>sub</c> claim), or
    /// <see cref="Domain.Workflows.WorkflowDefinition.SystemOwnerId"/> when the
    /// caller is not a signed-in user.
    /// </summary>
    /// <param name="principal">Authenticated principal.</param>
    public static string OwnerId(ClaimsPrincipal? principal)
    {
        var id = principal?.FindFirstValue(ClaimTypes.NameIdentifier);
        return string.IsNullOrWhiteSpace(id)
            ? Domain.Workflows.WorkflowDefinition.SystemOwnerId
            : id;
    }

    /// <summary>Returns the caller's email address, when present.</summary>
    /// <param name="principal">Authenticated principal.</param>
    public static string? Email(ClaimsPrincipal? principal) =>
        principal?.FindFirstValue(ClaimTypes.Email);

    /// <summary>Returns the caller's display name, when present.</summary>
    /// <param name="principal">Authenticated principal.</param>
    public static string? Name(ClaimsPrincipal? principal) =>
        principal?.FindFirstValue(ClaimTypes.Name);
}
