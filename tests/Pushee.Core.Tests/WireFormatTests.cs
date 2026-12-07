using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Pushee.Tests.Support;
using Xunit;

namespace Pushee.Tests
{
    /// <summary>
    /// The SDK's requests compared with the example blocks of docs/sdk-contract.md (via the synced
    /// fixture): same method, path, headers, and the same JSON keys and values.
    /// </summary>
    public class WireFormatTests
    {
        private const string Subscriber = "01jc5x3k9m2v7n4q8r6t0y1zab";
        private const string DeviceId = "3f2b8c1e-9a47-4d6e-b1c5-7e0a2d94f8aa";
        private static readonly Regex IdentityPath = new Regex("identity$");
        private static readonly Regex TagsPath = new Regex("tags$");

        private static readonly string[] DocumentedRegistrationFields =
        {
            "device_secret", "platform", "app_identifier", "token", "device_id", "sdk_version", "apns_environment",
            "notifications_enabled", "timezone", "language", "country", "app_version", "os_version", "device_model",
        };

        private static Dictionary<string, string> Vars(params (string Key, string Value)[] pairs) => pairs.ToDictionary(p => p.Key, p => p.Value);

        private static Rig IosRig() => Rig.Create(PusheePlatform.Ios, uuid: DeviceId);

        private static string Token(Exchange e) => (string)Contract.Field(e.Request, "token")!;

        [Fact]
        public async Task FirstIosRegistrationSendsExactlyTheContractBody()
        {
            Exchange example = Contract.Find("POST", "/api/v1/sdk/devices", 201);
            Rig r = IosRig();
            r.Server.Once("/api/v1/sdk/devices", new Reply(201, Contract.Fill(example.Response, Vars(("subscriber_id", Subscriber)))));
            await r.InitAsync();

            RecordedRequest req = r.Server.Of("/api/v1/sdk/devices").Single();
            Assert.Equal("POST", req.Method);
            Assert.Equal("https://pushee.io/api/v1/sdk/devices", req.Url);
            // The contract example names some sdk_version; this SDK sends its own.
            var expected = (IDictionary<string, object?>)Contract.Fill(example.Request, Vars(("device_secret", r.Secret!)))!;
            Assert.NotNull(Contract.Field(example.Request, "sdk_version"));
            expected["sdk_version"] = PusheeClient.SdkVersion;
            JsonAssert.Equal(expected, req.Body);
            Assert.Equal(Subscriber, r.Client.SubscriberId);
        }

        [Fact]
        public async Task RegistrationSendsTheAppKeyJsonHeadersAndNoDeviceSecretHeader()
        {
            Rig r = IosRig();
            await r.InitAsync();
            RecordedRequest req = r.Server.Of("/api/v1/sdk/devices").Single();
            Assert.Equal(
                new Dictionary<string, string> { ["Accept"] = "application/json", ["Content-Type"] = "application/json", ["X-Pushee-App-Key"] = Rig.AppKey },
                req.Headers);
        }

        [Fact]
        public async Task TheNextLaunchRepeatsTheRegistrationWithTheSameSecretDeviceIdAndToken()
        {
            Exchange repeat = Contract.Find("POST", "/api/v1/sdk/devices", 200, e => Token(e).StartsWith("a1b2"));
            Rig first = IosRig();
            await first.InitAsync();
            Rig second = Rig.Create(PusheePlatform.Ios, first.Store, first.Server);
            first.Server.Once("/api/v1/sdk/devices", new Reply(200, Contract.Fill(repeat.Response, Vars(("subscriber_id", Subscriber)))));
            await second.InitAsync();

            List<RecordedRequest> regs = first.Server.Of("/api/v1/sdk/devices");
            Assert.Equal(2, regs.Count);
            JsonAssert.Equal(regs[0].Body, regs[1].Body);
            JsonAssert.Subset(Contract.Fill(repeat.Request, Vars(("device_secret", first.Secret!))), regs[1].Body);
            Assert.Equal(Subscriber, second.Client.SubscriberId);
        }

