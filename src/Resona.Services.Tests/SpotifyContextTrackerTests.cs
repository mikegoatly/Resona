using Resona.Services.Spotify;

namespace Resona.Services.Tests;

public sealed class SpotifyContextTrackerTests
{
    private const string AlbumA = "spotify:album:a";
    private const string PlaylistB = "spotify:playlist:b";
    private const string PlaylistC = "spotify:playlist:c";

    private readonly SpotifyContextTracker tracker = new();

    [Fact]
    public void Report_AlreadyPlayingAtStartup_IsUsed()
    {
        this.tracker.Report(AlbumA);

        Assert.Equal(AlbumA, this.tracker.Current);
    }

    [Fact]
    public void Report_SpotifyMovesOnByItself_FollowsIt()
    {
        this.tracker.BeginPlay(AlbumA);
        this.tracker.EndPlay(AlbumA, succeeded: true);

        this.tracker.Report(PlaylistB);

        Assert.Equal(PlaylistB, this.tracker.Current);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Report_WithoutAContext_KeepsTheLastOne(string? context)
    {
        this.tracker.Report(AlbumA);

        this.tracker.Report(context);

        Assert.Equal(AlbumA, this.tracker.Current);
    }

    [Fact]
    public void Report_OfTheOldContextWhilePlayIsPending_DoesNotReplaceTheRequest()
    {
        this.tracker.BeginPlay(PlaylistB);

        this.tracker.Report(AlbumA);

        Assert.Equal(PlaylistB, this.tracker.Current);

        this.tracker.EndPlay(PlaylistB, succeeded: true);

        Assert.Equal(PlaylistB, this.tracker.Current);
    }

    [Fact]
    public void EndPlay_Failed_GoesBackToWhatSpotifyLastReported()
    {
        this.tracker.Report(AlbumA);
        this.tracker.BeginPlay(PlaylistB);

        this.tracker.EndPlay(PlaylistB, succeeded: false);

        Assert.Equal(AlbumA, this.tracker.Current);
    }

    [Fact]
    public void EndPlay_OfAnEarlierRequest_LeavesTheNewerOnePending()
    {
        this.tracker.BeginPlay(PlaylistB);
        this.tracker.BeginPlay(PlaylistC);

        this.tracker.EndPlay(PlaylistB, succeeded: false);

        Assert.Equal(PlaylistC, this.tracker.Current);
    }
}
