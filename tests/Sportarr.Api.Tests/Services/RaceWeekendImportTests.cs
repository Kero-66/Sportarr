using System.Reflection;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Sportarr.Api.Models;
using Sportarr.Api.Services;

namespace Sportarr.Api.Tests.Services;

/// <summary>One race weekend download imports every monitored race it holds.</summary>
public class RaceWeekendImportTests
{
    private const string Title = "Repco Supercars Championship. S2026. 14 - bp Adelaide Grand Final. 1-3 [ HDTV/720p/50fps, MKV/H.264, EN]";

    private static string FileName(int race) => $"Supercars.2026.Round14.Adelaide.Race{race}.HDTVRip.720p.x264.English.mkv";

    private static async Task<(DownloadQueueItem Row, string Folder, List<Event> Races)> ArrangeAsync(PackMemberLifecycleHarness rig)
    {
        var client = await rig.Db.DownloadClients.SingleAsync();
        var folder = Path.Combine(Path.GetDirectoryName((await rig.Db.RootFolders.SingleAsync()).Path)!, "incoming", "Supercars.2026.Round14.Adelaide");
        Directory.CreateDirectory(folder);
        rig.Transport.JobPath = folder;
        // Race 2 is the biggest, as in the real download.
        for (var n = 1; n <= 3; n++)
            await File.WriteAllBytesAsync(Path.Combine(folder, FileName(n)), new byte[n == 2 ? 4600 : 4096 + n]);

        var races = new List<Event>();
        for (var n = 35; n <= 37; n++)
        {
            var race = new Event { Title = $"Adelaide Grand Final - Race {n}", Sport = "Motorsport",
                LeagueId = rig.Event.LeagueId, League = rig.Event.League, Season = "2026", SeasonNumber = 2026,
                Round = "14", EpisodeNumber = n, EventDate = new DateTime(2026, 11, n - 8, 5, 0, 0, DateTimeKind.Utc),
                Status = "Completed", Monitored = true, QualityProfileId = rig.Event.QualityProfileId };
            races.Add(race);
        }
        rig.Db.Events.AddRange(races);
        await rig.Db.SaveChangesAsync();
        var row = new DownloadQueueItem { EventId = races[1].Id, Event = races[1], DownloadClientId = client.Id,
            DownloadClient = client, DownloadId = "owned-pack-job", Title = Title, Quality = "HDTV-720p", Protocol = "Torrent",
            Status = DownloadStatus.Completed, Progress = 100, CompletedAt = DateTime.UtcNow };
        rig.Db.DownloadQueue.Add(row);
        await rig.Db.SaveChangesAsync();
        return (row, folder, races);
    }

