using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Pushee.Tests.Support;
using Xunit;

namespace Pushee.Tests
{
    /// <summary>Push options in the payload (contract): launch URL, silent push, Android display data.</summary>
    public class PayloadOptionsTests
    {
        private static Dictionary<string, object?> IosPayload(string? url = null)
        {
            var pushee = new Dictionary<string, object?> { ["id"] = "n1" };
            if (url != null)
            {
                pushee["url"] = url;
            }

            return new Dictionary<string, object?>
            {
                ["aps"] = new Dictionary<string, object?> { ["alert"] = new Dictionary<string, object?> { ["title"] = "T", ["body"] = "B" } },
                ["pushee"] = pushee,
                ["order_id"] = "1042",
            };
        }

        private static Dictionary<string, object?> AndroidPayload(string? url = null)
        {
            var data = new Dictionary<string, object?> { ["pushee_id"] = "n1", ["order_id"] = "1042" };
            if (url != null)
            {
                data["pushee_url"] = url;
            }

            return data;
        }

        [Fact]
        public void ParsesTheIosLaunchUrlAndKeepsItOutOfTheData()
        {
            PusheeNotification n = PayloadParser.ParseIos(IosPayload("https://acme.example/orders/1042"));
            Assert.Equal("https://acme.example/orders/1042", n.LaunchUrl);
            Assert.False(n.Silent);
            Assert.Equal(new[] { "order_id" }, new List<string>(n.Data.Keys).ToArray());
        }

        [Fact]
        public void ParsesTheAndroidLaunchUrlAndDoesNotStripItFromTheData()
        {
            PusheeNotification n = PayloadParser.ParseAndroid(AndroidPayload("acme://orders/1042"));
            Assert.Equal("acme://orders/1042", n.LaunchUrl);
            Assert.Equal("acme://orders/1042", n.Data["pushee_url"]);
            Assert.Equal("1042", n.Data["order_id"]);
            Assert.False(n.Data.ContainsKey("pushee_id"));
        }

        [Fact]
        public void NoLaunchUrlIsNull()
        {
            Assert.Null(PayloadParser.ParseIos(IosPayload()).LaunchUrl);
            Assert.Null(PayloadParser.ParseAndroid(AndroidPayload()).LaunchUrl);
            Assert.Null(PayloadParser.ParseAndroid(AndroidPayload("")).LaunchUrl);
        }

        [Fact]
        public void RecognisesAnIosSilentPush()
        {
            var silent = new Dictionary<string, object?>
            {
                ["aps"] = new Dictionary<string, object?> { ["content-available"] = 1L },
                ["pushee"] = new Dictionary<string, object?> { ["id"] = "n1" },
                ["sync"] = "inbox",
            };
            PusheeNotification n = PayloadParser.ParseIos(silent);
            Assert.True(n.Silent);
            Assert.Equal("n1", n.NotificationId);
            Assert.Equal("inbox", n.Data["sync"]);

            ((Dictionary<string, object?>)silent["aps"]!)["badge"] = 3L;
            Assert.True(PayloadParser.ParseIos(silent).Silent);
            ((Dictionary<string, object?>)silent["aps"]!)["content-available"] = "1";
            Assert.True(PayloadParser.ParseIos(silent).Silent);
            ((Dictionary<string, object?>)silent["aps"]!)["content-available"] = true;
            Assert.True(PayloadParser.ParseIos(silent).Silent);
        }

        [Fact]
        public void AnIosPushWithAnAlertOrSoundOrWithoutContentAvailableIsNotSilent()
        {
            var withAlert = new Dictionary<string, object?> { ["content-available"] = 1L, ["alert"] = "Hi" };
            Assert.False(PayloadParser.IsSilentIos(withAlert));
            Assert.False(PayloadParser.IsSilentIos(new Dictionary<string, object?> { ["content-available"] = 1L, ["sound"] = "default" }));
            Assert.False(PayloadParser.IsSilentIos(new Dictionary<string, object?> { ["badge"] = 1L }));
            Assert.False(PayloadParser.IsSilentIos(new Dictionary<string, object?> { ["content-available"] = 0L }));
            Assert.False(PayloadParser.ParseIos(Contract.Example("payload-ios")).Silent);
        }

        [Fact]
        public void RecognisesAnAndroidSilentPush()
        {
            Dictionary<string, object?> data = AndroidPayload();
            data["pushee_silent"] = "true";
            PusheeNotification n = PayloadParser.ParseAndroid(data);
            Assert.True(n.Silent);
            Assert.False(n.Data.ContainsKey("pushee_silent"));
            Assert.False(PayloadParser.ParseAndroid(AndroidPayload()).Silent);
            data["pushee_silent"] = "false";
            Assert.False(PayloadParser.ParseAndroid(data).Silent);
        }

