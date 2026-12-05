using System;
using System.Threading;

namespace CX_RAI.Services
{
    // Binds a QR operation to its original server/account and explicit UI lifetime.
    // No network or UI dependencies so the acceptance boundary can be tested directly.
    public sealed class QrLoginAttempt
    {
        private readonly string _initialToken;
        private int _closed;
        public string ServerUrl { get; private set; }

        public QrLoginAttempt(string serverUrl, string initialToken)
        {
            if (string.IsNullOrWhiteSpace(serverUrl)) throw new ArgumentException("serverUrl");
            ServerUrl = serverUrl;
            _initialToken = initialToken ?? string.Empty;
        }

        public bool CanAccept(string currentServer, string currentToken)
        {
            return Volatile.Read(ref _closed) == 0
                && string.Equals(ServerUrl, currentServer, StringComparison.Ordinal)
                && string.Equals(_initialToken, currentToken ?? string.Empty, StringComparison.Ordinal);
        }

        public void Close() { Interlocked.Exchange(ref _closed, 1); }
    }
}
