using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.DataProtection;
using Windows.Storage;

namespace CXDesktop
{
    [DataContract]
    public sealed class DesktopRuntimeConfig
    {
        [DataMember] public string Revision;
        [DataMember] public string Origin;
        [DataMember] public string Account;
        [DataMember] public string Token;
        [DataMember] public Dictionary<string, string> Headers;
        [DataMember] public string UiLanguage;
        [DataMember] public bool KeepRunning;
        [DataMember] public bool Explain;
        [DataMember] public bool Translate;
        [DataMember] public bool PetEnabled;
        [DataMember] public string ChatterFrequency;
        [DataMember] public string[] Quotes;
        [DataMember] public string TranslationSession;

        public bool IsValid()
        {
            Uri uri;
            return Guid.TryParseExact(Revision, "N", out _) &&
                Uri.TryCreate(Origin, UriKind.Absolute, out uri) && uri.Scheme == "https" &&
                string.IsNullOrEmpty(uri.UserInfo) && uri.AbsolutePath == "/" &&
                string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment) &&
                (Token ?? "").Length <= 16384 && (Token ?? "").IndexOfAny(new[] { '\r', '\n' }) < 0 &&
                Headers != null && Headers.Count <= 8 && Quotes != null && Quotes.Length <= 200;
        }
    }

    // Settings and access-token renewals share one protected same-user snapshot.
    public sealed class DesktopRuntimeStore
    {
        public const string FileName = "desktop-runtime.bin";
        public const string RevisionFileName = "desktop-runtime.revision";
        public readonly string DirectoryPath;
        public DesktopRuntimeStore(string directory) { DirectoryPath = directory; }

        public string Revision
        {
            get { try { return File.ReadAllText(Path.Combine(DirectoryPath, RevisionFileName)); } catch { return null; } }
        }

        public string Revoke()
        {
            Directory.CreateDirectory(DirectoryPath);
            string revision = Guid.NewGuid().ToString("N");
            // Any incomplete marker fails closed while a new protected snapshot is published.
            File.WriteAllText(Path.Combine(DirectoryPath, RevisionFileName), revision);
            return revision;
        }

        public bool IsCurrent(DesktopRuntimeConfig config)
        {
            return config != null && config.Revision == Revision;
        }

        public async Task SaveAsync(DesktopRuntimeConfig config)
        {
            if (!config.IsValid()) throw new InvalidDataException("Invalid desktop settings");
            Directory.CreateDirectory(DirectoryPath);
            var folder = await StorageFolder.GetFolderFromPathAsync(DirectoryPath);
            var file = await folder.CreateFileAsync("desktop-runtime-" + Guid.NewGuid().ToString("N") + ".tmp", CreationCollisionOption.FailIfExists);
            try
            {
                var clear = CryptographicBuffer.ConvertStringToBinary(CXRemote.RemoteJson.Encode(config), BinaryStringEncoding.Utf8);
                var encrypted = await new DataProtectionProvider("LOCAL=user").ProtectAsync(clear);
                await FileIO.WriteBufferAsync(file, encrypted);
                if (IsCurrent(config)) await file.RenameAsync(FileName, NameCollisionOption.ReplaceExisting);
                else await file.DeleteAsync();
            }
            catch { try { await file.DeleteAsync(); } catch { } throw; }
        }

        public async Task<DesktopRuntimeConfig> ReadAsync(bool includeRevoked = false)
        {
            byte[] encrypted;
            // Watcher reads must permit the publisher's atomic replacement of this same path.
            using (var stream = new FileStream(Path.Combine(DirectoryPath, FileName), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                long length = stream.Length;
                if (length > 131072) throw new InvalidDataException("Desktop settings too large");
                encrypted = new byte[(int)length];
                int offset = 0;
                while (offset < encrypted.Length)
                {
                    int read = await stream.ReadAsync(encrypted, offset, encrypted.Length - offset);
                    if (read == 0) throw new InvalidDataException("Desktop settings truncated");
                    offset += read;
                }
            }
            var clear = await new DataProtectionProvider().UnprotectAsync(CryptographicBuffer.CreateFromByteArray(encrypted));
            var config = CXRemote.RemoteJson.Decode<DesktopRuntimeConfig>(CryptographicBuffer.ConvertBinaryToString(BinaryStringEncoding.Utf8, clear));
            return config.IsValid() && (includeRevoked || IsCurrent(config)) ? config : null;
        }

        // The OS lock serializes cookie rotation across the UWP and full-trust helper.
        public async Task<IDisposable> LockRefreshAsync(CancellationToken token)
        {
            Directory.CreateDirectory(DirectoryPath);
            for (int attempt = 0; ; attempt++)
            {
                token.ThrowIfCancellationRequested();
                try { return new FileStream(Path.Combine(DirectoryPath, "desktop-refresh.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException) { if (attempt >= 299) throw; await Task.Delay(100, token); }
            }
        }
    }
}
