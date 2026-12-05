namespace Dagforge.Api.Auth;

/// <summary>
/// Configuration for the Managed Better Auth (Neon Auth) token validator.
/// The values are public: they identify the branch's Auth URL and JWKS.
/// </summary>
public sealed class NeonAuthOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "NeonAuth";

    /// <summary>Public JWKS endpoint for the branch.</summary>
    public string JwksUrl { get; set; } = string.Empty;

    /// <summary>Expected <c>iss</c> claim: the origin of the Auth URL.</summary>
    public string Issuer { get; set; } = string.Empty;

    /// <summary>Expected <c>aud</c> claim: the origin of the Auth URL.</summary>
    public string Audience { get; set; } = string.Empty;
}
