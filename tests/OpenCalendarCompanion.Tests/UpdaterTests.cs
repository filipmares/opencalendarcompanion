using System.IO.Compression;
using System.Runtime.InteropServices;
using Companion;
using Xunit;

namespace OpenCalendarCompanion.Tests;

public class UpdaterTests
{
    [Fact]
    public void CalendarV01DefaultAssetPatternAcceptsTheCombinedPackage()
    {
        var legacy = new Updatum.UpdatumManager("shanselman", "opencalendarcompanion", new Version(0, 1, 1));
        var rid = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "win-arm64" : "win-x64";

        Assert.Matches(legacy.AssetRegex!, $"OpenCompanion-v0.2.0-{rid}.zip");
    }

    [Theory]
    [InlineData(Architecture.X64, "OpenCompanion-v0.2.0-win-x64.zip", true)]
    [InlineData(Architecture.X64, "OpenCompanion-v0.2.0-win-arm64.zip", false)]
    [InlineData(Architecture.Arm64, "OpenCompanion-v0.2.0-win-arm64.zip", true)]
    [InlineData(Architecture.Arm64, "OpenCompanion-v0.2.0-win-x64.zip", false)]
    [InlineData(Architecture.X64, "OpenCalendarCompanion-v0.1.1-win-x64.zip", false)]
    [InlineData(Architecture.X64, "OpenCompanion-v0.2.0-win-x64.exe", false)]
    public void SelectsOnlyCombinedZipForProcessArchitecture(Architecture architecture, string asset, bool expected)
    {
        var app = new AppInfo("OpenPeopleCompanion", "People", "Open people", "", System.Windows.Forms.Keys.P, typeof(Updater).Assembly);
        var manager = Updater.CreateManager(app, architecture);

        Assert.Equal(expected, manager.AssetRegex!.IsMatch(asset));
        Assert.Equal(app.Resources.GetName().Version, manager.CurrentVersion);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void RequiresOriginalExecutablesBeforeInstalling(bool includesPeople, bool includesFiles)
    {
        var path = Path.GetTempFileName();
        try
        {
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
            {
                zip.CreateEntry("OpenCalendarCompanion.exe");
                if (includesPeople) zip.CreateEntry("OpenPeopleCompanion.exe");
                if (includesFiles) zip.CreateEntry("OpenFilesCompanion.exe");
            }

            if (includesPeople) Updater.ValidateArchive(path);
            else Assert.Throws<InvalidDataException>(() => Updater.ValidateArchive(path));
        }
        finally { File.Delete(path); }
    }
}
