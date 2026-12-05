using System.Security.Claims;
using System.Text;
using System.Text.Json;

using Microsoft.Extensions.Options;

using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace Dagforge.Api.Auth;

/// <summary>
/// Validates Managed Better Auth (Neon Auth) access tokens against the branch's
/// published JWKS. Neon signs these tokens with EdDSA (Ed25519), so the
/// signature is verified with BouncyCastle instead of the platform's RSA/ECDSA
/// token handlers.
/// </summary>
public sealed class NeonJwtValidator
{
    private static readonly TimeSpan KeyCacheLifetime = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(60);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly NeonAuthOptions _options;
    private readonly ILogger<NeonJwtValidator> _logger;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private IReadOnlyDictionary<string, byte[]> _keys = new Dictionary<string, byte[]>();
    private DateTimeOffset _keysFetchedAt = DateTimeOffset.MinValue;

    /// <summary>Creates a validator that caches the branch's signing keys.</summary>
    public NeonJwtValidator(
        IHttpClientFactory httpClientFactory,
        IOptions<NeonAuthOptions> options,
        ILogger<NeonJwtValidator> logger)
    {
        _httpClientFactory = httpClientFactory;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>
    /// Returns a principal when the token is signed by the configured issuer,
    /// is unexpired, and targets the configured audience.
    /// </summary>
    public async Task<ClaimsPrincipal?> ValidateAsync(string token, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_options.JwksUrl) ||
            string.IsNullOrWhiteSpace(_options.Issuer) ||
            string.IsNullOrWhiteSpace(_options.Audience))
        {
            _logger.LogError(
                "Neon Auth is not configured. Set NeonAuth:JwksUrl, NeonAuth:Issuer and NeonAuth:Audience, or NEON_AUTH_JWKS_URL and NEON_AUTH_BASE_URL.");
            return null;
        }

        var parts = token.Split('.');
        if (parts.Length != 3)
        {
            return null;
        }

        string? keyId;
        try
        {
            using var header = JsonDocument.Parse(DecodeBase64Url(parts[0]));
            var alg = header.RootElement.TryGetProperty("alg", out var algElement) ? algElement.GetString() : null;
            keyId = header.RootElement.TryGetProperty("kid", out var kidElement) ? kidElement.GetString() : null;

            if (!string.Equals(alg, "EdDSA", StringComparison.Ordinal) || string.IsNullOrEmpty(keyId))
            {
                return null;
            }
        }
        catch (FormatException)
        {
            return null;
        }

        var publicKey = await GetKeyAsync(keyId, cancellationToken);
        if (publicKey is null)
        {
            return null;
        }

        try
        {
            var signingInput = Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}");
            var signature = DecodeBase64Url(parts[2]);
            var verifier = new Ed25519Signer();
            verifier.Init(false, new Ed25519PublicKeyParameters(publicKey, 0));
            verifier.BlockUpdate(signingInput, 0, signingInput.Length);

