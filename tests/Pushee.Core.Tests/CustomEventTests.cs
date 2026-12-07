using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Pushee.Tests.Support;
using Xunit;

namespace Pushee.Tests
{
    /// <summary>Custom events: TrackEventAsync(name, properties, value) and `POST /api/v1/sdk/devices/{id}/events`.</summary>
    public class CustomEventTests
    {
        private const string OpenedId = "01jc5x3k9m2v7n4q8r6t0y1zab";
        private static readonly Regex EventsPath = new Regex("^/api/v1/sdk/devices/[^/]+/events$");

        private static IDictionary<string, object?> IosPayload => Contract.Example("payload-ios");

        private static List<List<object?>> Bodies(Rig r)
        {
            return r.Server.Of(EventsPath).Select(q => (List<object?>)Contract.Field(q.Body, "events")!).ToList();
        }

        private static List<object?> Flat(Rig r) => Bodies(r).SelectMany(b => b).ToList();

        private static Dictionary<string, object?> Map(params (string Key, object? Value)[] pairs)
        {
            var map = new Dictionary<string, object?>();
            foreach ((string key, object? value) in pairs)
            {
                map[key] = value;
            }

            return map;
        }

        public static IEnumerable<object?[]> InvalidEvents()
        {
            yield return new object?[] { string.Empty, null, null };
            yield return new object?[] { new string('a', 65), null, null };
            yield return new object?[] { "level up", null, null };
            yield return new object?[] { "kauf_ä", null, null };
            yield return new object?[] { "pushee_open", null, null };
            yield return new object?[] { "PuShEe_x", null, null };
            yield return new object?[] { "x", Enumerable.Range(0, 21).ToDictionary(i => "k" + i, i => (object?)i), null };
            yield return new object?[] { "x", Map(("a/b", 1)), null };
            yield return new object?[] { "x", Map((new string('k', 65), 1)), null };
            yield return new object?[] { "x", Map(("cart", Map(("sku", "A-1")))), null };
            yield return new object?[] { "x", Map(("skus", new List<object?> { "A-1" })), null };
            yield return new object?[] { "x", Map(("note", new string('n', 257))), null };
            yield return new object?[] { "x", Map(("n", double.NaN)), null };
            yield return new object?[] { "x", null, 1_000_000_000.01 };
            yield return new object?[] { "x", null, -1_000_000_001.0 };
            yield return new object?[] { "x", null, double.PositiveInfinity };
            yield return new object?[] { "x", null, double.NaN };
        }

        [Theory]
        [MemberData(nameof(InvalidEvents))]
        public async Task RejectsAnInvalidEventLocallyLogsItAndSendsNothing(string name, Dictionary<string, object?>? properties, double? value)
        {
            Rig r = Rig.Create();
            await r.InitAsync();
            int before = r.Logs.Lines.Count;
            var e = await Assert.ThrowsAsync<PusheeException>(() => r.Client.TrackEventAsync(name, properties, value));
            Assert.Equal(PusheeErrorCode.InvalidEvent, e.Code);
            await r.SettleAsync();
            Assert.Empty(r.Server.Of(EventsPath));
            Assert.Contains(r.Logs.Lines.Skip(before), l => l.Level == PusheeLogLevel.Warn && l.Message.Contains("not queued"));
        }

        [Fact]
        public void AcceptsTheLimitsThemselves()
        {
            Validation.ValidateCustomEvent(new string('a', 64), null, null);
            Validation.ValidateCustomEvent("A.b:c-d_9", null, null);
            Validation.ValidateCustomEvent("mypushee_x", null, null);
            Validation.ValidateCustomEvent("x", Enumerable.Range(0, 20).ToDictionary(i => "k" + i, i => (object?)i), null);
            Validation.ValidateCustomEvent("x", Map(("s", new string('s', 256)), ("n", -1.5), ("b", false), ("z", null)), null);
            Validation.ValidateCustomEvent("x", new Dictionary<string, object?>(), 1_000_000_000);
            Validation.ValidateCustomEvent("x", null, -1_000_000_000);
        }

