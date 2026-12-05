using System;
using System.Threading;

namespace CX_RAI.Services
{
    // Approval belongs to the account/server that scanned; a later sign-out,
    // account switch, navigation or dialog dismissal can only reject it.
    public sealed class QrApprovalAttempt
    {
        private int _closed;
        public string ServerUrl { get; private set; }
        internal string Token { get; private set; }

        public QrApprovalAttempt(string serverUrl, string token)
        {
            if (string.IsNullOrWhiteSpace(serverUrl) || string.IsNullOrWhiteSpace(token))
                throw new ArgumentException("An authenticated server is required");
            ServerUrl = serverUrl;
            Token = token;
        }

        public bool CanApprove(string currentServer, string currentToken)
        {
            return Volatile.Read(ref _closed) == 0 &&
                string.Equals(ServerUrl, currentServer, StringComparison.Ordinal) &&
                string.Equals(Token, currentToken, StringComparison.Ordinal);
        }

        public void Close() { Interlocked.Exchange(ref _closed, 1); }
    }

    // The short-lived scan frame rotated before the claim reached the server.
    public sealed class QrScanExpiredException : Exception { }
}