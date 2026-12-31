using System;
using System.Collections.Generic;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Messaging;
using Il2CppScheduleOne.PlayerScripts;
using Il2CppScheduleOne.UI.Phone.Messages;
using UnityEngine;
using UnityEngine.Events;

namespace S1CoopTalk
{
    /// <summary>One button in the list of conversations that marks everything read, here and on the others' phones.</summary>
    internal static class ReadAll
    {
        private const string Told = "replies.read";
        private const float Right = -25f, Top = -65f, Tall = 42f, Widest = 260f;

        private static UnityAction _onPress;
        private static GameButton _button;

        public static void Install() => Mail.On(Told, (from, body) =>
        {
            if (Clear() > 0)
                Feed.System(Text.Pick($"{Ui.Name(from)} marked your messages as read", $"{Ui.Name(from)} marcou as mensagens como lidas"));
        });

        public static void Reset() => _button = null;

        /// <param name="app">The messages app while its list is in front of the player, otherwise null.</param>
        public static void Tick(MessagesApp app)
        {
            if (app == null || app.homePage == null || !app.homePage.activeInHierarchy)
            {
                if (_button != null && _button.Exists && Peers.Others().Count == 0)
                    _button.Visible = false;
                return;
            }
            bool any = Unread(app).Count > 0;
            if (_button == null || !_button.Exists)
            {
                if (!any || app.CounterofferInterface == null || app.CounterofferInterface.ConfirmButton == null)
                    return;
                _onPress ??= new Action(Press);
                _button = new GameButton(app.CounterofferInterface.ConfirmButton.gameObject, app.homePage.transform, "S1 Read All", _onPress) { TextSize = 20f };
                _button.Rect.At(1f, 1f, Right, Top);
                _button.Rect.pivot = new Vector2(1f, 0.5f);
                _button.Rect.sizeDelta = new Vector2(Widest, Tall);
            }
            _button.Visible = any;
            if (!any)
                return;
            _button.Set(Text.Pick("Mark all as read", "Marcar tudo como lido"), Widest);
            _button.Join(app.mainMessagesUIPanel);
        }

        // An offer that waits for an answer stays marked.
        private static List<MSGConversation> Unread(MessagesApp app)
        {
            var list = new List<MSGConversation>();
            for (int i = 0; i < app.unreadConversations.Count; i++)
            {
                MSGConversation c = app.unreadConversations[i];
                if (c != null && c.uiCreated && !Replies.HasOffer(c))
                    list.Add(c);
            }
            return list;
        }

        private static int Clear()
        {
            MessagesApp app = PlayerSingleton<MessagesApp>.Instance;
            if (app == null)
                return 0;
            List<MSGConversation> unread = Unread(app);
            foreach (MSGConversation c in unread)
                c.SetRead(true);
            return unread.Count;
        }

        private static void Press()
        {
            Clear();
            foreach (Player p in Peers.Others())
                if (Peers.Ready(p.PlayerName))
                    Mail.Send(p.PlayerName, Told, "", giveUpAfter: 60f);
        }
    }
}
