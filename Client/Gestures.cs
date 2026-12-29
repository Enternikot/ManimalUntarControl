using EFT;
using UnityEngine;

namespace UntarControl.Client;

// hands say it too: a fist with a warning, and santa's wave for come here
internal static class Gestures
{
    internal const EInteraction Stop = EInteraction.HoldGesture, ComeHere = EInteraction.ComeWithMeGesture;

    internal static bool Faces(BotOwner soldier, Player player)
    {
        var way = player.Position - soldier.Position;
        var look = soldier.GetPlayer.LookDirection;
        way.y = look.y = 0f;
        return Vector3.Angle(look, way) < 35f;
    }

    internal static void Show(BotOwner soldier, EInteraction gesture)
    {
        soldier.GetPlayer.MovementContext.SetInteractInHands(gesture);
#if TESTING
        Plugin.Logger.LogInfo($"[test] #{soldier.Id} shows {gesture}");
#endif
    }
}
