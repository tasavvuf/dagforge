using System.Text.Encodings.Web;

using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Dagforge.Api.Auth;

/// <summary>
/// ASP.NET authentication handler for Neon Auth bearer tokens. REST calls send
/// <c>Authorization: Bearer</c>; SignalR sends the same token as an
/// <c>access_token</c> query parameter during the WebSocket handshake.
/// </summary>
public sealed class NeonAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    /// <summary>Authentication scheme name.</summary>
    public const string SchemeName = "NeonAuth";

    private const string HubPathPrefix = "/hubs";
    private readonly NeonJwtValidator _validator;

    /// <summary>Creates the handler.</summary>
    public NeonAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        NeonJwtValidator validator)
        : base(options, logger, encoder)
    {
        _validator = validator;
    }

    /// <inheritdoc />
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var token = ReadBearerToken();

        if (token is null && Request.Path.StartsWithSegments(HubPathPrefix))
        {
            token = Request.Query["access_token"].FirstOrDefault();
        }

        if (string.IsNullOrWhiteSpace(token))
        {
            return AuthenticateResult.NoResult();
        }

        var principal = await _validator.ValidateAsync(token, Context.RequestAborted);
        if (principal is null)
        {
            Logger.LogWarning("Rejected an invalid Neon Auth token for {Path}.", Request.Path);
            return AuthenticateResult.Fail("Invalid or expired Neon Auth token.");
        }

        return AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name));
    }

    private string? ReadBearerToken()
    {
        var header = Request.Headers.Authorization.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(header))
        {
            return null;
        }

        const string prefix = "Bearer ";
        return header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? header[prefix.Length..].Trim()
            : null;
    }
}
