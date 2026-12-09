# Pushee for .NET MAUI

[![CI](https://github.com/pusheedotio/pushee-dotnet/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/pusheedotio/pushee-dotnet/actions/workflows/ci.yml)

Push notifications for .NET MAUI apps on iOS (APNs) and Android (FCM), talking to Pushee's device API.

- `src/Pushee.Core`: the platform-independent client (netstandard2.1 / net10.0, C# 8, no dependencies). It follows the Pushee device API contract and behaves like the Expo SDK: registration on every launch, device secret, retries and backoff, identity, tags, delivery and custom events, consent mode. The Unity SDK uses the same sources.
- `src/Pushee.Maui`: the MAUI layer (`net10.0-ios` and `net10.0-android`).
- `tests/Pushee.Core.Tests`: xUnit tests of the core against the contract examples (`dotnet test tests/Pushee.Core.Tests`).

> **Status:** `Pushee.Core` builds for netstandard2.1 and net10.0 and its 169 xUnit tests pass. `Pushee.Maui` builds for `net10.0-ios` and `net10.0-android`, and a new MAUI app that references the package builds for Android and the iOS simulator. Nothing has run on a phone yet: see [Not verified yet](#not-verified-yet).

## Requirements

- **.NET 10** (LTS) with the MAUI workload (`dotnet workload install maui`, or `maui-ios` and `maui-android`); the app targets `net10.0-ios` and/or `net10.0-android`. .NET 8 and .NET 9 reached the end of support in November 2026, and so did MAUI on them: version 1.x of this package was the last for `net8.0`/`net9.0` apps.
- **iOS:** the Xcode version the installed .NET for iOS workload asks for.
- **Android:** minimum API level 24 (`<SupportedOSPlatformVersion>24.0</SupportedOSPlatformVersion>` for android in the app's `.csproj`), which Firebase Messaging 25 requires. JDK 17 and the Android SDK as for any MAUI app.

## Installation

Add the `Pushee.Maui` package from NuGet (it brings `Pushee.Core`):

```bash
dotnet add package Pushee.Maui
```

or in the app's `.csproj`:

```xml
<PackageReference Include="Pushee.Maui" Version="2.0.0" />
```

## Setup

`MauiProgram.cs`:

```csharp
using Pushee.Maui;

builder
    .UseMauiApp<App>()
    .UsePushee(o =>
    {
        o.AppKey = "pk_live_...";          // the project's public app key
        o.RequestPermissionOnInit = true;   // or call RequestPermissionAsync() later
        // o.ConsentRequired = true;        // send nothing until SetConsentGivenAsync(true)
        // o.IdentityHashProvider = async externalId => await MyBackend.IdentityHashAsync(externalId);
    });
```

The client starts when the app launches. Use `PusheeMaui.Client`, or inject `PusheeClient`. `await PusheeMaui.Initialization` surfaces configuration errors, such as a missing app key.

### iOS

1. **Forward the APNs token and background pushes.** MAUI has no lifecycle event for these, so add these exports to `Platforms/iOS/AppDelegate.cs`:

   ```csharp
   using Foundation;
   using UIKit;
   using Pushee.Maui;

   [Register("AppDelegate")]
   public class AppDelegate : MauiUIApplicationDelegate
   {
       protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

       [Export("application:didRegisterForRemoteNotificationsWithDeviceToken:")]
       public void RegisteredForRemoteNotifications(UIApplication application, NSData deviceToken)
           => PusheeMaui.DidRegisterForRemoteNotifications(deviceToken);

       [Export("application:didFailToRegisterForRemoteNotificationsWithError:")]
       public void FailedToRegisterForRemoteNotifications(UIApplication application, NSError error)
           => PusheeMaui.DidFailToRegisterForRemoteNotifications(error);

       // Silent (background) pushes; also add the "remote-notification" UIBackgroundModes entry to Info.plist.
       [Export("application:didReceiveRemoteNotification:fetchCompletionHandler:")]
       public void ReceivedRemoteNotification(UIApplication application, NSDictionary userInfo, Action<UIBackgroundFetchResult> completionHandler)
           => PusheeMaui.DidReceiveRemoteNotification(userInfo, completionHandler);
   }
   ```

2. **Add the entitlement.** In `Platforms/iOS/Entitlements.plist`, add `aps-environment` with the value `development`. Distribution signing turns it into `production`. Register the plist with `<CodesignEntitlements>Platforms/iOS/Entitlements.plist</CodesignEntitlements>`. On the simulator, SecureStorage also needs a `keychain-access-groups` entry (`$(AppIdentifierPrefix)your.bundle.id`).
3. **Enable Push Notifications** for the App ID, and upload the APNs key in Pushee.
4. **Use the scene lifecycle (iOS 27 SDK).** Apps built with Xcode 27 / the iOS 27 SDK must use UIKit's scene lifecycle: the build fails with `MT7199` without it, and the app would crash at launch on iOS 27. New MAUI 10 templates already have it; for an older project, add to `Platforms/iOS/Info.plist`:

   ```xml
   <key>UIApplicationSceneManifest</key>
   <dict>
       <key>UIApplicationSupportsMultipleScenes</key>
       <false/>
       <key>UISceneConfigurations</key>
       <dict>
           <key>UIWindowSceneSessionRoleApplication</key>
           <array>
               <dict>
                   <key>UISceneConfigurationName</key>
                   <string>__MAUI_DEFAULT_SCENE_CONFIGURATION__</string>
                   <key>UISceneDelegateClassName</key>
                   <string>SceneDelegate</string>
               </dict>
           </array>
       </dict>
   </dict>
   ```

   and `Platforms/iOS/SceneDelegate.cs`:

   ```csharp
   using Foundation;

   [Register("SceneDelegate")]
   public class SceneDelegate : MauiUISceneDelegate { }
   ```

   The exports from step 1 stay on `AppDelegate`: UIKit still sends the APNs token, registration errors and background pushes to the app delegate, and still calls `FinishedLaunching`, where the SDK installs its notification delegate.

The SDK sets itself as the `UNUserNotificationCenter` delegate in `FinishedLaunching`. If your app also sets a delegate, the one set last wins.

It sends `apns_environment: sandbox` when the app has a development provisioning profile or runs on the simulator. Otherwise it sends production.

### Android

1. Put `google-services.json` in the app project and add it to the `.csproj`:

   ```xml
   <ItemGroup Condition="$(TargetFramework.Contains('-android'))">
     <GoogleServicesJson Include="Platforms/Android/google-services.json" />
   </ItemGroup>
   ```

2. Pushes that arrive while the app is in the background are shown by FCM. Point FCM at the SDK's channel and your icon in `Platforms/Android/AndroidManifest.xml`, inside `<application>`:

   ```xml
   <meta-data android:name="com.google.firebase.messaging.default_notification_channel_id" android:value="pushee_default" />
   <meta-data android:name="com.google.firebase.messaging.default_notification_icon" android:resource="@drawable/notification_icon" />
   ```

   The SDK creates the `pushee_default` channel when the app starts, so pushes FCM shows in the background land in it too. Buttons (`pushee_actions`) are added when the SDK shows a notification itself, in the foreground.

3. **Keep the device secret out of backups.** MAUI SecureStorage keeps it in EncryptedSharedPreferences. After a restore onto another device, the value can't be decrypted. MAUI then returns null, and the SDK generates a new secret for a token the server already knows. Exclude the file from backup in `Platforms/Android/Resources/xml/backup_rules.xml` (and in `data_extraction_rules.xml` on Android 12+):

   ```xml
   <full-backup-content>
     <exclude domain="sharedpref" path="${applicationId}.xamarinessentials.xml" />
   </full-backup-content>
   ```

   ```xml
   <application android:fullBackupContent="@xml/backup_rules" android:dataExtractionRules="@xml/data_extraction_rules" ... />
   ```

4. `MainActivity` should keep MAUI's default `LaunchMode = LaunchMode.SingleTop`. A tap then arrives through `OnNewIntent`, and the SDK reads its extras.

The SDK declares `PusheeFirebaseMessagingService`. If your app already has a `FirebaseMessagingService`, only one of them receives messages.

## API

```csharp
PusheeClient p = PusheeMaui.Client;

bool enabled = await p.RequestPermissionAsync();
string? subscriberId = p.SubscriberId;

IdentityResult who = await p.LoginAsync("user-42");              // identityHash optional
await p.LogoutAsync(removeTags: new[] { "plan" });

await p.SetTagsAsync(new Dictionary<string, object?> { ["plan"] = "pro", ["seats"] = 3 });
await p.RemoveTagsAsync(new[] { "seats" });

await p.TrackEventAsync("purchase", new Dictionary<string, object?> { ["sku"] = "A-1" }, value: 9.99);
await p.TrackNotificationEventAsync(notificationId, PusheeEventType.Clicked, action: "track");

await p.SetConsentGivenAsync(true);                               // with ConsentRequired
await p.FlushAsync();

IDisposable sub = p.AddNotificationOpenedListener(e =>
    MainThread.BeginInvokeOnMainThread(() => Navigate(e.Notification.Data["deep_link"])));
p.AddNotificationReceivedListener(n => { /* foreground push */ });
```

- Listeners run on a **background thread**. Switch to `MainThread` before you touch the UI. Up to 20 events that arrive before a listener is attached, such as a cold-start tap, are delivered as soon as one is added.
- Received and opened delivery events are reported automatically.
- **Launch URL.** A tap on the notification itself (not an action button) opens its launch URL through the system (`Launcher`): http(s) in the browser or your app's universal / app link handler, any other scheme as a deep link. Unsafe URLs (`javascript:`, `data:`, `file:`, malformed) are never opened. The URL is also on `e.Notification.LaunchUrl` (on Android it stays in `Data["pushee_url"]` too). Set `OpenLaunchUrl = false` in the options to handle it yourself.
- **Silent pushes** show nothing and reach the received listener with `n.Silent == true` (iOS needs the AppDelegate export above and the `remote-notification` background mode).
- **Android foreground notifications** built by the SDK use the large icon (`LargeIcon`: a drawable name or an https URL, downloaded with a 5 second timeout) and the group (`Group`); once a group has more than one notification the SDK posts a summary with `GroupSummary` as its text.
- Invalid input throws `PusheeException`, which carries a `Code` (`InvalidTags`, `InvalidEvent`, …) and `Fields`. Network failures are retried and are not thrown from the fire-and-forget calls.
- The Live Activity methods (`EnterLiveActivityAsync`, `ExitLiveActivityAsync`, `SetPushToStartTokenAsync`, `RemovePushToStartTokenAsync`) always throw `UnsupportedPlatform`. ActivityKit has no .NET binding.

## Not supported

- **In-app messages.** This SDK does not fetch or show them yet (the Swift, Flutter, Expo and native Android SDKs do).
- **iOS images and action buttons.** Both need a Notification Service Extension, which this SDK doesn't ship. Tapping the notification works.
- **Android big-picture images.** Foreground notifications show the title, body, buttons, large icon and group, but not the image.

## Not verified yet

The code compiles, so the MAUI and Firebase API names it uses exist. It has not run on a device, so the following still need checking:

- **MAUI behaviour at runtime:**
  - the lifecycle events `FinishedLaunching`, `OnActivated`, `OnCreate`, `OnNewIntent` and `OnResume` firing as expected;
  - `SecureStorage.SetAsync(..., SecAccessible)` and `Permissions.PostNotifications`.
- **Firebase at runtime:**
  - `FirebaseMessaging.Instance.GetToken()` and `DeleteToken()` (the 126.x binding marks both obsolete without a replacement; they still compile);
  - `RemoteMessage.GetNotification()`, `RemoteMessage.Data` and `OnNewToken(string)`.
- **Package versions:** Xamarin.Firebase.Messaging 126.0.1, with the AndroidX packages it needs raised above MAUI 10's pins (`Lifecycle.LiveData` and `Lifecycle.Process` 2.11.0.1, `Collection.Ktx` 1.7.0, `Fragment.Ktx` 1.9.1). Without those an app that references `Microsoft.Maui.Controls` fails restore with NU1107. If your app pins any of them lower, raise it to these versions.
- **Android behaviour on a device:**
  - background-tap extras reaching `OnCreate` or `OnNewIntent`;
  - the action-button intents;
  - `Get(key)` on the extras `Bundle`, which is deprecated on API 33 but still works.
