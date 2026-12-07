using System.Collections.Generic;
using Android.App;
using Firebase.Messaging;

namespace Pushee.Maui
{
    /// <summary>
    /// Receives FCM tokens and pushes while the app runs. Background pushes with a notification block are
    /// shown by FCM itself; their tap arrives as launch-intent extras (see AndroidPusheePlatform.HandleIntent).
    /// Data-only (silent) pushes always arrive here, in the foreground and the background.
    /// </summary>
    [Service(Exported = false)]
    [IntentFilter(new[] { "com.google.firebase.MESSAGING_EVENT" })]
    public sealed class PusheeFirebaseMessagingService : FirebaseMessagingService
    {
        public override void OnNewToken(string token)
        {
            AndroidPusheePlatform.Current?.RaiseToken(token);
        }

        public override void OnMessageReceived(RemoteMessage message)
        {
            IDictionary<string, string> data = message.Data;
            if (!data.ContainsKey("pushee_id"))
            {
                return; // Not a Pushee push.
            }

            RemoteMessage.Notification? notification = message.GetNotification();
            string? title = notification?.Title;
            string? body = notification?.Body;
            // A silent push is data-only (no notification block, `pushee_silent: "true"`): nothing is
            // shown, but it is reported to the received listener below with Silent = true.
            bool silent = data.TryGetValue("pushee_silent", out string? flag) && flag == "true";
            if (notification != null && !silent)
            {
                AndroidPusheePlatform.Show(this, data, title, body);
            }

            var payload = new Dictionary<string, object?>();
            foreach (KeyValuePair<string, string> pair in data)
            {
                payload[pair.Key] = pair.Value;
            }

            AndroidPusheePlatform.Current?.Report(false, new NativeNotification { Payload = payload, Title = title, Body = body });
        }
    }
}
