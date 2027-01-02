using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using OdectyMVC.Contracts;
using OdectyMVC.Options;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;

namespace OdectyMVC;

public class BasicAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    private readonly IIdentityGateway identityGateway;
    private readonly IOptions<BasicAuthentication> basicAuthenticationOptions;

    public BasicAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        IIdentityGateway identityGateway,
        IOptions<BasicAuthentication> basicAuthenticationOptions)
        : base(options, logger, encoder)
    {
        this.identityGateway = identityGateway;
        this.basicAuthenticationOptions = basicAuthenticationOptions;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request!.Headers.ContainsKey("Authorization"))
            return AuthenticateResult.Fail("Missing Authorization Header");

        if (!AuthenticationHeaderValue.TryParse(Request.Headers["Authorization"]!, out var authHeader)
            || !"Basic".Equals(authHeader.Scheme, StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrEmpty(authHeader.Parameter))
        {
            return AuthenticateResult.Fail("Invalid Authorization Header");
        }

        byte[] decoded;
        try
        {
            decoded = Convert.FromBase64String(authHeader.Parameter);
        }
        catch (FormatException)
        {
            return AuthenticateResult.Fail("Invalid Authorization Header");
        }

        var raw = Encoding.UTF8.GetString(decoded);
        var separator = raw.IndexOf(':');
        if (separator < 0)
            return AuthenticateResult.Fail("Invalid Authorization Header");

        var username = raw[..separator];
        var password = raw[(separator + 1)..];

        Verification verification;
        try
        {
            verification = await identityGateway.Verify(username, password, Context.RequestAborted);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !Context.RequestAborted.IsCancellationRequested)
        {
            Logger.LogError(ex, "Identity service is unavailable");
            return AuthenticateResult.Fail("Identity service unavailable");
        }

        if (verification.Status == VerificationStatus.Unknown)
        {
            verification = VerifyConfiguredClient(username, password);
        }

        if (verification.Status != VerificationStatus.Accepted)
        {
            Logger.LogWarning("Basic auth failed for user {User} from {RemoteIp}",
                SanitizeForLog(username), Context.Connection.RemoteIpAddress);
            return AuthenticateResult.Fail("Invalid credentials");
        }

        var claims = new List<Claim> { new(ClaimTypes.Name, username) };
        claims.AddRange(verification.Roles.Select(r => new Claim(ClaimTypes.Role, r)));
        var identity = new ClaimsIdentity(claims, Scheme.Name);
        var principal = new ClaimsPrincipal(identity);
        var ticket = new AuthenticationTicket(principal, Scheme.Name);
        return AuthenticateResult.Success(ticket);
    }

    private Verification VerifyConfiguredClient(string username, string password)
    {
        var client = basicAuthenticationOptions.Value.Clients
            .FirstOrDefault(c => c.Username == username);

        var expected = Encoding.UTF8.GetBytes(client?.Password ?? "\0");
        var actual = Encoding.UTF8.GetBytes(password);
        if (client == null || !CryptographicOperations.FixedTimeEquals(expected, actual))
        {
            return new Verification(VerificationStatus.Rejected, []);
        }

        Logger.LogInformation("User {User} authenticated from configuration, not from the identity database", client.Username);
        return new Verification(VerificationStatus.Accepted, client.Roles);
    }

    private static string SanitizeForLog(string value)
    {
        return value.Replace("\r", string.Empty).Replace("\n", string.Empty);
    }
}
