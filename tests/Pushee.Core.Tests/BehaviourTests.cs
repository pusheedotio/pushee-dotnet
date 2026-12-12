using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Pushee.Tests.Support;
using Xunit;

namespace Pushee.Tests
{
    /// <summary>Retry rules, 401 recovery, 402, storage, identity refresh, queue and listeners (contract "Required client behaviour").</summary>
    public class BehaviourTests
    {
        private const string Hash = "86a7fc2883ace458e6fe1fb45d4672e7a35adc38383b0e1b0870cd6a42d1ddd8";
        private static readonly Regex IdentityPath = new Regex("identity$");
        private static readonly Regex TagsPath = new Regex("tags$");

        private static object? LimitBody => Contract.Examples["subscriber-limit-reached"];

        private static object? RateLimited => Contract.Examples["rate-limited"];

        private static object? Unauth => Contract.Examples["unauthenticated"];

        private static Dictionary<string, object?> Tags(string key, object? value) => new Dictionary<string, object?> { [key] = value };

        private static Dictionary<string, string> RetryAfter(string seconds) => new Dictionary<string, string> { ["Retry-After"] = seconds };

        [Fact]
        public async Task RetriesRegistrationAfterNetworkErrorsAnd5xxWithGrowingDelays()
        {
            Rig r = Rig.Create();
            r.Server.Once("/api/v1/sdk/devices", Reply.NetworkError).Once("/api/v1/sdk/devices", new Reply(503)).Once("/api/v1/sdk/devices", Reply.NetworkError);
            await r.InitAsync();
            Assert.Single(r.Server.Of("/api/v1/sdk/devices"));
            var delays = new List<long>();
            for (int i = 0; i < 3; i++)
            {
                delays.Add(r.Clock.FireNext());
                await r.SettleAsync();
            }

            Assert.Equal(new long[] { 1000, 2000, 4000 }, delays);
            Assert.Equal(4, r.Server.Of("/api/v1/sdk/devices").Count);
            Assert.Equal(r.Server.SubscriberId, r.Client.SubscriberId);
            Assert.Equal(0, r.Clock.PendingTimers);
        }

        [Fact]
        public async Task WaitsAtLeastRetryAfterSecondsAfterA429()
        {
            Rig r = Rig.Create();
            r.Server.Once("/api/v1/sdk/devices", new Reply(429, RateLimited, RetryAfter("30")));
            await r.InitAsync();
            r.Clock.Advance(29_999);
            await r.SettleAsync();
            Assert.Single(r.Server.Of("/api/v1/sdk/devices"));
            // Coming to the foreground does not shortcut a running Retry-After.
            r.Platform.EmitForeground();
            await r.SettleAsync();
            Assert.Single(r.Server.Of("/api/v1/sdk/devices"));
            r.Clock.Advance(1_001);
            await r.SettleAsync();
            Assert.Equal(2, r.Server.Of("/api/v1/sdk/devices").Count);
        }

        [Fact]
        public async Task RetriesANetworkFailureEarlyWhenTheAppComesToTheForeground()
        {
            Rig r = Rig.Create();
            await r.InitAsync();
            r.Server.Once(TagsPath, Reply.NetworkError);
            Task<IReadOnlyDictionary<string, string>> tags = r.Client.SetTagsAsync(Tags("plan", "pro"));
            await r.SettleAsync();
            Assert.Equal(1, r.Clock.PendingTimers);
            r.Platform.EmitForeground();
            await r.SettleAsync();
            JsonAssert.Equal(Tags("plan", "pro"), await tags);
            Assert.Equal(0, r.Clock.PendingTimers);
        }

        [Theory]
        [InlineData(404)]
        [InlineData(422)]
        public async Task DoesNotRetry404Or422OnRegistrationAndFailsWaitingCalls(int status)
        {
            Rig r = Rig.Create();
            object body = status == 404
                ? new Dictionary<string, object?> { ["message"] = "Not found." }
                : new Dictionary<string, object?> { ["message"] = "x", ["errors"] = new Dictionary<string, object?> { ["token"] = new List<object?> { "x" } } };
            r.Server.Once("/api/v1/sdk/devices", new Reply(status, body));
            await r.InitAsync();
            var e = await Assert.ThrowsAsync<PusheeException>(() => r.Client.SetTagsAsync(Tags("plan", "pro")));
            Assert.Equal(PusheeErrorCode.RequestFailed, e.Code);
            Assert.Equal(status, e.Status);
            Assert.Equal(0, r.Clock.PendingTimers);
            Assert.Single(r.Server.Of("/api/v1/sdk/devices"));
            Assert.Contains(r.Logs.Lines, l => l.Level == PusheeLogLevel.Error && l.Message.Contains(status.ToString()));
        }