        [Fact]
        public void ParsesTheAndroidDisplayDataAndKeepsItOutOfTheData()
        {
            Dictionary<string, object?> data = AndroidPayload();
            data["pushee_large_icon"] = "https://cdn.acme.example/avatar.png";
            data["pushee_group"] = "orders";
            data["pushee_group_summary"] = "3 new orders";
            PusheeNotification n = PayloadParser.ParseAndroid(data);
            Assert.Equal("https://cdn.acme.example/avatar.png", n.LargeIcon);
            Assert.Equal("orders", n.Group);
            Assert.Equal("3 new orders", n.GroupSummary);
            Assert.Equal(new[] { "order_id" }, new List<string>(n.Data.Keys).ToArray());

            PusheeNotification plain = PayloadParser.ParseAndroid(AndroidPayload());
            Assert.Null(plain.LargeIcon);
            Assert.Null(plain.Group);
            Assert.Null(plain.GroupSummary);
        }

        [Theory]
        [InlineData("https://acme.example/orders/1042")]
        [InlineData("http://acme.example")]
        [InlineData("  https://acme.example/a?b=c#d  ")]
        [InlineData("acme://orders/1042")]
        [InlineData("acme:orders")]
        [InlineData("mailto:support@acme.example")]
        [InlineData("tel:+4930123456")]
        [InlineData("com.acme.app://open")]
        public void TheFilterAcceptsWebLinksAndDeepLinks(string url)
        {
            Uri? uri = LaunchUrlFilter.Safe(url);
            Assert.NotNull(uri);
            Assert.Equal(url.Trim(), uri!.OriginalString);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("javascript:alert(1)")]
        [InlineData("JavaScript:alert(1)")]
        [InlineData(" javascript:alert(1)")]
        [InlineData("java\tscript:alert(1)")]
        [InlineData("vbscript:msgbox(1)")]
        [InlineData("data:text/html;base64,PHNjcmlwdD4=")]
        [InlineData("file:///etc/passwd")]
        [InlineData("FILE:///etc/passwd")]
        [InlineData("content://com.acme.provider/secret")]
        [InlineData("about:blank")]
        [InlineData("blob:https://acme.example/uuid")]
        [InlineData("/orders/1042")]
        [InlineData("acme.example/orders")]
        [InlineData("not a url")]
        [InlineData("https://user:pass@acme.example/")]
        [InlineData("https:///nohost")]
        [InlineData("1acme://x")]
        [InlineData("https://acme.example/a\nb")]
        public void TheFilterRefusesUnsafeOrMalformedUrls(string? url)
        {
            Assert.Null(LaunchUrlFilter.Safe(url));
        }

        [Fact]
        public void OpenLaunchUrlIsOnByDefault()
        {
            Assert.True(new PusheeOptions().OpenLaunchUrl);
        }

        [Fact]
        public async Task OpensTheLaunchUrlOnATapOfTheNotificationAndStillReportsClicked()
        {
            Rig r = Rig.Create();
            await r.InitAsync();
            var opened = new List<PusheeNotificationOpenedEvent>();
            r.Client.AddNotificationOpenedListener(opened.Add);
            r.Platform.EmitOpened(IosPayload("https://acme.example/orders/1042"));
            await r.SettleAsync();

            Uri url = Assert.Single(r.Platform.OpenedUrls);
            Assert.Equal("https://acme.example/orders/1042", url.OriginalString);
            Assert.Equal("https://acme.example/orders/1042", Assert.Single(opened).Notification.LaunchUrl);
            RecordedRequest evt = Assert.Single(r.Server.Of("/api/v1/sdk/events"));
            JsonAssert.Equal(
                new Dictionary<string, object?> { ["subscriber"] = r.Server.SubscriberId, ["notification"] = "n1", ["type"] = "clicked" },
                evt.Body);
        }

        [Fact]
        public async Task OpensAnAndroidDeepLink()
        {
            Rig r = Rig.Create(PusheePlatform.Android);
            await r.InitAsync();
            r.Platform.EmitOpened(AndroidPayload("acme://orders/1042"));
            await r.SettleAsync();
            Assert.Equal("acme://orders/1042", Assert.Single(r.Platform.OpenedUrls).OriginalString);
        }

        [Fact]
        public async Task DoesNotOpenTheLaunchUrlForAnActionButton()
        {
            Rig r = Rig.Create();
            await r.InitAsync();
            r.Platform.EmitOpened(IosPayload("https://acme.example/orders/1042"), actionId: "track");
            await r.SettleAsync();
            Assert.Empty(r.Platform.OpenedUrls);
            Assert.Single(r.Server.Of("/api/v1/sdk/events"));
        }