        [Fact]
        public async Task RejectsAnInvalidEventEvenBeforeInit()
        {
            Rig r = Rig.Create();
            Assert.Equal(PusheeErrorCode.InvalidEvent, (await Assert.ThrowsAsync<PusheeException>(() => r.Client.TrackEventAsync("pushee_x"))).Code);
            Assert.Equal(PusheeErrorCode.NotInitialized, (await Assert.ThrowsAsync<PusheeException>(() => r.Client.TrackEventAsync("ok"))).Code);
        }

        [Fact]
        public async Task SendsTheContractBatchWithTheAppKeyAndDeviceSecret()
        {
            Exchange example = Contract.Find("POST", "/api/v1/sdk/devices/", 200, e => e.Path.EndsWith("/events"));
            Rig r = Rig.Create();
            await r.InitAsync();
            var events = (List<object?>)Contract.Field(example.Request, "events")!;
            var purchase = (IDictionary<string, object?>)events[0]!;
            Task a = r.Client.TrackEventAsync("purchase", (IDictionary<string, object?>)purchase["properties"]!, 9.99);
            Task b = r.Client.TrackEventAsync("level_up");
            await Task.WhenAll(a, b);

            List<RecordedRequest> sent = r.Server.Of(EventsPath);
            Assert.NotEmpty(sent);
            Assert.Equal("POST", sent[0].Method);
            Assert.Equal("https://pushee.io/api/v1/sdk/devices/" + r.Server.SubscriberId + "/events", sent[0].Url);
            Assert.Equal(Rig.AppKey, sent[0].Headers["X-Pushee-App-Key"]);
            Assert.Equal(r.Secret, sent[0].Headers["X-Pushee-Device-Secret"]);
            // Both events are in one batch when they were queued before the pump ran, else two batches;
            // either way the events on the wire equal the contract example.
            JsonAssert.Equal(events, Flat(r));
        }

        [Fact]
        public async Task OmitsEmptyPropertiesAndAMissingValue()
        {
            Rig r = Rig.Create();
            await r.InitAsync();
            await r.Client.TrackEventAsync("x", new Dictionary<string, object?>());
            JsonAssert.Equal(new List<object?> { new List<object?> { Map(("name", "x")) } }, Bodies(r));
        }

        [Fact]
        public async Task HoldsEventsUntilRegisteredAndSendsBatchesOfAtMost50InOrder()
        {
            Rig r = Rig.Create();
            r.Platform.Token = null;
            await r.InitAsync();
            List<Task> calls = Enumerable.Range(0, 120).Select(i => r.Client.TrackEventAsync("e" + i)).ToList();
            await r.SettleAsync();
            Assert.Empty(r.Server.Requests);

            r.Platform.EmitToken(FakePlatform.IosToken);
            await Task.WhenAll(calls);
            List<List<object?>> batches = Bodies(r);
            Assert.Equal(new[] { 50, 50, 20 }, batches.Select(b => b.Count).ToArray());
            Assert.Equal(Enumerable.Range(0, 120).Select(i => "e" + i).ToArray(), Flat(r).Select(e => (string)Contract.Field(e, "name")!).ToArray());
            Assert.Equal("/api/v1/sdk/devices", r.Server.Requests[0].Path);
        }

        [Fact]
        public async Task DropsTheWholeBatchOn422LogsOnceAndDoesNotRetry()
        {
            Rig r = Rig.Create();
            r.Platform.Token = null;
            await r.InitAsync();
            Task a = r.Client.TrackEventAsync("a");
            Task b = r.Client.TrackEventAsync("b");
            await r.SettleAsync();
            r.Server.Once(EventsPath, new Reply(422, Map(("message", "The events.0.name field is invalid."), ("errors", Map(("events.0.name", new List<object?> { "x" }))))));
            r.Platform.EmitToken(FakePlatform.IosToken);
            await r.SettleAsync();

            var ea = await Assert.ThrowsAsync<PusheeException>(() => a);
            Assert.Equal(PusheeErrorCode.RequestFailed, ea.Code);
            Assert.Equal(422, ea.Status);
            Assert.Equal(new[] { "events.0.name" }, ea.Fields);
            var eb = await Assert.ThrowsAsync<PusheeException>(() => b);
            Assert.Equal(422, eb.Status);
            Assert.Single(r.Server.Of(EventsPath));
            Assert.Equal(0, r.Clock.PendingTimers);
            Assert.Single(r.Logs.Lines, l => l.Level == PusheeLogLevel.Error && l.Message.Contains("422"));

            // The queue carries on with the next event.
            await r.Client.TrackEventAsync("c");
            JsonAssert.Equal(new List<object?> { Map(("name", "c")) }, Bodies(r).Last());
        }