        [Fact]
        public async Task A402IsNotRetriedForAnHourIsLoggedOnceAndFailsWaitingCalls()
        {
            Rig r = Rig.Create();
            r.Server.Once("/api/v1/sdk/devices", new Reply(402, LimitBody));
            await r.InitAsync();
            var e = await Assert.ThrowsAsync<PusheeException>(() => r.Client.SetTagsAsync(Tags("plan", "pro")));
            Assert.Equal(PusheeErrorCode.SubscriberLimitReached, e.Code);
            Assert.Equal(0, r.Clock.PendingTimers);
            Assert.Single(r.Logs.Lines, l => l.Level == PusheeLogLevel.Error && l.Message.Contains("subscriber_limit_reached"));

            // A token callback within the hour does not register again.
            r.Platform.EmitToken(new string('b', 64));
            await r.SettleAsync();
            Assert.Single(r.Server.Of("/api/v1/sdk/devices"));
            Assert.Equal((r.Clock.T + PusheeClient.LimitBackoffMs).ToString(), r.Store.Get(PusheeStorageKeys.BlockedUntil));
        }

        [Fact]
        public async Task A402BlocksLaunchesWithinTheHourAndTheFirstLaunchAfterItRegisters()
        {
            Rig first = Rig.Create();
            first.Server.Once("/api/v1/sdk/devices", new Reply(402, LimitBody));
            await first.InitAsync();

            first.Clock.Advance(PusheeClient.LimitBackoffMs - 1);
            Rig soon = Rig.Create(PusheePlatform.Ios, first.Store, first.Server, first.Clock);
            await soon.InitAsync();
            Assert.Single(first.Server.Of("/api/v1/sdk/devices"));

            first.Clock.Advance(1);
            Rig later = Rig.Create(PusheePlatform.Ios, first.Store, first.Server, first.Clock);
            await later.InitAsync();
            Assert.Equal(2, first.Server.Of("/api/v1/sdk/devices").Count);
            Assert.Equal(first.Server.SubscriberId, later.Client.SubscriberId);
            Assert.Null(first.Store.Get(PusheeStorageKeys.BlockedUntil));
        }

        [Fact]
        public async Task A402KeepsIdentityTagsAndEventsWorkingForAKnownDevice()
        {
            Rig r = Rig.Create();
            await r.InitAsync();
            r.Server.Once("/api/v1/sdk/devices", new Reply(402, LimitBody));
            r.Platform.EmitToken(string.Concat(Enumerable.Repeat("c0ffee00", 8)));
            await r.SettleAsync();
            JsonAssert.Equal(Tags("plan", "pro"), await r.Client.SetTagsAsync(Tags("plan", "pro")));
        }

        [Fact]
        public async Task RejectedTagsAreLoggedAsAWarningAndTheCallSucceeds()
        {
            Rig r = Rig.Create();
            await r.InitAsync();
            r.Server.Once(TagsPath, new Reply(200, new Dictionary<string, object?>
            {
                ["tags"] = Tags("plan", "pro"),
                ["rejected_tags"] = new List<object?> { "level", "birthday" },
            }));
            var changes = new Dictionary<string, object?> { ["plan"] = "pro", ["level"] = "high", ["birthday"] = "soon" };
            JsonAssert.Equal(Tags("plan", "pro"), await r.Client.SetTagsAsync(changes));
            var warning = Assert.Single(r.Logs.Lines, l => l.Level == PusheeLogLevel.Warn && l.Message.Contains("Tags left out"));
            Assert.Contains("birthday, level", warning.Message);
            Assert.DoesNotContain("high", warning.Message);
        }

        [Fact]
        public async Task A401ReRegistersWithTheSameTokenAndSecretThenRetriesOnce()
        {
            Rig r = Rig.Create();
            await r.InitAsync();
            r.Server.Once(TagsPath, new Reply(401, Unauth));
            JsonAssert.Equal(Tags("plan", "pro"), await r.Client.SetTagsAsync(Tags("plan", "pro")));
            List<RecordedRequest> regs = r.Server.Of("/api/v1/sdk/devices");
            Assert.Equal(2, regs.Count);
            JsonAssert.Equal(regs[0].Body, regs[1].Body);
            Assert.Equal(2, r.Server.Of(TagsPath).Count);
        }

