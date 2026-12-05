using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace CX_RAI.Services
{
    /// <summary>
    /// Mobile SSE requests must not reuse a previous turn's native connection pool.
    /// Each send owns a handler until its response body is disposed. No transport retry:
    /// a failed POST may already have been accepted by the server.
    /// </summary>
    internal sealed class IsolatedStreamHandler : HttpMessageHandler
    {
        private readonly Func<HttpMessageHandler> handlerFactory;

        internal IsolatedStreamHandler() : this(() => new HttpClientHandler
        {
            UseCookies = false,
            AllowAutoRedirect = false
        }) { }

        internal IsolatedStreamHandler(Func<HttpMessageHandler> handlerFactory)
        {
            this.handlerFactory = handlerFactory ?? throw new ArgumentNullException(nameof(handlerFactory));
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Version = new Version(1, 1);
            request.Headers.ConnectionClose = true;
            request.Headers.ExpectContinue = false;
            var owner = new HttpMessageInvoker(handlerFactory(), true);
            HttpResponseMessage response = null;
            try
            {
                // HttpMessageInvoker does not buffer the response content.
                response = await owner.SendAsync(request, cancellationToken).ConfigureAwait(false);
                response.Content = new OwnedStreamContent(response.Content ?? new ByteArrayContent(new byte[0]), owner);
                return response;
            }
            catch
            {
                response?.Dispose();
                owner.Dispose();
                throw;
            }
        }

        private sealed class OwnedStreamContent : HttpContent
        {
            private readonly HttpContent inner;
            private IDisposable owner;

            internal OwnedStreamContent(HttpContent inner, IDisposable owner)
            {
                this.inner = inner;
                this.owner = owner;
                foreach (var header in inner.Headers)
                    Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            protected override Task<Stream> CreateContentReadStreamAsync() => inner.ReadAsStreamAsync();
            protected override Task SerializeToStreamAsync(Stream stream, TransportContext context) => inner.CopyToAsync(stream);
            protected override bool TryComputeLength(out long length)
            {
                length = inner.Headers.ContentLength ?? 0;
                return inner.Headers.ContentLength.HasValue;
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    var release = Interlocked.Exchange(ref owner, null);
                    if (release != null)
                    {
                        try { inner.Dispose(); }
                        finally { release.Dispose(); }
                    }
                }
                base.Dispose(disposing);
            }
        }
    }
}
