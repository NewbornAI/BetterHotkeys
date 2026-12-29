// The in-game chat, for the tests: the HUD's chat view-model, noted as the game updates it. A skirmish has no chat
// (no lobby), so a test switches the capability on; the chat box then opens and closes as in multiplayer.
using System;
using HarmonyLib;
using KingArt.UI.ViewModels;

namespace BetterHotkeys.Tests;

public static class ChatProbe
{
    internal static InGameChatViewModel Chat;

    public static bool Ready => Chat != null && !Chat.WasCollected;

    public static void AllowInSkirmish()
    {
        Chat._hasChatCapability = true;
        Chat.HasChatCapability = true;
        Chat.ChatModuleActive = true;
        Chat.InputService.PushLayer(Chat._inputLayerGeneralUI); // Enter / Escape, which the game's Prepare skips without the capability
    }

    public static string Describe()
    {
        if (!Ready) return "no chat";
        var focus = "none";
        try { var g = UnityEngine.EventSystems.EventSystem.current?.currentSelectedGameObject; if (g != null) focus = g.name; } catch { /* gone */ }
        return $"chat {(Chat.ChatOpen ? "open" : "closed")}, box {(Chat.ChatBoxSelect ? "selected" : "not selected")}, " +
               $"layer {(Chat._addedInputLayer ? "on" : "off")}, capability {Chat.HasChatCapability}, focus {focus}, text '{Chat.MessageInput}'";
    }
}

[HarmonyPatch(typeof(InGameChatViewModel), nameof(InGameChatViewModel.Update))]
internal static class Patch_ChatUpdate
{
    private static string _last;
    static void Postfix(InGameChatViewModel __instance)
    {
        ChatProbe.Chat = __instance;
        var now = ChatProbe.Describe();
        if (now != _last) { _last = now; TestPlugin.L.LogInfo($"Chat: {now}"); }
    }
}
