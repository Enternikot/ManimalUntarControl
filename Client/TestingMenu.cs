#if TESTING
using System;
using System.IO;
using System.Linq;
using EFT.UI;
using EFT.UI.Screens;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;

namespace UntarControl.Client;

// only in test builds: presses menu buttons by name, so a test runs without the mouse
public sealed class MenuTest(IntPtr pointer) : MonoBehaviour(pointer)
{
    private static readonly string CommandFile = Environment.GetEnvironmentVariable("UNTAR_TEST") + ".menu";

    private void Update()
    {
        Application.runInBackground = true;
        if (!File.Exists(CommandFile)) return;
        var lines = File.ReadAllLines(CommandFile);
        File.Delete(CommandFile);
        foreach (string line in lines)
            try { Run(line.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries)); }
            catch (Exception e) { Plugin.Logger.LogError($"[menu] {line}: {e.Message}"); }
    }

    private static void Run(string[] a)
    {
        if (a.Length == 0) return;
        string what = a.Length > 1 ? a[1] : "";
        // what the season card's info button does, it doesn't listen to a plain click
        if (a[0] == "intro")
        {
            var data = what == "leagues" ? EFTHardSettings.Instance.SeasonsLeaguesCarouselData : EFTHardSettings.Instance.SeasonsIntroCarouselData;
            new SeasonsIntroScreen.SeasonsIntroScreenController(data.Pages).ShowScreen(EScreenState.Queued);
            return;
        }
        var found = FindObjectsOfType<MonoBehaviour>()
            .Where(b => b && b.isActiveAndEnabled && b.TryCast<IPointerClickHandler>() != null)
            .Select(b => (Behaviour: b, Path: PathOf(b.transform), Text: b.GetComponentInChildren<TMP_Text>()?.text?.Replace('\n', ' ') ?? ""))
            .Where(b => (b.Path + " '" + b.Text + "'").Contains(what, StringComparison.OrdinalIgnoreCase))
            .GroupBy(b => b.Behaviour.gameObject.GetInstanceID()).Select(g => g.First()).ToArray();
        if (a[0] == "ui")
        {
            foreach (var b in found) Plugin.Logger.LogInfo($"[menu] {b.Path} '{b.Text}' {b.Behaviour.GetIl2CppType().Name}");
            Plugin.Logger.LogInfo($"[menu] {found.Length} things to press");
        }
        else if (a[0] == "press")
        {
            if (found.Length == 0) { Plugin.Logger.LogInfo($"[menu] nothing called {what}"); return; }
            var data = new PointerEventData(EventSystem.current) { button = PointerEventData.InputButton.Left };
            bool done = ExecuteEvents.Execute(found[0].Behaviour.gameObject, data, ExecuteEvents.pointerClickHandler);
            Plugin.Logger.LogInfo($"[menu] pressed {found[0].Path} '{found[0].Text}' {done}, {found.Length} matched");
        }
    }

    private static string PathOf(Transform at)
    {
        string path = at.name;
        for (int i = 0; i < 4 && at.parent; i++) path = (at = at.parent).name + "/" + path;
        return path;
    }
}
#endif