        [Fact]
        public async Task ANewTokenKeepsDeviceIdAndSecret()
        {
            Exchange rotation = Contract.Find("POST", "/api/v1/sdk/devices", 200, e => Token(e).StartsWith("0f9e"));
            Rig r = IosRig();
            await r.InitAsync();
            r.Server.Once("/api/v1/sdk/devices", new Reply(200, Contract.Fill(rotation.Response, Vars(("subscriber_id", Subscriber)))));
            r.Platform.EmitToken(Token(rotation));
            await r.SettleAsync();

            List<RecordedRequest> regs = r.Server.Of("/api/v1/sdk/devices");
            Assert.Equal(2, regs.Count);
            JsonAssert.Subset(Contract.Fill(rotation.Request, Vars(("device_secret", r.Secret!))), regs[1].Body);
        }

        [Fact]
        public async Task AnAndroidDeviceRegistersWithTheFcmTokenAndNoApnsEnvironment()
        {
            Exchange example = Contract.Find("POST", "/api/v1/sdk/devices", 201, e => (string)Contract.Field(e.Request, "platform")! == "android");
            var platform = new FakePlatform(PusheePlatform.Android);
            platform.Device.Timezone = "Asia/Calcutta";
            platform.Device.Language = "en_IN";
            platform.Device.Country = "in";
            Rig r = Rig.Create(PusheePlatform.Android, fakePlatform: platform, uuid: "8c1d4e7a-2b3f-4a60-9d51-0e6f7a8b9c10");
            r.Server.Once("/api/v1/sdk/devices", new Reply(201, Contract.Fill(example.Response, Vars(("android_subscriber_id", "android-sub")))));
            await r.InitAsync();

            RecordedRequest req = r.Server.Of("/api/v1/sdk/devices").Single();
            JsonAssert.Subset(Contract.Fill(example.Request, Vars(("android_device_secret", r.Secret!))), req.Body);
            Assert.Equal(FakePlatform.AndroidToken, Contract.Field(req.Body, "token"));
            JsonAssert.HasNoKey(req.Body, "apns_environment");
            Assert.Equal("android-sub", r.Client.SubscriberId);
        }

        [Theory]
        [InlineData(PusheePlatform.Ios)]
        [InlineData(PusheePlatform.Android)]
        public async Task RegistrationSendsOnlyDocumentedFields(PusheePlatform platform)
        {
            Rig r = Rig.Create(platform);
            await r.InitAsync();
            var body = (IDictionary<string, object?>)r.Server.Of("/api/v1/sdk/devices")[0].Body!;
            foreach (string key in body.Keys)
            {
                Assert.Contains(key, DocumentedRegistrationFields);
            }
        }

        [Fact]
        public async Task TheGeneratedSecretIsOneTheContractAccepts()
        {
            Rig r = IosRig();
            await r.InitAsync();
            string secret = (string)Contract.Field(r.Server.Of("/api/v1/sdk/devices")[0].Body, "device_secret")!;
            Assert.Matches("^[A-Za-z0-9_-]{32,128}$", secret);
            Assert.True(secret.Distinct().Count() >= 8);
            Assert.Equal(43, secret.Length);
        }

        [Fact]
        public async Task UnknownTimezoneLanguageAndCountryAreOmitted()
        {
            var platform = new FakePlatform(PusheePlatform.Ios);
            platform.Device.Timezone = null;
            platform.Device.Language = null;
            platform.Device.Country = null;
            Rig r = Rig.Create(fakePlatform: platform);
            await r.InitAsync();
            object? body = r.Server.Of("/api/v1/sdk/devices")[0].Body;
            JsonAssert.HasNoKey(body, "timezone");
            JsonAssert.HasNoKey(body, "language");
            JsonAssert.HasNoKey(body, "country");
        }

