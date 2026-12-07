using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Foundation;
using ObjCRuntime;
using UIKit;
using UserNotifications;

namespace Pushee.Maui
{
    /// <summary>APNs token, UNUserNotificationCenter permission and delegate, device facts.</summary>
    internal sealed class IosPusheePlatform : PusheePlatformBase
    {
        private const string DefaultAction = "com.apple.UNNotificationDefaultActionIdentifier";
        private const string DismissAction = "com.apple.UNNotificationDismissActionIdentifier";

        private NotificationDelegate? _delegate;

        /// <summary>FinishedLaunching: the delegate must be set before it returns to see a cold-start tap.</summary>
        public void Launched(UIApplication app)
        {
            _delegate = new NotificationDelegate(this);
            UNUserNotificationCenter.Current.Delegate = _delegate;
            app.RegisterForRemoteNotifications();
        }

        public void TokenReceived(NSData deviceToken)
        {
            byte[] bytes = deviceToken.ToArray();
            var hex = new StringBuilder(bytes.Length * 2);
            foreach (byte b in bytes)
            {
                hex.Append(b.ToString("x2"));
            }

            RaiseToken(hex.ToString());
        }

        /// <summary>
        /// application:didReceiveRemoteNotification:fetchCompletionHandler:. A silent (background) push
        /// (`aps` with only `content-available: 1`) goes to the received listener; a visible push is
        /// reported by the notification center delegate instead, so it is not reported twice here.
        /// </summary>
        public void RemoteNotificationReceived(NSDictionary userInfo, Action<UIBackgroundFetchResult>? completionHandler)
        {
            Dictionary<string, object?> payload = ToDictionary(userInfo);
            bool silent = PayloadParser.ParseIos(payload).Silent;
            if (silent)
            {
                Report(false, new NativeNotification { Payload = payload });
            }

            completionHandler?.Invoke(silent ? UIBackgroundFetchResult.NewData : UIBackgroundFetchResult.NoData);
        }

        public override Task<DeviceInfo> GetDeviceInfoAsync()
        {
            NSLocale locale = NSLocale.CurrentLocale;
            return Task.FromResult(new DeviceInfo
            {
                Platform = PusheePlatform.Ios,
                AppIdentifier = Microsoft.Maui.ApplicationModel.AppInfo.Current.PackageName,
                Timezone = NSTimeZone.LocalTimeZone.Name,
                Language = Language(locale.LanguageCode),
                Country = Country(locale.CountryCode),
                ApnsEnvironment = ApnsEnvironment(),
                AppVersion = Microsoft.Maui.ApplicationModel.AppInfo.Current.VersionString,
                OsVersion = Microsoft.Maui.Devices.DeviceInfo.Current.VersionString,
                DeviceModel = Microsoft.Maui.Devices.DeviceInfo.Current.Model,
            });
        }

        public override async Task<PermissionStatus> GetPermissionStatusAsync()
        {
            UNNotificationSettings settings = await UNUserNotificationCenter.Current.GetNotificationSettingsAsync();
            switch (settings.AuthorizationStatus)
            {
                case UNAuthorizationStatus.Authorized:
                    return PermissionStatus.Granted;
                case UNAuthorizationStatus.Provisional:
                    return PermissionStatus.Provisional;
                case UNAuthorizationStatus.Ephemeral:
                    return PermissionStatus.Ephemeral;
                case UNAuthorizationStatus.Denied:
                    return PermissionStatus.Denied;
                default:
                    return PermissionStatus.NotDetermined;
            }
        }

        public override async Task<PermissionStatus> RequestPermissionAsync()
        {
            await UNUserNotificationCenter.Current.RequestAuthorizationAsync(
                UNAuthorizationOptions.Alert | UNAuthorizationOptions.Sound | UNAuthorizationOptions.Badge);
            return await GetPermissionStatusAsync();
        }

