using System;
using System.IO;
using Windows.Storage;

namespace CX_RAI.Services
{
    public partial class ChatService
    {
        private static readonly Lazy<InterruptedTurnArchive> InterruptedTurns = new Lazy<InterruptedTurnArchive>(() =>
            new InterruptedTurnArchive(Path.Combine(ApplicationData.Current.LocalFolder.Path, "InterruptedTurnsV1"),
                async (temporary, destination) => {
                    var file = await StorageFile.GetFileFromPathAsync(temporary).AsTask().ConfigureAwait(false);
                    await file.RenameAsync(Path.GetFileName(destination), NameCollisionOption.ReplaceExisting).AsTask().ConfigureAwait(false);
                }));
    }
}