        [Fact]
        public async Task DoesNotOpenTheLaunchUrlWhenTheAppOptedOut()
        {
            Rig r = Rig.Create();
            await r.InitAsync(o => o.OpenLaunchUrl = false);
            var opened = new List<PusheeNotificationOpenedEvent>();
            r.Client.AddNotificationOpenedListener(opened.Add);
            r.Platform.EmitOpened(IosPayload("https://acme.example/orders/1042"));
            await r.SettleAsync();
            Assert.Empty(r.Platform.OpenedUrls);
            Assert.Equal("https://acme.example/orders/1042", Assert.Single(opened).Notification.LaunchUrl);
            Assert.Single(r.Server.Of("/api/v1/sdk/events"));
        }

        [Fact]
        public async Task RefusesAnUnsafeLaunchUrlLogsWithoutTheUrlAndStillReportsClicked()
        {
            Rig r = Rig.Create();
            await r.InitAsync();
            r.Platform.EmitOpened(IosPayload("javascript:alert(document.cookie)"));
            await r.SettleAsync();
            Assert.Empty(r.Platform.OpenedUrls);
            Assert.Contains(r.Logs.Lines, l => l.Level == PusheeLogLevel.Warn && l.Message.Contains("launch URL"));
            Assert.DoesNotContain(r.Logs.Lines, l => l.Message.Contains("javascript"));
            Assert.Single(r.Server.Of("/api/v1/sdk/events"));
        }

        [Fact]
        public async Task OpensTheLaunchUrlOfATapThatLaunchedTheApp()
        {
            var platform = new FakePlatform(PusheePlatform.Ios);
            platform.Pending.Add(new BufferedNotification { Opened = true, Notification = new NativeNotification { Payload = IosPayload("acme://orders/1042") } });
            Rig r = Rig.Create(fakePlatform: platform);
            await r.InitAsync();
            Assert.Equal("acme://orders/1042", Assert.Single(r.Platform.OpenedUrls).OriginalString);
        }

        [Fact]
        public async Task DeliversASilentPushToTheReceivedListenerWithoutOpeningAnything()
        {
            Rig r = Rig.Create(PusheePlatform.Android);
            await r.InitAsync();
            var received = new List<PusheeNotification>();
            r.Client.AddNotificationReceivedListener(received.Add);
            Dictionary<string, object?> data = AndroidPayload("https://acme.example");
            data["pushee_silent"] = "true";
            r.Platform.EmitReceived(data);
            await r.SettleAsync();

            PusheeNotification n = Assert.Single(received);
            Assert.True(n.Silent);
            Assert.Equal("1042", n.Data["order_id"]);
            Assert.Empty(r.Platform.OpenedUrls);
        }

        [Fact]
        public void TheGroupSummaryIdIsJavasStringHashCode()
        {
            // Values of Java's "pushee_group:<group>".hashCode(), as the Unity / Kotlin SDKs compute them.
            Assert.Equal(JavaHash("pushee_group:orders"), AndroidNotificationDisplay.GroupSummaryId("orders"));
            Assert.Equal(0, AndroidNotificationDisplay.JavaHashCode(string.Empty));
            Assert.Equal(97, AndroidNotificationDisplay.JavaHashCode("a"));
            Assert.Equal(192231205, AndroidNotificationDisplay.JavaHashCode("pushee_group:orders"));
            Assert.Equal(AndroidNotificationDisplay.GroupSummaryId("orders"), AndroidNotificationDisplay.GroupSummaryId("orders"));
            Assert.NotEqual(AndroidNotificationDisplay.GroupSummaryId("orders"), AndroidNotificationDisplay.GroupSummaryId("chat"));
        }

        [Fact]
        public void PostsASummaryOnlyOnceTheGroupHasMoreThanOneNotification()
        {
            Assert.False(AndroidNotificationDisplay.NeedsGroupSummary(1));
            Assert.True(AndroidNotificationDisplay.NeedsGroupSummary(2));
        }

        [Theory]
        [InlineData("https://cdn.acme.example/a.png", true)]
        [InlineData("HTTPS://cdn.acme.example/a.png", true)]
        [InlineData("http://cdn.acme.example/a.png", false)]
        [InlineData("ic_avatar", false)]
        [InlineData("https://", false)]
        [InlineData(null, false)]
        public void TellsARemoteLargeIconFromADrawableName(string? value, bool remote)
        {
            Assert.Equal(remote, AndroidNotificationDisplay.IsRemoteLargeIcon(value));
        }

        private static int JavaHash(string value)
        {
            int h = 0;
            foreach (char c in value)
            {
                h = unchecked((31 * h) + c);
            }

            return h;
        }
    }
}
