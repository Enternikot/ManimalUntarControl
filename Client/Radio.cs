using EFT;
using EFT.Communications;
using EFT.InventoryLogic;
using UnityEngine;

namespace UntarControl.Client;

// line numbers from the UN voice banks. this build's phrase list ends before them
internal enum UnLine
{
    CheckStart = 120, CheckMore = 121, CheckConfirmed = 122, CheckRejected = 123, CheckCleared = 124,
    CheckpointApproach = 125, CeaseFire = 127, StopAiming = 129, LeaveArea = 130, NoRunning = 131, NonCompliance = 134, BackOff = 136, Compliance = 137
}

internal sealed class Radio(Player player)
{
    private const string Item = "6b1ee1fec5f32a044908fe95";
    private static float _nextLine;
    private AudioSource _source;
    private TagBank[] _lines;

    internal bool IsEquipped()
    {
        var pockets = player.Equipment.GetSlot(EquipmentSlot.Pockets).ContainedItem?.TryCast<CompoundItem>();
        if (pockets == null) return false;
        foreach (var slot in pockets.Slots)
            if (slot.ContainedItem?.StringTemplateId == Item) return true;
        return false;
    }

    internal static void Show(string text, bool bad = false)
    {
        if (bad) NotificationManager.DisplayWarningNotification(text, ENotificationDurationType.Long);
        else NotificationManager.DisplayMessageNotification(text, ENotificationDurationType.Long);
    }

    // a soldier's own voice, from where he stands
    internal static void Say(Player soldier, UnLine line)
    {
        if (!soldier || Time.time < _nextLine) return;
        _nextLine = Time.time + 2f;
        try
        {
            soldier.Speaker.PlayDirectRandom((EPhraseTrigger)(int)line);
#if TESTING
            var said = soldier.Speaker.Clip;
            Plugin.Logger.LogInfo($"[test] #{soldier.Id} says {line}: {(said?.Clip ? said.Clip.name : "nothing")}, speaking {soldier.Speaker.Speaking}");
#endif
        }
        catch (System.Exception e) { Plugin.Logger.LogWarning($"A soldier could not say line {(int)line}: {e.Message}"); }
    }

    // the voice files are only loaded once a soldier has spawned, so borrow his
    internal void LearnVoice(BaseSpeaker speaker)
    {
        if (_lines != null || speaker?.PhrasesBanks == null) return;
        var lines = new TagBank[5];
        for (int i = 0; i < lines.Length; i++)
            if (!speaker.PhrasesBanks.TryGetValue((EPhraseTrigger)((int)UnLine.CheckStart + i), out lines[i])) return;
        _lines = lines;
    }

    // a kill gets judged with or without a voice
    internal void Play(UnLine line)
    {
        try { PlayClip(line); }
        catch (System.Exception e) { Plugin.Logger.LogWarning($"The radio could not play line {(int)line}: {e.Message}"); }
    }

    private void PlayClip(UnLine line)
    {
        var clips = _lines?[line - UnLine.CheckStart]?.Clips;
        if (clips == null || clips.Length == 0) return;
        var clip = clips[Random.Range(0, clips.Length)]?.Clip;
        if (!clip) return;
        if (!_source)
        {
            var box = new GameObject("UntarRadio");
            box.transform.SetParent(player.transform, false);
            _source = box.AddComponent<AudioSource>();
            _source.spatialBlend = 0f;
            // no distortion, this build of the game comes without that filter
            box.AddComponent<AudioHighPassFilter>().cutoffFrequency = 600f;
            box.AddComponent<AudioLowPassFilter>().cutoffFrequency = 2800f;
        }
        _source.Stop();
        _source.clip = clip;
        _source.volume = Plugin.RadioVolume.Value;
        _source.Play();
#if TESTING
        Plugin.Logger.LogInfo($"[test] radio plays {line}: {clip.name} {clip.length:0.0}s, playing {_source.isPlaying}");
#endif
    }
}
