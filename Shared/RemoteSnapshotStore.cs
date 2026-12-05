using System;
using System.IO;
using System.Threading.Tasks;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.DataProtection;
using Windows.Storage;

namespace CXRemote
{
    public sealed class RemoteSnapshotStore
    {
        public const string FileName = "remote-device.bin";
        public readonly string DirectoryPath;
        public RemoteSnapshotStore(string directory) { DirectoryPath = directory; }
        public bool Exists { get { return File.Exists(Path.Combine(DirectoryPath, FileName)); } }
        private string DisabledPath { get { return Path.Combine(DirectoryPath, "remote-disabled"); } }
        public void Block(string generation = "*")
        {
            Directory.CreateDirectory(DirectoryPath);
            File.WriteAllText(generation == "*" ? DisabledPath : Path.Combine(DirectoryPath, "remote-revoked-" + generation), "revoked");
        }
        public bool IsBlocked(string generation)
        {
            try
            {
                return File.Exists(DisabledPath) || File.Exists(Path.Combine(DirectoryPath, "remote-revoked-" + generation));
            }
            catch { return true; }
        }
        // Only called by the UWP after explicit opt-in. Helper never writes credentials or re-registers.
        public async Task SaveAsync(RemoteDeviceSnapshot snapshot)
        {
            if (!snapshot.IsValid()) throw new InvalidOperationException("Invalid remote identity");
            Directory.CreateDirectory(DirectoryPath);
            var folder = await StorageFolder.GetFolderFromPathAsync(DirectoryPath);
            var file = await folder.CreateFileAsync("remote-" + Guid.NewGuid().ToString("N") + ".tmp", CreationCollisionOption.FailIfExists);
            try
            {
                // Use the SAME Windows Runtime provider in both processes; not ProtectedData.Unprotect.
                var buffer = CryptographicBuffer.ConvertStringToBinary(RemoteJson.Encode(snapshot), BinaryStringEncoding.Utf8);
                var encrypted = await new DataProtectionProvider("LOCAL=user").ProtectAsync(buffer);
                await FileIO.WriteBufferAsync(file, encrypted);
                await file.RenameAsync(FileName, NameCollisionOption.ReplaceExisting);
            }
            catch { try { await file.DeleteAsync(); } catch { } throw; }
        }
        public void AllowAfterConsent() { if (File.Exists(DisabledPath)) File.Delete(DisabledPath); }
        public async Task<RemoteDeviceSnapshot> ReadAsync(bool includeBlocked = false)
        {
            if (!Exists) return null;
            var file = await StorageFile.GetFileFromPathAsync(Path.Combine(DirectoryPath, FileName));
            if ((await file.GetBasicPropertiesAsync()).Size > 65536) throw new InvalidOperationException("Remote identity too large");
            var encrypted = await FileIO.ReadBufferAsync(file);
            var clear = await new DataProtectionProvider().UnprotectAsync(encrypted);
            var snapshot = RemoteJson.Decode<RemoteDeviceSnapshot>(CryptographicBuffer.ConvertBinaryToString(BinaryStringEncoding.Utf8, clear));
            if (!snapshot.IsValid() || (!includeBlocked && IsBlocked(snapshot.Generation))) return null;
            return snapshot;
        }
        // Shared OS file lock closes the final check-vs-revoke race across UWP and helper.
        // It contains no credentials, is released on process death, and never clears stop markers.
        public async Task<IDisposable> LockCredentialsAsync()
        {
            Directory.CreateDirectory(DirectoryPath);
            for (int attempt = 0; ; attempt++)
            {
                try { return new FileStream(Path.Combine(DirectoryPath, "remote-credentials.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException) { if (attempt >= 99) throw; await Task.Delay(50); }
            }
        }
        public async Task<bool> BlockRejectedIdentityAsync(RemoteDeviceSnapshot rejected, bool allowControlledRotation = true)
        {
            using (await LockCredentialsAsync())
            {
                RemoteDeviceSnapshot latest = null;
                try { latest = await ReadAsync(); } catch { }
                if (allowControlledRotation && RemoteCredentialPolicy.IsControlledRotation(rejected, latest)) return false;
                Block(rejected.Generation);
                return true;
            }
        }
        public void Delete() { File.Delete(Path.Combine(DirectoryPath, FileName)); }
    }
}
