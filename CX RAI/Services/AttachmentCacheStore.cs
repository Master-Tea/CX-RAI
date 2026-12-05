using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CX_RAI.Services
{
    internal sealed class AttachmentCacheStore
    {
        internal const int RetentionDays = 7;
        private readonly string root;
        private readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);
        private readonly Dictionary<string, int> active = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        internal AttachmentCacheStore(string root) { this.root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar); }

        internal sealed class Lease : IDisposable
        {
            private AttachmentCacheStore owner;
            internal string Path { get; private set; }
            internal Lease(AttachmentCacheStore owner, string path) { this.owner = owner; Path = path; }
            public void Dispose() { Interlocked.Exchange(ref owner, null)?.Release(Path); }
        }

        internal bool Owns(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path)) return false;
                string full = Path.GetFullPath(path);
                if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
                string relative = full.Substring(root.Length + 1);
                var parts = relative.Split(Path.DirectorySeparatorChar);
                Guid id;
                return parts.Length == 2 && Guid.TryParseExact(parts[0], "N", out id) &&
                    !string.IsNullOrEmpty(parts[1]) && !parts[1].Contains(":") &&
                    !IsReparsePoint(root) && !IsReparsePoint(Path.GetDirectoryName(full)) && !IsReparsePoint(full);
            }
            catch (ArgumentException) { return false; }
            catch (NotSupportedException) { return false; }
            catch (IOException) { return false; }
        }
        private static bool IsReparsePoint(string path) => (File.Exists(path) || Directory.Exists(path)) &&
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

        internal async Task<Lease> ImportAsync(string fileName, Func<string, Task<string>> copy)
        {
            if (string.IsNullOrWhiteSpace(fileName) || Path.GetFileName(fileName) != fileName || fileName.Contains(":"))
                throw new ArgumentException("Invalid attachment name.");
            await gate.WaitAsync().ConfigureAwait(false);
            string folder = Path.Combine(root, Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(folder);
                string path = await copy(folder).ConfigureAwait(false);
                if (!Owns(path) || !File.Exists(path) || new FileInfo(path).Length > 20 * 1024 * 1024)
                    throw new IOException("Invalid attachment copy.");
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
                return AcquireCore(path);
            }
            catch
            {
                // Only our newly created GUID directory is eligible for cleanup.
                if (Directory.Exists(folder))
                {
                    foreach (string file in Directory.GetFiles(folder)) if (Owns(file)) File.Delete(file);
                    if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
                }
                throw;
            }
            finally { gate.Release(); }
        }

        private Lease AcquireCore(string path)
        {
            lock (active)
            {
                int count; active.TryGetValue(path, out count); active[path] = count + 1;
                return new Lease(this, path);
            }
        }
        internal Lease Acquire(string path)
        {
            lock (active)
            {
                try
                {
                    if (!Owns(path) || !File.Exists(path)) return null;
                    File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
                    return AcquireCore(path);
                }
                catch (IOException) { return null; }
                catch (UnauthorizedAccessException) { return null; }
            }
        }
        private void Release(string path)
        {
            lock (active)
            {
                int count;
                if (active.TryGetValue(path, out count)) { if (count <= 1) active.Remove(path); else active[path] = count - 1; }
            }
        }

        internal async Task<int> CleanAsync(bool all, DateTime utcNow)
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                return await Task.Run(() => {
                    int count = 0;
                    if (!Directory.Exists(root) || IsReparsePoint(root)) return count;
                    foreach (string folder in Directory.GetDirectories(root))
                    {
                        Guid id;
                        if (!Guid.TryParseExact(Path.GetFileName(folder), "N", out id) || IsReparsePoint(folder)) continue;
                        foreach (string file in Directory.GetFiles(folder))
                        {
                            lock (active)
                            {
                                if (!Owns(file) || active.ContainsKey(file) || (!all && File.GetLastWriteTimeUtc(file) > utcNow.AddDays(-RetentionDays))) continue;
                                try { File.Delete(file); count++; } catch (IOException) { } catch (UnauthorizedAccessException) { }
                            }
                        }
                        if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
                    }
                    return count;
                }).ConfigureAwait(false);
            }
            finally { gate.Release(); }
        }

        internal async Task<long> SizeAsync()
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try { return await Task.Run(() => Directory.Exists(root) && !IsReparsePoint(root)
                ? Directory.GetDirectories(root).Where(f => !IsReparsePoint(f)).SelectMany(f => Directory.GetFiles(f))
                    .Where(Owns).Sum(f => new FileInfo(f).Length) : 0).ConfigureAwait(false); }
            finally { gate.Release(); }
        }
    }
}
