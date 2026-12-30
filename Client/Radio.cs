using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using EFT;
using EFT.Communications;
using EFT.InventoryLogic;
using UnityEngine;
using Random = UnityEngine.Random;

namespace UntarControl.Client;

// line numbers from the UN voice banks. this build's phrase list ends before most of them
internal enum UnLine
{
    GoForward = 33, Warning = 111,
    CheckStart = 120, CheckMore = 121, CheckConfirmed = 122, CheckRejected = 123, CheckCleared = 124,
    CheckpointApproach = 125, CeaseFire = 127, StopAiming = 129, LeaveArea = 130, NoRunning = 131, SlowDown = 132, CheckpointBreach = 133,
    NonCompliance = 134, Unauthorized = 135, BackOff = 136, Compliance = 137, PatrolMove = 138, SupportAlly = 140, AreaSecure = 141
}

internal sealed class Radio(Player player)
{
    private const string Item = "6b1ee1fec5f32a044908fe95";
    // one source tops out at volume 1, too quiet for most of these recordings. several of them add up
    private const int MaxSources = 6;
    private const float Loudness = -25f, UsualLevel = -27f;
    // live's mix: how loud each sound is next to the voice
    private const float ClickVolume = 0.25f, NoiseVolume = 0.125f, CrackleVolume = 0.6f, Overlap = 0.08f;
    // what may cut in on what. a line that ranks lower than the one on the air is not sent at all
    private const int OrderRank = 0, HostileRank = 1, VerdictRank = 2;
    private static Dictionary<string, float> _levels;
    private static Dictionary<string, AudioClip> _sounds;
    private readonly List<AudioSource> _sources = [];
    private AudioSource _click, _clickEnd, _noise, _crackle;
    private TagBank[] _lines;
    private AudioClip _loading;
    private int _rank;
    private float _freeAt, _nextOrder, _nextCrackle, _voiceEnd;
    private int _lastCrackle = -1;

#if TESTING
    internal static bool Missing;
#endif

