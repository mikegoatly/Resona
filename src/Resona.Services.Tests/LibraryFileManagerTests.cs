using Resona.Services.Libraries;
using Resona.Services.Tests.Support;

namespace Resona.Services.Tests;

public sealed class LibraryFileManagerTests : IDisposable
{
    private readonly TempSettingsDirectory dir = new();
    private readonly string musicRoot;
    private readonly string sleepRoot;
    private readonly LibraryFileManager manager;

    public LibraryFileManagerTests()
    {
        musicRoot = Path.Combine(dir.Path, "music");
        sleepRoot = Path.Combine(dir.Path, "sleep");
        manager = new LibraryFileManager(new Dictionary<AudioKind, string>
        {
            { AudioKind.Music, musicRoot },
            { AudioKind.Sleep, sleepRoot },
        });
    }

    public void Dispose() => dir.Dispose();

    [Fact]
    public void DeleteAlbumFolder_RemovesFolderAndContents()
    {
        var album = CreateAlbum(musicRoot, "Album One", "01.mp3", "cover.jpg");
        var other = CreateAlbum(musicRoot, "Album Two", "01.mp3");

        manager.DeleteAlbumFolder(AudioKind.Music, album);

        Assert.False(Directory.Exists(album));
        Assert.True(Directory.Exists(other));
        Assert.True(Directory.Exists(musicRoot));
    }

    [Fact]
    public void DeleteAlbumFolder_WhenFolderAlreadyGone_DoesNothing()
    {
        Directory.CreateDirectory(musicRoot);

        manager.DeleteAlbumFolder(AudioKind.Music, Path.Combine(musicRoot, "Missing"));
    }

    [Fact]
    public void DeleteAlbumFolder_RefusesLibraryRoot()
    {
        CreateAlbum(musicRoot, "Album One", "01.mp3");

        Assert.Throws<ResonaException>(() => manager.DeleteAlbumFolder(AudioKind.Music, musicRoot));

        Assert.True(Directory.Exists(Path.Combine(musicRoot, "Album One")));
    }

    [Fact]
    public void DeleteAlbumFolder_RefusesFolderOutsideKindRoot()
    {
        var sleepAlbum = CreateAlbum(sleepRoot, "Rain", "rain.mp3");

        Assert.Throws<ResonaException>(() => manager.DeleteAlbumFolder(AudioKind.Music, sleepAlbum));

        Assert.True(Directory.Exists(sleepAlbum));
    }

    [Fact]
    public void DeleteAlbumFolder_RefusesNestedFolder()
    {
        var album = CreateAlbum(musicRoot, "Album One", "01.mp3");
        var nested = Directory.CreateDirectory(Path.Combine(album, "Disc 1")).FullName;

        Assert.Throws<ResonaException>(() => manager.DeleteAlbumFolder(AudioKind.Music, nested));

        Assert.True(Directory.Exists(nested));
    }

    [Fact]
    public void DeleteAlbumFolder_RefusesTraversalOutOfRoot()
    {
        var sleepAlbum = CreateAlbum(sleepRoot, "Rain", "rain.mp3");

        Assert.Throws<ResonaException>(
            () => manager.DeleteAlbumFolder(AudioKind.Music, Path.Combine(musicRoot, "..", "sleep", "Rain")));

        Assert.True(Directory.Exists(sleepAlbum));
    }

    private static string CreateAlbum(string root, string name, params string[] files)
    {
        var album = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
        foreach (var file in files)
        {
            File.WriteAllBytes(Path.Combine(album, file), [1, 2, 3]);
        }

        return album;
    }
}
