using System.Text.RegularExpressions;
using Sportarr.Api.Models;

namespace Sportarr.Api.Helpers;

/// <summary>
/// Maps the race files of one race weekend download to their events.
///
/// Supercars weekends ship as one download with a file per race, named by the
/// race of that weekend ("Round14.Adelaide.Race2"). Events carry the race
/// number of the season ("Adelaide Grand Final - Race 36"). Some releases use
/// the season number in the file name too. The scheme is decided once for the
/// whole download, and anything uncertain maps nothing, so the caller can ask.
/// </summary>
public static class RaceWeekendFileMapper
{
    private static readonly Regex EventRacePattern = new(
        @"\bRace\s*(\d{1,3})\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex FileRacePattern = new(
        @"(?<![0-9A-Za-z])Race[\s._\-]*(\d{1,3})(?![0-9A-Za-z])", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex FileRoundPattern = new(
        @"(?<![0-9A-Za-z])(?:Round|Rd|R)[\s._\-]*(\d{1,2})(?![0-9A-Za-z])", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Events and files for these sessions name a race too ("Qualifying - Race 36").
    private static readonly Regex OtherSessionPattern = new(
        @"(?<![A-Za-z])(?:qualifying|quali|shootout|practice|warm[\s._\-]*up)(?![A-Za-z])",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <param name="files">Every video file of the download.</param>
    /// <param name="roundEvents">Every event of the round, monitored or not.
    /// Unmonitored races still count toward the order of the weekend.</param>
    /// <returns>Event id to file. Empty when the mapping is not certain.</returns>
    public static IReadOnlyDictionary<int, string> Map(
        IReadOnlyList<string> files, IReadOnlyList<Event> roundEvents, int round, Func<string, long> sizeOf)
    {
        var none = new Dictionary<int, string>();

        var races = roundEvents
            .Where(e => !OtherSessionPattern.IsMatch(e.Title))
            .Select(e => (Event: e, Match: EventRacePattern.Match(e.Title)))
            .Where(x => x.Match.Success)
            .Select(x => (x.Event, Number: int.Parse(x.Match.Groups[1].Value)))
            .OrderBy(x => x.Number)
            .ToList();
        // A gap or a repeat means the round is incomplete, so positions lie.
        if (races.Count == 0 || races.Where((race, index) => race.Number != races[0].Number + index).Any())
            return none;

        var maxSize = files.Count == 0 ? 0 : files.Max(sizeOf);
        var numbered = new Dictionary<int, string>();
        var everyFileNamesRound = true;
        foreach (var file in files)
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (sizeOf(file) < maxSize / 4 || MainFileSelector.HasAncillaryName(file) || OtherSessionPattern.IsMatch(name))
                continue;
            var matches = FileRacePattern.Matches(name);
            if (matches.Count == 0) continue;
            if (matches.Count > 1) return none;

            var roundMatch = FileRoundPattern.Match(name);
            if (!roundMatch.Success) everyFileNamesRound = false;
            else if (int.Parse(roundMatch.Groups[1].Value) != round) return none;

            if (!numbered.TryAdd(int.Parse(matches[0].Groups[1].Value), file)) return none;
        }
        if (numbered.Count == 0) return none;

        var bySeason = numbered.Keys.All(n => races.Any(r => r.Number == n));
        var byWeekend = everyFileNamesRound && numbered.Keys.All(n => n >= 1 && n <= races.Count);
        // Both can only agree when the round opens the season with race 1.
        if (bySeason == byWeekend && !(bySeason && races[0].Number == 1)) return none;

        return numbered.ToDictionary(
            x => bySeason ? races.First(r => r.Number == x.Key).Event.Id : races[x.Key - 1].Event.Id,
            x => x.Value);
    }
}
