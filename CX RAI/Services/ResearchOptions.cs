using System;
using System.Collections.Generic;
using System.Linq;

namespace CX_RAI.Services
{
    // Explicit, immutable request options. Never stored in the system prompt or default model.
    public sealed class ResearchOptions
    {
        private static readonly string[] Models = { "deepseek-v4.1-flash", "gpt-6.2-sol", "gpt-6-luna", "gpt-6.2-astra" };
        private readonly string[] agents;
        public string Mode { get; private set; }
        public string MasterModel { get; private set; }
        public int MaxRounds { get; private set; }
        public int MaxOutputTokens { get; private set; }
        public string[] AgentModels { get { return (string[])agents.Clone(); } }
        public static string[] AllowedModels { get { return (string[])Models.Clone(); } }
        public static bool IsAllowed(string model) { return Models.Contains(model, StringComparer.Ordinal); }
        public static string Label(string id)
        {
            switch (id)
            {
                case "deepseek-v4.1-flash": return "DeepSeek V4.1 Flash";
                case "gpt-6.2-sol": return "GPT 6.2 Sol";
                case "gpt-6-luna": return "GPT 6 Luna";
                case "gpt-6.2-astra": return "GPT 6.2 Astra";
                case "gemma": return "Gemma";
                case "qwen3.6-35b-a3b": return "Qwen 3.6 35B";
                case "kimi-k2.6": return "Kimi K2.6";
                case "chatgpt-gpt-oss-120b": return "ChatGPT OSS 120B";
                case "nemotron-3-ultra": return "Nemotron 3 Ultra";
                case "gemini-3-flash": return "Gemini 3 Flash";
                default: return "其他模型";
            }
        }
        public ResearchOptions(string mode, IEnumerable<string> agentModels, string masterModel, int maxRounds, int maxOutputTokens)
        {
            if (mode != "fast" && mode != "deep") throw new ArgumentException("请选择快速或深度研究。");
            agents = agentModels == null ? new string[0] : agentModels.ToArray();
            if (agents.Length < 1 || agents.Length > 4 || agents.Any(id => !IsAllowed(id)) || agents.Distinct(StringComparer.Ordinal).Count() != agents.Length)
                throw new ArgumentException("请选择 1–4 个不同的有效子模型。");
            if (!IsAllowed(masterModel)) throw new ArgumentException("请选择有效的主控模型。");
            if (maxRounds < 1 || maxRounds > 50) throw new ArgumentException("研究轮次须为 1–50。");
            if (maxOutputTokens < 100 || maxOutputTokens > 8000) throw new ArgumentException("最终输出长度须为 100–8000 token。");
            Mode = mode; MasterModel = masterModel; MaxRounds = maxRounds; MaxOutputTokens = maxOutputTokens;
        }
        public ResearchOptions Snapshot() { return new ResearchOptions(Mode, agents, MasterModel, MaxRounds, MaxOutputTokens); }
        public static ResearchOptions Default() { return new ResearchOptions("fast", new[] { "deepseek-v4.1-flash" }, "deepseek-v4.1-flash", 2, 8000); }
        public static Dictionary<string, object> RequestFields(string selection, ResearchOptions options)
        {
            var fields = new Dictionary<string, object> { { "researchMode", "off" } };
            // Saved settings may exist, but normal/custom selections never inherit research or its budget.
            if (!PromptPolicy.IsResearch(selection)) return fields;
            if (options == null) throw new InvalidOperationException("请先确认本次会话的研究配置。");
            var snapshot = options.Snapshot();
            fields["researchMode"] = snapshot.Mode;
            fields["researchAgentModels"] = snapshot.AgentModels;
            fields["researchMasterModel"] = snapshot.MasterModel;
            fields["researchMaxRounds"] = snapshot.MaxRounds;
            fields["max_tokens"] = snapshot.MaxOutputTokens;
            return fields;
        }
    }
}