        [Fact]
        public async Task GivesUpAfterTheSecond401()
        {
            Rig r = Rig.Create();
            await r.InitAsync();
            r.Server.Once(TagsPath, new Reply(401, Unauth)).Once(TagsPath, new Reply(401, Unauth));
            var e = await Assert.ThrowsAsync<PusheeException>(() => r.Client.SetTagsAsync(Tags("plan", "pro")));
            Assert.Equal(PusheeErrorCode.Unauthenticated, e.Code);
            await r.SettleAsync();
            Assert.Equal(2, r.Server.Of(TagsPath).Count);
            Assert.Equal(2, r.Server.Of("/api/v1/sdk/devices").Count);
        }

        [Fact]
        public async Task AndroidA401OnRegistrationAsksFcmForANewTokenAndKeepsTheSecret()
        {
            Rig r = Rig.Create(PusheePlatform.Android);
            r.Platform.NextTokenAfterDelete = "fcm-new-token:APA91b-rotated";
            r.Server.Once("/api/v1/sdk/devices", new Reply(401, Unauth));
            await r.InitAsync();
            List<RecordedRequest> regs = r.Server.Of("/api/v1/sdk/devices");
            Assert.Equal(1, r.Platform.DeletedTokens);
            Assert.Equal(2, regs.Count);
            Assert.Equal("fcm-new-token:APA91b-rotated", Contract.Field(regs[1].Body, "token"));
            Assert.Equal(Contract.Field(regs[0].Body, "device_secret"), Contract.Field(regs[1].Body, "device_secret"));
            Assert.Equal(r.Server.SubscriberId, r.Client.SubscriberId);
        }

        [Fact]
        public async Task IosA401OnRegistrationNeverRegeneratesTheSecretAndExplainsTheLockout()
        {
            Rig r = Rig.Create();
            r.Server.Once("/api/v1/sdk/devices", new Reply(401, Unauth));
            await r.InitAsync();
            string? secret = r.Secret;
            Assert.Equal(0, r.Platform.DeletedTokens);
            Assert.Single(r.Server.Of("/api/v1/sdk/devices"));
            Assert.Contains(r.Logs.Lines, l => l.Level == PusheeLogLevel.Error && l.Message.Contains("cannot force a new APNs token"));
            var e = await Assert.ThrowsAsync<PusheeException>(() => r.Client.SetTagsAsync(Tags("a", "b")));
            Assert.Equal(PusheeErrorCode.Unauthenticated, e.Code);

            Rig next = Rig.Create(PusheePlatform.Ios, r.Store, r.Server);
            await next.InitAsync();
            Assert.Equal(secret, r.Secret);
        }

        [Fact]
        public async Task PersistsTheSecretAndDeviceIdBeforeTheFirstRegistrationRequest()
        {
            var order = new List<string>();
            var store = new MemoryStore { OnWrite = key => { lock (order) { order.Add("store:" + key); } } };
            Rig r = Rig.Create(store: store);
            r.Server.OnRequest = path => { lock (order) { order.Add("fetch:" + path); } };
            await r.InitAsync();
            int fetch = order.IndexOf("fetch:/api/v1/sdk/devices");
            Assert.True(fetch > 0);
            Assert.True(order.IndexOf("store:" + PusheeStorageKeys.DeviceSecret) is int s && s >= 0 && s < fetch);
            Assert.True(order.IndexOf("store:" + PusheeStorageKeys.DeviceId) is int d && d >= 0 && d < fetch);
        }

        [Fact]
        public async Task DoesNotRegisterWhenTheSecretCannotBeWrittenAndTriesAgainNextLaunch()
        {
            var store = new MemoryStore { FailWrites = true };
            Rig r = Rig.Create(store: store);
            await r.InitAsync();
            Assert.Empty(r.Server.Requests);
            var e = await Assert.ThrowsAsync<PusheeException>(() => r.Client.SetTagsAsync(Tags("a", "b")));
            Assert.Equal(PusheeErrorCode.StorageFailed, e.Code);

            store.FailWrites = false;
            Rig next = Rig.Create(PusheePlatform.Ios, store, r.Server);
            await next.InitAsync();
            Assert.Single(r.Server.Of("/api/v1/sdk/devices"));
        }

