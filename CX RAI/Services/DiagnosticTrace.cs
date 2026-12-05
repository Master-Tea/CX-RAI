using System;
using System.Net.Http;
using System.Linq;
using System.Diagnostics;
using Newtonsoft.Json.Linq;
namespace CX_RAI.Services
{
    public sealed class DiagnosticTrace
    {
        public string OperationId, ClientRequestId, ServerRequestId, ChatRequestId, Model, Method, Endpoint;
        public string RequestedModel, ReportedModel, FinishReason, Protocol;
        public string SessionId;
        public string ActivityAccountScope;
        public JObject ActivityContext;
        public long? HeaderMs, HttpStatus, Attempt;
        internal readonly string LocalId = Guid.NewGuid().ToString("D");
        private readonly long started = Stopwatch.GetTimestamp();
        internal long ElapsedMs => (Stopwatch.GetTimestamp() - started) * 1000 / Stopwatch.Frequency;
        public static DiagnosticTrace FromResponse(HttpResponseMessage response, string operationId = null)
        {
            System.Collections.Generic.IEnumerable<string> values;
            object stored;
            var trace = response?.RequestMessage != null && response.RequestMessage.Properties.TryGetValue("rai.diagnostic-trace", out stored) ? stored as DiagnosticTrace : null;
            trace = trace ?? new DiagnosticTrace { OperationId = operationId };
            if (response != null)
            {
                trace.ServerRequestId = response.Headers.TryGetValues("X-RAI-Diagnostic-Id", out values) ? DiagnosticPolicy.Id(values.FirstOrDefault()) : null;
                trace.ChatRequestId = response.Headers.TryGetValues("X-Request-ID", out values) ? DiagnosticPolicy.ChatId(values.FirstOrDefault()) : null;
            }
            return trace;
        }
        public JObject Fields()
        {
            return new JObject { ["operationId"] = DiagnosticPolicy.Id(OperationId), ["clientRequestId"] = DiagnosticPolicy.Id(ClientRequestId),
                ["serverRequestId"] = DiagnosticPolicy.Id(ServerRequestId), ["chatRequestId"] = DiagnosticPolicy.ChatId(ChatRequestId), ["model"] = DiagnosticPolicy.Model(Model), ["method"] = DiagnosticPolicy.Label(Method), ["endpoint"] = DiagnosticPolicy.Label(Endpoint),
                ["requestedModel"] = RequestedModel == null ? null : DiagnosticPolicy.Model(RequestedModel),
                ["reportedModel"] = ReportedModel == null ? null : DiagnosticPolicy.Model(ReportedModel),
                ["finishReason"] = DiagnosticPolicy.FinishReason(FinishReason), ["protocol"] = DiagnosticPolicy.Protocol(Protocol),
                ["headerMs"] = HeaderMs, ["httpStatus"] = HttpStatus, ["attempt"] = Attempt };
        }
    }
}