        [Fact]
        public async Task RetriesTheSameBatchAfter5xxAndNetworkErrorsWithGrowingBackoff()
        {
            Rig r = Rig.Create();
            await r.InitAsync();
            r.Server.Once(EventsPath, new Reply(503)).Once(EventsPath, Reply.NetworkError);
            Task done = r.Client.TrackEventAsync("purchase", Map(("sku", "A-1")), 5);
            await r.SettleAsync();
            Assert.Single(r.Server.Of(EventsPath));
            var delays = new List<long>();
            for (int i = 0; i < 2; i++)
            {
                delays.Add(r.Clock.FireNext());
                await r.SettleAsync();
            }

            await done;
            Assert.Equal(new long[] { 1000, 2000 }, delays);
            List<List<object?>> sent = Bodies(r);
            Assert.Equal(3, sent.Count);
            Assert.Single(sent.Select(b => PusheeJson.Serialize(b)).Distinct());
            Assert.Equal(0, r.Clock.PendingTimers);
        }

        [Fact]
        public async Task WaitsAtLeastRetryAfterSecondsAfterA429()
        {
            Rig r = Rig.Create();
            await r.InitAsync();
            r.Server.Once(EventsPath, new Reply(429, Contract.Examples["rate-limited"], new Dictionary<string, string> { ["Retry-After"] = "20" }));
            Task done = r.Client.TrackEventAsync("x");
            await r.SettleAsync();
            r.Clock.Advance(19_999);
            await r.SettleAsync();
            Assert.Single(r.Server.Of(EventsPath));
            r.Clock.Advance(1_001);
            await r.SettleAsync();
            await done;
            Assert.Equal(2, r.Server.Of(EventsPath).Count);
        }

        [Fact]
        public async Task RegistersAgainAfterA401AndRetriesTheBatchOnceASecond401IsFinal()
        {
            object? unauth = Contract.Examples["unauthenticated"];
            Rig r = Rig.Create();
            await r.InitAsync();
            r.Server.Once(EventsPath, new Reply(401, unauth));
            await r.Client.TrackEventAsync("x");
            Assert.Equal(new[] { "devices", "events", "devices", "events" }, r.Server.Requests.Select(q => q.Path.Split('/').Last()).ToArray());

            r.Server.Once(EventsPath, new Reply(401, unauth)).Once(EventsPath, new Reply(401, unauth));
            var e = await Assert.ThrowsAsync<PusheeException>(() => r.Client.TrackEventAsync("y"));
            Assert.Equal(PusheeErrorCode.Unauthenticated, e.Code);
            Assert.Equal(4, r.Server.Of(EventsPath).Count);
            Assert.Equal(3, r.Server.Of("/api/v1/sdk/devices").Count);
        }

        [Fact]
        public async Task DropsEventsThatWaitedLongerThan24Hours()
        {
            Rig r = Rig.Create();
            await r.InitAsync();
            r.Server.Once(EventsPath, Reply.NetworkError);
            Task old = r.Client.TrackEventAsync("old");
            await r.SettleAsync();
            r.Clock.Advance(PusheeClient.CustomEventTtlMs + 1); // fires the retry; the event is too old by then
            await r.SettleAsync();
            Task fresh = r.Client.TrackEventAsync("fresh");
            await r.SettleAsync();
            Assert.Equal(PusheeErrorCode.RequestFailed, (await Assert.ThrowsAsync<PusheeException>(() => old)).Code);
            await fresh;
            JsonAssert.Equal(
                new List<object?> { new List<object?> { Map(("name", "old")) }, new List<object?> { Map(("name", "fresh")) } },
                Bodies(r));
        }

