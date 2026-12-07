using System;
using System.Collections.Generic;
using System.IO;
using Pushee.Tests.Support;
using Xunit;

namespace Pushee.Tests
{
    public class UnitTests
    {
        [Fact]
        public void BacksOffExponentiallyWithJitterCappedAtFiveMinutes()
        {
            Assert.Equal(500, Backoff.Delay(0, 0));
            Assert.Equal(1000, Backoff.Delay(0, 1));
            Assert.Equal(2000, Backoff.Delay(1, 1));
            Assert.Equal(4000, Backoff.Delay(2, 1));
            Assert.Equal(Backoff.CapMs, Backoff.Delay(30, 1));
            Assert.Equal(Backoff.CapMs / 2, Backoff.Delay(30, 0));
        }

        [Fact]
        public void ReadsRetryAfterAsIntegerSecondsOnly()
        {
            Assert.Equal(30, Backoff.ParseRetryAfter("30"));
            Assert.Equal(7, Backoff.ParseRetryAfter(" 7 "));
            Assert.Null(Backoff.ParseRetryAfter("Wed, 21 Oct 2015 07:28:00 GMT"));
            Assert.Null(Backoff.ParseRetryAfter(null));
            Assert.Null(Backoff.ParseRetryAfter("7\n"  + "8"));
        }

        [Fact]
        public void ClassifiesStatusesAsTheContractsTableSays()
        {
            Assert.Equal(OutcomeKind.Ok, ApiOutcome.Classify(201, new Dictionary<string, object?>(), null).Kind);
            Assert.Equal(OutcomeKind.Ok, ApiOutcome.Classify(204, null, null).Kind);
            ApiOutcome server = ApiOutcome.Classify(500, null, null);
            Assert.Equal(OutcomeKind.Retry, server.Kind);
            Assert.Null(server.RetryAfterSeconds);
            Assert.Equal(OutcomeKind.Retry, ApiOutcome.Classify(503, null, null).Kind);
            ApiOutcome limited = ApiOutcome.Classify(429, Contract.Examples["rate-limited"], "12");
            Assert.Equal(OutcomeKind.Retry, limited.Kind);
            Assert.Equal(12, limited.RetryAfterSeconds);
            Assert.Equal(OutcomeKind.Unauthenticated, ApiOutcome.Classify(401, Contract.Examples["unauthenticated"], null).Kind);
            ApiOutcome limit = ApiOutcome.Classify(402, Contract.Examples["subscriber-limit-reached"], null);
            Assert.Equal(OutcomeKind.Limit, limit.Kind);
            Assert.Equal("subscriber_limit_reached", limit.Code);
            ApiOutcome notFound = ApiOutcome.Classify(404, new Dictionary<string, object?> { ["message"] = "Not found." }, null);
            Assert.Equal(OutcomeKind.Fail, notFound.Kind);
            Assert.Empty(notFound.Fields);
            ApiOutcome invalid = ApiOutcome.Classify(422, PusheeJson.Parse("{\"message\":\"x\",\"errors\":{\"token\":[\"x\"]}}"), null);
            Assert.Equal(OutcomeKind.Fail, invalid.Kind);
            Assert.Equal("token", Assert.Single(invalid.Fields));
            Assert.Equal(OutcomeKind.Fail, ApiOutcome.Classify(413, null, null).Kind);
        }