    internal bool IsEquipped()
    {
#if TESTING
        if (Missing) return false;
#endif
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

    // a soldier talks to the player: his own voice from where he stands, and over the radio for anyone who carries one
    internal void Order(Player soldier, UnLine line)
    {
        // the last word always gets out
        if (Time.time < _nextOrder && line is not (UnLine.NonCompliance or UnLine.CheckpointBreach)) return;
        if (Say(soldier, line) is not { } clip) return;
        _nextOrder = Time.time + 2f;
        if (IsEquipped()) Send(clip, OrderRank);
    }

    internal void Report(UnLine line)
    {
        var clips = _lines?[line - UnLine.CheckStart]?.Clips;
        if (clips is { Length: > 0 }) Send(clips[Random.Range(0, clips.Length)]?.Clip, VerdictRank);
    }

    // sealed ground and UN property have recordings of their own
    internal void ReportHostile()
    {
        if (IsEquipped()) Send(Sound("untar_1_restrictedAreaHostile_0" + Random.Range(1, 4) + "_n"), HostileRank);
    }

    internal void Tick(float now)
    {
#if TESTING
        RadioMeter.Tick(_sources.Count > 0 ? _sources[0] : null);
#endif
        if (_loading && _loading.loadState != AudioDataLoadState.Loading) Transmit(now);
        if (now >= _voiceEnd || now < _nextCrackle) return;
        int pick = Random.Range(0, Crackles.Length);
        if (pick == _lastCrackle) pick = (pick + 1) % Crackles.Length;
        _lastCrackle = pick;
        _crackle.clip = Sound(Crackles[pick]);
        _crackle.volume = Mathf.Min(CrackleVolume * Plugin.RadioStatic.Value * Gain(UsualLevel), 1f);
        if (_crackle.volume <= 0f) return;
        _crackle.Play();
        _crackle.SetScheduledEndTime(AudioSettings.dspTime + _voiceEnd - now + Overlap);
        _nextCrackle = now + _crackle.clip.length + Random.Range(1f, 3f);
    }

    // only from where he stands
    internal AudioClip Say(Player soldier, UnLine line)
    {
        if (!soldier || !soldier.HealthController.IsAlive) return null;
        var speaker = soldier.Speaker;
        if (speaker?.PhrasesBanks == null || !speaker.PhrasesBanks.ContainsKey((EPhraseTrigger)(int)line)) return null;
        speaker.PlayDirectRandom((EPhraseTrigger)(int)line);
        var clip = speaker.Clip?.Clip;
#if TESTING
        Plugin.Logger.LogInfo($"[test] #{soldier.Id} says {line}: {(clip ? clip.name : "nothing")}, speaking {speaker.Speaking}, {Vector3.Distance(soldier.Position, player.Position):0} m away");
#endif
        return clip;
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

    private void Send(AudioClip clip, int rank)
    {
        float now = Time.time;
        if (!clip || (now < _freeAt && rank < _rank)) return;
        foreach (var source in _sources) source.Stop();
        if (_noise)
            foreach (var source in new[] { _click, _clickEnd, _noise, _crackle }) source.Stop();
        clip.LoadAudioData();
        (_loading, _rank, _freeAt, _voiceEnd) = (clip, rank, now + clip.length + 0.6f, 0f);
    }

    private static float Gain(float level) => Plugin.RadioLoudness.Value * Mathf.Pow(10f, (Loudness - level) / 20f);

    private void Transmit(float now)
    {
        var clip = _loading;
        _loading = null;
        float gain = Gain(LevelOf(clip.name));
        int count = Mathf.Clamp(Mathf.CeilToInt(gain), 1, MaxSources);
        while (_sources.Count < count) _sources.Add(CreateSource(true));
#if TESTING
        if (RadioMeter.Old) (gain, count) = (0.6f, 1);
#endif
        // the same start for all of them, or it turns into an echo
        double start = AudioSettings.dspTime + 0.05;
        for (int i = 0; i < count; i++)
        {
            _sources[i].clip = clip;
            _sources[i].volume = Mathf.Min(gain / count, 1f);
            _sources[i].PlayScheduled(start);
        }
        if (_sounds == null) LoadSounds();
        if (!_noise)
        {
            (_click, _clickEnd, _noise, _crackle) = (CreateSource(false), CreateSource(false), CreateSource(false), CreateSource(false));
            (_click.clip, _clickEnd.clip, _noise.clip) = (Sound("radio_click_start"), Sound("radio_click_end"), Sound("radio_noise_loop"));
            _noise.loop = true;
        }
        float usual = Gain(UsualLevel);
        _click.volume = _clickEnd.volume = Mathf.Min(ClickVolume * usual, 1f);
        _noise.volume = Mathf.Min(NoiseVolume * Plugin.RadioStatic.Value * usual, 1f);
        _click.PlayScheduled(start);
        _noise.PlayScheduled(start + _click.clip.length - Overlap);
        _noise.SetScheduledEndTime(start + clip.length + Overlap);
        _clickEnd.PlayScheduled(start + clip.length);
        _voiceEnd = now + 0.05f + clip.length;
        _nextCrackle = now + Random.Range(0.2f, 1.5f);
#if TESTING
        Plugin.Logger.LogInfo($"[test] radio plays {clip.name} {clip.length:0.0}s, rank {_rank}, gain {gain:0.00} on {count} sources, playing {_sources[0].isPlaying}, noise {_noise.clip.name} {_noise.clip.length:0.00}s at {_noise.volume:0.00}, click {_click.isPlaying}");
#endif
    }

    private AudioSource CreateSource(bool voice)
    {
        var box = new GameObject("UntarRadio");
        box.transform.SetParent(player.transform, false);
        var source = box.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.spatialBlend = 0f;
        source.priority = 0;
        // without it the game's volume slider does nothing here
        source.outputAudioMixerGroup = MonoBehaviourSingleton<BetterAudio>.Instance.MasterMixerGroup;
        if (!voice) return source;
        // no distortion, this build of the game comes without that filter
        box.AddComponent<AudioHighPassFilter>().cutoffFrequency = 600f;
        box.AddComponent<AudioLowPassFilter>().cutoffFrequency = 2800f;
        return source;
    }

    // the recordings are up to 18 dB apart, so every line gets brought to the same loudness
    private static float LevelOf(string clip)
    {
        if (_levels == null)
        {
            using var stream = typeof(Radio).Assembly.GetManifestResourceStream("voice-levels.json");
            _levels = JsonSerializer.Deserialize<Dictionary<string, float>>(stream);
        }
        return _levels.GetValueOrDefault(clip, UsualLevel);
    }

    private static readonly string[] Crackles =
    [
        "radio_noise_oneshot_01", "radio_noise_oneshot_02", "radio_noise_oneshot_03", "radio_noise_oneshot_04", "radio_noise_oneshot_05",
        "radio_noise_oneshot_06", "radio_noise_oneshot_07", "radio_heavy_noise_oneshot_01", "radio_heavy_noise_oneshot_02", "radio_heavy_noise_oneshot_03"
    ];

    private static AudioClip Sound(string name)
    {
        if (_sounds == null) LoadSounds();
        return _sounds.GetValueOrDefault(name);
    }

    // plain 16 bit mono wavs, all written by tools/build_radio_sounds.py with the same short header
    private static void LoadSounds()
    {
        const int header = 44;
        _sounds = [];
        var assembly = typeof(Radio).Assembly;
        foreach (string file in assembly.GetManifestResourceNames())
        {
            if (!file.EndsWith(".wav", StringComparison.Ordinal)) continue;
            using var stream = assembly.GetManifestResourceStream(file);
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            var samples = new float[(bytes.Length - header) / 2];
            for (int i = 0; i < samples.Length; i++) samples[i] = BitConverter.ToInt16(bytes, header + 2 * i) / 32768f;
            string name = Path.GetFileNameWithoutExtension(file);
            // kept for the next raid
            var clip = AudioClip.Create(name, samples.Length, 1, BitConverter.ToInt32(bytes, 24), false);
            clip.name = name;
            clip.hideFlags = HideFlags.DontUnloadUnusedAsset;
            clip.SetData(samples, 0);
            _sounds[name] = clip;
        }
    }
}
