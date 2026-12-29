using System.Collections.Generic;

namespace UntarControl.Client;

internal enum Offence { Shooting, Aiming, Running, Lingering, TooClose }

// one offence at a time gets a warning. it only counts as ignored when it goes on past the grace time,
// or when it keeps coming back
internal sealed class Warnings
{
    internal enum Verdict { Nothing, Warn, Remind, Ignored }

    private sealed class Record
    {
        internal float WarnedAt, LastSeen;
        internal int Count = 1;
        internal bool Reminded;
    }

    private const float CompliedAfter = 5f, ForgottenAfter = 120f;
    private const int MostWarnings = 3;
    private readonly Dictionary<Offence, Record> _records = [];

    internal static float Grace(Offence offence) => offence switch
    {
        Offence.Shooting => 3f,
        Offence.Lingering => 20f,
        Offence.TooClose => 12f,
        _ => 5f
    };

#if TESTING
    internal void Forget() => _records.Clear();
#endif

    internal Verdict Check(Offence offence, bool active, float now)
    {
        _records.TryGetValue(offence, out var record);
        if (!active)
        {
            if (record != null && now - record.LastSeen > ForgottenAfter) _records.Remove(offence);
            return Verdict.Nothing;
        }
        if (record == null)
        {
            _records[offence] = new Record { WarnedAt = now, LastSeen = now };
            return Verdict.Warn;
        }

        bool complied = now - record.LastSeen > CompliedAfter;
        record.LastSeen = now;
        if (!complied)
        {
            float since = now - record.WarnedAt, grace = Grace(offence);
            if (since > grace) return Verdict.Ignored;
            if (record.Reminded || grace < 10f || since < grace / 2f) return Verdict.Nothing;
            record.Reminded = true;
            return Verdict.Remind;
        }
        // a patrol may walk up to the player again and again, that isn't on them
        if (offence != Offence.TooClose && ++record.Count > MostWarnings) return Verdict.Ignored;
        record.WarnedAt = now;
        record.Reminded = false;
        return Verdict.Warn;
    }
}
