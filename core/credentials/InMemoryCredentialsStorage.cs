namespace XYVR.Core;

public class InMemoryCredentialsStorage : ICredentialsStorage
{
    private string? _token;

    public NetworkUsage NetworkUsage { get; }

    public InMemoryCredentialsStorage(string? token, NetworkUsage? networkUsage = null)
    {
        _token = token;
        NetworkUsage = networkUsage ?? new NetworkUsage();
    }
    
    public async Task<string?> RequireCookieOrToken()
    {
        await Task.CompletedTask;
        return _token;
    }

    public async Task StoreCookieOrToken(string cookie__sensitive)
    {
        await Task.CompletedTask;
        _token = cookie__sensitive;
    }

    public async Task DeleteCookieOrToken()
    {
        await Task.CompletedTask;
        _token = null;
    }
}