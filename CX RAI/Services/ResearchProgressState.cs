using System;
using System.Collections.Generic;
using System.Linq;

namespace CX_RAI.Services
{
    public sealed class ResearchProgressUpdate
    {
        public string Type, StepId, Role, Status, Detail, Content, MasterModel;
        public string[] SelectedModels;
        public bool Reset;
        public int? Round, DiscussionRounds;
    }
    public sealed class ResearchProgressStep
    {
        public string Key, Role, Status, Detail, Content;
        public int Round;
        public ResearchProgressStep Snapshot() { return (ResearchProgressStep)MemberwiseClone(); }
    }
    // Stored on the originating user turn; never sent as chat content.
    public sealed class ResearchProgressRecord
    {
        public string Summary { get; set; }
        public ResearchProgressStep[] Steps { get; set; }
    }
    // UI state only; never forwarded as assistant text, instructions, or diagnostic payload.
    public sealed class ResearchProgressState
    {
        private readonly Dictionary<string, ResearchProgressStep> steps = new Dictionary<string, ResearchProgressStep>();
        public string Summary { get; private set; }
        public bool HasData { get { return Summary != null || steps.Count > 0; } }
        public static bool IsProgressEvent(string type) { return (type ?? "").StartsWith("agent_", StringComparison.Ordinal); }
        private static string Limit(string value, int length) { return value == null ? "" : value.Length <= length ? value : value.Substring(0, length); }
        public void Apply(ResearchProgressUpdate update)
        {
            if (update == null || !IsProgressEvent(update.Type)) return;
            if (update.Type == "agent_plan")
            {
                Summary = "主控：" + ResearchOptions.Label(update.MasterModel) + "；参与："
                    + string.Join("、", (update.SelectedModels ?? new string[0]).Take(4).Select(ResearchOptions.Label))
                    + (update.DiscussionRounds.HasValue ? "；最多 " + Math.Max(1, Math.Min(50, update.DiscussionRounds.Value)) + " 轮" : "");
                return;
            }
            if (update.Type == "agent_metrics")
            {
                Summary = "研究讨论已结束" + (update.DiscussionRounds.HasValue ? " · " + Math.Max(0, Math.Min(50, update.DiscussionRounds.Value)) + " 轮" : "")
                    + (string.IsNullOrEmpty(update.MasterModel) ? "" : " · 主控 " + ResearchOptions.Label(update.MasterModel));
                return;
            }
            if (update.Type != "agent_status" && update.Type != "agent_draft_delta" && update.Type != "agent_draft") return;
            string key = Limit(string.IsNullOrEmpty(update.StepId) ? update.Role ?? "stage" : update.StepId, 128);
            ResearchProgressStep step;
            if (!steps.TryGetValue(key, out step))
            {
                if (steps.Count >= 16) return;
                step = new ResearchProgressStep { Key = key, Role = Limit(update.Role, 80), Status = "running", Content = "", Detail = "" };
                steps.Add(key, step);
            }
            if (update.Round.HasValue) step.Round = Math.Max(1, Math.Min(50, update.Round.Value));
            if (update.Status != null) step.Status = Limit(update.Status, 32);
            if (update.Detail != null) step.Detail = Limit(update.Detail, 1200);
            if (update.Reset) step.Content = "";
            if (update.Type == "agent_draft") step.Content = Limit(update.Content, 12000);
            else if (update.Type == "agent_draft_delta" && update.Content != null)
                step.Content = Limit(step.Content + Limit(update.Content, 12000), 12000);
        }
        public ResearchProgressStep[] Snapshot() { return steps.Values.Select(step => step.Snapshot()).ToArray(); }
        public void Restore(ResearchProgressRecord record)
        {
            record = Bounded(record);
            steps.Clear();
            Summary = record == null ? null : record.Summary;
            ResearchProgressStep[] restored = record == null || record.Steps == null
                ? new ResearchProgressStep[0] : record.Steps;
            foreach (ResearchProgressStep step in restored) steps[step.Key] = step;
        }
        public ResearchProgressRecord Capture()
        {
            if (!HasData) return null;
            return new ResearchProgressRecord { Summary = Limit(Summary, 1800), Steps = Snapshot() };
        }
        public static ResearchProgressRecord Bounded(ResearchProgressRecord record)
        {
            if (record == null) return null;
            return new ResearchProgressRecord
            {
                Summary = Limit(record.Summary, 1800),
                Steps = (record.Steps ?? new ResearchProgressStep[0]).Where(step => step != null)
                    .Take(16).Select((step, index) => new ResearchProgressStep {
                        Key = Limit(step.Key ?? ("step-" + index), 128),
                        Role = Limit(step.Role, 80), Status = Limit(step.Status, 32),
                        Detail = Limit(step.Detail, 1200), Content = Limit(step.Content, 12000),
                        Round = Math.Max(0, Math.Min(50, step.Round))
                    }).ToArray()
            };
        }
        public void Finish(bool completed)
        {
            if (!HasData) return;
            foreach (var step in steps.Values)
                if (step.Status != "done" && step.Status != "error" && step.Status != "failed") step.Status = completed ? "ended" : "stopped";
            Summary = (completed ? "研究流程已结束；最终回答见下方。" : "研究已停止或中断；已收到的讨论保留在此。") + "\n" + Summary;
        }
    }
}
