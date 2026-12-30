using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using EFT;
using UnityEngine;
using Random = UnityEngine.Random;

namespace UntarControl.Client;

public sealed class PhantomSound
{
    public string Bank { get; set; }
    public bool Around { get; set; }
    public bool? Indoor { get; set; }
    public float[] Angle { get; set; }
    public float[] Distance { get; set; }
}

public sealed class PhantomCategory
{
    public int From { get; set; }
    public float Weight { get; set; }
    public PhantomSound[] Entries { get; set; }
}

public sealed class PhantomData
{
    public float Interval { get; set; }
    public float Chance { get; set; }
    public float Increase { get; set; }
    public float Length { get; set; }
    public int Min { get; set; }
    public int Max { get; set; }
    public float Volume { get; set; }
    public PhantomCategory[] Categories { get; set; }
}

// sounds only the player hears. rules and sounds are live's, both came with its sound bundle
internal sealed class Phantoms(Player me, PhantomData data)
{
    private static readonly Dictionary<string, SoundBank> Banks = [];
    private static AssetBundle _bundle;
    private static AssetBundleCreateRequest _opening;
    private static AssetBundleRequest _reading;
    private static bool _broken;

    private readonly List<float> _due = [];
    // when each sound on the air is over, two at once at most
    private readonly List<float> _voices = [];
    private float _next = Time.time + data.Interval, _chance = data.Chance;
    private int _episodes;
    private PhantomSound _last;

    internal void Tick(float now)
    {
        if (!Ready()) return;
        if (now > _next)
        {
            _next = now + data.Interval;
            if (Random.value < _chance) Begin(now);
            else _chance += data.Increase;
        }
        _voices.RemoveAll(end => now >= end);
        for (int i = _due.Count - 1; i >= 0; i--)
        {
            if (now < _due[i]) continue;
            _due.RemoveAt(i);
            // a sound that finds both voices busy is dropped
            if (_voices.Count >= 2) continue;
            _voices.Add(now + Play());
        }
    }

    internal void Begin(float now)
    {
        _chance = data.Chance;
        // one slot per sound across the episode, each jittered inside its own
        int count = Math.Max(1, Random.Range(data.Min, data.Max + 1));
        float slot = data.Length / count;
        for (int i = 0; i < count; i++) _due.Add(now + i * slot + Random.Range(0f, slot * 0.5f));
        _episodes++;
    }

    // it gets worse with every episode, live's later categories only open up then
    private float Play()
    {
        bool indoor = me.Environment == EnvironmentType.Indoor;
        var open = data.Categories.Where(c => c.From < _episodes)
            .Select(c => (c.Weight, Sounds: c.Entries.Where(e => (e.Indoor == null || e.Indoor == indoor) && Banks.ContainsKey(e.Bank)).ToArray()))
            .Where(c => c.Sounds.Length > 0).ToArray();
        float pick = Random.value * open.Sum(c => c.Weight);
        foreach (var (weight, sounds) in open)
        {
            if ((pick -= weight) > 0) continue;
            // never the same one twice in a row
            int index = Random.Range(0, sounds.Length);
            if (sounds.Length > 1 && sounds[index] == _last) index = (index + 1) % sounds.Length;
            _last = sounds[index];
            return Play(_last);
        }
        return 0f;
    }

    internal float Play(PhantomSound sound)
    {
        var audio = MonoBehaviourSingleton<BetterAudio>.Instance;
        var bank = Banks[sound.Bank];
        var look = me.LookDirection;
        look.y = 0f;
        BetterSource source = null;
        var at = me.MainParts[BodyPartType.head].Position + Quaternion.Euler(0f, Random.Range(sound.Angle[0], sound.Angle[1]), 0f) * look.normalized * Random.Range(sound.Distance[0], sound.Distance[1]);
        if (sound.Around)
        {
            var options = PlayOptions.Default;
            options.volume = data.Volume;
            options.environment = me.Environment;
            source = audio.PlayAtPoint(at, bank, ref options);
        }
        else
        {
            var clip = bank.PickSingleClip((int)me.Environment);
            if (clip) source = audio.PlayNonspatial(clip, BetterAudio.AudioSourceGroupType.Nonspatial, 0f, data.Volume);
        }
#if TESTING
        Plugin.Logger.LogInfo($"[test] phantom {sound.Bank} {(sound.Around ? $"{Vector3.Distance(at, me.Position):0} m away, {Vector3.SignedAngle(look, at - me.Position, Vector3.up):0} degrees off" : "in the head")}, episode {_episodes}");
#endif
        var playing = source ? source.GetClip(0) : null;
        return playing ? playing.length : 3f;
    }

    // 37 MB, so it's read in the background, once per game start and only for someone who has the modifier
    internal static bool Ready()
    {
        if (Banks.Count > 0) return true;
        if (_broken) return false;
        try
        {
            if (_opening == null)
                _opening = AssetBundle.LoadFromFileAsync(Path.Combine(Path.GetDirectoryName(typeof(Phantoms).Assembly.Location), "sounds", "schizophrenia.bundle"));
            else if (!_bundle && _opening.isDone)
            {
                _bundle = _opening.assetBundle;
                if (!_bundle) throw new FileNotFoundException("sounds/schizophrenia.bundle didn't load");
                _reading = _bundle.LoadAllAssetsAsync();
            }
            else if (_reading is { isDone: true }) Collect();
        }
        catch (Exception e)
        {
            _broken = true;
            Plugin.Logger.LogError($"Schizo stays silent: {e}");
        }
        return Banks.Count > 0;
    }

    // the bundle's one named asset is a class this client doesn't have, the banks behind it load along with it
    private static void Collect()
    {
        foreach (var bank in Resources.FindObjectsOfTypeAll<SoundBank>())
        {
            if (!bank || !bank.name.StartsWith("schizophrenia_", StringComparison.Ordinal)) continue;
            bank.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            Banks[bank.name] = bank;
        }
        _reading = null;
        if (Banks.Count == 0) throw new InvalidDataException("no sounds in schizophrenia.bundle");
        Plugin.Logger.LogInfo($"{Banks.Count} sets of phantom sounds loaded.");
    }
}
