using System;
using System.Globalization;

namespace CX_RAI.Services
{
    /// <summary>Reveal received text only; never invent content or delay starting the HTTP stream.</summary>
    internal sealed class StreamTextReveal
    {
        private int visibleLength;
        private int targetLength;
        private int stepSize = 1;
        internal void Reset() { visibleLength = 0; targetLength = 0; stepSize = 1; }
        internal void RestoreReceivedText(int length) { visibleLength = targetLength = Math.Max(0, length); stepSize = 1; }
        internal bool HasPending(string text) => visibleLength < (text ?? string.Empty).Length;

        internal string Advance(string text)
        {
            text = text ?? string.Empty;
            if (visibleLength > text.Length) Reset();
            // Show the first character immediately. Large chunks catch up in about 400 ms
            // at 20 ms/tick instead of leaving a long fake typing queue after the server finishes.
            int remaining = text.Length - visibleLength;
            if (targetLength != text.Length)
            {
                targetLength = text.Length;
                stepSize = Math.Max(1, (remaining + 19) / 20);
            }
            int budget = visibleLength == 0 ? 1 : stepSize;
            int end = Math.Min(text.Length, visibleLength + budget);
            while (visibleLength < end)
            {
                // Do not split a surrogate pair / combining sequence / ordinal emoji.
                visibleLength += StringInfo.GetNextTextElement(text, visibleLength).Length;
            }
            return text.Substring(0, visibleLength);
        }
    }
}
