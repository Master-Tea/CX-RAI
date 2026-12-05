using System.Text;

namespace CX_RAI.Services
{
    internal sealed class AttachmentReplyPolicy
    {
        internal bool HasImages { get; private set; }
        private bool afterTool;

        internal void Reset(bool hasImages)
        {
            HasImages = hasImages;
            afterTool = false;
        }

        internal void ObserveTool()
        {
            if (HasImages) afterTool = true;
        }

        internal bool Append(StringBuilder buffer, string delta, bool preserveProgress = false)
        {
            if (string.IsNullOrEmpty(delta)) return false;
            // Recorded execution reports keep their original offsets; unrecorded image previews can be replaced.
            bool replaced = afterTool && !preserveProgress;
            if (replaced) buffer.Clear();
            afterTool = false;
            buffer.Append(delta);
            return replaced;
        }
    }
}
