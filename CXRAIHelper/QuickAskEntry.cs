using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using Windows.System;

namespace CXRAIHelper
{
    internal static class QuickAskEntry
    {
        internal static bool Enabled(string entry) => !string.IsNullOrEmpty(CommandEngine.BridgeDirectory) && CX_RAI.Shared.QuickAskEntries.Enabled(Path.GetDirectoryName(CommandEngine.BridgeDirectory), entry);

        internal static async void Open(string text = null, string[] paths = null)
        {
            try
            {
                var family = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(CommandEngine.BridgeDirectory)));
                if (string.IsNullOrWhiteSpace(family)) return;
                bool hasMaterial = text != null || paths != null;
                if (hasMaterial) await Task.Run(() => Stage(text, paths));
                if (!await Launcher.LaunchUriAsync(new Uri(hasMaterial ? "cxrai://share" : "cxrai://quick-ask"), new LauncherOptions { TargetApplicationPackageFamilyName = family })) throw new IOException("无法打开 CX RAI。");
            }
            catch (Exception error) { MessageBox.Show(error.Message, "CX RAI"); }
        }

        private static void Stage(string text, string[] paths)
        {
            if ((text?.Length ?? 0) > 64000 || (paths?.Length ?? 0) > 9) throw new InvalidDataException("最多 9 个文件、64000 字。");
            var inbox = Path.Combine(Path.GetDirectoryName(CommandEngine.BridgeDirectory), "QuickAsk");
            Directory.CreateDirectory(inbox);
            string key = CX_RAI.Shared.QuickAskDraftName.Create();
            var folder = Directory.CreateDirectory(Path.Combine(inbox, "pending-" + key));
            try
            {
                int index = 0;
                foreach (var path in paths ?? Array.Empty<string>())
                {
                    var file = new FileInfo(path);
                    if (!file.Exists || file.Length == 0 || file.Length > 20 * 1024 * 1024 || (file.Attributes & (FileAttributes.Offline | FileAttributes.ReparsePoint)) != 0) throw new IOException(file.Name + "：无法暂存，请先下载到本地并确认不超过 20 MB。");
                    var slot = folder.CreateSubdirectory((index++).ToString("D2"));
                    file.CopyTo(Path.Combine(slot.FullName, file.Name));
                }
                if (text != null) File.WriteAllText(Path.Combine(folder.FullName, "text.txt"), text);
                folder.MoveTo(Path.Combine(inbox, key));
            }
            catch { folder.Delete(true); throw; }
        }
    }
}