    private static async Task CompleteAsync(PackMemberLifecycleHarness rig, DownloadQueueItem row)
    {
        var monitor = new EnhancedDownloadMonitorService(rig.Services,
            NullLogger<EnhancedDownloadMonitorService>.Instance, new DownloadMonitorWakeSignal());
        await ((Task)typeof(EnhancedDownloadMonitorService)
            .GetMethod("HandleCompletedDownload", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(monitor, new object[] { row, rig.Services.GetRequiredService<DownloadClientService>(),
                rig.Services.GetRequiredService<FileImportService>(), rig.Db })!).WaitAsync(TimeSpan.FromSeconds(30));
    }

    // Every other condition for removing the torrent and its files is met.
    private static async Task AllowTorrentRemovalAsync(PackMemberLifecycleHarness rig, DownloadQueueItem row)
    {
        var indexer = new Indexer { Name = "Fixture", Url = "http://localhost", SeedRatio = 0.5 };
        rig.Db.Indexers.Add(indexer);
        (await rig.Db.DownloadClients.SingleAsync()).RemoveCompletedDownloads = true;
        await rig.Db.SaveChangesAsync();
        row.IndexerId = indexer.Id;
        await rig.Db.SaveChangesAsync();
    }

    [Fact]
    public async Task ADownloadWithAnUnimportedSessionIsNeverRemoved()
    {
        await using var rig = await PackMemberLifecycleHarness.CreateAsync(rename: true, multipart: false);
        var (row, folder, _) = await ArrangeAsync(rig);
        await AllowTorrentRemovalAsync(rig, row);
        var qualifying = Path.Combine(folder, "Supercars.2026.Round14.Adelaide.Qualifying.Race2.mkv");
        await File.WriteAllBytesAsync(qualifying, new byte[4096]);

        await CompleteAsync(rig, row);

        (await rig.Db.EventFiles.CountAsync()).Should().Be(3);
        File.Exists(qualifying).Should().BeTrue();
        rig.Transport.Calls.Should().NotContain(c => c.Contains("torrents/delete"));
        // The later cleanup passes skip rows with this flag.
        (await rig.Db.DownloadQueue.AsNoTracking().SingleAsync()).ClientCleanupCompleted.Should().BeTrue();
    }

    [Fact]
    public async Task EveryMonitoredRaceImportsAndTheSourceStays()
    {
        await using var rig = await PackMemberLifecycleHarness.CreateAsync(rename: true, multipart: false);
        var (row, folder, races) = await ArrangeAsync(rig);

        await CompleteAsync(rig, row);

        row.Status.Should().Be(DownloadStatus.Imported, row.ErrorMessage);
        var files = await rig.Db.EventFiles.AsNoTracking().ToListAsync();
        // Each size belongs to one source file, so this proves the right file went to each race.
        for (var i = 0; i < 3; i++)
            files.Single(f => f.EventId == races[i].Id).Size
                .Should().Be(new FileInfo(Path.Combine(folder, FileName(i + 1))).Length);
        files.Select(f => f.FilePath).Distinct().Should().HaveCount(3);
        (await rig.Db.Events.AsNoTracking().CountAsync(e => e.Round == "14" && e.HasFile)).Should().Be(3);
        Directory.GetFiles(folder).Should().HaveCount(3);
        (await rig.Db.DownloadQueue.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task UnmonitoredRacesStayOutButStillCount()
    {
        await using var rig = await PackMemberLifecycleHarness.CreateAsync(rename: true, multipart: false);
        var (row, folder, races) = await ArrangeAsync(rig);
        races[0].Monitored = false;
        await rig.Db.SaveChangesAsync();

        await CompleteAsync(rig, row);

        var files = await rig.Db.EventFiles.AsNoTracking().ToListAsync();
        files.Select(f => f.EventId).Should().BeEquivalentTo(new[] { races[1].Id, races[2].Id });
        files.Single(f => f.EventId == races[2].Id).Size.Should().Be(new FileInfo(Path.Combine(folder, FileName(3))).Length);
    }

    [Fact]
    public async Task AFailedRaceKeepsTheOthersAndTheDownload()
    {
        await using var rig = await PackMemberLifecycleHarness.CreateAsync(rename: true, multipart: false);
        var (row, folder, races) = await ArrangeAsync(rig);
        await AllowTorrentRemovalAsync(rig, row);
        // A directory in the way makes the race 3 import fail.
        var library = (await rig.Db.RootFolders.SingleAsync()).Path;
        Directory.CreateDirectory(Path.Combine(library, "Adelaide Grand Final - Race 37.mkv"));

        await CompleteAsync(rig, row);

        row.Status.Should().Be(DownloadStatus.Imported, row.ErrorMessage);
        (await rig.Db.DownloadQueue.AsNoTracking().SingleAsync()).Status.Should().Be(DownloadStatus.Imported);
        var imported = await rig.Db.EventFiles.AsNoTracking().Select(f => f.EventId).ToListAsync();
        imported.Should().Contain(new[] { races[0].Id, races[1].Id }).And.NotContain(races[2].Id);
        File.Exists(Path.Combine(folder, FileName(3))).Should().BeTrue("the file is still needed");
        rig.Transport.Calls.Should().NotContain(c => c.Contains("torrents/delete"));
    }

    [Fact]
    public async Task UncertainFilesStillWaitForAChoice()
    {
        await using var rig = await PackMemberLifecycleHarness.CreateAsync(rename: true, multipart: false);
        var (row, folder, _) = await ArrangeAsync(rig);
        File.Move(Path.Combine(folder, FileName(3)), Path.Combine(folder, FileName(1).Replace("Adelaide", "Again")));

        await CompleteAsync(rig, row);

        row.Status.Should().Be(DownloadStatus.ImportWarning);
        row.ErrorMessage.Should().StartWith(ManualQueueImportPolicy.AmbiguousVideoWarning);
        (await rig.Db.EventFiles.CountAsync()).Should().Be(0);
    }
}
