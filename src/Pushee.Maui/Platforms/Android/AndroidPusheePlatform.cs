using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.Gms.Tasks;
using Android.Graphics;
using Android.OS;
using Android.Service.Notification;
using AndroidX.Core.App;
using Firebase.Messaging;
using Microsoft.Maui.ApplicationModel;
using Task = System.Threading.Tasks.Task;

namespace Pushee.Maui
{
    /// <summary>FCM token, POST_NOTIFICATIONS, foreground notifications and taps (intent extras).</summary>
    internal sealed class AndroidPusheePlatform : PusheePlatformBase
    {
        public const string ChannelId = "pushee_default";
        private const string ActionExtra = "pushee_action_id";
        private const string NotifyIdExtra = "pushee_notify_id";

        /// <summary>A remote large icon that takes longer is left out.</summary>
        private static readonly TimeSpan LargeIconTimeout = TimeSpan.FromSeconds(5);
        private static readonly System.Net.Http.HttpClient IconClient = new System.Net.Http.HttpClient { Timeout = LargeIconTimeout };

        public AndroidPusheePlatform()
        {
            Current = this;
            // Create the channel up front: background pushes are shown by FCM, which falls back to its own
            // "fcm_fallback_notification_channel" while pushee_default does not exist yet.
            EnsureChannel(App);
        }

        /// <summary>For <see cref="PusheeFirebaseMessagingService"/>, which Android creates on its own.</summary>
        internal static AndroidPusheePlatform? Current { get; private set; }

        private static Context App => Android.App.Application.Context;

        /// <summary>Activity created or re-launched: a tap on a notification carries its data as extras.</summary>
        public void HandleIntent(Intent? intent)
        {
            Bundle? extras = intent?.Extras;
            if (intent == null || extras == null || !extras.ContainsKey("pushee_id"))
            {
                return;
            }

            var payload = new Dictionary<string, object?>();
            foreach (string key in extras.KeySet() ?? (ICollection<string>)Array.Empty<string>())
            {
                payload[key] = extras.Get(key)?.ToString();
            }

            string? actionId = extras.GetString(ActionExtra);
            int notifyId = extras.GetInt(NotifyIdExtra, 0);
            if (actionId != null && notifyId != 0)
            {
                // An action button does not dismiss its notification by itself.
                NotificationManagerCompat.From(App).Cancel(notifyId);
            }

            // Reported once: a re-created activity sees the same intent again.
            intent.RemoveExtra("pushee_id");
            intent.RemoveExtra(ActionExtra);
            intent.RemoveExtra(NotifyIdExtra);
            Report(true, new NativeNotification { Payload = payload, ActionId = actionId });
        }

        public override Task<DeviceInfo> GetDeviceInfoAsync()
        {
            Java.Util.Locale locale = Java.Util.Locale.Default;
            return Task.FromResult(new DeviceInfo
            {
                Platform = PusheePlatform.Android,
                AppIdentifier = AppInfo.Current.PackageName,
                Timezone = Java.Util.TimeZone.Default.ID,
                Language = Language(locale.Language),
                Country = Country(locale.Country),
                AppVersion = AppInfo.Current.VersionString,
                OsVersion = Microsoft.Maui.Devices.DeviceInfo.Current.VersionString,
                DeviceModel = Microsoft.Maui.Devices.DeviceInfo.Current.Model,
            });
        }

        // ponytail: Android cannot tell "never asked" from "denied"; both report Denied.
        public override Task<PermissionStatus> GetPermissionStatusAsync() =>
            Task.FromResult(NotificationManagerCompat.From(App).AreNotificationsEnabled() ? PermissionStatus.Granted : PermissionStatus.Denied);

        public override async Task<PermissionStatus> RequestPermissionAsync()
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(33))
            {
                await MainThread.InvokeOnMainThreadAsync(() => Permissions.RequestAsync<Permissions.PostNotifications>());
            }