        [Fact]
        public async Task NeverGeneratesANewSecretWhenReadingStorageFails()
        {
            var store = new MemoryStore();
            Rig first = Rig.Create(store: store);
            await first.InitAsync();
            string? secret = first.Secret;
            store.FailReads = true;
            Rig second = Rig.Create(PusheePlatform.Ios, store, first.Server);
            await second.InitAsync();
            Assert.Equal(secret, store.Get(PusheeStorageKeys.DeviceSecret));
            Assert.Single(first.Server.Of("/api/v1/sdk/devices"));
        }

        [Fact]
        public async Task IdentifiesAgainWithAFreshHashWhenRegistrationSaysUnverified()
        {
            var asked = new List<string>();
            Func<string, Task<string?>> provider = id =>
            {
                lock (asked)
                {
                    asked.Add(id);
                }

                return Task.FromResult<string?>(Hash);
            };
            Rig r = Rig.Create();
            await r.InitAsync(o => o.IdentityHashProvider = provider);
            await r.Client.LoginAsync("user-42", Hash);

            r.Server.IdentityRequired = true;
            r.Server.IdentityVerified = false;
            Rig next = Rig.Create(PusheePlatform.Ios, r.Store, r.Server);
            await next.InitAsync(o => o.IdentityHashProvider = provider);
            Assert.Contains("user-42", asked);
            List<RecordedRequest> calls = r.Server.Of(IdentityPath);
            Assert.Equal(2, calls.Count);
            JsonAssert.Equal(new Dictionary<string, object?> { ["external_id"] = "user-42", ["identity_hash"] = Hash }, calls[1].Body);
        }

        [Fact]
        public async Task DoesNothingWhenNobodyIsSignedIn()
        {
            Rig r = Rig.Create();
            r.Server.IdentityRequired = true;
            await r.InitAsync(o => o.IdentityHashProvider = _ => Task.FromResult<string?>(Hash));
            Assert.Empty(r.Server.Of(IdentityPath));
        }

        [Fact]
        public async Task AsksTheProviderForAFreshHashOnceAfterA422OnIdentityHash()
        {
            string fresh = new string('f', 64);
            Rig r = Rig.Create();
            await r.InitAsync(o => o.IdentityHashProvider = _ => Task.FromResult<string?>(fresh));
            r.Server.Once(IdentityPath, new Reply(422, new Dictionary<string, object?>
            {
                ["message"] = "Identity hash is invalid.",
                ["errors"] = new Dictionary<string, object?> { ["identity_hash"] = new List<object?> { "Identity hash is invalid." } },
            }));
            IdentityResult result = await r.Client.LoginAsync("user-42", Hash);
            Assert.True(result.IdentityVerified);
            Assert.Equal(new[] { Hash, fresh }, r.Server.Of(IdentityPath).Select(c => (string)Contract.Field(c.Body, "identity_hash")!).ToArray());
        }

        [Fact]
        public async Task SendsALoginQueuedOfflineAgainAtTheNextLaunch()
        {
            Rig r = Rig.Create();
            await r.InitAsync();
            r.Server.Once(IdentityPath, Reply.NetworkError);
            _ = r.Client.LoginAsync("user-7");
            await r.SettleAsync();
            Assert.Equal("0", r.Store.Get(PusheeStorageKeys.IdentitySynced));

            // App killed before the retry; next launch.
            Rig next = Rig.Create(PusheePlatform.Ios, r.Store, r.Server);
            await next.InitAsync();
            List<RecordedRequest> calls = r.Server.Of(IdentityPath);
            Assert.Equal(2, calls.Count);
            JsonAssert.Equal(new Dictionary<string, object?> { ["external_id"] = "user-7" }, calls[0].Body);
            JsonAssert.Equal(new Dictionary<string, object?> { ["external_id"] = "user-7" }, calls[1].Body);
            Assert.Equal("1", r.Store.Get(PusheeStorageKeys.IdentitySynced));
        }

        [Fact]
        public async Task LogoutClearsTheExternalIdAndRemovesTheGivenTags()
        {
            Rig r = Rig.Create();
            await r.InitAsync();
            await r.Client.LoginAsync("user-42");
            await r.Client.LogoutAsync(new[] { "plan" });
            JsonAssert.Equal(new Dictionary<string, object?> { ["external_id"] = null }, r.Server.Of(IdentityPath).Last().Body);
            JsonAssert.Equal(new Dictionary<string, object?> { ["tags"] = Tags("plan", null) }, r.Server.Of(TagsPath).Last().Body);
            Assert.Null(r.Store.Get(PusheeStorageKeys.ExternalId));
        }