        [Fact]
        public async Task AppVersionOsVersionAndDeviceModelAreSent()
        {
            var ios = new FakePlatform(PusheePlatform.Ios);
            ios.Device.AppVersion = "2.4.1";
            ios.Device.OsVersion = "17.4.1";
            ios.Device.DeviceModel = "iPhone15,2";
            Rig r = Rig.Create(fakePlatform: ios);
            await r.InitAsync();
            JsonAssert.Subset(
                new Dictionary<string, object?> { ["app_version"] = "2.4.1", ["os_version"] = "17.4.1", ["device_model"] = "iPhone15,2" },
                r.Server.Of("/api/v1/sdk/devices")[0].Body);

            var android = new FakePlatform(PusheePlatform.Android);
            android.Device.AppVersion = "1.0.0+42";
            android.Device.OsVersion = "14";
            android.Device.DeviceModel = "Pixel 8 (Pro)";
            Rig a = Rig.Create(PusheePlatform.Android, fakePlatform: android);
            await a.InitAsync();
            JsonAssert.Subset(
                new Dictionary<string, object?> { ["app_version"] = "1.0.0+42", ["os_version"] = "14", ["device_model"] = "Pixel 8 (Pro)" },
                a.Server.Of("/api/v1/sdk/devices")[0].Body);
        }

        [Theory]
        [InlineData(null, null, null)]
        [InlineData("", "", "")]
        [InlineData("  ", " ", "\n")]
        [InlineData("1.0 beta", "17/4", "Pixel 8™")]
        [InlineData("111111111111111111111111111111111", "111111111111111111111111111111111", "xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx")]
        [InlineData("1.0\n2", "v1;rm", "Pixel\n8")]
        public async Task EmptyOrInvalidVersionsAndModelAreLeftOut(string? appVersion, string? osVersion, string? deviceModel)
        {
            var platform = new FakePlatform(PusheePlatform.Android);
            platform.Device.AppVersion = appVersion;
            platform.Device.OsVersion = osVersion;
            platform.Device.DeviceModel = deviceModel;
            Rig r = Rig.Create(PusheePlatform.Android, fakePlatform: platform);
            await r.InitAsync();
            object? body = r.Server.Of("/api/v1/sdk/devices")[0].Body;
            Assert.NotNull(r.Client.SubscriberId);
            JsonAssert.HasNoKey(body, "app_version");
            JsonAssert.HasNoKey(body, "os_version");
            JsonAssert.HasNoKey(body, "device_model");
        }

        [Fact]
        public async Task RegistersWithNotificationsDisabledWithoutPermissionAndEnabledOnceGranted()
        {
            Rig r = IosRig();
            r.Platform.Permission = PermissionStatus.NotDetermined;
            await r.InitAsync();
            JsonAssert.Subset(new Dictionary<string, object?> { ["notifications_enabled"] = false }, r.Server.Of("/api/v1/sdk/devices")[0].Body);
            Assert.True(await r.Client.RequestPermissionAsync());
            await r.SettleAsync();
            List<RecordedRequest> regs = r.Server.Of("/api/v1/sdk/devices");
            Assert.Equal(2, regs.Count);
            JsonAssert.Subset(new Dictionary<string, object?> { ["notifications_enabled"] = true }, regs[1].Body);
        }

        [Theory]
        [InlineData(PermissionStatus.Provisional, true)]
        [InlineData(PermissionStatus.Ephemeral, true)]
        [InlineData(PermissionStatus.Denied, false)]
        public async Task MapsIosPermissionsToNotificationsEnabled(PermissionStatus status, bool expected)
        {
            Rig r = IosRig();
            r.Platform.Permission = status;
            await r.InitAsync();
            JsonAssert.Subset(new Dictionary<string, object?> { ["notifications_enabled"] = expected }, r.Server.Of("/api/v1/sdk/devices")[0].Body);
        }

        [Fact]
        public async Task SendsApnsEnvironmentProductionWithoutADevelopmentProfile()
        {
            var platform = new FakePlatform(PusheePlatform.Ios);
            platform.Device.ApnsEnvironment = null;
            Rig r = Rig.Create(fakePlatform: platform);
            await r.InitAsync();
            JsonAssert.Subset(new Dictionary<string, object?> { ["apns_environment"] = "production" }, r.Server.Of("/api/v1/sdk/devices")[0].Body);
        }

