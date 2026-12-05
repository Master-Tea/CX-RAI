using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CX_RAI.Services
{
    internal sealed class ResumableChatReader : StreamReader
    {
        private readonly Func<long, Task<HttpResponseMessage>> _resume;
        private readonly CancellationToken _stop;
        private StreamReader _input;
        private HttpResponseMessage _attached;
        private long _cursor;

        internal ResumableChatReader(Stream stream, Func<long, Task<HttpResponseMessage>> resume, CancellationToken stop) : base(Stream.Null)
        { _input = new StreamReader(stream, Encoding.UTF8); _resume = resume; _stop = stop; }

        public override async Task<string> ReadLineAsync()
        {
            System.Diagnostics.Stopwatch recovery = null;
            for (int attempt = 0; ; attempt++)
            {
                _stop.ThrowIfCancellationRequested();
                try
                {
                    if (_input == null)
                    {
                        _attached = await _resume(_cursor).ConfigureAwait(false);
                        int status = (int)_attached.StatusCode;
                        if (status < 500 && status != 408 && status != 429 && !_attached.IsSuccessStatusCode) throw new InvalidDataException("Chat replay is no longer available: " + status);
                        _attached.EnsureSuccessStatusCode();
                        _input = new StreamReader(await _attached.Content.ReadAsStreamAsync().ConfigureAwait(false), Encoding.UTF8);
                    }
                    long sequence = 0;
                    string data = null;
                    using (var idle = CancellationTokenSource.CreateLinkedTokenSource(_stop))
                    {
                        while (true)
                        {
                            idle.CancelAfter(TimeSpan.FromSeconds(40));
                            string line = await TaskCancellation.WaitAsync(_input.ReadLineAsync(), idle.Token).ConfigureAwait(false);
                            if (line == null) throw new EndOfStreamException();
                            if (line.StartsWith("id: ", StringComparison.Ordinal)) long.TryParse(line.Substring(4), out sequence);
                            else if (line.StartsWith("data:", StringComparison.Ordinal)) data = line;
                            else if (line.Length == 0)
                            {
                                if (data == null) return ": keepalive";
                                if (sequence != _cursor + 1) throw new InvalidDataException("Missing chat event");
                                _cursor = sequence; return data;
                            }
                        }
                    }
                }
                catch (Exception error) when (!_stop.IsCancellationRequested && (recovery == null || recovery.Elapsed.TotalSeconds < 55) &&
                    (error is IOException || error is HttpRequestException || error is OperationCanceledException))
                {
                    _input?.Dispose(); _input = null; _attached?.Dispose(); _attached = null;
                    if (recovery == null) recovery = System.Diagnostics.Stopwatch.StartNew();
                    await Task.Delay(250 << Math.Min(attempt, 4), _stop).ConfigureAwait(false);
                }
            }
        }

        protected override void Dispose(bool disposing) { if (disposing) { _input?.Dispose(); _attached?.Dispose(); } base.Dispose(disposing); }
    }
}
