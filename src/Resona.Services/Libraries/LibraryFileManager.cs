using Serilog;

namespace Resona.Services.Libraries
{
    public interface ILibraryFileManager
    {
        IReadOnlyList<(string path, AudioKind kind)> AudioPaths { get; }

        Task UploadFileAsync(AudioKind albumKind, string folderName, string fileName, long length, Stream stream, CancellationToken cancellationToken);

        /// <summary>
        /// Deletes an album's folder and everything in it. The folder must be a direct child of the
        /// library folder for <paramref name="albumKind"/>; anything else is refused with a <see cref="ResonaException"/>.
        /// The library syncer notices the folder has gone and removes the album from the database.
        /// </summary>
        void DeleteAlbumFolder(AudioKind albumKind, string albumPath);
    }

    public class LibraryFileManager : ILibraryFileManager
    {
        private static readonly ILogger logger = Log.ForContext<LibraryFileManager>();
        private readonly Dictionary<AudioKind, string> audioPaths;

        public LibraryFileManager()
            : this(new Dictionary<AudioKind, string>
            {
                { AudioKind.Audiobook, Settings.Default.AudiobooksFolder },
                { AudioKind.Music, Settings.Default.MusicFolder },
                { AudioKind.Sleep, Settings.Default.SleepFolder },
            })
        {
        }

        internal LibraryFileManager(Dictionary<AudioKind, string> audioPaths)
        {
            this.audioPaths = audioPaths;
            this.AudioPaths = this.audioPaths.Select(x => (x.Value, x.Key)).ToList();
        }

        public IReadOnlyList<(string path, AudioKind kind)> AudioPaths { get; }

        public async Task UploadFileAsync(AudioKind albumKind, string folderName, string fileName, long length, Stream stream, CancellationToken cancellationToken)
        {
            // Ensure the folder name has no special characters in it
            folderName = string.Join("_", folderName.Split(Path.GetInvalidFileNameChars()));

            var file = new FileInfo(Path.Combine(this.audioPaths[albumKind], folderName, fileName));
            if (file.Exists)
            {
                if (file.Length == length)
                {
                    logger.Information("File {FileName} already exists with the same length - skipping upload.", file.FullName);
                    return;
                }

                logger.Information("File {FileName} exists, but has a different length; overwriting.", file.FullName);
                file.Delete();
            }

            if (file.Directory!.Exists == false)
            {
                file.Directory.Create();
            }

            logger.Information("Uploading file {FileName}", file.FullName);
            using var fileStream = file.Create();
            await stream.CopyToAsync(fileStream, cancellationToken);
        }

        public void DeleteAlbumFolder(AudioKind albumKind, string albumPath)
        {
            var root = TrimSeparators(Path.GetFullPath(this.audioPaths[albumKind]));
            var album = new DirectoryInfo(Path.GetFullPath(albumPath));
            var parent = album.Parent == null ? null : TrimSeparators(album.Parent.FullName);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

            if (parent == null || !string.Equals(parent, root, comparison))
            {
                throw new ResonaException($"Refusing to delete {album.FullName}: it is not an album folder in the {albumKind} library");
            }

            if (!album.Exists)
            {
                logger.Warning("Album folder {AlbumPath} does not exist; nothing to delete", album.FullName);
                return;
            }

            logger.Information("Deleting album folder {AlbumPath}", album.FullName);
            album.Delete(recursive: true);
        }

        private static string TrimSeparators(string path)
            => path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