            if (!verifier.VerifySignature(signature))
            {
                return null;
            }
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Neon Auth token signature could not be verified.");
            return null;
        }

        try
        {
            using var payload = JsonDocument.Parse(DecodeBase64Url(parts[1]));
            return BuildPrincipal(payload.RootElement);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private ClaimsPrincipal? BuildPrincipal(JsonElement payload)
    {
        var now = DateTimeOffset.UtcNow;

        if (!payload.TryGetProperty("exp", out var expElement) ||
            !expElement.TryGetInt64(out var expiresAt) ||
            DateTimeOffset.FromUnixTimeSeconds(expiresAt) <= now - ClockSkew)
        {
            return null;
        }

        if (payload.TryGetProperty("nbf", out var nbfElement) &&
            nbfElement.TryGetInt64(out var notBefore) &&
            DateTimeOffset.FromUnixTimeSeconds(notBefore) > now + ClockSkew)
        {
            return null;
        }

        var issuer = payload.TryGetProperty("iss", out var issuerElement) ? issuerElement.GetString() : null;
        if (!string.Equals(issuer, _options.Issuer, StringComparison.Ordinal))
        {
            return null;
        }

        if (!AudienceMatches(payload))
        {
            return null;
        }

        var claims = new List<Claim>();
        AddStringClaim(claims, payload, "sub", ClaimTypes.NameIdentifier);
        AddStringClaim(claims, payload, "email", ClaimTypes.Email);
        AddStringClaim(claims, payload, "name", ClaimTypes.Name);
        AddStringClaim(claims, payload, "role", ClaimTypes.Role);

        if (!claims.Any(claim => claim.Type == ClaimTypes.NameIdentifier))
        {
            return null;
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, NeonAuthHandler.SchemeName));
    }

    private bool AudienceMatches(JsonElement payload)
    {
        if (!payload.TryGetProperty("aud", out var audience))
        {
            return false;
        }

        return audience.ValueKind switch
        {
            JsonValueKind.String => string.Equals(audience.GetString(), _options.Audience, StringComparison.Ordinal),
            JsonValueKind.Array => audience.EnumerateArray()
                .Any(item => string.Equals(item.GetString(), _options.Audience, StringComparison.Ordinal)),
            _ => false,
        };
    }

    private static void AddStringClaim(List<Claim> claims, JsonElement payload, string jsonName, string claimType)
    {
        if (payload.TryGetProperty(jsonName, out var element) &&
            element.ValueKind == JsonValueKind.String &&
            element.GetString() is { Length: > 0 } value)
        {
            claims.Add(new Claim(claimType, value));
        }
    }

    private async Task<byte[]?> GetKeyAsync(string keyId, CancellationToken cancellationToken)
    {
        if (TryGetCachedKey(keyId, out var cached))
        {
            return cached;
        }

        await _refreshLock.WaitAsync(cancellationToken);
        try
        {
            if (TryGetCachedKey(keyId, out cached))
            {
                return cached;
            }

            await RefreshKeysAsync(cancellationToken);
            return _keys.TryGetValue(keyId, out var refreshed) ? refreshed : null;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private bool TryGetCachedKey(string keyId, out byte[]? key)
    {
        key = null;
        return _keys.TryGetValue(keyId, out key) &&
               DateTimeOffset.UtcNow - _keysFetchedAt < KeyCacheLifetime;
    }

    private async Task RefreshKeysAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _httpClientFactory
                .CreateClient(nameof(NeonJwtValidator))
                .GetAsync(_options.JwksUrl, cancellationToken);
            response.EnsureSuccessStatusCode();

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

            var keys = new Dictionary<string, byte[]>();
            if (document.RootElement.TryGetProperty("keys", out var keyArray))
            {
                foreach (var key in keyArray.EnumerateArray())
                {
                    var kty = key.TryGetProperty("kty", out var ktyElement) ? ktyElement.GetString() : null;
                    var crv = key.TryGetProperty("crv", out var crvElement) ? crvElement.GetString() : null;
                    var kid = key.TryGetProperty("kid", out var kidElement) ? kidElement.GetString() : null;
                    var x = key.TryGetProperty("x", out var xElement) ? xElement.GetString() : null;

                    if (!string.Equals(kty, "OKP", StringComparison.Ordinal) ||
                        !string.Equals(crv, "Ed25519", StringComparison.Ordinal) ||
                        string.IsNullOrEmpty(kid) ||
                        string.IsNullOrEmpty(x))
                    {
                        continue;
                    }

                    keys[kid] = DecodeBase64Url(x);
                }
            }

            _keys = keys;
            _keysFetchedAt = DateTimeOffset.UtcNow;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(
                exception,
                "Could not refresh Neon Auth signing keys from {JwksUrl}; keeping the previous cache.",
                _options.JwksUrl);
        }
    }

    private static byte[] DecodeBase64Url(string value)
    {
        var normalized = value.Replace('-', '+').Replace('_', '/');
        normalized = (normalized.Length % 4) switch
        {
            2 => normalized + "==",
            3 => normalized + "=",
            _ => normalized,
        };

        return Convert.FromBase64String(normalized);
    }
}