        [Fact]
        public void JsonRoundTripsTheContractFixture()
        {
            string raw = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, Contract.FixtureFile));
            object? parsed = PusheeJson.Parse(raw);
            object? again = PusheeJson.Parse(PusheeJson.Serialize(parsed));
            JsonAssert.Equal(parsed, again);
            Assert.Equal(PusheeJson.Serialize(parsed), PusheeJson.Serialize(again));
        }

        [Fact]
        public void JsonWritesLikeJsonStringify()
        {
            var value = new Dictionary<string, object?>
            {
                ["s"] = "a\"b\\c\n\u0001ä",
                ["i"] = 7,
                ["d"] = 9.99,
                ["whole"] = 7.0,
                ["neg"] = -1.5,
                ["t"] = true,
                ["n"] = null,
                ["list"] = new List<object?> { 1L, "x" },
            };
            Assert.Equal("{\"s\":\"a\\\"b\\\\c\\n\\u0001ä\",\"i\":7,\"d\":9.99,\"whole\":7,\"neg\":-1.5,\"t\":true,\"n\":null,\"list\":[1,\"x\"]}", PusheeJson.Serialize(value));
            Assert.Throws<ArgumentException>(() => PusheeJson.Serialize(double.NaN));
        }

        [Fact]
        public void JsonParsesEscapesNumbersAndRejectsGarbage()
        {
            var map = (Dictionary<string, object?>)PusheeJson.Parse("{\"a\":\"\\u00e4\\n\",\"b\":-12,\"c\":1.5e2,\"d\":[true,false,null],\"e\":{}}")!;
            Assert.Equal("ä\n", map["a"]);
            Assert.Equal(-12L, map["b"]);
            Assert.Equal(150.0, map["c"]);
            Assert.Equal(3, ((List<object?>)map["d"]!).Count);
            Assert.Empty((Dictionary<string, object?>)map["e"]!);
            foreach (string bad in new[] { "", "{", "[1,]", "{\"a\" 1}", "tru", "01x", "\"abc", "{} x", "1e999" })
            {
                Assert.False(PusheeJson.TryParse(bad, out _), bad);
            }
        }

        [Fact]
        public void Base64UrlSecretsHaveTheContractShape()
        {
            string secret = Credentials.GenerateDeviceSecret(new SystemRandomSource());
            Assert.Matches("^[A-Za-z0-9_-]{43}$", secret);
            Assert.Equal("-_8", Credentials.Base64Url(new byte[] { 0xfb, 0xff }).Substring(0, 3));
        }

        [Fact]
        public void ParsesTheContractsIosPayload()
        {
            AssertExpected(PayloadParser.ParseIos(Contract.Example("payload-ios")));
        }

        [Fact]
        public void ParsesTheContractsAndroidPayload()
        {
            IDictionary<string, object?> android = Contract.Example("payload-android");
            var data = (IDictionary<string, object?>)android["data"]!;
            var notification = (IDictionary<string, object?>)android["notification"]!;
            AssertExpected(PayloadParser.ParseAndroid(data, (string)notification["title"]!, (string)notification["body"]!));
        }

        [Fact]
        public void DropsFcmIntentExtrasFromTheDataOfABackgroundTap()
        {
            var data = new Dictionary<string, object?>((IDictionary<string, object?>)Contract.Example("payload-android")["data"]!)
            {
                ["google.message_id"] = "0:123",
                ["gcm.n.e"] = "1",
                ["from"] = "1234",
                ["collapse_key"] = "order-1042",
            };
            JsonAssert.Equal(new Dictionary<string, object?> { ["order_id"] = "1042", ["deep_link"] = "acme://orders/1042" }, PayloadParser.ParseAndroid(data).Data);
        }

        [Fact]
        public void TheExpectedNotificationMatchesThePayloadInputExample()
        {
            IDictionary<string, object?> input = Contract.Example("payload-input");
            PusheeNotification n = PayloadParser.ParseIos(Contract.Example("payload-ios"));
            Assert.Equal(input["title"], n.Title);
            Assert.Equal(input["body"], n.Body);
            Assert.Equal(input["image_url"], n.ImageUrl);
            JsonAssert.Equal(input["data"], n.Data);
            JsonAssert.Equal(input["actions"], ActionsAsJson(n));
        }

        [Fact]
        public void IgnoresMalformedActions()
        {
            var payload = new Dictionary<string, object?> { ["pushee_id"] = "n1", ["pushee_actions"] = "not json" };
            Assert.Empty(PayloadParser.ParseAndroid(payload).Actions);
            payload["pushee_actions"] = "[{\"id\":\"a\"},{\"id\":\"b\",\"title\":\"B\"},3]";
            PusheeAction only = Assert.Single(PayloadParser.ParseAndroid(payload).Actions);
            Assert.Equal("b", only.Id);
        }

        [Fact]
        public void SanitizesVersionsAndModels()
        {
            Assert.Equal("1.0.0+42", Registration.SanitizeVersion(" 1.0.0+42 "));
            Assert.Null(Registration.SanitizeVersion("1.0\n"  + "2"));
            Assert.Null(Registration.SanitizeVersion(null));
            Assert.Equal("Pixel 8 (Pro)", Registration.SanitizeDeviceModel("Pixel 8 (Pro)"));
            Assert.Null(Registration.SanitizeDeviceModel("Pixel 8™"));
        }

        private static void AssertExpected(PusheeNotification n)
        {
            Assert.Equal("01jc5x3k9m2v7n4q8r6t0y1zab", n.NotificationId);
            Assert.Equal("Order shipped", n.Title);
            Assert.Equal("Your order #1042 is on its way.", n.Body);
            Assert.Equal("https://cdn.example.com/orders/1042.jpg", n.ImageUrl);
            JsonAssert.Equal(new Dictionary<string, object?> { ["order_id"] = "1042", ["deep_link"] = "acme://orders/1042" }, n.Data);
            JsonAssert.Equal(PusheeJson.Parse("[{\"id\":\"track\",\"title\":\"Track\"},{\"id\":\"dismiss\",\"title\":\"Dismiss\"}]"), ActionsAsJson(n));
        }

        private static List<object?> ActionsAsJson(PusheeNotification n)
        {
            var list = new List<object?>();
            foreach (PusheeAction a in n.Actions)
            {
                list.Add(new Dictionary<string, object?> { ["id"] = a.Id, ["title"] = a.Title });
            }

            return list;
        }
    }

    public class ContractSyncTests
    {
        /// <summary>
        /// contract-examples.json must equal the example blocks of docs/sdk-contract.md. Refresh it from
        /// the Expo SDK's copy (`UPDATE_CONTRACT_FIXTURES=1 npm test` in sdks/react-native-expo, then copy
        /// the file). Outside the monorepo (no docs/) there is nothing to compare with.
        /// </summary>
        [Fact]
        public void TheFixtureEqualsTheExampleBlocksOfTheContract()
        {
            string? path = Contract.FindContractMarkdown();
            if (path == null)
            {
                return;
            }

            Dictionary<string, object?> fresh = Contract.ParseMarkdown(File.ReadAllText(path));
            JsonAssert.Equal(fresh, Contract.Fixture);
        }

        [Fact]
        public void TheFixtureIsTheSameFileTheExpoSdkTestsRead()
        {
            string? contract = Contract.FindContractMarkdown();
            if (contract == null)
            {
                return;
            }

            string root = Path.GetDirectoryName(Path.GetDirectoryName(contract)!)!;
            string expo = Path.Combine(root, "sdks", "react-native-expo", "src", "__tests__", "contract", Contract.FixtureFile);
            if (!File.Exists(expo))
            {
                return;
            }

            Assert.Equal(File.ReadAllText(expo), File.ReadAllText(Path.Combine(AppContext.BaseDirectory, Contract.FixtureFile)));
        }
    }
}
