namespace Banking.UserProfiles.Client;

public sealed class UserProfileClientOptions
{
    public string BaseUrl { get; set; } = "http://127.0.0.1:5000";
    public string ApiKey { get; set; } = "";
    /// <summary>How long a locally held profile is served without asking the API (backstop if an event is ever missed).</summary>
    public TimeSpan LocalTtl { get; set; } = TimeSpan.FromSeconds(30);
    public int LocalMaxEntries { get; set; } = 5000;
    /// <summary>Subscribe to the API change feed (SSE) so local copies are dropped within milliseconds of a change.</summary>
    public bool StreamEvents { get; set; } = true;
}
