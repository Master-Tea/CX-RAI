using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Windows.Storage;

namespace CX_RAI.Services
{
    public partial class ChatService
    {
        private static readonly Lazy<ToolActivityArchive> ToolHistory = new Lazy<ToolActivityArchive>(() =>
            new ToolActivityArchive(Path.Combine(ApplicationData.Current.LocalFolder.Path, "ToolActivityHistoryV1"),
                async (temporary, destination) => {
                    var file = await StorageFile.GetFileFromPathAsync(temporary).AsTask().ConfigureAwait(false);
                    await file.RenameAsync(Path.GetFileName(destination), NameCollisionOption.ReplaceExisting).AsTask().ConfigureAwait(false);
                }));

        private async Task SaveToolHistoryAsync(string scope, string session, List<ChatMessage> messages)
        {
            try { await ToolHistory.Value.SaveAsync(scope, session, messages, () => IsMessageCacheScopeCurrent(scope)).ConfigureAwait(false); }
            catch (Exception ex) { DiagnosticLog.Write("stream", "tool_history_save_failed", status: ex.HResult); }
        }

        private async Task RestoreToolHistoryAsync(string scope, string session, List<ChatMessage> messages)
        {
            try { await ToolHistory.Value.RestoreAsync(scope, session, messages, () => IsMessageCacheScopeCurrent(scope)).ConfigureAwait(false); }
            catch (Exception ex) { DiagnosticLog.Write("stream", "tool_history_load_failed", status: ex.HResult); }
        }
    }
}
