using FluentAssertions;
using Sportarr.Api.Helpers;
using Sportarr.Api.Models;

namespace Sportarr.Api.Tests.Helpers;

public class RaceWeekendFileMapperTests
{
    private static List<Event> Round(int firstRace, int count)
    {
        var events = new List<Event>();
        for (var n = firstRace; n < firstRace + count; n++)
        {
            // Event id = season race number. Other sessions get ids above 1000.
            events.Add(new Event { Id = 1000 + n, Title = $"Fixture 500 Qualifying - Race {n}", Sport = "Motorsport" });
            events.Add(new Event { Id = 2000 + n, Title = $"Fixture 500 Top 10 Shootout - Race {n}", Sport = "Motorsport" });
            events.Add(new Event { Id = n, Title = $"Fixture 500 - Race {n}", Sport = "Motorsport" });
        }
        return events;
    }

    private static string Name(int round, string place, int race) =>
        $"/d/Supercars.2026.Round{round:00}.{place}.Race{race}.HDTVRip.720p.x264.English.mkv";

    private static IReadOnlyDictionary<int, string> Map(List<Event> events, int round, params string[] files) =>
        RaceWeekendFileMapper.Map(files, events, round, _ => 4_000_000_000);

    [Theory]
    [InlineData(14, "Adelaide", 35, 3)]
    [InlineData(12, "Gold.Coast", 31, 2)]
    [InlineData(13, "Sandown", 33, 2)]
    [InlineData(9, "Ipswich", 26, 3)]
    public void WeekendNumbersMapToSeasonRaces(int round, string place, int first, int count)
    {
        var files = Enumerable.Range(1, count).Select(n => Name(round, place, n)).ToArray();
        var map = Map(Round(first, count), round, files);
        map.Should().HaveCount(count);
        for (var i = 0; i < count; i++) map[first + i].Should().Be(files[i]);
    }

    [Fact]
    public void SeasonNumbersMapDirectly()
    {
        var map = Map(Round(35, 3), 14, "/d/Supercars.2026.Race.35.mkv", "/d/Supercars.2026.Race.37.mkv");
        map.Keys.Should().BeEquivalentTo(new[] { 35, 37 });
        map[37].Should().Contain("Race.37");
    }

    [Fact]
    public void FirstRoundOfTheSeasonReadsTheSameEitherWay() =>
        Map(Round(1, 3), 1, Name(1, "Sydney", 1), Name(1, "Sydney", 2)).Keys.Should().BeEquivalentTo(new[] { 1, 2 });

    [Fact]
    public void NumbersThatFitBothSchemesDifferentlyMapNothing() =>
        Map(Round(2, 3), 2, Name(2, "X", 2), Name(2, "X", 3)).Should().BeEmpty();

    [Fact]
    public void AnotherRoundMapsNothing() =>
        Map(Round(35, 3), 14, Name(13, "Sandown", 1), Name(13, "Sandown", 2)).Should().BeEmpty();

    [Fact]
    public void WeekendNumbersWithoutARoundMapNothing() =>
        Map(Round(35, 3), 14, "/d/Adelaide.Race1.mkv", "/d/Adelaide.Race2.mkv").Should().BeEmpty();

    [Fact]
    public void TwoFilesForOneRaceMapNothing() =>
        Map(Round(35, 3), 14, Name(14, "A", 1), Name(14, "B", 1)).Should().BeEmpty();

    [Fact]
    public void MoreFilesThanRacesMapsNothing() =>
        Map(Round(35, 2), 14, Name(14, "A", 1), Name(14, "A", 2), Name(14, "A", 3)).Should().BeEmpty();

    [Fact]
    public void ARoundWithAMissingRaceEventMapsNothing()
    {
        var events = Round(35, 3);
        events.RemoveAll(e => e.Id == 36);
        Map(events, 14, Name(14, "A", 1), Name(14, "A", 2)).Should().BeEmpty();
    }

    [Fact]
    public void QualifyingHighlightsAndSmallClipsAreNotRaces()
    {
        var clip = "/d/Supercars.2026.Round14.Adelaide.Race3.mkv";
        var files = new[] { Name(14, "A", 1), Name(14, "A", 2),
            "/d/Supercars.2026.Round14.Adelaide.Qualifying.Race3.mkv",
            "/d/Supercars.2026.Round14.Adelaide.Race3.Highlights.mkv", clip };
        RaceWeekendFileMapper.Map(files, Round(35, 3), 14, f => f == clip ? 50_000_000 : 4_000_000_000)
            .Keys.Should().BeEquivalentTo(new[] { 35, 36 });
    }

    [Fact]
    public void OtherSportsMapNothing() =>
        Map(new List<Event> { new() { Id = 1, Title = "Team A vs Team B", Sport = "Soccer" } }, 1,
            "/d/one.mkv", "/d/two.mkv").Should().BeEmpty();
}
