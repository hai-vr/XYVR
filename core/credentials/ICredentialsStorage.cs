namespace XYVR.Core;

public interface ICredentialsStorage
{
    public Task<string?> RequireCookieOrToken();
    public Task StoreCookieOrToken(string cookie__sensitive);
    public Task DeleteCookieOrToken();

    /// Everything sent and received using these credentials is counted here.
    public NetworkUsage NetworkUsage { get; }
}