using System.Collections.Generic;

namespace UntarControl.Client;

internal enum Offence { Shooting, Aiming, Running, Lingering, TooClose, NoRadio }

// live's steps: an order, a shot in the air after 7 seconds, an enemy after 12. whoever obeys is off the hook, but the same
// thing a third time within half a minute each is one too many
internal sealed class Warnings
{
    internal enum Verdict { Nothing, Warn, Repeat, WarningShot, Obeyed, Ignored }

    private sealed class Record
    {
        internal float WarnedAt, LastSeen, ShotAt, ObeyedAt;
        internal int Count = 1;
        internal bool Repeated;
    }

    private const float RepeatAfter = 3.5f, ShotAfter = 7f, EnemyAfter = 12f, Calm = 2f, SameAgain = 30f;
    private const int MostWarnings = 2;
    private readonly Dictionary<Offence, Record> _records = [];

#if TESTING
    internal void Forget() => _records.Clear();
#endif

    // for a shot, active means one was just fired. those count one by one, the rest goes by time
    internal Verdict Check(Offence offence, bool active, float now)
    {
        _records.TryGetValue(offence, out var record);
        if (record is { ObeyedAt: > 0f } && now - record.ObeyedAt > SameAgain)
        {
            _records.Remove(offence);
            record = null;
        }
        if (record == null)
        {
            if (!active) return Verdict.Nothing;
            _records[offence] = new Record { WarnedAt = now, LastSeen = now };
            return Verdict.Warn;
        }
        if (record.ObeyedAt > 0f)
        {
            if (!active) return Verdict.Nothing;
            // a patrol may walk up to the player again and again, that isn't on them
            if (offence != Offence.TooClose && record.Count >= MostWarnings) return Verdict.Ignored;
            _records[offence] = new Record { WarnedAt = now, LastSeen = now, Count = record.Count + 1 };
            return Verdict.Warn;
        }

        float since = now - record.WarnedAt;
        if (offence == Offence.Shooting)
        {
            if (!active) return since < EnemyAfter ? Verdict.Nothing : Obey(record, now);
            // one burst is one offence
            if (now - record.LastSeen < 1f) return Verdict.Nothing;
            record.LastSeen = now;
            if (record.ShotAt > 0f) return now - record.ShotAt > 1.5f ? Verdict.Ignored : Verdict.Nothing;
            record.ShotAt = now;
            return Verdict.WarningShot;
        }
        if (!active) return now - record.LastSeen < Calm ? Verdict.Nothing : Obey(record, now);
        record.LastSeen = now;
        if (since > EnemyAfter) return Verdict.Ignored;
        if (since > ShotAfter && record.ShotAt <= 0f)
        {
            record.ShotAt = now;
            return Verdict.WarningShot;
        }
        if (since < RepeatAfter || record.Repeated) return Verdict.Nothing;
        record.Repeated = true;
        return Verdict.Repeat;
    }

    private static Verdict Obey(Record record, float now)
    {
        record.ObeyedAt = now;
        return Verdict.Obeyed;
    }
}
