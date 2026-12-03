using Automation.Core;
using Automation.Models.Persons;
using Automation.Models.Traffic;

namespace Automation.apps.General.Work;

/// <summary>
/// Whoever is planned to go to the office by public transport but arrives there without any sign of the train that morning (never at the
/// station at home, never on the track, never at Ede) came by car. The choice for today (<c>input_select.vervoer_vandaag_{person}</c>) then
/// becomes the car, so the way home is the car too: the message, the route on the dashboard and the departure all follow it. A choice made by
/// hand on the dashboard is never overruled, and the choice is cleared every night (see <see cref="SetUpTrainTracking"/>).
/// </summary>
public partial class CommuteReport
{
    /// <summary>Who showed a sign of the train to the office today.</summary>
    private readonly HashSet<string> _trainSeenToday = [];

    /// <summary>
    /// Remembers that the person is at the station at home, on the track next to it or on the track at Ede. The station and the track
    /// of the trip home are not signs: the office can be next to that station, so a person arriving there by car is in that zone as well.
    /// </summary>
    private void NoteTrainSign(Commuter commuter)
    {
        if (StationLinks.Where(link => link.Direction == CommuteDirection.ToWork)
                .Any(link => InZone(link.Station, commuter.PersonId) || InZone(link.Track, commuter.PersonId))
            || InZone(EdeTrack, commuter.PersonId))
            _trainSeenToday.Add(commuter.Id);
    }

    /// <summary>The person just arrived at the place of work: when that was by car instead of the planned train, today is a car day.</summary>
    private void ChooseCarWhenThereWasNoTrain(Commuter commuter)
    {
        var now = Scheduler.NowNl();
        // Only the trip to the office in the morning on an office day, planned by public transport, with no choice made yet and no sign of the train
        if (now.Hour >= 12 || !commuter.Schedule.IsOfficeDay(now.DayOfWeek)
                           || commuter.Schedule.Transport(now.DayOfWeek) != WorkSchedule.PublicTransport
                           || _trainSeenToday.Contains(commuter.Id)) return;

        var today = $"input_select.vervoer_vandaag_{commuter.Id}";
        if (HaContext.GetState(today)?.State != WorkSchedule.FollowSchedule) return;

        new InputSelectEntity(HaContext, today).SelectOption(WorkSchedule.Car);
        ActivityContext.Note($"{commuter.Id} kwam zonder trein op het werk aan: vandaag met de auto, dus ook terug");
        Logger.LogInformation("{Person} arrived at work without a sign of the train, planned by public transport: today is a car day", commuter.Id);
    }
}
