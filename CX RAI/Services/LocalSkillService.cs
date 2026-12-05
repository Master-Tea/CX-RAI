using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CX_RAI.Services
{
    /// <summary>
    /// read_skill 工具的入口。技能清单与正文读取统一委托给 <see cref="SkillRegistryService"/>，
    /// 因此官方随包技能和用户安装的第三方技能走同一条闭合校验路径。
    /// </summary>
    public static class LocalSkillService
    {
        /// <summary>官方技能键名（安装包内 Assets/Skills/&lt;key&gt;.md）。</summary>
        public static IReadOnlyList<string> OfficialNames => SkillRegistryService.OfficialKeys;

        /// <summary>启用中的技能（官方 + 第三方），供 @ 菜单与提示使用。</summary>
        public static async Task<IReadOnlyList<SkillDescriptor>> GetAvailableSkillsAsync(bool agentMode = false)
        {
            return await SkillRegistryService.Instance.GetEnabledSkillsAsync(agentMode);
        }

        public static async Task<bool> IsKnownSkillAsync(string name, bool agentMode = false)
        {
            if (string.IsNullOrWhiteSpace(name))
                return false;
            SkillDescriptor skill = await SkillRegistryService.Instance.FindAsync(name);
            return skill != null && skill.EnabledForMode(agentMode);
        }

        public static async Task<string> GetDisplayNameAsync(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return name;
            SkillDescriptor skill = await SkillRegistryService.Instance.FindAsync(name);
            return skill?.DisplayName ?? name;
        }

        /// <summary>
        /// 读取单个技能正文并包成 JSON。未登记、已停用或正文超限时返回失败，
        /// 绝不按调用方给的路径读任意文件。
        /// </summary>
        public static async Task<string> ReadAsync(string name, int offset = 0, bool agentMode = false)
        {
            if (string.IsNullOrWhiteSpace(name))
                return new JObject { ["success"] = false, ["name"] = name ?? string.Empty, ["error"] = "unknown_skill" }.ToString(Formatting.None);

            SkillDescriptor skill = await SkillRegistryService.Instance.FindAsync(name);
            if (skill == null)
                return new JObject { ["success"] = false, ["name"] = name, ["error"] = "unknown_skill" }.ToString(Formatting.None);
            if (!skill.EnabledForMode(agentMode))
                return new JObject { ["success"] = false, ["name"] = skill.Key,
                    ["error"] = !agentMode && skill.IsAgentEnabled ? "agent_mode_required" : "skill_disabled",
                    ["message"] = !agentMode && skill.IsAgentEnabled ? "Call enable_agent_mode for this local task, then read the skill. Do not enable user-disabled skills." : "The user disabled this skill in the current mode." }.ToString(Formatting.None);

            string content = await SkillRegistryService.Instance.ReadContentAsync(skill.Key);
            if (string.IsNullOrEmpty(content))
            {
                DiagnosticLog.Write("skill", "read_failed");
                return new JObject { ["success"] = false, ["name"] = skill.Key, ["error"] = "skill_unavailable" }.ToString(Formatting.None);
            }
            if (skill.IsOfficial && (skill.Key == "ponytail" || skill.Key.StartsWith("ponytail-", StringComparison.Ordinal)))
                content = SkillModePolicy.LocalizeCommands(content, UiText.IsEnglish);

            if (skill.IsOfficial)
            {
                string resources = await OfficeSkillResources.PrepareAsync(skill.Key);
                if (resources != null) content = "本次技能资源绝对目录 SKILL_DIR（只读使用，输出写入授权工作目录）：" + resources + "\n\n" + content;
            }

            DiagnosticLog.Write("skill", skill.Key, content.Length);
            UserActivityLog.Record("stream", "skill_loaded", control: skill.Key, context: new JObject { ["loadedSkills"] = new JArray(skill.Key), ["agentMode"] = agentMode });
            return SkillPromptPolicy.ReadResult(skill.Key, content, offset);
        }

        /// <summary>
        /// 生成有界技能索引（只有 name 与 description，不含正文），
        /// 供模型判断该不该调用 read_skill；已停用的技能不列出。
        /// 没有任何技能时返回 null，避免提示里出现空段落。
        /// </summary>
        public static async Task<string> BuildCatalogHintAsync()
        {
            IReadOnlyList<SkillDescriptor> skills = await GetAvailableSkillsAsync();
            return SkillPromptPolicy.CatalogHint(SkillPromptPolicy.Catalog(skills));
        }

        public static async Task<JObject> BuildRequestContextAsync(IEnumerable<string> requested, CancellationToken cancellationToken, bool agentMode = false)
        {
            IReadOnlyList<SkillDescriptor> skills = await GetAvailableSkillsAsync(agentMode);
            var selected = new JArray();
            var names = new List<string>();
            var explicitNames = (requested ?? Enumerable.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (explicitNames.Count > SkillPromptPolicy.MaxSelectedSkills)
                throw new InvalidOperationException(UiText.T("每条消息最多指定 8 个技能，请移除部分技能后重试。"));
            var automatic = skills.Where(skill => skill.Key == "ponytail" || skill.Key == "humanizer").Select(skill => skill.Key);
            foreach (string name in explicitNames.Concat(automatic))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (names.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                names.Add(name);
                JObject read = JObject.Parse(await ReadAsync(name, agentMode: agentMode));
                if (read["name"] == null) read["name"] = name;
                selected.Add(read);
            }
            JArray catalog = SkillPromptPolicy.Catalog(skills, names);
            return new JObject
            {
                ["protocol"] = 1, ["catalog"] = catalog,
                ["catalog_truncated"] = catalog.Count < skills.Count, ["selected"] = selected
            };
        }
    }
}
