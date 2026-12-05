using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.Core;
using Windows.Storage;
using Windows.Storage.AccessCache;
using System.Runtime.InteropServices.WindowsRuntime;

namespace CX_RAI.Services
{
    internal static class QuickAskRename
    {
        private const string Ledger = "RAI_QuickAskRenameUndo";
        private sealed class Change { public string Token, Before, After, Digest; }
        private static List<Change> Read() => ApplicationData.Current.LocalSettings.Values.TryGetValue(Ledger, out var value) ? JsonConvert.DeserializeObject<List<Change>>(value as string) : new List<Change>();
        private static void Write(List<Change> changes) { var settings = ApplicationData.Current.LocalSettings.Values; if (changes.Count == 0) settings.Remove(Ledger); else settings[Ledger] = JsonConvert.SerializeObject(changes); }

        private static async Task<string> Digest(StorageFile file)
        {
            using (var stream = await file.OpenStreamForReadAsync())
            {
                var hash = HashAlgorithmProvider.OpenAlgorithm(HashAlgorithmNames.Sha256).CreateHash();
                var buffer = new byte[65536]; int count;
                while ((count = await stream.ReadAsync(buffer, 0, buffer.Length)) != 0) hash.Append(buffer.AsBuffer(0, count));
                return CryptographicBuffer.EncodeToHexString(hash.GetValueAndReset());
            }
        }

        internal static async Task Apply(StorageFile file, string target)
        {
            var entries = Read(); if (entries.Count >= 20) throw new InvalidOperationException("请先撤销或结束上一批（每批最多 20 项）。");
            ShareTargetService.CheckAvailable(file);
            var access = StorageApplicationPermissions.FutureAccessList;
            var change = new Change { Before = file.Name, After = target, Digest = await Digest(file) };
            change.Token = access.Add(file);
            try { entries.Add(change); Write(entries); }
            catch { access.Remove(change.Token); throw; }
            try { await file.RenameAsync(target, NameCollisionOption.FailIfExists); }
            catch { entries.Remove(change); Write(entries); access.Remove(change.Token); throw; }
            access.AddOrReplace(change.Token, file);
        }

        internal static async Task<string> Undo()
        {
            var entries = Read(); if (entries.Count == 0) return "没有可撤销的改名。";
            var notes = new List<string>(); var access = StorageApplicationPermissions.FutureAccessList;
            foreach (var change in entries.ToArray().Reverse())
            {
                try
                {
                    var file = await access.GetFileAsync(change.Token);
                    if (file.Name != change.After || await Digest(file) != change.Digest) throw new IOException("文件已变化，未撤销");
                    await file.RenameAsync(change.Before, NameCollisionOption.FailIfExists);
                    entries.Remove(change); Write(entries); access.Remove(change.Token);
                }
                catch (Exception error) { notes.Add(change.After + ": " + error.Message); }
            }
            return notes.Count == 0 ? "已撤销" : string.Join("\n", notes);
        }

        internal static void Finish()
        {
            var access = StorageApplicationPermissions.FutureAccessList;
            foreach (var change in Read()) if (access.ContainsItem(change.Token)) access.Remove(change.Token);
            ApplicationData.Current.LocalSettings.Values.Remove(Ledger);
        }
    }
}