        [Fact]
        public async Task IdentitySendsTheContractBodiesForLoginWithoutHashWithHashAndLogout()
        {
            List<Exchange> ok = Contract.Exchanges.Where(e => e.Path.EndsWith("/identity") && e.Status == 200).ToList();
            Exchange plain = ok[0];
            Exchange verified = ok[1];
            Exchange logout = ok[2];
            Rig r = IosRig();
            r.Server.SubscriberId = Subscriber;
            await r.InitAsync();

            r.Server.Once(IdentityPath, new Reply(200, Contract.Fill(plain.Response, Vars(("subscriber_id", Subscriber)))));
            IdentityResult a = await r.Client.LoginAsync("user-42");
            Assert.Equal(Subscriber, a.Id);
            Assert.Equal("user-42", a.ExternalId);
            Assert.False(a.IdentityVerified);

            string hash = (string)Contract.Field(verified.Request, "identity_hash")!;
            r.Server.Once(IdentityPath, new Reply(200, Contract.Fill(verified.Response, Vars(("subscriber_id", Subscriber)))));
            IdentityResult b = await r.Client.LoginAsync("user-42", hash);
            Assert.True(b.IdentityVerified);

            r.Server.Once(IdentityPath, new Reply(200, Contract.Fill(logout.Response, Vars(("subscriber_id", Subscriber)))));
            await r.Client.LogoutAsync();

            List<RecordedRequest> sent = r.Server.Of(IdentityPath);
            Assert.Equal(3, sent.Count);
            JsonAssert.Equal(plain.Request, sent[0].Body);
            JsonAssert.Equal(verified.Request, sent[1].Body);
            JsonAssert.Equal(logout.Request, sent[2].Body);
            foreach (RecordedRequest s in sent)
            {
                Assert.Equal("PUT", s.Method);
                Assert.Equal(Contract.FillPath(plain.Path, Vars(("subscriber_id", Subscriber))), s.Path);
                Assert.Equal(r.Secret, s.Headers["X-Pushee-Device-Secret"]);
                Assert.Equal(Rig.AppKey, s.Headers["X-Pushee-App-Key"]);
            }
        }

        [Fact]
        public async Task IdentityRejectsWithTheFieldNamesOfA422AndDoesNotRetryIt()
        {
            Exchange wrong = Contract.Exchanges.First(e => e.Path.EndsWith("/identity") && e.Status == 422 && (string?)Contract.Field(e.Request, "identity_hash") == "not-a-hash");
            Rig r = IosRig();
            await r.InitAsync();
            r.Server.Once(IdentityPath, new Reply(422, wrong.Response));
            // A well-formed hash passes the client check; the server says it is wrong.
            var e = await Assert.ThrowsAsync<PusheeException>(() => r.Client.LoginAsync("user-43", new string('a', 64)));
            Assert.Equal(422, e.Status);
            Assert.Equal(new[] { "identity_hash" }, e.Fields);
            await r.SettleAsync();
            Assert.Single(r.Server.Of(IdentityPath));
        }

        [Fact]
        public async Task AMalformedHashIsRefusedBeforeAnyRequest()
        {
            Rig r = IosRig();
            await r.InitAsync();
            var e = await Assert.ThrowsAsync<PusheeException>(() => r.Client.LoginAsync("user-42", "not-a-hash"));
            Assert.Equal(PusheeErrorCode.InvalidArgument, e.Code);
            Assert.Empty(r.Server.Of(IdentityPath));
        }

        [Fact]
        public async Task TagsSendTheContractBodiesAndReturnTheServersTagSet()
        {
            List<Exchange> ok = Contract.Exchanges.Where(e => e.Path.EndsWith("/tags") && e.Status == 200).ToList();
            Exchange set = ok[0];
            Exchange remove = ok[1];
            Rig r = IosRig();
            r.Server.SubscriberId = Subscriber;
            await r.InitAsync();

            r.Server.Once(TagsPath, new Reply(200, set.Response));
            var tags = (IDictionary<string, object?>)Contract.Field(set.Request, "tags")!;
            JsonAssert.Equal(Contract.Field(set.Response, "tags"), await r.Client.SetTagsAsync(tags));

            r.Server.Once(TagsPath, new Reply(200, remove.Response));
            JsonAssert.Equal(
                new Dictionary<string, object?> { ["level"] = "7" },
                await r.Client.SetTagsAsync(new Dictionary<string, object?> { ["logged_in"] = null, ["plan"] = "   " }));

            List<RecordedRequest> sent = r.Server.Of(TagsPath);
            JsonAssert.Equal(set.Request, sent[0].Body);
            JsonAssert.Equal(remove.Request, sent[1].Body);
            Assert.Equal(Contract.FillPath(set.Path, Vars(("subscriber_id", Subscriber))), sent[0].Path);
            Assert.Equal(r.Secret, sent[0].Headers["X-Pushee-Device-Secret"]);
        }

