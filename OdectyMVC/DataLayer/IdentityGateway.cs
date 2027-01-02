using System.Net;
using OdectyMVC.Contracts;

namespace OdectyMVC.DataLayer;

public class IdentityGateway : IIdentityGateway
{
    private const string BasePath = "internal/identity";

    private readonly HttpClient httpClient;

    public IdentityGateway(HttpClient httpClient)
    {
        this.httpClient = httpClient;
    }

    public async Task<Verification> Verify(string name, string password, CancellationToken cancellationToken)
    {
        using var response = await httpClient.PostAsJsonAsync(
            $"{BasePath}/verify", new { Name = name, Password = password }, cancellationToken);
        switch (response.StatusCode)
        {
            case HttpStatusCode.NotFound:
                return new Verification(VerificationStatus.Unknown, []);
            case HttpStatusCode.Unauthorized:
            case HttpStatusCode.BadRequest:
                return new Verification(VerificationStatus.Rejected, []);
        }
        response.EnsureSuccessStatusCode();
        var identity = await response.Content.ReadFromJsonAsync<VerifiedIdentity>(cancellationToken)
            ?? throw new HttpRequestException("OdectyStat returned an empty identity verification response");
        return new Verification(VerificationStatus.Accepted, identity.Roles);
    }

    private sealed record VerifiedIdentity(string Name, List<string> Roles);
}
