namespace Resona.Services.Spotify;

/// <summary>
/// Works out which playlist/album is playing. Spotify's own reports are the truth (it can move on by itself, or have
/// been playing before Resona started), except while a play request is pending: reports then may still be about
/// whatever was playing before.
/// </summary>
public sealed class SpotifyContextTracker
{
    private readonly Lock gate = new();
    private string? reported;
    private string? pending;

    public string? Current
    {
        get
        {
            lock (this.gate)
            {
                return this.pending ?? this.reported;
            }
        }
    }

    /// <summary>A play request is being sent; pair with <see cref="EndPlay"/>.</summary>
    public void BeginPlay(string contextUri)
    {
        lock (this.gate)
        {
            this.pending = contextUri;
        }
    }

    /// <summary>The request finished. Ignored if a newer one has replaced it.</summary>
    public void EndPlay(string contextUri, bool succeeded)
    {
        lock (this.gate)
        {
            if (!string.Equals(this.pending, contextUri, StringComparison.Ordinal))
            {
                return;
            }

            this.pending = null;
            if (succeeded)
            {
                this.reported = contextUri;
            }
        }
    }

    /// <summary>Records the context Spotify says is playing; reports without one are ignored.</summary>
    public void Report(string? contextUri)
    {
        if (string.IsNullOrEmpty(contextUri))
        {
            return;
        }

        lock (this.gate)
        {
            this.reported = contextUri;
        }
    }
}