        [Fact]
        public async Task HoldsCallsMadeBeforeRegistrationAndSendsThemInOrder()
        {
            Rig r = Rig.Create();
            r.Platform.Token = null; // the APNs token arrives later
            await r.InitAsync();
            Task<IReadOnlyDictionary<string, string>> tags = r.Client.SetTagsAsync(Tags("plan", "pro"));
            Task<IdentityResult> login = r.Client.LoginAsync("user-1");
            await r.SettleAsync();
            Assert.Empty(r.Server.Requests);
            r.Platform.EmitToken(FakePlatform.IosToken);
            await Task.WhenAll(tags, login);
            Assert.Equal(new[] { "devices", "tags", "identity" }, r.Server.Requests.Select(q => q.Path.Split('/').Last()).ToArray());
        }

        [Fact]
        public async Task DropsDeliveryEventsThatWaitedLongerThanTheTtl()
        {
            Rig r = Rig.Create();
            await r.InitAsync();
            r.Server.Once("/api/v1/sdk/events", Reply.NetworkError);
            Task evt = r.Client.TrackNotificationEventAsync("01ARZ3NDEKTSV4RRFFQ69G5FAV", PusheeEventType.Received);
            await r.SettleAsync();
            r.Clock.Advance(PusheeClient.EventTtlMs + 1);
            await r.SettleAsync();
            var e = await Assert.ThrowsAsync<PusheeException>(() => evt);
            Assert.Equal(PusheeErrorCode.RequestFailed, e.Code);
            Assert.Single(r.Server.Of("/api/v1/sdk/events"));
        }

        [Fact]
        public async Task ReRegistersWhenNotificationsWereTurnedOffInSystemSettings()
        {
            Rig r = Rig.Create(PusheePlatform.Android);
            await r.InitAsync();
            r.Platform.Permission = PermissionStatus.Denied;
            r.Platform.EmitForeground();
            await r.SettleAsync();
            List<RecordedRequest> regs = r.Server.Of("/api/v1/sdk/devices");
            Assert.Equal(2, regs.Count);
            JsonAssert.Subset(new Dictionary<string, object?> { ["notifications_enabled"] = false }, regs[1].Body);
            r.Platform.EmitForeground();
            await r.SettleAsync();
            Assert.Equal(2, r.Server.Of("/api/v1/sdk/devices").Count);
        }

        [Fact]
        public async Task RequiresInitBeforeOtherCalls()
        {
            Rig r = Rig.Create();
            var e = await Assert.ThrowsAsync<PusheeException>(() => r.Client.SetTagsAsync(Tags("a", "b")));
            Assert.Equal(PusheeErrorCode.NotInitialized, e.Code);
            var invalid = await Assert.ThrowsAsync<PusheeException>(() => r.Client.InitAsync(new PusheeOptions { AppKey = "" }));
            Assert.Equal(PusheeErrorCode.InvalidArgument, invalid.Code);
        }

        [Fact]
        public async Task LiveActivitiesAreUnsupported()
        {
            Rig r = Rig.Create();
            await r.InitAsync();
            foreach (Func<Task> call in new Func<Task>[]
            {
                () => r.Client.EnterLiveActivityAsync("order-1042", "DeliveryAttributes", new string('a', 64)),
                () => r.Client.ExitLiveActivityAsync("order-1042"),
                () => r.Client.SetPushToStartTokenAsync("DeliveryAttributes", new string('a', 64)),
                () => r.Client.RemovePushToStartTokenAsync("DeliveryAttributes"),
            })
            {
                var e = await Assert.ThrowsAsync<PusheeException>(call);
                Assert.Equal(PusheeErrorCode.UnsupportedPlatform, e.Code);
            }

            Assert.DoesNotContain(r.Server.Requests, q => q.Path.Contains("live-activit"));
        }

