using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Maui.ApplicationModel;

namespace Pushee.Maui
{
    /// <summary>
    /// Event plumbing shared by the iOS and Android layers: a push seen before the client listened
    /// (cold start from a tap) is buffered, at most 20, and handed over by <see cref="TakePendingEvents"/>.
    /// </summary>
    internal abstract class PusheePlatformBase : IPusheePlatform, ILaunchUrlOpener
    {
        private const int MaxPending = 20;
        private static readonly Regex LanguagePattern = new Regex("^[a-z]{2,3}\\z");
        private static readonly Regex CountryPattern = new Regex("^[A-Z]{2}\\z");

        private readonly object _gate = new object();
        private readonly List<BufferedNotification> _pending = new List<BufferedNotification>();
        private Action<NativeNotification>? _received;
        private Action<NativeNotification>? _opened;
        private volatile string? _token;

        public event Action<string> PushTokenChanged = delegate { };

        public event Action Foregrounded = delegate { };

        public event Action<NativeNotification> NotificationReceived
        {
            add { lock (_gate) { _received += value; } }
            remove { lock (_gate) { _received -= value; } }
        }

        public event Action<NativeNotification> NotificationOpened
        {
            add { lock (_gate) { _opened += value; } }
            remove { lock (_gate) { _opened -= value; } }
        }

        protected string? Token => _token;

        public abstract Task<DeviceInfo> GetDeviceInfoAsync();

        public abstract Task<PermissionStatus> GetPermissionStatusAsync();

        public abstract Task<PermissionStatus> RequestPermissionAsync();

        public abstract Task<string?> GetPushTokenAsync();

        public abstract Task DeletePushTokenAsync();

        public IReadOnlyList<BufferedNotification> TakePendingEvents()
        {
            lock (_gate)
            {
                BufferedNotification[] events = _pending.ToArray();
                _pending.Clear();
                return events;
            }
        }

        internal void RaiseToken(string token)
        {
            _token = token;
            PushTokenChanged(token);
        }

        internal void RaiseForegrounded() => Foregrounded();

        internal void Report(bool opened, NativeNotification notification)
        {
            Action<NativeNotification>? handler;
            lock (_gate)
            {
                handler = opened ? _opened : _received;
                if (handler == null)
                {
                    if (_pending.Count < MaxPending)
                    {
                        _pending.Add(new BufferedNotification { Opened = opened, Notification = notification });
                    }

                    return;
                }
            }

            handler(notification);
        }

        /// <summary>
        /// A tap opened a notification with a safe launch URL (checked by the core): hand it to the OS.
        /// http(s) goes to the browser or the app's universal / app link handler, any other scheme is a deep link.
        /// </summary>
        public void OpenLaunchUrl(Uri url)
        {
            MainThread.BeginInvokeOnMainThread(async () =>
            {
                try
                {
                    if (!await Launcher.Default.OpenAsync(url))
                    {
                        System.Diagnostics.Debug.WriteLine("[Pushee] No app can open the notification's launch URL.");
                    }
                }
                catch (Exception)
                {
                    System.Diagnostics.Debug.WriteLine("[Pushee] Could not open the notification's launch URL.");
                }
            });
        }

        /// <summary>The server rejects a malformed language/country with 422; such a value is left out.</summary>
        protected static string? Language(string? value)
        {
            string v = (value ?? string.Empty).Trim().ToLowerInvariant();
            return LanguagePattern.IsMatch(v) ? v : null;
        }

        protected static string? Country(string? value)
        {
            string v = (value ?? string.Empty).Trim().ToUpperInvariant();
            return CountryPattern.IsMatch(v) ? v : null;
        }
    }
}
