using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using CX_RAI.Services;
namespace CX_RAI.Services { internal sealed class ChatMessage { public string Id, Role, Content; public JToken ProcessTrace; } }
class ToolActivityHarness
{
    static int assertions;
    static void Check(bool condition, string message) { assertions++; if (!condition) throw new Exception(message); }
    static JToken Parse(string json) { return new JValue(json); }
    static void Main()
    {
        Check(ToolActivityState.FromTrace(null).Count == 0, "Legacy turns must not gain fabricated tools");
        foreach (string raw in new[] { "null", "[]", "{", "{} {}", "{\"tools\":false}" })
            Check(ToolActivityState.FromTrace(Parse(raw)).Count == 0, "Malformed trace must not break conversation load");
        var trace = JObject.Parse("{\"version\":3,\"tools\":[{\"id\":\"write-1\",\"tool\":\"write_file\",\"status\":\"completed\",\"summary\":\"Test file written\"}]}");
        var rows = ToolActivityState.FromTrace(trace);
        Check(rows.Count == 1 && rows[0].Tool == "write_file" && rows[0].Status == "completed", "Web execution trace lost");
        Check(rows[0].Detail == "Test file written", "Summary fallback lost");
        Check(ToolActivityState.FromTrace(new JValue(trace.ToString())).Count == 1, "String-encoded server trace lost");
        var duplicate = (JObject)trace.DeepClone();
        ((JArray)duplicate["tools"]).Add(JObject.Parse("{\"id\":\"write-1\",\"tool\":\"write_file\",\"status\":\"running\"}"));
        Check(ToolActivityState.FromTrace(duplicate).Single().Status == "completed", "Late progress regressed completed tool");
        var state = new ToolActivityState();
        state.Record("write_file", "call-1", "calling", "Awaiting approval");
        state.Record("write_file", "call-1", "completed", "Written");
        state.Record("write_file", "call-1", "running", "Late progress");
        rows = ToolActivityState.FromTrace(state.Capture());
        Check(rows.Count == 1 && rows[0].Status == "completed", "Local completed record lost on reload");
        Check(rows[0].Detail == "Written", "Late progress replaced final detail");
        var details = new ToolActivityState();
        details.Record("run_command", "command-1", "calling", "Running", "{\"command\":\"python convert.py\"}");
        details.Record("run_command", "command-1", "result", "Completed", null, "output.pdf");
        var detailed = ToolActivityState.FromTrace(details.Capture()).Single();
        Check(detailed.Id == "run_command:command-1", "Restoring tool history changed the stable call id");
        Check(detailed.Arguments.Contains("python convert.py") && detailed.Result == "output.pdf", "Final result overwrote exact command arguments or details did not survive reload");
        details.Record("run_command", "command-2", "result", "Completed", new string('a', 9000), new string('b', 15000));
        detailed = ToolActivityState.FromTrace(details.Capture()).Last();
        Check(detailed.Arguments.Length == 8000 && detailed.Result.Length == 12000, "Tool details grew without bounds");
        var structured = ToolActivityState.FromTrace(JObject.Parse("{\"tools\":[{\"tool\":\"read_skill\",\"status\":\"result\",\"parameters\":{\"name\":\"pdf\"},\"result\":{\"success\":true}}]}"));
        Check(structured.Single().Arguments.Contains("pdf") && structured.Single().Result.Contains("success"), "Structured server parameters or result were lost");
        var single = new ToolActivityState();
        single.Record("read_file", "r1", "calling", "read");
        single.Record("read_file", null, "result", "read complete");
        Check(ToolActivityState.FromTrace(single.Capture()).Single().Status == "result", "Unique call id fallback failed");
        var parallel = new ToolActivityState();
        parallel.Record("read_file", "r1", "calling", "first");
        parallel.Record("read_file", "r2", "calling", "second");
        parallel.Record("read_file", null, "result", "unknown completion");
        rows = ToolActivityState.FromTrace(parallel.Capture());
        Check(rows.Count == 3 && rows.Count(r => r.Status == "unrecorded") == 2, "Ambiguous calls falsely completed");
        foreach (string status in new[] {"denied", "cancelled", "timeout", "error"})
        {
            var rejected = new ToolActivityState(); rejected.Record("write_file", "x", status, "Stopped");
            Check(ToolActivityState.FromTrace(rejected.Capture()).Single().Status == status, "Failure or denial lost");
            Check(ChatPresentationPolicy.ToolStatus(status) != "已完成", "Failed operation displayed as successful");
        }
        var oversized = new ToolActivityState();
        for (int i = 0; i < 100; i++) oversized.Record("write_file", "call-" + i, "result", new string('x', 6000));
        rows = ToolActivityState.FromTrace(oversized.Capture());
        Check(rows.Count == 64 && rows.All(r => r.Detail.Length == 4000), "Unbounded history rendering");
        Check(ToolActivityState.FromTrace(new JValue(new string('x', 2 * 1024 * 1024 + 1))).Count == 0, "Oversized raw trace accepted");
        string deep = new string('[', 40) + "0" + new string(']', 40);
        Check(ToolActivityState.FromTrace(new JValue(deep)).Count == 0, "Depth limit ignored");
        var ordered = new ToolActivityState();
        ordered.Record("read_file", "first", "running", "Read", null, null, 10);
        ordered.Record("write_file", "second", "complete", "Saved", null, null, 25);
        ordered.Record("read_file", "first", "complete", "Read complete", null, null, 40);
        for (int round = 0; round < 9; round++) ordered.MarkCompletedToolRound(0);
        ordered.ObserveContent("First text[TITLE]Title[/TITLE][RAI_FINAL]");
        var orderedTrace = ordered.Capture();
        var orderedRows = ToolActivityState.FromTrace(orderedTrace);
        Check(orderedRows[0].ContentOffset == 10 && orderedRows[1].ContentOffset == 25, "Terminal events moved tools past intervening progress");
        Check(ordered.FinalAnswerOffset == 10 && ToolActivityState.ReadOffset(orderedTrace["finalAnswerOffset"]) == 10, "Final boundary did not persist independently of title metadata");
        ordered.MarkFinalAnswer(100);
        Check(ordered.FinalAnswerOffset == 10, "A later stage event moved the final boundary");
        var shortRun = new ToolActivityState();
        shortRun.Record("read_file", "short", "complete", "Done", "{}", "ok", 7);
        for (int round = 0; round < 8; round++) shortRun.MarkCompletedToolRound(0);
        shortRun.ObserveContent("Progress[RAI_FINAL]Answer");
        Check(shortRun.FinalAnswerOffset == -1, "The final marker split an answer before the ninth completed tool round");
        Check(ToolActivityState.ReadOffset(shortRun.Capture()["finalAnswerOffset"]) == -1, "A rejected boundary was saved");
        foreach (string early in new[] { "Progress[RAI_FINAL]", "Progress[RAI_FI" })
        {
            var longRun = new ToolActivityState();
            for (int round = 0; round < 8; round++) longRun.MarkCompletedToolRound(0);
            longRun.ObserveContent(early);
            longRun.MarkCompletedToolRound(early.Length);
            longRun.ObserveContent("Progress[RAI_FINAL]Answer");
            Check(longRun.FinalAnswerOffset == -1, "A marker that started before the ninth round became eligible retroactively");
            longRun.ObserveContent("Progress[RAI_FINAL]Answer[RAI_FINAL]Summary");
            Check(longRun.FinalAnswerOffset == 14, "The first marker that started after the ninth round was not accepted");
        }
        foreach (string marker in new[] { "[RAI_FINAL]", "[rai_final]", "[/RAI_FINAL]" })
            for (int length = 1; length <= marker.Length; length++)
                Check(ChatPresentationPolicy.VisibleContent("Straße 完成😀" + marker.Substring(0, length)) == "Straße 完成😀", "Partial final marker leaked into the visible stream");
        foreach (var token in new JToken[] { new JValue(-1), new JValue(2000001), JToken.Parse("999999999999999999999999999999"), new JValue("10"), null })
            Check(ToolActivityState.ReadOffset(token) == -1, "Invalid or overflowing trace offset accepted");
        string question = "Report\n```rai_ask_user\n{\"question\":\"choose\",\"options\":[\"a\",\"b\"]}\n```\n";
        Check(ChatPresentationPolicy.StreamingOffset(question + "Done", question.Length) == ChatPresentationPolicy.StreamingText(question).Length, "Question placeholder shifted the final transition");
        Check(ChatPresentationPolicy.ToolStatus("unrecorded") == "状态未记录", "Incomplete history pretending to run");
        Check(ChatPresentationPolicy.ToolLabel("write_file") == "写入文件", "Local file label missing");
        Check(ChatPresentationPolicy.ToolLabel("web_search") == "联网搜索", "Search must be named as a tool");
        var sequential = new ToolActivityState();
        sequential.Record("read_file", null, "calling", "first");
        sequential.Record("read_file", null, "result", "first done");
        sequential.Record("read_file", null, "calling", "second");
        sequential.Record("read_file", null, "result", "second done");
        Check(ToolActivityState.FromTrace(sequential.Capture()).Count == 2, "Successive id-less calls merged into one operation");
        var interrupted = new ToolActivityState();
        interrupted.Record("sandbox_exec", "c1", "calling", "pending");
        interrupted.Record("read_skill", "c2", "result", "read");
        interrupted.Finish("interrupted");
        rows = ToolActivityState.FromTrace(interrupted.Capture("connection lost"));
        Check(rows[0].Status == "interrupted" && rows[1].Status == "result", "Disconnect changed a completed tool or left one running");
        Check(ToolActivityState.ErrorFromTrace(interrupted.Capture("connection lost")) == "connection lost", "Interrupted reply lost its error");
        Check(ToolActivityState.ErrorFromTrace(new JValue(interrupted.Capture("connection lost").ToString())) == "connection lost", "String trace lost its error");
        Check(ToolActivityState.ErrorFromTrace(new ToolActivityState().Capture("empty answer")) == "empty answer", "Empty answer must retain a visible explanation");
        Check(ToolActivityState.ErrorFromTrace(Parse("{failure:{type:'upstream',status:402,message:'Upstream HTTP 402'}}")) == "Upstream HTTP 402" && ToolActivityState.ErrorFromTrace(Parse("{error:'local reason',failure:{message:'server reason'}}")) == "local reason", "Reload lost the server failure message or replaced the original local reason");
        Check(ToolActivityState.ErrorFromTrace(new JValue(new JObject { ["failure"] = new JObject { ["message"] = new string('x', 5000) } }.ToString())).Length == 4000 && ToolActivityState.ErrorFromTrace(Parse("{failure:{message:{text:'not a string'}}}")) == "", "Server failure message must be a bounded string");
        Check(ToolActivityState.ErrorFromTrace(new JValue("{} {}")) == "" && ToolActivityState.ErrorFromTrace(new JValue("[]")) == "", "Malformed trace error must not render");
        Check(ChatPresentationPolicy.ToolStatus("delivery_failed") == "结果回传失败" && ChatPresentationPolicy.ToolStatus("interrupted") == "结果未确认", "Delivery and unknown execution must remain distinct");
        interrupted.Record("read_skill", "c2", "delivery_failed", "post failed");
        interrupted.Record("read_skill", "c2", "completed", "late echo");
        Check(ToolActivityState.FromTrace(interrupted.Capture()).Last().Status == "delivery_failed", "Late status echo erased a delivery failure");
        var search = new ToolActivityState();
        Check(search.RecordSearch("analyzing", null, null, "Considering search", null) == null && search.RecordSearch("no_search", null, null, "No search needed", null) == null && search.Capture() == null, "Search decisions must not fabricate tool calls");
        var searching = search.RecordSearch("searching", "Synthetic query", null, "Searching", null);
        var completed = search.RecordSearch("complete", "Synthetic query", null, "Found sources", 3);
        Check(ReferenceEquals(searching, completed) && completed.Status == "complete" && completed.Arguments.Contains("Synthetic query"), "Legacy search progress/completion must share one tool row and retain query");
        search.RecordSearchSources(JArray.Parse("[{\"title\":\"Synthetic source\",\"url\":\"https://example.org/source\"},{\"url\":\"javascript:alert(1)\"},null,1]"));
        var savedSearch = ToolActivityState.FromTrace(search.Capture()).Single();
        Check(savedSearch.Result.Contains("https://example.org/source") && !savedSearch.Result.Contains("javascript:") && savedSearch.Result.Contains("resultCount"), "Search count/safe sources must survive history reload");
        search.RecordSearch("searching", "Synthetic query", null, "Search again", null);
        search.RecordSearch("no_results", "Synthetic query", null, "No results", 0);
        Check(ToolActivityState.FromTrace(search.Capture()).Count == 2 && ToolActivityState.FromTrace(search.Capture()).Last().Status == "no_results", "Repeated searches must not overwrite the previous completed call or pretend no results are still running");
        search.RecordSearch("searching", "Failed query", null, "Searching", null);
        search.RecordSearch("failed", "Failed query", null, "Provider failed", null);
        Check(ToolActivityState.FromTrace(search.Capture()).Last().Status == "failed" && ChatPresentationPolicy.ToolStatus("failed") == "未完成", "Search failures must stay failed on reload");
        var historicSearch = ToolActivityState.FromTrace(JObject.Parse("{\"tools\":[{\"id\":\"server-search\",\"tool\":\"web_search\",\"status\":\"complete\",\"query\":\"Original query\"}]}"));
        Check(historicSearch.Single().Arguments.Contains("Original query"), "Server search query must render in historical tool details");
        search.Record("finance_quote", "quote-1", "complete", "Quote returned");
        Check(search.RecordSearchSources(JArray.Parse("[{\"url\":\"https://example.org/finance\"}]")) == null, "Sources from another tool must not be assigned to a previous search");
        Archive().GetAwaiter().GetResult();
        Console.WriteLine("PASS: " + assertions + " production tool activity assertions");
    }

