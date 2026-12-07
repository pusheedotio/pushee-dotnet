using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Pushee.Tests.Support
{
    /// <summary>The platform layer as the tests script it (mirrors the Expo SDK's FakeNative).</summary>
    public sealed class FakePlatform : IPusheePlatform, ILaunchUrlOpener
    {
        public const string IosToken = "a1b2c3d4e5f60718293a4b5c6d7e8f90a1b2c3d4e5f60718293a4b5c6d7e8f90";
        public const string AndroidToken = "fcm-token-example:APA91bH-example_registration.token";

        public FakePlatform(PusheePlatform platform = PusheePlatform.Ios)
        {
            Device = new DeviceInfo
            {
                Platform = platform,
                AppIdentifier = "com.acme.app",
                Timezone = "Europe/Berlin",
                Language = "de-DE",
                Country = "DE",
                ApnsEnvironment = platform == PusheePlatform.Ios ? "sandbox" : null,
            };
            Token = platform == PusheePlatform.Ios ? IosToken : AndroidToken;
        }

        public event Action<string> PushTokenChanged = delegate { };

        public event Action<NativeNotification> NotificationReceived = delegate { };

        public event Action<NativeNotification> NotificationOpened = delegate { };

        public event Action Foregrounded = delegate { };

        public DeviceInfo Device { get; set; }

        public PermissionStatus Permission { get; set; } = PermissionStatus.Granted;

        public string? Token { get; set; }

        public List<BufferedNotification> Pending { get; set; } = new List<BufferedNotification>();

        public int DeletedTokens { get; private set; }

        public string? NextTokenAfterDelete { get; set; }

        public Task<DeviceInfo> GetDeviceInfoAsync()
        {
            return Task.FromResult(new DeviceInfo
            {
                Platform = Device.Platform,
                AppIdentifier = Device.AppIdentifier,
                Timezone = Device.Timezone,
                Language = Device.Language,
                Country = Device.Country,
                ApnsEnvironment = Device.ApnsEnvironment,
                AppVersion = Device.AppVersion,
                OsVersion = Device.OsVersion,
                DeviceModel = Device.DeviceModel,
            });
        }

        public Task<PermissionStatus> GetPermissionStatusAsync() => Task.FromResult(Permission);

        public Task<PermissionStatus> RequestPermissionAsync()
        {
            if (Permission == PermissionStatus.NotDetermined)
            {
                Permission = PermissionStatus.Granted;
            }

            return Task.FromResult(Permission);
        }

        public Task<string?> GetPushTokenAsync() => Task.FromResult(Token);

        public Task DeletePushTokenAsync()
        {
            DeletedTokens++;
            Token = NextTokenAfterDelete;
            return Task.CompletedTask;
        }

        public IReadOnlyList<BufferedNotification> TakePendingEvents()
        {
            List<BufferedNotification> pending = Pending;
            Pending = new List<BufferedNotification>();
            return pending;
        }

        public void EmitToken(string token) => PushTokenChanged(token);

        public void EmitReceived(IDictionary<string, object?> payload, string? title = null, string? body = null)
        {
            NotificationReceived(new NativeNotification { Payload = payload, Title = title, Body = body });
        }

        public void EmitOpened(IDictionary<string, object?> payload, string? actionId = null, string? title = null, string? body = null)
        {
            NotificationOpened(new NativeNotification { Payload = payload, Title = title, Body = body, ActionId = actionId });
        }

        public void EmitForeground() => Foregrounded();

        /// <summary>Launch URLs the client handed to the platform.</summary>
        public List<Uri> OpenedUrls { get; } = new List<Uri>();

        public void OpenLaunchUrl(Uri url) => OpenedUrls.Add(url);
    }

    public sealed class RecordedRequest
    {
        public string Method { get; set; } = string.Empty;

        public string Url { get; set; } = string.Empty;

        public string Path { get; set; } = string.Empty;

        public Dictionary<string, string> Headers { get; set; } = new Dictionary<string, string>();

        public object? Body { get; set; }

        public bool HasBody { get; set; }
    }

    public sealed class Reply
    {
        public static readonly Reply NetworkError = new Reply(0) { IsNetworkError = true };

        public Reply(int status, object? body = null, Dictionary<string, string>? headers = null)
        {
            Status = status;
            Body = body;
            Headers = headers ?? new Dictionary<string, string>();
        }

        public int Status { get; }

        public object? Body { get; }

        public Dictionary<string, string> Headers { get; }

        public bool IsNetworkError { get; private set; }
    }

    /// <summary>A scripted Pushee server: replies come from per-route queues, then from the default handler.</summary>
    public sealed class FakeServer : IHttpTransport
    {
        private readonly object _gate = new object();
        private readonly List<RecordedRequest> _requests = new List<RecordedRequest>();
        private readonly List<(Func<RecordedRequest, bool> Match, Reply Reply)> _scripted = new List<(Func<RecordedRequest, bool>, Reply)>();

        public string SubscriberId { get; set; } = "01jc5x3k9m2v7n4q8r6t0y1zab";

        public bool IdentityRequired { get; set; }

        public bool IdentityVerified { get; set; }

        public Action<string>? OnRequest { get; set; }

        public List<RecordedRequest> Requests
        {
            get
            {
                lock (_gate)
                {
                    return _requests.ToList();
                }
            }
        }

        public FakeServer Once(string path, Reply reply)
        {
            return Once(r => r.Path == path, reply);
        }

        public FakeServer Once(Regex path, Reply reply)
        {
            return Once(r => path.IsMatch(r.Path), reply);
        }

        public List<RecordedRequest> Of(string path) => Requests.Where(r => r.Path == path).ToList();

        public List<RecordedRequest> Of(Regex path) => Requests.Where(r => path.IsMatch(r.Path)).ToList();

        public Task<HttpResult> SendAsync(HttpRequestData request, CancellationToken cancellationToken)
        {
            string path = Regex.Replace(request.Url, "^https?://[^/]+", string.Empty);
            var recorded = new RecordedRequest
            {
                Method = request.Method,
                Url = request.Url,
                Path = path,
                Headers = request.Headers.ToDictionary(h => h.Key, h => h.Value),
                Body = request.Body == null ? null : PusheeJson.Parse(request.Body),
                HasBody = request.Body != null,
            };
            OnRequest?.Invoke(path);
            Reply reply;
            lock (_gate)
            {
                _requests.Add(recorded);
                int i = _scripted.FindIndex(s => s.Match(recorded));
                if (i >= 0)
                {
                    reply = _scripted[i].Reply;
                    _scripted.RemoveAt(i);
                }
                else
                {
                    reply = Fallback(recorded);
                }
            }

            if (reply.IsNetworkError)
            {
                return Task.FromException<HttpResult>(new HttpRequestException("Network request failed"));
            }

            string text = reply.Body == null ? string.Empty : PusheeJson.Serialize(reply.Body);
            string? retryAfter = reply.Headers.TryGetValue("Retry-After", out string? ra) ? ra : null;
            return Task.FromResult(new HttpResult(reply.Status, text, retryAfter));
        }

        private FakeServer Once(Func<RecordedRequest, bool> match, Reply reply)
        {
            lock (_gate)
            {
                _scripted.Add((match, reply));
            }

            return this;
        }

        private Reply Fallback(RecordedRequest req)
        {
            if (req.Path == "/api/v1/sdk/devices")
            {
                return new Reply(201, new Dictionary<string, object?>
                {
                    ["id"] = SubscriberId,
                    ["identity"] = new Dictionary<string, object?> { ["required"] = IdentityRequired, ["verified"] = IdentityVerified },
                });
            }

            if (req.Path.EndsWith("/identity", StringComparison.Ordinal))
            {
                object? externalId = Contract.Field(req.Body, "external_id");
                bool hasHash = req.Body is IDictionary<string, object?> b && b.ContainsKey("identity_hash");
                return new Reply(200, new Dictionary<string, object?>
                {
                    ["id"] = SubscriberId,
                    ["external_id"] = externalId,
                    ["identity_verified"] = hasHash && externalId != null,
                });
            }

            if (req.Path.EndsWith("/tags", StringComparison.Ordinal))
            {
                var tags = (IDictionary<string, object?>)Contract.Field(req.Body, "tags")!;
                var result = new SortedDictionary<string, object?>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, object?> pair in tags)
                {
                    if (pair.Value == null)
                    {
                        continue;
                    }

                    string value = PusheeJson.ToScalarString(pair.Value);
                    if (value.Trim().Length > 0)
                    {
                        result[pair.Key] = value;
                    }
                }

                return new Reply(200, new Dictionary<string, object?> { ["tags"] = new Dictionary<string, object?>(result) });
            }

            if (req.Path == "/api/v1/sdk/events")
            {
                return new Reply(204);
            }

            if (Regex.IsMatch(req.Path, "^/api/v1/sdk/devices/[^/]+/events$"))
            {
                var events = (List<object?>)Contract.Field(req.Body, "events")!;
                return new Reply(200, new Dictionary<string, object?> { ["accepted"] = (long)events.Count });
            }

            return new Reply(404, new Dictionary<string, object?> { ["message"] = "Not found." });
        }
    }

    public sealed class MemoryStore : ISecureStore
    {
        public ConcurrentDictionary<string, string> Items { get; } = new ConcurrentDictionary<string, string>();

        public bool FailReads { get; set; }

        public bool FailWrites { get; set; }

        public Action<string>? OnWrite { get; set; }

        public string? Get(string key) => Items.TryGetValue(key, out string? v) ? v : null;

        public Task<string?> GetAsync(string key)
        {
            if (FailReads)
            {
                return Task.FromException<string?>(new InvalidOperationException("keychain locked"));
            }

            return Task.FromResult(Get(key));
        }

        public Task SetAsync(string key, string value)
        {
            if (FailWrites)
            {
                return Task.FromException(new InvalidOperationException("keychain full"));
            }

            OnWrite?.Invoke(key);
            Items[key] = value;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string key)
        {
            Items.TryRemove(key, out _);
            return Task.CompletedTask;
        }
    }

    /// <summary>A clock that only moves when the test says so; timers fire on <see cref="Advance"/>.</summary>
    public sealed class ManualScheduler : IScheduler
    {
        private readonly object _gate = new object();
        private readonly List<Timer> _timers = new List<Timer>();

        public long T { get; private set; } = 1_700_000_000_000;

        public DateTimeOffset Now
        {
            get
            {
                lock (_gate)
                {
                    return DateTimeOffset.FromUnixTimeMilliseconds(T);
                }
            }
        }

        public int PendingTimers
        {
            get
            {
                lock (_gate)
                {
                    return _timers.Count;
                }
            }
        }

        public IDisposable Schedule(TimeSpan delay, Action action)
        {
            lock (_gate)
            {
                var timer = new Timer(this, T + (long)delay.TotalMilliseconds, (long)delay.TotalMilliseconds, action);
                _timers.Add(timer);
                return timer;
            }
        }

        /// <summary>Moves time forward without firing timers (like `clock.t += ms` in the Expo tests).</summary>
        public void Shift(long ms)
        {
            lock (_gate)
            {
                T += ms;
            }
        }

        /// <summary>Moves time forward and fires due timers.</summary>
        public void Advance(long ms)
        {
            List<Timer> due;
            lock (_gate)
            {
                T += ms;
                due = _timers.Where(t => t.At <= T).ToList();
                _timers.RemoveAll(t => t.At <= T);
            }

            foreach (Timer timer in due)
            {
                timer.Action();
            }
        }

        /// <summary>Fires the next timer, whatever its delay; returns its delay.</summary>
        public long FireNext()
        {
            Timer next;
            lock (_gate)
            {
                next = _timers.OrderBy(t => t.At).FirstOrDefault() ?? throw new InvalidOperationException("no timer pending");
            }

            Advance(next.At - T);
            return next.Ms;
        }

        private void Remove(Timer timer)
        {
            lock (_gate)
            {
                _timers.Remove(timer);
            }
        }

        private sealed class Timer : IDisposable
        {
            private readonly ManualScheduler _owner;

            public Timer(ManualScheduler owner, long at, long ms, Action action)
            {
                _owner = owner;
                At = at;
                Ms = ms;
                Action = action;
            }

            public long At { get; }

            public long Ms { get; }

            public Action Action { get; }

            public void Dispose() => _owner.Remove(this);
        }
    }

    public sealed class FakeRandom : IRandomSource
    {
        public string? Uuid { get; set; }

        public double Jitter { get; set; } = 1;

        public byte[] GetBytes(int count) => RandomNumberGenerator.GetBytes(count);

        public string NewUuid() => Uuid ?? Guid.NewGuid().ToString();

        public double NextDouble() => Jitter;
    }

    public sealed class ListLogSink : ILogSink
    {
        private readonly ConcurrentQueue<(PusheeLogLevel Level, string Message)> _lines = new ConcurrentQueue<(PusheeLogLevel, string)>();

        public List<(PusheeLogLevel Level, string Message)> Lines => _lines.ToList();

        public void Write(PusheeLogLevel level, string message) => _lines.Enqueue((level, message));
    }

    /// <summary>One client with its fakes (mirrors the Expo SDK's `rig`).</summary>
    public sealed class Rig
    {
        public const string AppKey = "pk_test_app_key_0123456789";

        private Rig(PusheeClient client, FakePlatform platform, FakeServer server, MemoryStore store, ManualScheduler clock, FakeRandom random, ListLogSink logs)
        {
            Client = client;
            Platform = platform;
            Server = server;
            Store = store;
            Clock = clock;
            Random = random;
            Logs = logs;
        }

        public PusheeClient Client { get; }

        public FakePlatform Platform { get; }

        public FakeServer Server { get; }

        public MemoryStore Store { get; }

        public ManualScheduler Clock { get; }

        public FakeRandom Random { get; }

        public ListLogSink Logs { get; }

        public string? Secret => Store.Get(PusheeStorageKeys.DeviceSecret);

        public static Rig Create(
            PusheePlatform platform = PusheePlatform.Ios,
            MemoryStore? store = null,
            FakeServer? server = null,
            ManualScheduler? clock = null,
            FakePlatform? fakePlatform = null,
            string? uuid = null)
        {
            var p = fakePlatform ?? new FakePlatform(platform);
            var s = server ?? new FakeServer();
            var st = store ?? new MemoryStore();
            var c = clock ?? new ManualScheduler();
            var random = new FakeRandom { Uuid = uuid };
            var logs = new ListLogSink();
            var client = new PusheeClient(p, st, s, c, random, logs);
            return new Rig(client, p, s, st, c, random, logs);
        }

        public static PusheeOptions Options(Action<PusheeOptions>? configure = null)
        {
            var options = new PusheeOptions { AppKey = AppKey, LogLevel = PusheeLogLevel.Debug };
            configure?.Invoke(options);
            return options;
        }

        public async Task InitAsync(Action<PusheeOptions>? configure = null)
        {
            await Client.InitAsync(Options(configure));
            await SettleAsync();
        }

        /// <summary>Lets every queued piece of work run (strand hops, the pump, fire-and-forget events).</summary>
        public async Task SettleAsync()
        {
            for (int i = 0; i < 6; i++)
            {
                await Client.FlushAsync();
                await Task.Delay(2);
            }
        }
    }
}
