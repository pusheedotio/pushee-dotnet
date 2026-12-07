using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Pushee.Tests.Support;
using Xunit;

namespace Pushee.Tests
{
    /// <summary>
    /// Privacy consent mode (ConsentRequired + SetConsentGivenAsync): nothing is sent or stored for
    /// sending before consent, identity and tag calls are replayed after it, revoking stops every
    /// request and keeps the device secret.
    /// </summary>
    public class ConsentTests
    {
        private static Dictionary<string, object?> Tags(string key, object? value) => new Dictionary<string, object?> { [key] = value };

        private static Dictionary<string, object?> Payload(string id) => new Dictionary<string, object?>
        {
            ["pushee"] = new Dictionary<string, object?> { ["id"] = id },
        };

        [Fact]
        public async Task SendsAndStoresNothingBeforeConsent()
        {
            Rig r = Rig.Create();
            await r.InitAsync(o => o.ConsentRequired = true);
            r.Platform.EmitToken(new string('b', 64));
            r.Platform.EmitReceived(Payload("n1"));
            r.Platform.EmitForeground();
            await r.Client.TrackNotificationEventAsync("n1", PusheeEventType.Opened);
            await r.Client.TrackEventAsync("purchase");
            await r.SettleAsync();

            Assert.Empty(r.Server.Requests);
            Assert.Null(r.Store.Get(PusheeStorageKeys.DeviceSecret));
            Assert.Null(r.Store.Get(PusheeStorageKeys.DeviceId));
            Assert.False(r.Client.IsConsentGiven);
            Assert.Null(r.Client.SubscriberId);
        }

        [Fact]
        public async Task KeepsLoginAndTagsInMemoryAndReplaysThemAfterConsent()
        {
            Rig r = Rig.Create();
            await r.InitAsync(o => o.ConsentRequired = true);
            Task<IdentityResult> login = r.Client.LoginAsync("user-42");
            Task<IReadOnlyDictionary<string, string>> tags = r.Client.SetTagsAsync(Tags("plan", "pro"));
            // Invalid input still fails at once.
            await Assert.ThrowsAsync<PusheeException>(() => r.Client.SetTagsAsync(Tags("pushee_x", "1")));
            await r.SettleAsync();
            Assert.Empty(r.Server.Requests);
            Assert.Null(r.Store.Get(PusheeStorageKeys.ExternalId));

            await r.Client.SetConsentGivenAsync(true);
            Assert.Equal("user-42", (await login).ExternalId);
            JsonAssert.Equal(Tags("plan", "pro"), await tags);
            await r.SettleAsync();

            List<string> paths = r.Server.Requests.Select(q => q.Path).ToList();
            Assert.Equal("/api/v1/sdk/devices", paths[0]);
            Assert.Contains(paths, p => p.EndsWith("/identity"));
            Assert.Contains(paths, p => p.EndsWith("/tags"));
            Assert.Equal("1", r.Store.Get(PusheeStorageKeys.ConsentGiven));
            Assert.True(r.Client.IsConsentGiven);
        }

        [Fact]
        public async Task DropsCustomEventsUntilConsent()
        {
            Rig r = Rig.Create();
            await r.InitAsync(o => o.ConsentRequired = true);
            await r.Client.TrackEventAsync("purchase", Tags("sku", "A-1"), 9.99);
            await r.SettleAsync();
            Assert.Empty(r.Server.Requests);

            await r.Client.SetConsentGivenAsync(true);
            await r.SettleAsync();
            Assert.DoesNotContain(r.Server.Requests, q => q.Path.EndsWith("/events"));
            Assert.Single(r.Server.Of("/api/v1/sdk/devices"));
        }

        [Fact]
        public async Task RemembersConsentAcrossLaunches()
        {
            Rig first = Rig.Create();
            await first.Client.SetConsentGivenAsync(true); // before init is fine
            await first.InitAsync(o => o.ConsentRequired = true);
            Assert.Single(first.Server.Of("/api/v1/sdk/devices"));

            Rig next = Rig.Create(PusheePlatform.Ios, first.Store, first.Server);
            await next.InitAsync(o => o.ConsentRequired = true);
            Assert.Equal(2, first.Server.Of("/api/v1/sdk/devices").Count);
        }

        [Fact]
        public async Task RevokingStopsEveryRequestAndKeepsTheSecret()
        {
            Rig r = Rig.Create();
            await r.InitAsync(o => o.ConsentRequired = true);
            await r.Client.SetConsentGivenAsync(true);
            await r.SettleAsync();
            string? secret = r.Secret;
            Assert.NotNull(secret);
            int before = r.Server.Requests.Count;

            await r.Client.SetConsentGivenAsync(false);
            r.Platform.EmitToken(new string('c', 64));
            r.Platform.Permission = PermissionStatus.Denied;
            r.Platform.EmitForeground();
            await r.Client.TrackNotificationEventAsync("n1", PusheeEventType.Opened);
            Task<IReadOnlyDictionary<string, string>> tags = r.Client.SetTagsAsync(Tags("plan", "free"));
            await r.SettleAsync();
            Assert.Equal(before, r.Server.Requests.Count);
            Assert.Equal(secret, r.Secret);
            Assert.Equal("0", r.Store.Get(PusheeStorageKeys.ConsentGiven));

            await r.Client.SetConsentGivenAsync(true);
            JsonAssert.Equal(Tags("plan", "free"), await tags);
            await r.SettleAsync();
            RecordedRequest last = r.Server.Of("/api/v1/sdk/devices").Last();
            Assert.Equal(secret, Contract.Field(last.Body, "device_secret"));
            Assert.Equal(new string('c', 64), Contract.Field(last.Body, "token"));
            Assert.Empty(r.Server.Of("/api/v1/sdk/events"));
        }

        [Fact]
        public async Task ChangesNothingWithoutConsentRequired()
        {
            Rig r = Rig.Create();
            await r.InitAsync();
            Assert.True(r.Client.IsConsentGiven);
            List<RecordedRequest> regs = r.Server.Of("/api/v1/sdk/devices");
            Assert.Single(regs);
            Assert.Equal(FakePlatform.IosToken, Contract.Field(regs[0].Body, "token"));
        }
    }
}