    static List<ChatMessage> Conversation(JToken trace = null)
    {
        return new List<ChatMessage> { new ChatMessage { Role = "user", Content = "Synthetic question" },
            new ChatMessage { Role = "assistant", Content = "Synthetic answer", ProcessTrace = trace } };
    }

    static async Task Archive()
    {
        string root = Path.Combine(Path.GetTempPath(), "cx-tool-archive-" + Guid.NewGuid().ToString("N"));
        Func<string, string, Task> replace = (from, to) => { if (File.Exists(to)) File.Replace(from, to, null); else File.Move(from, to); return Task.CompletedTask; };
        var archive = new ToolActivityArchive(root, replace);
        var state = new ToolActivityState();
        state.Record("run_command", "command-1", "result", "Done", "python convert.py", "output.pdf", 4);
        state.MarkFinalAnswer(6);
        try
        {
            await archive.SaveAsync("account-a", "session-a", Conversation(state.Capture("connection lost")), () => true);
            var loaded = Conversation(JObject.Parse("{\"plan\":\"preserve server research\"}"));
            await new ToolActivityArchive(root, replace).RestoreAsync("account-a", "session-a", loaded, () => true);
            Check(ToolActivityState.FromTrace(loaded[1].ProcessTrace).Single().Arguments == "python convert.py", "Tool details lost after archive reload without message cache");
            Check(loaded[1].ProcessTrace.Value<string>("plan") == "preserve server research", "Local tools erased server research metadata");
            Check(ToolActivityState.ErrorFromTrace(loaded[1].ProcessTrace) == "connection lost", "Archive reload lost the interrupted reply explanation");
            Check(ToolActivityState.ReadOffset(loaded[1].ProcessTrace["finalAnswerOffset"]) == 6 && ToolActivityState.FromTrace(loaded[1].ProcessTrace).Single().ContentOffset == 4, "Archive reload lost execution order or the final body boundary");
            foreach (var target in new[] { new[] { "account-b", "session-a" }, new[] { "account-a", "session-b" } })
            {
                loaded = Conversation(); await archive.RestoreAsync(target[0], target[1], loaded, () => true);
                Check(loaded[1].ProcessTrace == null, "Tool history crossed account or session");
            }
            loaded = Conversation(); loaded[1].Content = "Edited answer";
            await archive.RestoreAsync("account-a", "session-a", loaded, () => true);
            Check(loaded[1].ProcessTrace == null, "Tool history crossed an edited reply");
            loaded = Conversation(); loaded.AddRange(Conversation());
            await archive.RestoreAsync("account-a", "session-a", loaded, () => true);
            Check(loaded.All(m => m.ProcessTrace == null), "Identical repeated prompts/replies gained ambiguous tool history");
            loaded = Conversation(); loaded.Insert(0, new ChatMessage { Role = "user", Content = "Changed timeline" });
            await archive.RestoreAsync("account-a", "session-a", loaded, () => true);
            Check(loaded[2].ProcessTrace == null, "Idless history reused a different timeline");
            var identified = Conversation(state.Capture()); identified[0].Id = "u1"; identified[1].Id = "a1";
            await archive.SaveAsync("account-a", "session-a", identified, () => true);
            loaded = Conversation(); loaded[0].Id = "u2"; loaded[1].Id = "a2";
            await archive.RestoreAsync("account-a", "session-a", loaded, () => true);
            Check(loaded[1].ProcessTrace == null, "Foreign message ids reused private tool details");
            loaded = Conversation(); await archive.RestoreAsync("account-a", "session-a", loaded, () => false);
            Check(loaded[1].ProcessTrace == null, "Revoked account published a tool archive");
            var fault = new ToolActivityArchive(root, (from, to) => { throw new IOException("Synthetic atomic failure"); });
            bool rejected = false;
            try { await fault.SaveAsync("account-a", "session-a", Conversation(state.Capture()), () => true); } catch (IOException) { rejected = true; }
            Check(rejected, "Archive ignored failed atomic persistence");
            loaded = Conversation(); await archive.RestoreAsync("account-a", "session-a", loaded, () => true);
            Check(ToolActivityState.FromTrace(loaded[1].ProcessTrace).Count == 1, "Atomic failure destroyed existing tool history");
            Check(Directory.GetFiles(root, "*.tmp", SearchOption.AllDirectories).Length == 0, "Failed archive write left temporary tool payloads");
            await archive.DeleteAsync("account-a", "session-a");
            loaded = Conversation(); await archive.RestoreAsync("account-a", "session-a", loaded, () => true);
            Check(loaded[1].ProcessTrace == null, "Deleting the conversation retained its tool archive");
            var unicode = new ToolActivityState();
            for (int i = 0; i < 64; i++) unicode.Record("read_file", "unicode-" + i, "result", new string('\u4e2d', 4000), new string('\u4e2d', 8000), new string('\u4e2d', 12000));
            await archive.SaveAsync("account-a", "session-unicode", Conversation(unicode.Capture()), () => true);
            loaded = Conversation(); await archive.RestoreAsync("account-a", "session-unicode", loaded, () => true);
            Check(ToolActivityState.FromTrace(loaded[1].ProcessTrace).Count == 64, "Bounded Unicode tool details exceeded the byte-based archive read limit");
        }
        finally
        {
            if (!Path.GetFullPath(root).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase)) throw new Exception("Unsafe archive test cleanup");
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
