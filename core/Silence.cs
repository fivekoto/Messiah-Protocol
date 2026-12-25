namespace Messiah.Core;

/// <summary>
/// Has the event stream gone quiet? Messiah writes to its own database every few seconds and those writes are events
/// too, so a stream with nothing in it for a minute is not a calm computer but a stream that was cut.
/// Counted in looks as well as in time: a computer that slept has missed no looks.
/// </summary>
internal sealed class Silence
{
    private const int Looks = 10;
    private static readonly long Least = (long)TimeSpan.FromSeconds(60).TotalMilliseconds;
    private long last = -1, since;
    private int quiet;

    public bool Look(long events, bool running, long now)
    {
        if (!running || events != last)
        {
            (last, since, quiet) = (events, now, 0);
            return false;
        }
        if (++quiet < Looks || now - since < Least)
            return false;
        (since, quiet) = (now, 0);
        return true;
    }
}