        [Fact]
        public async Task KeepsAtMost1000WaitingAndDropsTheOldestFirst()
        {
            Rig r = Rig.Create();
            r.Platform.Token = null;
            await r.InitAsync();
            List<Task> calls = Enumerable.Range(0, PusheeClient.MaxQueuedCustomEvents + 2).Select(i => r.Client.TrackEventAsync("e" + i)).ToList();
            await r.SettleAsync();
            Assert.Equal(PusheeErrorCode.RequestFailed, (await Assert.ThrowsAsync<PusheeException>(() => calls[0])).Code);
            Assert.Equal(PusheeErrorCode.RequestFailed, (await Assert.ThrowsAsync<PusheeException>(() => calls[1])).Code);
            r.Platform.EmitToken(FakePlatform.IosToken);
            await Task.WhenAll(calls.Skip(2));
            List<string> names = Flat(r).Select(e => (string)Contract.Field(e, "name")!).ToList();
            Assert.Equal(PusheeClient.MaxQueuedCustomEvents, names.Count);
            Assert.Equal("e2", names[0]);
        }

        [Fact]
        public async Task AttachesTheOpenedNotificationWithin24HoursNotAfter()
        {
            Rig r = Rig.Create();
            await r.InitAsync();
            await r.Client.TrackEventAsync("before");
            r.Platform.EmitOpened(IosPayload);
            await r.SettleAsync();

            await r.Client.TrackEventAsync("purchase", Map(("sku", "A-1")), 9.99);
            r.Clock.Shift(PusheeClient.AttributionWindowMs);
            await r.Client.TrackEventAsync("edge");
            r.Clock.Shift(1);
            await r.Client.TrackEventAsync("late");

            JsonAssert.Equal(
                new List<object?>
                {
                    Map(("name", "before")),
                    Map(("name", "purchase"), ("properties", Map(("sku", "A-1"))), ("value", 9.99), ("notification", OpenedId)),
                    Map(("name", "edge"), ("notification", OpenedId)),
                    Map(("name", "late")),
                },
                Flat(r));
        }

        [Fact]
        public async Task UsesTheMostRecentOpenIncludingTrackNotificationEventButNotReceived()
        {
            Rig r = Rig.Create();
            await r.InitAsync();
            r.Platform.EmitOpened(IosPayload, "track");
            await r.Client.TrackNotificationEventAsync("01ARZ3NDEKTSV4RRFFQ69G5FAV", PusheeEventType.Clicked);
            await r.Client.TrackNotificationEventAsync("01BX5ZZKBKACTAV9WEVGEMMVRZ", PusheeEventType.Received);
            await r.Client.TrackEventAsync("x");
            JsonAssert.Equal(new List<object?> { Map(("name", "x"), ("notification", "01ARZ3NDEKTSV4RRFFQ69G5FAV")) }, Flat(r));
        }

        [Fact]
        public async Task RemembersTheOpenAcrossLaunches()
        {
            Rig first = Rig.Create();
            await first.InitAsync();
            first.Platform.EmitOpened(IosPayload);
            await first.SettleAsync();
            JsonAssert.Equal(
                Map(("id", OpenedId), ("at", first.Clock.T)),
                PusheeJson.Parse(first.Store.Get(PusheeStorageKeys.LastOpened)!));

            first.Clock.Shift(60 * 60_000);
            Rig next = Rig.Create(PusheePlatform.Ios, first.Store, first.Server, first.Clock);
            await next.InitAsync();
            await next.Client.TrackEventAsync("after_restart");
            JsonAssert.Equal(Map(("name", "after_restart"), ("notification", OpenedId)), Flat(next).Last());
        }

        [Fact]
        public async Task OnlyTheTimeOfTrackingCountsForAttribution()
        {
            Rig r = Rig.Create();
            r.Platform.Token = null;
            await r.InitAsync();
            Task early = r.Client.TrackEventAsync("early");
            await r.SettleAsync();
            r.Platform.EmitOpened(IosPayload);
            Task late = r.Client.TrackEventAsync("late");
            r.Platform.EmitToken(FakePlatform.IosToken);
            await Task.WhenAll(early, late);
            JsonAssert.Equal(new List<object?> { Map(("name", "early")), Map(("name", "late"), ("notification", OpenedId)) }, Flat(r));
        }
    }
}
