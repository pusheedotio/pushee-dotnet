# Changelog

## 1.1.0

- Launch URL: a tap on the notification itself (not an action button) opens `pushee.url` / `pushee_url` through the system (`Launcher`): http(s) in the browser or the app's universal / app link handler, other schemes as deep links. Unsafe URLs (`javascript:`, `data:`, `file:`, `vbscript:`, `content:`, malformed, http(s) with credentials) are refused and logged without the URL. The `clicked` event is reported as before.
- New option `PusheeOptions.OpenLaunchUrl` (default `true`) and new `PusheeNotification.LaunchUrl`. On Android `pushee_url` is no longer stripped from `Data`.
- Silent pushes: new `PusheeNotification.Silent`. Android data-only pushes and iOS background pushes (new `PusheeMaui.DidReceiveRemoteNotification`, forwarded from the AppDelegate) reach the received listener; nothing is shown.
- Android foreground notifications: large icon (`pushee_large_icon`, drawable name or https URL), group (`pushee_group`) and a group summary (`pushee_group_summary`) once a group has more than one notification. New `PusheeNotification.LargeIcon`, `Group`, `GroupSummary`.
- Core: new `LaunchUrlFilter`, `ILaunchUrlOpener` and `AndroidNotificationDisplay`; `sdk_version` is `1.1.0`.

## 1.0.0

- First public release on NuGet: `Pushee.Core` (netstandard2.1 / net8.0, no dependencies) and `Pushee.Maui` (iOS via APNs, Android via FCM): registration, identity with identity verification, tags, custom events, delivery events, consent mode and an offline queue. The SDK always talks to https://pushee.io.
