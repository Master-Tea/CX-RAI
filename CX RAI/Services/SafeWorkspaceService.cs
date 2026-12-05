using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using CX_RAI.Models;
using Newtonsoft.Json.Linq;
using Windows.Storage;

namespace CX_RAI.Services
{
    internal static class SafeWorkspaceService
    {
        internal static string ScopeName
        {
            get
            {
                using (var sha = SHA256.Create())
                    return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(ServerConfig.GetCacheScope() ?? string.Empty)))
                        .Replace("-", string.Empty).ToLowerInvariant();
            }
        }

        internal static async Task<StorageFolder> GetDefaultFolderAsync()
        {
            string owner = ScopeName;
            StorageFolder root = await ApplicationData.Current.LocalFolder.CreateFolderAsync("AIWorkspace", CreationCollisionOption.OpenIfExists);
            return await root.CreateFolderAsync(owner, CreationCollisionOption.OpenIfExists);
        }

        internal static bool IsDefault(StorageFolder folder) => folder != null && string.Equals(folder.Path,
            Path.Combine(ApplicationData.Current.LocalFolder.Path, "AIWorkspace", ScopeName), StringComparison.OrdinalIgnoreCase);

        internal static bool CanExecute(StorageFolder folder, string tool, JObject parameters) =>
            IsDefault(folder) && SafeWorkspacePolicy.CanExecute(folder.Path, tool, parameters, ApplicationData.Current.LocalFolder.Path);

        internal static string BuildContext(StorageFolder folder) => UiText.Get(
            "默认安全工作区：", "Default safe workspace: ", "預設安全工作區：") + folder.Path + "\n" + UiText.Get(
            "未选择其他目录时，文件工具默认使用此目录。目录内的文件读写、文档生成、编辑、移动和删除无需确认；只传文件名或相对路径。命令、脚本、提权、设置修改及目录外访问仍需用户授权。这里是文件操作范围，不是任意脚本的系统沙箱。不要把路径放入稳定 system 提示词。",
            "File tools use this folder unless another folder was explicitly selected. Reading, writing, creating, editing, moving and deleting files inside it need no confirmation; use relative paths. Commands, scripts, elevation, settings and access outside it still require permission. This is a file scope, not an OS sandbox for arbitrary scripts. Keep this path out of the stable system prompt.",
            "未選擇其他目錄時，檔案工具預設使用此目錄。目錄內的檔案操作無需確認；請使用相對路徑。命令、指令碼、提權、設定修改及目錄外存取仍需授權。");
    }
}
