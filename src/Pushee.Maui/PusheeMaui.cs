using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui.Hosting;
using Microsoft.Maui.LifecycleEvents;

namespace Pushee.Maui
{
    /// <summary>
    /// Entry point: <c>builder.UsePushee(o =&gt; o.AppKey = "pk_...")</c> in <c>MauiProgram</c>, then
    /// <see cref="Client"/> (or inject <see cref="PusheeClient"/>) anywhere.
    /// </summary>
    public static class PusheeMaui
    {
        private static PusheeClient? s_client;
        private static Task? s_init;
#if IOS
        private static IosPusheePlatform? s_platform;
#elif ANDROID
        private static AndroidPusheePlatform? s_platform;
#endif

        /// <summary>The client. Throws until <see cref="UsePushee"/> ran.</summary>
        public static PusheeClient Client =>
            s_client ?? throw new PusheeException(PusheeErrorCode.NotInitialized, "Call builder.UsePushee(...) in MauiProgram.CreateMauiApp first.");

        /// <summary>
        /// The client's <c>InitAsync</c>, started when the app launches (null before that). Await it to
        /// see a configuration error such as a missing app key.
        /// </summary>
        public static Task? Initialization => s_init;

        public static MauiAppBuilder UsePushee(this MauiAppBuilder builder, Action<PusheeOptions> configure)
        {
            if (builder == null)
            {
                throw new ArgumentNullException(nameof(builder));
            }

            var options = new PusheeOptions();
            configure(options);
#if IOS
            var platform = new IosPusheePlatform();
#elif ANDROID
            var platform = new AndroidPusheePlatform();
#endif
            s_platform = platform;
            s_client = new PusheeClient(platform, new MauiSecureStore());
            builder.Services.AddSingleton(s_client);

            builder.ConfigureLifecycleEvents(events =>
            {
#if IOS
                events.AddiOS(ios => ios
                    .FinishedLaunching((app, launchOptions) =>
                    {
                        platform.Launched(app);
                        Start(options);
                        return true;
                    })
                    .OnActivated(app => platform.RaiseForegrounded()));
#elif ANDROID
                events.AddAndroid(android => android
                    .OnCreate((activity, state) =>
                    {
                        platform.HandleIntent(activity.Intent);
                        Start(options);
                    })
                    .OnNewIntent((activity, intent) => platform.HandleIntent(intent))
                    .OnResume(activity => platform.RaiseForegrounded()));
#endif
            });
            return builder;
        }

#if IOS
        /// <summary>Forward from your AppDelegate's <c>application:didRegisterForRemoteNotificationsWithDeviceToken:</c> export.</summary>
        public static void DidRegisterForRemoteNotifications(Foundation.NSData deviceToken) => s_platform?.TokenReceived(deviceToken);

        /// <summary>
        /// Forward from your AppDelegate's <c>application:didReceiveRemoteNotification:fetchCompletionHandler:</c>
        /// export so silent (background) pushes reach the received listener (needs the
        /// <c>remote-notification</c> background mode). Calls <paramref name="completionHandler"/>.
        /// </summary>
        public static void DidReceiveRemoteNotification(Foundation.NSDictionary userInfo, Action<UIKit.UIBackgroundFetchResult> completionHandler)
        {
            if (s_platform == null)
            {
                completionHandler?.Invoke(UIKit.UIBackgroundFetchResult.NoData);
                return;
            }

            s_platform.RemoteNotificationReceived(userInfo, completionHandler);
        }

        /// <summary>Forward from your AppDelegate's <c>application:didFailToRegisterForRemoteNotificationsWithError:</c> export.</summary>
        public static void DidFailToRegisterForRemoteNotifications(Foundation.NSError error) =>
            Debug.WriteLine("[Pushee] APNs registration failed: " + error.LocalizedDescription);
#endif

        private static void Start(PusheeOptions options)
        {
            if (s_init != null || s_client == null)
            {
                return;
            }

            s_init = s_client.InitAsync(options);
            s_init.ContinueWith(
                t => Debug.WriteLine("[Pushee] InitAsync failed: " + t.Exception?.GetBaseException().Message),
                TaskContinuationOptions.OnlyOnFaulted);
        }
    }
}
