using Aurelia.App;
using Xunit;

namespace Aurelia.Tests;

public sealed class LocalMusicFolderTests
{
    [Fact]
    public void FolderChoiceCanBeReopenedAndReplacedEvenWhenOriginalDriveIsMissing()
    {
        var folder = Directory.CreateTempSubdirectory();
        string setting = Path.Combine(folder.FullName, "choice.txt");
        try
        {
            string first = Path.Combine(folder.FullName, "Nhạc cũ");
            string second = Path.Combine(folder.FullName, "Nhạc mới");
            Assert.Null(LocalMusicFolder.LoadChoice(setting));
            LocalMusicFolder.RememberChoice(setting, first);
            Assert.Equal(first, LocalMusicFolder.LoadChoice(setting));
            LocalMusicFolder.RememberChoice(setting, second);
            Assert.Equal(second, LocalMusicFolder.LoadChoice(setting));
            Assert.Equal(setting, Assert.Single(Directory.EnumerateFiles(folder.FullName)));
        }
        finally
        {
            File.Delete(setting);
            folder.Delete();
        }
    }

    [Fact]
    public void ScansSupportedFilesInOrderWithoutCopyingThem()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            string[] names = ["Z.wav", Path.Combine("Album", "A.FLAC"), Path.Combine("Album", "B.lrc"), "readme.txt"];
            folder.CreateSubdirectory("Album");
            foreach (string name in names)
            {
                File.WriteAllText(Path.Combine(folder.FullName, name), name);
            }

            var tracks = LocalMusicFolder.Read(folder.FullName);
            Assert.Collection(tracks,
                track => Assert.Equal(Path.Combine(folder.FullName, names[1]), track.Path),
                track => Assert.Equal(Path.Combine(folder.FullName, names[0]), track.Path));
            Assert.All(tracks, track => Assert.Equal(track.RelativePath, File.ReadAllText(track.Path)));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
