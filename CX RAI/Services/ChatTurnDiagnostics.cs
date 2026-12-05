using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace CX_RAI.Services
{
    // One clock starts at send intent and survives request preparation, SSE and XAML updates.
    // Only booleans, bounded timings and the existing sanitized correlation IDs leave this class.
    public sealed class ChatTurnDiagnostics
    {
        private readonly object gate = new object();
        private readonly Func<long> elapsed;
        private readonly Action<string, long, DiagnosticTrace, IDictionary<string, long>> emit;
        private DiagnosticTrace trace;
        private long prepared = -1, receivedContent = -1, receivedReasoning = -1;
        private long visibleContent = -1, visibleReasoning = -1;

        public Guid OperationId { get; }

        public ChatTurnDiagnostics(string model,
            Action<string, long, DiagnosticTrace, IDictionary<string, long>> emit,
            Func<long> elapsed = null)
        {
            OperationId = Guid.NewGuid();
            var clock = Stopwatch.StartNew();
            this.elapsed = elapsed ?? (() => clock.ElapsedMilliseconds);
            this.emit = emit;
            trace = new DiagnosticTrace { OperationId = OperationId.ToString("D"), Model = model, RequestedModel = model, Endpoint = "chat" };
            Publish("started");
        }

        public void Prepared()
        {
            lock (gate)
            {
                if (prepared >= 0) return;
                prepared = elapsed();
                Publish("prepared");
            }
        }

        public void AttachResponse(DiagnosticTrace response)
        {
            if (response == null) return;
            lock (gate)
            {
                trace = response;
                Publish("headers");
            }
        }

        public void Received(bool reasoning, bool content)
        {
            lock (gate)
            {
                bool changed = false;
                if (reasoning && receivedReasoning < 0) { receivedReasoning = elapsed(); changed = true; }
                if (content && receivedContent < 0) { receivedContent = elapsed(); changed = true; }
                if (changed) Publish("received");
            }
        }

        // Called after adding/updating the visible XAML text; this is a UI commit,
        // not a claim about compositor/GPU presentation or a physical screen.
        public void Visible(bool reasoning)
        {
            lock (gate)
            {
                if (reasoning)
                {
                    if (visibleReasoning >= 0) return;
                    visibleReasoning = elapsed();
                }
                else
                {
                    if (visibleContent >= 0) return;
                    visibleContent = elapsed();
                }
                Publish("visible");
            }
        }

        private void Publish(string action)
        {
            var values = new Dictionary<string, long>
            {
                ["firstRequestPreparedMs"] = prepared,
                ["firstReceivedContentMs"] = receivedContent,
                ["firstReceivedReasoningMs"] = receivedReasoning,
                ["firstUiContentMs"] = visibleContent,
                ["firstUiReasoningMs"] = visibleReasoning
            };
            if (receivedContent >= 0 && visibleContent >= receivedContent) values["contentUiDelayMs"] = visibleContent - receivedContent;
            if (receivedReasoning >= 0 && visibleReasoning >= receivedReasoning) values["reasoningUiDelayMs"] = visibleReasoning - receivedReasoning;
            try { emit?.Invoke(action, elapsed(), trace, values); } catch { }
        }
    }
}
