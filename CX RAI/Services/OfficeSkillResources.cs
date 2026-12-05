using System;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.Storage;

namespace CX_RAI.Services
{
    internal static class OfficeSkillResources
    {
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);

        public static async Task<string> PrepareAsync(string name)
        {
            if (name != "presentations" && name != "documents" && name != "spreadsheets") return null;
            if (!CommandBridgeService.IsSupported) return null;
            var version = Package.Current.Id.Version;
            string root = Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, "OfficeSkills",
                version.Major + "." + version.Minor + "." + version.Build + "." + version.Revision, name);
            await Gate.WaitAsync();
            try
            {
                if (!File.Exists(Path.Combine(root, ".ready")))
                {
                    var file = await StorageFile.GetFileFromApplicationUriAsync(new Uri("ms-appx:///Assets/OfficeSkills/" + name + ".zip"));
                    using (var stream = await file.OpenStreamForReadAsync())
                    using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
                        await Task.Run(() => Extract(archive, root));
                    File.WriteAllText(Path.Combine(root, ".ready"), "complete");
                }
                return root;
            }
            finally { Gate.Release(); }
        }

        internal static void Extract(ZipArchive archive, string root)
        {
            Directory.CreateDirectory(root);
            string prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            foreach (var entry in archive.Entries)
            {
                string destination = Path.GetFullPath(Path.Combine(root, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
                if (!destination.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || entry.FullName.Contains(":"))
                    throw new InvalidDataException("Office skill resource is outside its package directory.");
                if (string.IsNullOrEmpty(entry.Name)) { Directory.CreateDirectory(destination); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(destination));
                using (var input = entry.Open())
                using (var output = File.Create(destination)) input.CopyTo(output);
            }
        }
    }
}
