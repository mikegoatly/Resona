using System.Reactive.Subjects;

using Android.Content;
using Android.Media;
using Android.OS;

using Com.Spotify.Android.Appremote.Api;
using Com.Spotify.Android.Appremote.Api.Error;
using Com.Spotify.Protocol.Client;
using Com.Spotify.Protocol.Types;

using Resona.Services.Audio;
using Resona.Services.Spotify;

using Serilog;

using Throwable = Java.Lang.Throwable;

namespace Resona.Android.Platform;

/// <summary>
/// Plays Spotify content by driving the installed Spotify app (com.spotify.music) through the official Spotify App
/// Remote SDK. Unlike the Web API this can wake the Spotify app on demand, which matters under lock task where the
/// app is otherwise never in the foreground.
/// <para>
/// Connection is lazy (first command, or at startup if something is already playing) and re-established by the next
/// command after a disconnect. Failures never
/// propagate to callers; they're logged and published on <see cref="ErrorOccurred"/>.
/// </para>
/// </summary>
internal sealed class AppRemoteSpotifyPlaybackService : ISpotifyPlaybackService
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(60); // allows for the user completing Spotify's auth view
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(10);
    private static readonly ILogger logger = Log.ForContext<AppRemoteSpotifyPlaybackService>();

    private readonly Context context;
    private readonly ISpotifySettings settings;
    private readonly Handler mainHandler = new(Looper.MainLooper!);
    private readonly SemaphoreSlim connectLock = new(1, 1);
    private readonly SpotifyPositionTracker position;
    private readonly Subject<SpotifyNowPlaying?> nowPlayingChanged = new();
    private readonly Subject<SpotifyPlaybackError> errorOccurred = new();

    private readonly SpotifyContextTracker playContext = new();

    // Completes when the Spotify app first reports its player state
    private readonly TaskCompletionSource firstPlayerState = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Cancelled by the first real command, so it never has to wait for the startup check's connection attempt
    private readonly CancellationTokenSource startupConnect = new();

    private SpotifyAppRemote? remote;
    private Subscription? stateSubscription;
    private Subscription? contextSubscription;
    private string? lastTrackUri;
    private volatile bool paused = true;
    private volatile bool disposed;

    public AppRemoteSpotifyPlaybackService(Context context, ISpotifySettings settings, TimeProvider timeProvider)
    {
        this.context = context;
        this.settings = settings;
        // App Remote only reports player state on changes, so the position is interpolated between them
        this.position = new SpotifyPositionTracker(timeProvider);
    }

    public bool UsesConnectDevice => false;

    public bool Paused => this.paused;

    public SpotifyNowPlaying? Current { get; private set; }

    /// <summary>The Spotify app plays on the system media stream, so its volume is the STREAM_MUSIC volume.</summary>
    public float Volume
    {
        get
        {
            var audio = this.AudioManager;
            var max = audio?.GetStreamMaxVolume(global::Android.Media.Stream.Music) ?? 0;
            return max > 0 ? audio!.GetStreamVolume(global::Android.Media.Stream.Music) / (float)max : 0F;
        }
        set
        {
            try
            {
                var audio = this.AudioManager;
                if (audio is null)
                {
                    return;
                }

                var max = audio.GetStreamMaxVolume(global::Android.Media.Stream.Music);
                audio.SetStreamVolume(global::Android.Media.Stream.Music, (int)Math.Round(Math.Clamp(value, 0F, 1F) * max), VolumeNotificationFlags.RemoveSoundAndVibrate);
            }
            catch (Exception ex)
            {
                logger.Warning(ex, "Failed to set the media volume");
            }
        }
    }

    public IObservable<PlaybackState> PlaybackStateChanged => this.position.PlaybackStateChanged;

    public IObservable<SpotifyNowPlaying?> NowPlayingChanged => this.nowPlayingChanged;

    public IObservable<SpotifyPlaybackError> ErrorOccurred => this.errorOccurred;

    private AudioManager? AudioManager => this.context.GetSystemService(Context.AudioService) as AudioManager;

    /// <summary>
    /// App Remote image URIs look like <c>spotify:image:&lt;id&gt;</c>; the same id is served publicly by Spotify's CDN at
    /// <c>https://i.scdn.co/image/&lt;id&gt;</c>, which lets the UI load artwork over plain HTTP instead of through the
    /// (async, bitmap-returning) ImagesApi.
    /// </summary>
    internal static string? ToImageUrl(string? imageUri)
    {
        const string Prefix = "spotify:image:";
        return imageUri is not null && imageUri.StartsWith(Prefix, StringComparison.Ordinal) && imageUri.Length > Prefix.Length
            ? "https://i.scdn.co/image/" + imageUri[Prefix.Length..]
            : null;
    }

    /// <summary>
    /// Connecting launches the Spotify app, so this only connects when the phone is already playing something, and
    /// never shows Spotify's authorization view. The player state subscription then reports what's playing.
    /// </summary>
    public async Task DetectPlaybackAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (this.AudioManager is not { IsMusicActive: true })
            {
                return;
            }

            logger.Information("Audio is already playing at startup; checking whether it's Spotify");
            using var connecting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, this.startupConnect.Token);
            if (await this.EnsureConnectedAsync(connecting.Token, quiet: true).ConfigureAwait(false) is not null)
            {
                // However long it takes: until then it isn't known whether Spotify was already playing
                await this.firstPlayerState.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (System.OperationCanceledException)
        {
            logger.Information("Stopped checking whether Spotify is already playing");
        }
        catch (Exception ex)
        {
            logger.Warning(ex, "Failed to check whether Spotify is already playing");
        }
    }

    public async Task<bool> PlayAsync(string contextUri, int? trackIndex = null, CancellationToken cancellationToken = default)
    {
        var succeeded = false;
        this.playContext.BeginPlay(contextUri);
        try
        {
            // SkipToIndex starts the given playlist/album at that position, so it doubles as "play from this song"
            succeeded = await (trackIndex is { } index
                ? this.RunAsync("play", player => player.SkipToIndex(contextUri, index), cancellationToken)
                : this.RunAsync("play", player => player.Play(contextUri), cancellationToken)).ConfigureAwait(false);
            return succeeded;
        }
        finally
        {
            this.playContext.EndPlay(contextUri, succeeded);
            this.PostToMain(this.RefreshCurrentContext);
        }
    }

    public Task PauseAsync(CancellationToken cancellationToken = default) =>
        this.RunAsync("pause", player => player.Pause(), cancellationToken);

    public Task ResumeAsync(CancellationToken cancellationToken = default) =>
        this.RunAsync("resume", player => player.Resume(), cancellationToken);

    public Task TogglePauseAsync(CancellationToken cancellationToken = default) =>
        this.paused ? this.ResumeAsync(cancellationToken) : this.PauseAsync(cancellationToken);

    public Task NextAsync(CancellationToken cancellationToken = default) =>
        this.RunAsync("next", player => player.SkipNext(), cancellationToken);

    public Task PreviousAsync(CancellationToken cancellationToken = default) =>
        this.RunAsync("previous", player => player.SkipPrevious(), cancellationToken);

    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;
        this.startupConnect.Cancel();
        this.DropConnection();
        this.position.Dispose();
        this.nowPlayingChanged.Dispose();
        this.errorOccurred.Dispose();
    }

    /// <summary>Runs a player command; false if it failed (already reported on <see cref="ErrorOccurred"/>) or was cancelled.</summary>
    private async Task<bool> RunAsync(string description, Func<IPlayerApi, CallResult?> command, CancellationToken cancellationToken)
    {
        try
        {
            this.startupConnect.Cancel();
            var appRemote = await this.EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
            if (appRemote is null)
            {
                return false;
            }

            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            this.PostToMain(() =>
            {
                try
                {
                    var result = command(appRemote.PlayerApi!);
                    if (result is null)
                    {
                        completion.TrySetResult();
                        return;
                    }

                    result.SetResultCallback(new ResultCallback(() => completion.TrySetResult()));
                    result.SetErrorCallback(new ErrorCallback(error => completion.TrySetException(new SpotifyAppRemoteException(error))));
                }
                catch (Exception ex)
                {
                    completion.TrySetException(ex);
                }
            });

            await completion.Task.WaitAsync(CommandTimeout, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (System.OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // caller gave up
            return false;
        }
        catch (Exception ex)
        {
            logger.Warning(ex, "Spotify App Remote {Command} failed", description);
            this.Report((ex as SpotifyAppRemoteException)?.Error, ex);
            return false;
        }
    }

    /// <summary>
    /// Returns the connected remote, connecting (on the main thread) if needed. Null if the connection failed (already
    /// reported, or only logged when <paramref name="quiet"/>, which also never shows Spotify's authorization view).
    /// </summary>
    private async Task<SpotifyAppRemote?> EnsureConnectedAsync(CancellationToken cancellationToken, bool quiet = false)
    {
        await this.connectLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(this.disposed, this);

            if (this.remote is { IsConnected: true } existing)
            {
                return existing;
            }

            this.DropConnection();

            var clientId = this.settings.ClientId;
            if (string.IsNullOrWhiteSpace(clientId))
            {
                logger.Warning("Spotify client id is not configured; cannot connect to the Spotify app");
                if (!quiet)
                {
                    this.errorOccurred.OnNext(SpotifyPlaybackError.NotConnected);
                }

                return null;
            }

            var connection = new TaskCompletionSource<SpotifyAppRemote>(TaskCreationOptions.RunContinuationsAsynchronously);
            this.PostToMain(() =>
            {
                try
                {
                    var connectionParams = new ConnectionParams.Builder(clientId)
                        .SetRedirectUri(SpotifyAuthService.RedirectUri)
                        .ShowAuthView(!quiet)
                        .Build();
                    // Spotify's one-time authorization view can only be launched from an activity; with the application
                    // context the SDK fails immediately with "Explicit user authorization is required"
                    var activity = ForegroundActivity.Current;
                    if (activity is null && !quiet)
                    {
                        logger.Warning("Resona has no foreground activity; Spotify's authorization view can't be shown if needed");
                    }

                    SpotifyAppRemote.Connect(activity ?? this.context, connectionParams, new ConnectionListener(connection));
                }
                catch (Exception ex)
                {
                    connection.TrySetException(ex);
                }
            });

            try
            {
                var connected = await connection.Task.WaitAsync(quiet ? CommandTimeout : ConnectTimeout, cancellationToken).ConfigureAwait(false);
                this.remote = connected;
                this.PostToMain(() => this.Subscribe(connected));
                logger.Information("Connected to the Spotify app");
                return connected;
            }
            catch (System.OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                this.DisconnectIfLate(connection.Task);
                throw;
            }
            catch (Exception ex)
            {
                this.DisconnectIfLate(connection.Task);
                logger.Warning(ex, "Failed to connect to the Spotify app");
                if (!quiet)
                {
                    this.Report((ex as SpotifyAppRemoteException)?.Error, ex);
                }

                return null;
            }
        }
        finally
        {
            this.connectLock.Release();
        }
    }

    /// <summary>Closes a connection that still succeeds after we've stopped waiting for it, as nothing will use it.</summary>
    private void DisconnectIfLate(Task<SpotifyAppRemote> connection) =>
        connection.ContinueWith(
            task =>
            {
                if (!task.IsCompletedSuccessfully)
                {
                    _ = task.Exception; // already reported, or of no interest any more
                    return;
                }

                logger.Information("Closing a Spotify connection that arrived too late");
                this.PostToMain(() => Disconnect(task.Result));
            },
            CancellationToken.None,
            TaskContinuationOptions.None,
            TaskScheduler.Default);

    private static void Disconnect(SpotifyAppRemote appRemote)
    {
        try
        {
            SpotifyAppRemote.Disconnect(appRemote);
        }
        catch (Exception ex)
        {
            logger.Debug(ex, "Error while disconnecting from the Spotify app");
        }
    }

    private void Subscribe(SpotifyAppRemote appRemote)
    {
        this.stateSubscription = SubscribeTo(
            "state",
            () => appRemote.PlayerApi!.SubscribeToPlayerState(),
            state => this.OnPlayerState(Cast<PlayerState>(state)),
            error => this.Report(error, new InvalidOperationException(error.Message)));

        this.contextSubscription = SubscribeTo(
            "context",
            () => appRemote.PlayerApi!.SubscribeToPlayerContext(),
            playerContext => this.OnPlayerContext(Cast<PlayerContext>(playerContext)));
    }

    /// <summary>Subscribes to one of the player's event streams. Null (and logged) if that fails.</summary>
    private static Subscription? SubscribeTo(string name, Func<Subscription> subscribe, Action<Java.Lang.Object> onEvent, Action<Throwable>? onError = null)
    {
        try
        {
            var subscription = subscribe();
            subscription.SetEventCallback(new EventCallback(onEvent));
            subscription.SetErrorCallback(new ErrorCallback(error =>
            {
                logger.Warning("Spotify player {Subscription} subscription failed: {Error}", name, error.Message);
                onError?.Invoke(error);
            }));
            return subscription;
        }
        catch (Exception ex)
        {
            logger.Warning(ex, "Failed to subscribe to the Spotify player {Subscription}", name);
            return null;
        }
    }

    private void OnPlayerContext(PlayerContext playerContext)
    {
        this.playContext.Report(playerContext.Uri);
        this.RefreshCurrentContext();
    }

    /// <summary>
    /// Republishes the current song if its playlist/album has turned out to be a different one, so the controls open
    /// the right song list. Main thread only, like everything else that sets <see cref="Current"/>.
    /// </summary>
    private void RefreshCurrentContext()
    {
        var contextUri = this.playContext.Current;
        if (this.disposed || this.Current is not { } current || string.Equals(current.ContextUri, contextUri, StringComparison.Ordinal))
        {
            return;
        }

        this.Current = current with { ContextUri = contextUri };
        this.nowPlayingChanged.OnNext(this.Current);
    }

    private void OnPlayerState(PlayerState state)
    {
        try
        {
            var track = state.Track;
            this.paused = track is null || state.IsPaused;
            if (track is null)
            {
                this.lastTrackUri = null;
                this.Current = null;
                this.nowPlayingChanged.OnNext(null);
                this.position.Stop();
                return;
            }

            this.position.Update(state.IsPaused, state.PlaybackPosition, track.Duration);

            if (!string.Equals(track.Uri, this.lastTrackUri, StringComparison.Ordinal))
            {
                this.lastTrackUri = track.Uri;
                this.Current = new SpotifyNowPlaying(
                    track.Name ?? string.Empty,
                    track.Artist?.Name ?? string.Empty,
                    track.Album?.Name,
                    ToImageUrl(track.ImageUri?.Raw),
                    this.playContext.Current,
                    track.Uri);
                this.nowPlayingChanged.OnNext(this.Current);
            }
        }
        catch (Exception ex)
        {
            logger.Warning(ex, "Failed to process a Spotify player state");
        }
        finally
        {
            this.firstPlayerState.TrySetResult();
        }
    }

    private void Report(Throwable? error, Exception fallback)
    {
        SpotifyPlaybackError kind;
        switch (error)
        {
            case CouldNotFindSpotifyApp:
                kind = SpotifyPlaybackError.DeviceNotFound; // Spotify isn't installed
                break;
            case UserNotAuthorizedException:
                kind = SpotifyPlaybackError.AppNotAuthorized; // "Explicit user authorization is required..."
                break;
            case NotLoggedInException or AuthenticationFailedException or OfflineModeException:
                kind = SpotifyPlaybackError.NotConnected;
                break;
            case SpotifyDisconnectedException or SpotifyConnectionTerminatedException:
                this.DropConnection(); // next command reconnects
                kind = SpotifyPlaybackError.NotConnected;
                break;
            case null when fallback is TimeoutException:
                kind = SpotifyPlaybackError.NotConnected;
                break;
            default:
                kind = SpotifyPlaybackError.Unknown;
                break;
        }

        if (!this.disposed)
        {
            this.errorOccurred.OnNext(kind);
        }
    }

    private void DropConnection()
    {
        var state = this.stateSubscription;
        var playerContext = this.contextSubscription;
        var appRemote = this.remote;
        this.stateSubscription = null;
        this.contextSubscription = null;
        this.remote = null;
        this.lastTrackUri = null;

        if (state is null && playerContext is null && appRemote is null)
        {
            return;
        }

        this.PostToMain(() =>
        {
            try
            {
                state?.Cancel();
                playerContext?.Cancel();
                if (appRemote is not null)
                {
                    Disconnect(appRemote);
                }
            }
            catch (Exception ex)
            {
                logger.Debug(ex, "Error while disconnecting from the Spotify app");
            }
        });
    }

    private void PostToMain(Action action)
    {
        if (Looper.MyLooper() == Looper.MainLooper)
        {
            action();
        }
        else
        {
            this.mainHandler.Post(action);
        }
    }

    /// <summary>Generic callbacks arrive as Java.Lang.Object; JavaCast yields the bound type.</summary>
    private static T Cast<T>(Java.Lang.Object value)
        where T : Java.Lang.Object
        => value as T ?? Java.Interop.JavaObjectExtensions.JavaCast<T>(value);

    private sealed class SpotifyAppRemoteException : Exception
    {
        public SpotifyAppRemoteException(Throwable error)
            : base(error.Message ?? error.GetType().Name)
        {
            this.Error = error;
        }

        public Throwable Error { get; }
    }

    private sealed class ConnectionListener : Java.Lang.Object, IConnector.IConnectionListener
    {
        private readonly TaskCompletionSource<SpotifyAppRemote> completion;

        public ConnectionListener(TaskCompletionSource<SpotifyAppRemote> completion) => this.completion = completion;

        public void OnConnected(SpotifyAppRemote? spotifyAppRemote)
        {
            if (spotifyAppRemote is null)
            {
                this.completion.TrySetException(new InvalidOperationException("Spotify connected without a remote"));
            }
            else
            {
                this.completion.TrySetResult(spotifyAppRemote);
            }
        }

        public void OnFailure(Throwable? error) =>
            this.completion.TrySetException(error is null ? new InvalidOperationException("Spotify connection failed") : new SpotifyAppRemoteException(error));
    }

    private sealed class ResultCallback : Java.Lang.Object, CallResult.IResultCallback
    {
        private readonly Action onResult;

        public ResultCallback(Action onResult) => this.onResult = onResult;

        public void OnResult(Java.Lang.Object? result)
        {
            try
            {
                this.onResult();
            }
            catch (Exception ex)
            {
                logger.Warning(ex, "Spotify result callback failed");
            }
        }
    }

    private sealed class ErrorCallback : Java.Lang.Object, IErrorCallback
    {
        private readonly Action<Throwable> onError;

        public ErrorCallback(Action<Throwable> onError) => this.onError = onError;

        public void OnError(Throwable? error)
        {
            try
            {
                if (error is not null)
                {
                    this.onError(error);
                }
            }
            catch (Exception ex)
            {
                logger.Warning(ex, "Spotify error callback failed");
            }
        }
    }

    private sealed class EventCallback : Java.Lang.Object, Subscription.IEventCallback
    {
        private readonly Action<Java.Lang.Object> onEvent;

        public EventCallback(Action<Java.Lang.Object> onEvent) => this.onEvent = onEvent;

        public void OnEvent(Java.Lang.Object? value)
        {
            try
            {
                if (value is not null)
                {
                    this.onEvent(value);
                }
            }
            catch (Exception ex)
            {
                logger.Warning(ex, "Spotify event callback failed");
            }
        }
    }
}