        [Fact]
        public async Task RemoveTagsSendsNullValues()
        {
            Rig r = IosRig();
            await r.InitAsync();
            await r.Client.RemoveTagsAsync(new[] { "plan", "logged_in" });
            JsonAssert.Equal(
                new Dictionary<string, object?> { ["tags"] = new Dictionary<string, object?> { ["plan"] = null, ["logged_in"] = null } },
                r.Server.Of(TagsPath)[0].Body);
        }

        [Fact]
        public async Task TheReservedPrefixIsRefusedLocallyLikeTheServers422()
        {
            Exchange reserved = Contract.Exchanges.First(e => e.Path.EndsWith("/tags") && e.Status == 422);
            Rig r = IosRig();
            await r.InitAsync();
            var tags = (IDictionary<string, object?>)Contract.Field(reserved.Request, "tags")!;
            var e = await Assert.ThrowsAsync<PusheeException>(() => r.Client.SetTagsAsync(tags));
            Assert.Equal(PusheeErrorCode.InvalidTags, e.Code);
            Assert.Empty(r.Server.Of(TagsPath));
        }

        [Fact]
        public async Task ATappedActionButtonSendsTheContractClickedBody()
        {
            Exchange example = Contract.Find("POST", "/api/v1/sdk/events", 204, e => (string?)Contract.Field(e.Request, "type") == "clicked");
            Rig r = IosRig();
            r.Server.SubscriberId = Subscriber;
            await r.InitAsync();
            IDictionary<string, object?> ios = Contract.Example("payload-ios");
            r.Platform.EmitOpened(ios, "track", "Order shipped");
            await r.SettleAsync();

            RecordedRequest sent = r.Server.Of("/api/v1/sdk/events").Single();
            string notificationId = (string)Contract.Field(ios["pushee"], "id")!;
            Assert.Equal("POST", sent.Method);
            JsonAssert.Equal(Contract.Fill(example.Request, Vars(("subscriber_id", Subscriber), ("notification_id", notificationId))), sent.Body);
            Assert.Equal(r.Secret, sent.Headers["X-Pushee-Device-Secret"]);
        }

        [Fact]
        public async Task AForegroundAndroidPushReportsReceivedWithPusheeId()
        {
            Rig r = Rig.Create(PusheePlatform.Android);
            await r.InitAsync();
            var data = (IDictionary<string, object?>)Contract.Example("payload-android")["data"]!;
            r.Platform.EmitReceived(data, "Order shipped");
            await r.SettleAsync();
            JsonAssert.Equal(
                new Dictionary<string, object?> { ["subscriber"] = r.Server.SubscriberId, ["notification"] = data["pushee_id"], ["type"] = "received" },
                r.Server.Of("/api/v1/sdk/events")[0].Body);
        }

        [Fact]
        public async Task A204WithAnEmptyBodyIsSuccessAndNotRetried()
        {
            Rig r = IosRig();
            await r.InitAsync();
            await r.Client.TrackNotificationEventAsync("01ARZ3NDEKTSV4RRFFQ69G5FAV", PusheeEventType.Received);
            await r.SettleAsync();
            Assert.Single(r.Server.Of("/api/v1/sdk/events"));
        }

        [Fact]
        public async Task AnUnknownEventTypeIsRefusedLocally()
        {
            Rig r = IosRig();
            await r.InitAsync();
            var e = await Assert.ThrowsAsync<PusheeException>(() => r.Client.TrackNotificationEventAsync("01ARZ3NDEKTSV4RRFFQ69G5FAV", (PusheeEventType)42));
            Assert.Equal(PusheeErrorCode.InvalidArgument, e.Code);
        }
    }
}
