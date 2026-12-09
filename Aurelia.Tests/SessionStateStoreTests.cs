using Aurelia.App;
using Xunit;

namespace Aurelia.Tests;

public sealed class SessionStateStoreTests
{
    [Fact]
    public void SavesAndRestoresSessionPreferencesAndPositionAtomically()
    {
        var folder = Directory.CreateTempSubdirectory();
        string file = Path.Combine(folder.FullName, "session.json");
        try
        {
            var initial = SessionStateStore.Load(file);
            Assert.Equal("Default", initial.Theme);
            Assert.False(initial.Shuffle);
            Assert.Null(initial.LastLocalPath);

            var saved = new SessionState(
                Theme: "Dark",
                Shuffle: true,
                Repeat: true,
                ShowRemainingTime: true,
                LastLocalPath: @"C:\Music\sample.flac",
                PositionSeconds: 84.5);
            SessionStateStore.Save(file, saved);

            var loaded = SessionStateStore.Load(file);
            Assert.Equal(saved, loaded);
            Assert.Single(Directory.EnumerateFiles(folder.FullName));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void ReturnsDefaultsWhenSessionFileIsCorrupted()
    {
        var folder = Directory.CreateTempSubdirectory();
        string file = Path.Combine(folder.FullName, "session.json");
        try
        {
            File.WriteAllText(file, "{not-valid-json");
            var loaded = SessionStateStore.Load(file);
            Assert.Equal(new SessionState(), loaded);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