            return await GetPermissionStatusAsync();
        }

        public override async Task<string?> GetPushTokenAsync()
        {
            Java.Lang.Object? result = await Await(FirebaseMessaging.Instance.GetToken());
            return result?.ToString() ?? Token;
        }

        public override async Task DeletePushTokenAsync()
        {
            await Await(FirebaseMessaging.Instance.DeleteToken());
        }

        /// <summary>FCM shows a notification only while the app is in the background; in the foreground the SDK does.</summary>
        internal static void Show(Context context, IDictionary<string, string> data, string? title, string? body)
        {
            var manager = NotificationManagerCompat.From(context);
            if (!manager.AreNotificationsEnabled())
            {
                return;
            }

            EnsureChannel(context);
            int notifyId = System.Environment.TickCount & 0x7fffffff;
            var payload = new Dictionary<string, object?>();
            foreach (KeyValuePair<string, string> pair in data)
            {
                payload[pair.Key] = pair.Value;
            }

            PusheeNotification parsed = PayloadParser.ParseAndroid(payload);
            int smallIcon = context.ApplicationInfo!.Icon;
            var builder = new NotificationCompat.Builder(context, ChannelId)
                .SetSmallIcon(smallIcon)
                .SetContentTitle(title)
                .SetContentText(body)
                .SetAutoCancel(true)
                .SetPriority(NotificationCompat.PriorityHigh)
                .SetContentIntent(TapIntent(context, data, notifyId, null, 0));

            Bitmap? largeIcon = LargeIcon(context, parsed.LargeIcon);
            if (largeIcon != null)
            {
                builder.SetLargeIcon(largeIcon);
            }

            if (parsed.Group != null)
            {
                builder.SetGroup(parsed.Group);
            }

            IReadOnlyList<PusheeAction> actions = parsed.Actions;
            for (int i = 0; i < actions.Count; i++)
            {
                builder.AddAction(0, actions[i].Title, TapIntent(context, data, notifyId, actions[i].Id, i + 1));
            }

            try
            {
                manager.Notify(notifyId, builder.Build());
                if (parsed.Group != null)
                {
                    PostGroupSummary(context, manager, parsed.Group, parsed.GroupSummary, title, smallIcon, notifyId);
                }
            }
            catch (Java.Lang.SecurityException)
            {
                // POST_NOTIFICATIONS revoked between the check and the call.
            }
        }

        /// <summary>
        /// `pushee_large_icon`: a drawable resource name, or an https URL downloaded with a short timeout
        /// (this runs on FCM's worker thread). Any failure means no large icon.
        /// </summary>
        private static Bitmap? LargeIcon(Context context, string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return null;
            }

            try
            {
                if (AndroidNotificationDisplay.IsRemoteLargeIcon(value))
                {
                    byte[] bytes = IconClient.GetByteArrayAsync(value).GetAwaiter().GetResult();
                    return BitmapFactory.DecodeByteArray(bytes, 0, bytes.Length);
                }

                int id = context.Resources?.GetIdentifier(value, "drawable", context.PackageName) ?? 0;
                return id == 0 ? null : BitmapFactory.DecodeResource(context.Resources, id);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Once the group has more than one notification, posts its summary (stable id per group) with
        /// `pushee_group_summary` as the summary text. Needs getActiveNotifications (API 23+).
        /// </summary>
        private static void PostGroupSummary(Context context, NotificationManagerCompat manager, string group, string? summary, string? title, int smallIcon, int notifyId)
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(23))
            {
                return;
            }

            var system = (NotificationManager?)context.GetSystemService(Context.NotificationService);
            StatusBarNotification[]? active = system?.GetActiveNotifications();
            int inGroup = 1; // the one just posted, which may not be listed yet
            foreach (StatusBarNotification sbn in active ?? Array.Empty<StatusBarNotification>())
            {
                Notification? n = sbn.Notification;
                if (n != null && sbn.Id != notifyId && n.Group == group && (n.Flags & NotificationFlags.GroupSummary) == 0)
                {
                    inGroup++;
                }
            }

            if (!AndroidNotificationDisplay.NeedsGroupSummary(inGroup))
            {
                return;
            }

            var style = new NotificationCompat.InboxStyle();
            if (summary != null)
            {
                style.SetSummaryText(summary);
            }

            var builder = new NotificationCompat.Builder(context, ChannelId);
            builder.SetSmallIcon(smallIcon);
            builder.SetContentTitle(title);
            builder.SetContentText(summary ?? title);
            builder.SetStyle(style);
            builder.SetGroup(group);
            builder.SetGroupSummary(true);
            builder.SetAutoCancel(true);
            manager.Notify(AndroidNotificationDisplay.GroupSummaryId(group), builder.Build()!);
        }

        internal static void EnsureChannel(Context context)
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(26))
            {
                return;
            }

            var manager = (NotificationManager?)context.GetSystemService(Context.NotificationService);
            manager?.CreateNotificationChannel(new NotificationChannel(ChannelId, "Notifications", NotificationImportance.High));
        }

        private static PendingIntent? TapIntent(Context context, IDictionary<string, string> data, int notifyId, string? actionId, int index)
        {
            Intent? intent = context.PackageManager?.GetLaunchIntentForPackage(context.PackageName!);
            if (intent == null)
            {
                return null;
            }

            intent.AddFlags(ActivityFlags.SingleTop);
            foreach (KeyValuePair<string, string> pair in data)
            {
                intent.PutExtra(pair.Key, pair.Value);
            }

            intent.PutExtra(NotifyIdExtra, notifyId);
            if (actionId != null)
            {
                intent.PutExtra(ActionExtra, actionId);
            }

            PendingIntentFlags flags = PendingIntentFlags.UpdateCurrent;
            if (OperatingSystem.IsAndroidVersionAtLeast(23))
            {
                flags |= PendingIntentFlags.Immutable;
            }

            // ponytail: request codes may collide after 2^31 / 8 notifications; harmless (an older tap gets newer extras).
            return PendingIntent.GetActivity(context, unchecked(notifyId * 8 + index), intent, flags);
        }

        private static Task<Java.Lang.Object?> Await(Android.Gms.Tasks.Task task)
        {
            var listener = new CompletionListener();
            task.AddOnCompleteListener(listener);
            return listener.Completion.Task;
        }

        private sealed class CompletionListener : Java.Lang.Object, IOnCompleteListener
        {
            public TaskCompletionSource<Java.Lang.Object?> Completion { get; } =
                new TaskCompletionSource<Java.Lang.Object?>(TaskCreationOptions.RunContinuationsAsynchronously);

            public void OnComplete(Android.Gms.Tasks.Task task)
            {
                if (task.IsSuccessful)
                {
                    Completion.TrySetResult(task.Result);
                }
                else
                {
                    Completion.TrySetException((Exception?)task.Exception ?? new InvalidOperationException("Firebase task failed."));
                }
            }
        }
    }
}
