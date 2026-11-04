namespace Innovayse.Hostpanel.Plugins.Inecobank.Tests;

/// <summary>An <see cref="IHttpClientFactory"/> that records the client names it is asked for.</summary>
internal sealed class RecordingHttpClientFactory : IHttpClientFactory
{
    /// <summary>Gets the client names requested so far, in order.</summary>
    public List<string> RequestedNames { get; } = [];

    /// <inheritdoc/>
    public HttpClient CreateClient(string name)
    {
        RequestedNames.Add(name);
        return new HttpClient();
    }
}
