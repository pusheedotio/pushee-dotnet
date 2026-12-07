using System;
using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

namespace Pushee.Tests
{
    /// <summary>
    /// Source-level checks of the Pushee.Maui platform layer (it needs the MAUI workload and a device to
    /// run): launch URL opening, silent pushes and the Android large icon / group.
    /// </summary>
    public class MauiPlatformSourceTests
    {
        [Fact]
        public void BothPlatformsOpenLaunchUrlsThroughTheMauiLauncherOnTheMainThread()
        {
            string source = Read("PusheePlatformBase.cs");
            Assert.Contains("IPusheePlatform, ILaunchUrlOpener", source);
            Assert.Contains("MainThread.BeginInvokeOnMainThread", source);
            Assert.Contains("Launcher.Default.OpenAsync(url)", source);
        }

        [Fact]
        public void TheFirebaseServiceShowsNothingForASilentPushButReportsIt()
        {
            string source = Read("Platforms", "Android", "PusheeFirebaseMessagingService.cs");
            Assert.Contains("data.TryGetValue(\"pushee_silent\", out string? flag) && flag == \"true\"", source);
            Assert.Contains("if (notification != null && !silent)", source);
            Assert.True(
                source.IndexOf("Report(false", StringComparison.Ordinal) > source.IndexOf("!silent", StringComparison.Ordinal),
                "every Pushee push, silent ones included, is reported to the received listener");
        }

        [Fact]
        public void TheAndroidNotificationGetsTheLargeIconTheGroupAndASummary()
        {
            string source = Read("Platforms", "Android", "AndroidPusheePlatform.cs");
            Assert.Contains("builder.SetLargeIcon(largeIcon)", source);
            Assert.Contains("AndroidNotificationDisplay.IsRemoteLargeIcon(value)", source);
            Assert.Contains("GetIdentifier(value, \"drawable\", context.PackageName)", source);
            Assert.Contains("Timeout = LargeIconTimeout", source);
            Assert.Contains("builder.SetGroup(parsed.Group)", source);
            Assert.Contains("GetActiveNotifications()", source);
            Assert.Contains("IsAndroidVersionAtLeast(23)", source);
            Assert.Contains("builder.SetGroupSummary(true)", source);
            Assert.Contains("style.SetSummaryText(summary)", source);
            Assert.Contains("AndroidNotificationDisplay.GroupSummaryId(group)", source);
        }

        [Fact]
        public void IosRoutesSilentRemoteNotificationsToTheReceivedListenerAndCompletes()
        {
            string platform = Read("Platforms", "iOS", "IosPusheePlatform.cs");
            Assert.Contains("PayloadParser.ParseIos(payload).Silent", platform);
            Assert.Contains("completionHandler?.Invoke(silent ? UIBackgroundFetchResult.NewData : UIBackgroundFetchResult.NoData)", platform);

            string entry = Read("PusheeMaui.cs");
            Assert.Contains("public static void DidReceiveRemoteNotification(Foundation.NSDictionary userInfo, Action<UIKit.UIBackgroundFetchResult> completionHandler)", entry);
        }

        private static string Read(params string[] parts)
        {
            string root = Path.GetFullPath(Path.Combine(SourceDirectory(), "..", "..", "src", "Pushee.Maui"));
            return File.ReadAllText(Path.Combine(root, Path.Combine(parts)));
        }

        private static string SourceDirectory([CallerFilePath] string path = "")
        {
            return Path.GetDirectoryName(path)!;
        }
    }
}