        /// <summary>Null until didRegisterForRemoteNotifications arrived; the token then comes as PushTokenChanged.</summary>
        public override Task<string?> GetPushTokenAsync() => Task.FromResult(Token);

        public override Task DeletePushTokenAsync() => Task.CompletedTask;

        /// <summary>
        /// "sandbox" for a development provisioning profile or the simulator, null (production) for an
        /// App Store / TestFlight build, which has no embedded.mobileprovision.
        /// </summary>
        private static string? ApnsEnvironment()
        {
            if (Runtime.Arch == Arch.SIMULATOR)
            {
                return "sandbox";
            }

            try
            {
                string? path = NSBundle.MainBundle.PathForResource("embedded", "mobileprovision");
                if (path == null)
                {
                    return null;
                }

                // The profile is a CMS envelope around a plain XML plist; Latin-1 keeps every byte.
                string text = File.ReadAllText(path, Encoding.Latin1);
                int key = text.IndexOf("<key>aps-environment</key>", StringComparison.Ordinal);
                if (key < 0)
                {
                    return null;
                }

                int start = text.IndexOf("<string>", key, StringComparison.Ordinal);
                int end = start < 0 ? -1 : text.IndexOf("</string>", start, StringComparison.Ordinal);
                if (end < 0)
                {
                    return null;
                }

                string value = text.Substring(start + 8, end - start - 8).Trim();
                return value == "development" ? "sandbox" : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static NativeNotification ToNative(UNNotificationContent content, string? actionId) => new NativeNotification
        {
            Payload = ToDictionary(content.UserInfo),
            Title = content.Title,
            Body = content.Body,
            ActionId = actionId,
        };

        private static Dictionary<string, object?> ToDictionary(NSDictionary? dictionary)
        {
            var map = new Dictionary<string, object?>();
            if (dictionary == null)
            {
                return map;
            }

            foreach (KeyValuePair<NSObject, NSObject> pair in dictionary)
            {
                map[pair.Key.ToString()] = ToValue(pair.Value);
            }

            return map;
        }

        private static object? ToValue(NSObject? value)
        {
            switch (value)
            {
                case null:
                case NSNull _:
                    return null;
                case NSString s:
                    return s.ToString();
                case NSNumber n:
                    double d = n.DoubleValue;
                    return Math.Floor(d) == d && Math.Abs(d) < 1e15 ? (object)n.Int64Value : d;
                case NSDictionary dict:
                    return ToDictionary(dict);
                case NSArray array:
                    var list = new List<object?>();
                    for (nuint i = 0; i < array.Count; i++)
                    {
                        list.Add(ToValue(array.GetItem<NSObject>(i)));
                    }

                    return list;
                default:
                    return value.ToString();
            }
        }

        private sealed class NotificationDelegate : UNUserNotificationCenterDelegate
        {
            private readonly IosPusheePlatform _platform;

            public NotificationDelegate(IosPusheePlatform platform)
            {
                _platform = platform;
            }

            public override void WillPresentNotification(UNUserNotificationCenter center, UNNotification notification, Action<UNNotificationPresentationOptions> completionHandler)
            {
                _platform.Report(false, ToNative(notification.Request.Content, null));
                completionHandler(OperatingSystem.IsIOSVersionAtLeast(14)
                    ? UNNotificationPresentationOptions.Banner | UNNotificationPresentationOptions.List | UNNotificationPresentationOptions.Sound | UNNotificationPresentationOptions.Badge
                    : UNNotificationPresentationOptions.Alert | UNNotificationPresentationOptions.Sound | UNNotificationPresentationOptions.Badge);
            }

            public override void DidReceiveNotificationResponse(UNUserNotificationCenter center, UNNotificationResponse response, Action completionHandler)
            {
                string action = response.ActionIdentifier;
                if (action != DismissAction)
                {
                    _platform.Report(true, ToNative(response.Notification.Request.Content, action == DefaultAction ? null : action));
                }

                completionHandler();
            }
        }
    }
}
