# Changelog

## 2.1.0

- Tags: when the project declared a type for a tag key and a value does not fit it, the server leaves that tag out and applies the others. The SDK now logs the left-out keys (never the values) at warning level; `SetTagsAsync` still completes with the device's tag set and does not fail.

## 2.0.2

- Tests run on Microsoft.NET.Test.Sdk 18.13 and xunit.runner.visualstudio 4.0. The packages' own dependencies are unchanged (Xamarin.Firebase.Messaging 126.0.1 and the AndroidX packages were already current).

## 2.0.1

- When fetching the push token fails at launch (offline, Firebase gives up), the SDK asks for it again the next time the app comes to the foreground; before, the device stayed unregistered until a cold start.
- Android: the notification channel is created at startup, not only when the first push arrives.

## 2.0.0

- **Breaking: .NET 10 only.** `Pushee.Maui` targets `net10.0-ios` and `net10.0-android` (was `net8.0`/`net9.0`): .NET 8 and .NET 9, and MAUI on them, reached the end of support in November 2026. Apps on .NET 8 or 9 stay on 1.1.0. `Pushee.Core` targets netstandard2.1 and net10.0 (was net8.0); its API is unchanged and netstandard2.1 still covers older runtimes.
- **Breaking: Android API level 24 or higher** (was 21), the minimum of Firebase Messaging 25.
- Android: Xamarin.Firebase.Messaging 126.0.1, and the AndroidX packages it needs (`Lifecycle.LiveData`, `Lifecycle.Process` 2.11.0.1, `Collection.Ktx` 1.7.0, `Fragment.Ktx` 1.9.1) referenced directly, so an app that references `Microsoft.Maui.Controls` 10 restores without NU1107.
- `sdk_version` is `2.0.0`. `PusheeClient.SdkVersion` now lives in `SdkVersion.cs` (each package that shares the core sources keeps its own).

## 1.1.0

- Launch URL: a tap on the notification itself (not an action button) opens `pushee.url` / `pushee_url` through the system (`Launcher`): http(s) in the browser or the app's universal / app link handler, other schemes as deep links. Unsafe URLs (`javascript:`, `data:`, `file:`, `vbscript:`, `content:`, malformed, http(s) with credentials) are refused and logged without the URL. The `clicked` event is reported as before.
- New option `PusheeOptions.OpenLaunchUrl` (default `true`) and new `PusheeNotification.LaunchUrl`. On Android `pushee_url` is no longer stripped from `Data`.
- Silent pushes: new `PusheeNotification.Silent`. Android data-only pushes and iOS background pushes (new `PusheeMaui.DidReceiveRemoteNotification`, forwarded from the AppDelegate) reach the received listener; nothing is shown.
- Android foreground notifications: large icon (`pushee_large_icon`, drawable name or https URL), group (`pushee_group`) and a group summary (`pushee_group_summary`) once a group has more than one notification. New `PusheeNotification.LargeIcon`, `Group`, `GroupSummary`.
- Core: new `LaunchUrlFilter`, `ILaunchUrlOpener` and `AndroidNotificationDisplay`; `sdk_version` is `1.1.0`.

## 1.0.0

- First public release on NuGet: `Pushee.Core` (netstandard2.1 / net8.0, no dependencies) and `Pushee.Maui` (iOS via APNs, Android via FCM): registration, identity with identity verification, tags, custom events, delivery events, consent mode and an offline queue. The SDK always talks to https://pushee.io.
