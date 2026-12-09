using System.Threading.Tasks;
using Pushee.Tests.Support;
using Xunit;

namespace Pushee.Tests
{
    public class TokenRetryTests
    {
        [Fact]
        public async Task FetchesTheTokenAgainWhenTheAppComesToTheForegroundAfterAFailedFetch()
        {
            Rig r = Rig.Create(Pushee.PusheePlatform.Android);
            r.Platform.Token = null; // Firebase failed to deliver a token at launch (e.g. FIS unavailable)
            await r.InitAsync();
            Assert.Empty(r.Server.Of("/api/v1/sdk/devices"));
            Assert.Null(r.Client.SubscriberId);

            r.Platform.Token = FakePlatform.AndroidToken; // Firebase recovered, but sends no onNewToken
            r.Platform.EmitForeground();
            await r.SettleAsync();

            Assert.Single(r.Server.Of("/api/v1/sdk/devices"));
            Assert.NotNull(r.Client.SubscriberId);
        }
    }
}
