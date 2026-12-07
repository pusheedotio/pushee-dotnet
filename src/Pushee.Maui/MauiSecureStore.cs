using System.Threading.Tasks;
using Microsoft.Maui.Storage;

namespace Pushee.Maui
{
    /// <summary>
    /// MAUI SecureStorage: iOS Keychain (AfterFirstUnlockThisDeviceOnly, so the secret never leaves the
    /// device through a backup), Android EncryptedSharedPreferences (exclude it from backup, see README).
    /// </summary>
    internal sealed class MauiSecureStore : ISecureStore
    {
        // ponytail: on Android, MAUI returns null (and deletes the entry) when it cannot decrypt a value,
        // e.g. after a restore onto a new device. The core then generates a new secret; the README tells
        // apps to exclude the store from backup so that this does not happen.
        public Task<string?> GetAsync(string key) => SecureStorage.Default.GetAsync(key);

        public Task SetAsync(string key, string value)
        {
#if IOS
            return SecureStorage.Default.SetAsync(key, value, Security.SecAccessible.AfterFirstUnlockThisDeviceOnly);
#else
            return SecureStorage.Default.SetAsync(key, value);
#endif
        }

        public Task DeleteAsync(string key)
        {
            SecureStorage.Default.Remove(key);
            return Task.CompletedTask;
        }
    }
}