        [Fact]
        public async Task DeliversATapThatLaunchedTheAppToALaterListenerAndReportsClickedOnce()
        {
            IDictionary<string, object?> ios = Contract.Example("payload-ios");
            var platform = new FakePlatform(PusheePlatform.Ios);
            platform.Pending.Add(new BufferedNotification { Opened = true, Notification = new NativeNotification { Payload = ios } });
            Rig r = Rig.Create(fakePlatform: platform);
            await r.InitAsync();
            var opened = new List<PusheeNotificationOpenedEvent>();
            r.Client.AddNotificationOpenedListener(opened.Add);
            PusheeNotificationOpenedEvent evt = Assert.Single(opened);
            Assert.Equal("01jc5x3k9m2v7n4q8r6t0y1zab", evt.Notification.NotificationId);
            Assert.Null(evt.ActionId);
            JsonAssert.Equal(new Dictionary<string, object?> { ["order_id"] = "1042", ["deep_link"] = "acme://orders/1042" }, evt.Notification.Data);
            List<RecordedRequest> events = r.Server.Of("/api/v1/sdk/events");
            Assert.Single(events);
            JsonAssert.Equal(
                new Dictionary<string, object?> { ["subscriber"] = r.Server.SubscriberId, ["notification"] = "01jc5x3k9m2v7n4q8r6t0y1zab", ["type"] = "clicked" },
                events[0].Body);
        }

        [Fact]
        public async Task CallsReceivedListenersAndSurvivesAThrowingListener()
        {
            IDictionary<string, object?> ios = Contract.Example("payload-ios");
            Rig r = Rig.Create();
            await r.InitAsync();
            int good = 0;
            r.Client.AddNotificationReceivedListener(_ => throw new InvalidOperationException("app bug"));
            IDisposable sub = r.Client.AddNotificationReceivedListener(_ => good++);
            r.Platform.EmitReceived(ios, "Order shipped", "Your order #1042 is on its way.");
            await r.SettleAsync();
            Assert.Equal(1, good);
            sub.Dispose();
            r.Platform.EmitReceived(ios);
            await r.SettleAsync();
            Assert.Equal(1, good);
        }

        [Fact]
        public async Task DoesNotReportEventsForPushesWithoutAPusheeId()
        {
            Rig r = Rig.Create();
            await r.InitAsync();
            r.Platform.EmitOpened(new Dictionary<string, object?>
            {
                ["aps"] = new Dictionary<string, object?> { ["alert"] = new Dictionary<string, object?> { ["title"] = "x" } },
            });
            await r.SettleAsync();
            Assert.Empty(r.Server.Of("/api/v1/sdk/events"));
        }

        [Fact]
        public async Task NeverLogsTheSecretTheTokenTheAppKeyOrAnIdentityHash()
        {
            Rig r = Rig.Create(PusheePlatform.Android);
            r.Platform.NextTokenAfterDelete = "fcm-rotated-token-secretish";
            r.Server
                .Once("/api/v1/sdk/devices", new Reply(401, Unauth))
                .Once("/api/v1/sdk/devices", Reply.NetworkError)
                .Once("/api/v1/sdk/devices", new Reply(429, RateLimited, RetryAfter("1")));
            await r.InitAsync(o => o.IdentityHashProvider = _ => Task.FromResult<string?>(Hash));
            for (int i = 0; i < 3; i++)
            {
                if (r.Clock.PendingTimers > 0)
                {
                    r.Clock.FireNext();
                }

                await r.SettleAsync();
            }

            r.Server.Once(IdentityPath, new Reply(422, new Dictionary<string, object?>
            {
                ["message"] = "Identity hash is invalid.",
                ["errors"] = new Dictionary<string, object?> { ["identity_hash"] = new List<object?> { "x" } },
            }));
            try
            {
                await r.Client.LoginAsync("user-42", Hash);
            }
            catch (PusheeException)
            {
            }

            r.Server.Once(TagsPath, new Reply(422, new Dictionary<string, object?> { ["message"] = "x", ["errors"] = new Dictionary<string, object?> { ["tags"] = new List<object?> { "x" } } }));
            try
            {
                await r.Client.SetTagsAsync(Tags("plan", "pro"));
            }
            catch (PusheeException)
            {
            }

            r.Server.Once("/api/v1/sdk/devices", new Reply(402, LimitBody));
            const string third = "another-fcm-token";
            r.Platform.EmitToken(third);
            await r.SettleAsync();

            List<(PusheeLogLevel Level, string Message)> lines = r.Logs.Lines;
            Assert.True(lines.Count > 3);
            string secret = r.Secret!;
            string[] forbidden = { secret, Rig.AppKey, Hash, "fcm-token-example", "fcm-rotated-token-secretish", third, "user-42" };
            foreach ((PusheeLogLevel _, string message) in lines)
            {
                foreach (string f in forbidden)
                {
                    Assert.DoesNotContain(f, message);
                }
            }
        }
    }
}
