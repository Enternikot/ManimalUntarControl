using EFT;
using UnityEngine;

namespace UntarControl.Client;

// live's routine at a post: walk in, a soldier comes over and checks you, then you may pass
internal sealed class Checkpoint(UnPlayer player)
{
    private const float CheckTime = 8f, ClearedFor = 300f, StandStill = 0.4f, Close = 4f, CloseEnough = 15f;

    private BotOwner _soldier;
    private Vector3 _lastPosition, _clearedAt;
    private bool _waved;
    private float _waveUntil, _nextWave, _giveUpAt, _checkingSince = -1f, _nextOrder, _clearedUntil, _endedAt = -100f, _closest, _closerAt;

    internal bool Busy => _soldier != null;
    internal bool StandsStill { get; private set; }

    // counts for the post it was given at, not for the next one over
    internal bool Cleared => Time.time < _clearedUntil && Vector3.Distance(player.Me.Position, _clearedAt) < 150f;

    // someone waiting in the exit gets another try sooner than someone passing by
    internal void Begin(BotOwner soldier, float now, bool waiting = false)
    {
        if (Busy || Cleared || now < _endedAt + (waiting ? 5f : 60f) || !soldier || soldier.Memory.HaveEnemy) return;
        _soldier = soldier;
        _giveUpAt = now + 45f + Vector3.Distance(soldier.Position, player.Me.Position);
        _checkingSince = -1f;
        _closest = float.MaxValue;
        soldier.PatrollingData?.Pause();
        Wave(now);
        player.Order(soldier.GetPlayer, UnLine.CheckpointApproach);
        if (!waiting) player.End.Show("UN checkpoint. Walk, keep your weapon down, and stand still when a soldier comes to check you.");
    }

    internal void Tick(float now)
    {
        float speed = Vector3.Distance(player.Me.Position, _lastPosition) / UnRaid.TickTime;
        _lastPosition = player.Me.Position;
        StandsStill = speed <= StandStill;
        if (!Busy) return;
        if (!_soldier || _soldier.IsDead || _soldier.Memory.HaveEnemy || now > _giveUpAt)
        {
            End(now);
            return;
        }

        if (now < _waveUntil)
        {
            _soldier.StopMove();
            _soldier.Steering.LookToPoint(player.Me.Position + Vector3.up * 1.5f);
            if (_waved || !Gestures.Faces(_soldier, player.Me)) return;
            Gestures.Show(_soldier, Gestures.ComeHere);
            _waved = true;
            _waveUntil = now + 2.5f;
            return;
        }

        float distance = Vector3.Distance(_soldier.Position, player.Me.Position);
        if (distance < _closest - 0.5f || speed > StandStill) (_closest, _closerAt) = (distance, now);
        // up on a truck or behind a fence he checks from where he got to, as long as he can see me
        bool stuck = now - _closerAt > 5f && distance < CloseEnough && UnPlayer.CanSee(_soldier.GetPlayer, player.Me);
        if (distance > Close && !stuck)
        {
            _checkingSince = -1f;
            // walking off on him gets another wave
            if (speed > StandStill && now > _nextWave) Wave(now);
            if (now < _nextOrder) return;
            _nextOrder = now + 1.5f;
            _soldier.PatrollingData?.Pause();
            _soldier.GoToPoint(Vector3.MoveTowards(player.Me.Position, _soldier.Position, 2.5f), true, 1f);
            return;
        }

        _soldier.StopMove();
        _soldier.Steering.LookToPoint(player.Me.Position + Vector3.up * 1.5f);
        // nobody gets waved through while pointing a gun at him
        if (speed > StandStill || (player.Me.HandsController && player.Me.HandsController.IsAiming)) _checkingSince = -1f;
        else if (_checkingSince < 0f) _checkingSince = now;
        else if (now - _checkingSince > CheckTime)
        {
            player.Order(_soldier.GetPlayer, UnLine.Compliance);
            Clear(now, "UNTAR has checked you. You may pass, no running.");
            End(now);
        }
    }

    // he turns to the player first, then waves him over
    private void Wave(float now) => (_waved, _waveUntil, _nextWave) = (false, now + 3f, now + 12f);

    internal bool IsChecking(BotOwner soldier) => _soldier && soldier && _soldier.Pointer == soldier.Pointer;

    internal void Clear(float now, string why)
    {
        _clearedUntil = now + ClearedFor;
        _clearedAt = player.Me.Position;
        player.End.Show(why);
        Plugin.Logger.LogInfo("Cleared at a UN checkpoint.");
    }

#if TESTING
    internal void Forget() => (_clearedUntil, _endedAt) = (0f, -100f);
#endif

    internal void End(float now)
    {
        var soldier = _soldier;
        _soldier = null;
        _endedAt = now;
        if (!soldier || soldier.IsDead) return;
        soldier.Steering?.LookToMovingDirection();
        soldier.PatrollingData?.Unpause();
    }
}
