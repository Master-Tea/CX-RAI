using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.AccessCache;
using Newtonsoft.Json;

namespace CX_RAI.Services
{
    /// <summary>技能来源：官方随包只读，或用户安装的第三方技能。</summary>
    public enum SkillSource
    {
        Official = 0,
        Installed = 1
    }

    /// <summary>第三方技能所在的技能根：应用沙箱内，或用户自选的外部目录。</summary>
    public enum SkillRootKind
    {
        /// <summary>ApplicationData.LocalFolder\skills</summary>
        App = 0,
        /// <summary>用户通过文件夹选择器授权的目录</summary>
        External = 1
    }

    /// <summary>
    /// 单个技能的清单信息。Key 是 read_skill 的 name 参数（官方为固定键名，
    /// 第三方为安装目录名），DisplayName/Description 来自 SKILL.md 头部。
    /// </summary>
    public sealed class SkillDescriptor
    {
        public string Key { get; set; }
        public string DisplayName { get; set; }
        public string Description { get; set; }
        /// <summary>Segoe MDL2 Assets 字形，仅用于菜单行图标。</summary>
        public string Glyph { get; set; }
        public SkillSource Source { get; set; }
        public SkillRootKind RootKind { get; set; }
        public bool IsEnabled { get; set; } = true;
        public bool IsChatEnabled { get; set; } = true;
        public bool IsAgentEnabled { get; set; } = true;
        public bool EnabledForMode(bool agentMode) => agentMode ? IsAgentEnabled : IsChatEnabled;
        /// <summary>第三方技能的安装目录名（= Key）；官方技能为 null。</summary>
        public string FolderName { get; set; }
        /// <summary>排序用序号，仅第三方技能持久化。</summary>
        public int Order { get; set; }
        public string Version { get; set; }

        public bool IsOfficial => Source == SkillSource.Official;

        /// <summary>是否可写（删除/重命名/移动/排序）：官方技能只读。</summary>
        public bool IsWritable => Source == SkillSource.Installed;

        /// <summary>移动的目标描述，用于设置页按钮文案。</summary>
        public string RootLabel => RootKind == SkillRootKind.App ? UiText.T("应用内") : UiText.T("外部目录");

        /// <summary>描述为空时给出可用占位，避免菜单/提示里出现空白项。</summary>
        public string SafeDescription => string.IsNullOrWhiteSpace(Description) ? UiText.T("（无描述）") : Description;
    }

    /// <summary>一次安装/导入的结果。</summary>
    public sealed class SkillInstallResult
    {
        public bool Success { get; set; }
        public string Error { get; set; }
        public SkillDescriptor Skill { get; set; }
        /// <summary>失败是否值得换下一个候选地址再试（4xx 路径不存在时为 true）。</summary>
        public bool Retryable { get; set; }
        /// <summary>下载成功时的原始字节（仅用于在候选尝试之间传递，不对外承诺）。</summary>
        public byte[] Payload { get; set; }
        /// <summary>下载成功时的 Content-Type。</summary>
        public string MediaType { get; set; }

        public static SkillInstallResult Fail(string error) => new SkillInstallResult { Success = false, Error = error };
        public static SkillInstallResult Ok(SkillDescriptor skill) => new SkillInstallResult { Success = true, Skill = skill };

        /// <summary>把「已尝试的地址」附到错误信息末尾，便于用户判断是不是地址本身写错了。</summary>
        public SkillInstallResult Wrap(IReadOnlyList<string> attempted)
        {
            if (Success || attempted == null || attempted.Count == 0)
                return this;
            Error = (Error ?? UiText.T("下载失败")) + UiText.T("\n已尝试 ") + attempted.Count + UiText.T(" 个地址：\n") + string.Join("\n", attempted);
            return this;
        }
    }

    /// <summary>
    /// 技能注册表：统一管理官方（随包只读）和第三方（用户安装）技能。
    ///
    /// 安装目标默认为 ApplicationData.LocalFolder\skills\&lt;name&gt;\SKILL.md —— UWP 沙箱内可写目录，
    /// 真机路径为 %LOCALAPPDATA%\Packages\&lt;包名&gt;\LocalState\skills。
    /// UWP 无权限直接写 ~/.vibe，需要放到用户主目录时由用户显式选择该目录作为外部技能根。
    ///
    /// 扫描顺序：应用内根 → 外部根（若已授权）。同名技能以应用内为准。
    /// 所有名字都要经 <see cref="NormalizeKey"/> 归一化并检查保留名，避免路径穿越与覆盖官方技能。
    /// </summary>
    public sealed class SkillRegistryService
    {
        public const string SkillsFolderName = "skills";
        public const string SkillFileName = "SKILL.md";
        /// <summary>
        /// 单个技能正文上限。参考官方技能实际规模：常见技能 1.5k–20k 字符，
        /// skill-creator 约 33k、claude-api 约 105k。这里取 120k，
        /// 既能容纳完整技能文档，又能挡住误把仓库 README 或整本书当技能的情况。
        /// </summary>
        public const int MaxSkillContentLength = 120000;
        /// <summary>低于这个长度基本可以判定不是技能本体（如空文件、占位模板）。</summary>
        public const int MinSkillContentLength = 40;
        /// <summary>单个技能包/目录总大小上限。</summary>
        public const long MaxSkillPackageBytes = 4 * 1024 * 1024;
        private const int MaxDescriptionLength = 300;
        private const int MaxSkillNameLength = 48;
        private const string ExternalRootToken = "CXRAI_SkillRoot";

        private const string OrderSettingsKey = "SkillOrder";
        private const string DisabledSettingsKey = "SkillDisabled";
        // Retained only to clear legacy default-off preferences when the user changes a toggle.
        private const string ExplicitlyEnabledSettingsKey = "SkillExplicitlyEnabled";
        private const string RenameMapKey = "SkillDisplayNames";

        private static readonly Lazy<SkillRegistryService> InstanceFactory =
            new Lazy<SkillRegistryService>(() => new SkillRegistryService());

        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private List<SkillDescriptor> _cache;

        public static SkillRegistryService Instance => InstanceFactory.Value;

        private SkillRegistryService()
        {
        }

        // ── 官方技能（随包只读）──────────────────────────────────────────────
        // Key 必须与 Assets/Skills/<key>.md 一致。

        /// <summary>技能默认图标（Segoe MDL2 拼图 EA86 = 扩展/插件），第三方技能使用它。</summary>
        public const string SkillGlyph = "\uEA86";

        // 官方技能按用途各配一个语义图标，便于在列表与 @ 菜单里一眼区分；
        // 第三方技能没有约定图标，统一回退到 SkillGlyph。
        private const string DocumentGlyph = "\uE8A5";     // 文档页
        private const string SpreadsheetGlyph = "\uE80A";  // 表格网格
        private const string PresentationGlyph = "\uE786";  // 放映屏
        private const string ProductInfoGlyph = "\uE946";   // 信息
        private const string DesktopGlyph = "\uE7F4";       // 显示器
        private const string WebGlyph = "\uE774";           // 地球
        private const string TerminalGlyph = "\uE756";      // 命令行

        private static readonly SkillDescriptor[] OfficialSkills =
        {
            new SkillDescriptor { Key = "image_generation", DisplayName = UiText.Get("图片生成", "Image generation", "圖片生成"), Glyph = "\uE91B", Source = SkillSource.Official,
                Description = UiText.Get("GPT Image 2.6：每张 100–300 点，支持 2K 和会话参考图。", "GPT Image 2.6: 100–300 points per image, with 2K output and conversation reference images.", "GPT Image 2.6：每張 100–300 點，支援 2K 和會話參考圖。") },
            new SkillDescriptor { Key = "memory", DisplayName = UiText.Get("长期记忆", "Memory", "長期記憶"), Glyph = "\uE8F1", Source = SkillSource.Official,
                Description = UiText.Get("按需读写长期记忆；每批最多 500 条，修改前自动备份。", "Saved memory: up to 500 per batch, with automatic version backups.", "按需讀寫長期記憶；每批最多 500 條，修改前自動備份。") },
            new SkillDescriptor { Key = "documents", DisplayName = UiText.T("Word 文档"), Glyph = DocumentGlyph, Source = SkillSource.Official,
                Description = UiText.T("创建与修改 Word 文档，支持标题、列表、表格与局部替换。") },
            new SkillDescriptor { Key = "spreadsheets", DisplayName = UiText.T("表格"), Glyph = SpreadsheetGlyph, Source = SkillSource.Official,
                Description = UiText.T("处理 XLSX/CSV 表格：公式、图表与数据核对。") },
            new SkillDescriptor { Key = "presentations", DisplayName = UiText.T("PPT 演示"), Glyph = PresentationGlyph, Source = SkillSource.Official,
                Description = UiText.T("生成与编辑 PPTX 演示文稿，支持主题与分页内容。") },
            new SkillDescriptor { Key = "rai-product", DisplayName = UiText.T("产品详情"), Glyph = ProductInfoGlyph, Source = SkillSource.Official,
                Description = UiText.T("RAI 产品事实与归属说明。") },
            new SkillDescriptor { Key = "cx-rai-ui", DisplayName = UiText.T("CX 界面"), Glyph = DesktopGlyph, Source = SkillSource.Official,
                Description = UiText.T("CX RAI 原生客户端的界面与设置项说明。") },
            new SkillDescriptor { Key = "rai-web-ui", DisplayName = UiText.T("Web 界面"), Glyph = WebGlyph, Source = SkillSource.Official,
                Description = UiText.T("RAI Web 在桌面、手机与 PWA 上的界面说明。") },
            new SkillDescriptor { Key = "local-tools", DisplayName = UiText.T("本地操作"), Glyph = TerminalGlyph, Source = SkillSource.Official,
                Description = UiText.T("本地工作目录、命令执行与安全边界说明。") },
            new SkillDescriptor { Key = "humanizer", DisplayName = UiText.T("自然写作"), Glyph = DocumentGlyph, Source = SkillSource.Official,
                Description = UiText.T("Humanizer：减少文字中的 AI 写作痕迹。默认关闭，需手动开启。") },
            new SkillDescriptor { Key = "ponytail", DisplayName = UiText.T("极简编码"), Glyph = TerminalGlyph, Source = SkillSource.Official,
                Description = UiText.T("用最小完整改动完成编码任务。Agent 模式默认启用。") },
            new SkillDescriptor { Key = "ponytail-review", DisplayName = UiText.T("审查变更"), Glyph = TerminalGlyph, Source = SkillSource.Official,
                Description = UiText.T("审查代码变更的逻辑、安全、性能与必要性。") },
            new SkillDescriptor { Key = "ponytail-audit", DisplayName = UiText.T("审查代码"), Glyph = TerminalGlyph, Source = SkillSource.Official,
                Description = UiText.T("审计整个仓库，按严重程度报告问题，不修改代码。") },
            new SkillDescriptor { Key = "ponytail-debt", DisplayName = UiText.T("技术债务"), Glyph = TerminalGlyph, Source = SkillSource.Official,
                Description = UiText.T("整理代码中明确标注的暂缓事项。") },
            new SkillDescriptor { Key = "ponytail-gain", DisplayName = UiText.T("节省基准"), Glyph = TerminalGlyph, Source = SkillSource.Official,
                Description = UiText.T("展示上游公开性能与成本基准，不虚构当前仓库节省量。") },
            new SkillDescriptor { Key = "ponytail-help", DisplayName = UiText.T("编码技能帮助"), Glyph = ProductInfoGlyph, Source = SkillSource.Official,
                Description = UiText.T("查看极简编码的级别和命令帮助。") }
        };

        /// <summary>官方技能固定键名，安装第三方技能时不能占用。</summary>
        public static IReadOnlyList<string> OfficialKeys =>
            OfficialSkills.Select(skill => skill.Key).ToArray();

        /// <summary>
        /// 官方技能的同步快照（含中文显示名）。@ 菜单需要在打开前同步建好行，
        /// 不能等异步注册表扫描，否则首帧会缺行或只剩英文 key。
        ///
        /// 应用 Chat/Agent 默认值并保留用户显式选择；第三方技能由异步扫描补齐。
        /// </summary>
        public static IReadOnlyList<SkillDescriptor> OfficialSkillsSnapshot()
        {
            HashSet<string> disabled = ReadStringSet(DisabledSettingsKey);
            HashSet<string> explicitlyEnabled = ReadStringSet(ExplicitlyEnabledSettingsKey);
            var displayNames = ReadStringMap(RenameMapKey);
            var snapshot = OfficialSkills.Select(skill => new SkillDescriptor
            {
                Key = skill.Key,
                DisplayName = displayNames.TryGetValue(skill.Key, out string renamed) && !string.IsNullOrWhiteSpace(renamed)
                    ? renamed
                    : skill.DisplayName,
                Description = skill.Description,
                Glyph = skill.Glyph,
                Source = SkillSource.Official,
                RootKind = SkillRootKind.App,
                IsEnabled = ResolveEnabled(skill.Key, disabled, explicitlyEnabled)
            }).ToArray();
            ApplyModePreferences(snapshot);
            return snapshot;
        }

        public static bool IsOfficialKey(string key)
        {
            return !string.IsNullOrEmpty(key) && OfficialKeys.Contains(key, StringComparer.Ordinal);
        }

        // ── 归一化 ──────────────────────────────────────────────────────────

        /// <summary>
        /// 归一化技能名：小写、仅保留 a-z0-9、其余转 '-'、折叠连续 '-'、截断长度。
        /// 结果会直接当作目录名，因此必须剔除任何路径分隔符与 '.'/'..'。
        /// </summary>
        public static string NormalizeKey(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return string.Empty;
            var builder = new StringBuilder(name.Length);
            bool lastDash = false;
            foreach (char raw in name.Trim().ToLowerInvariant())
            {
                char ch = raw;
                bool keep = (ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9');
                if (!keep)
                {
                    if ((ch == '-' || ch == '_' || ch == ' ' || ch == '.') && !lastDash && builder.Length > 0)
                    {
                        builder.Append('-');
                        lastDash = true;
                    }
                    continue;
                }
                builder.Append(ch);
                lastDash = false;
            }
            string normalized = builder.ToString().Trim('-');
            if (normalized.Length > MaxSkillNameLength)
                normalized = normalized.Substring(0, MaxSkillNameLength).Trim('-');
            return normalized;
        }

        // ── 技能根目录 ──────────────────────────────────────────────────────

        /// <summary>应用内可写的技能根目录（LocalFolder\skills，首次访问时创建）。</summary>
        public static async Task<StorageFolder> GetAppRootAsync()
        {
            return await ApplicationData.Current.LocalFolder.CreateFolderAsync(
                SkillsFolderName, CreationCollisionOption.OpenIfExists);
        }

        private static async Task<StorageFolder> TryGetAppRootAsync()
        {
            try
            {
                return await ApplicationData.Current.LocalFolder.GetFolderAsync(SkillsFolderName);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>当前已授权的技能根列表（应用内 + 可选外部）。</summary>
        public async Task<IReadOnlyList<Tuple<SkillRootKind, StorageFolder>>> GetRootsAsync()
        {
            var roots = new List<Tuple<SkillRootKind, StorageFolder>>();
            StorageFolder appRoot = await TryGetAppRootAsync();
            if (appRoot != null)
                roots.Add(Tuple.Create(SkillRootKind.App, appRoot));
            StorageFolder externalRoot = await TryGetExternalRootAsync();
            if (externalRoot != null)
                roots.Add(Tuple.Create(SkillRootKind.External, externalRoot));
            return roots;
        }

        /// <summary>已授权的外部技能根（用于设置页展示与「移动」目标判断）。</summary>
        public static async Task<StorageFolder> TryGetExternalRootAsync()
        {
            try
            {
                return await StorageApplicationPermissions.FutureAccessList.GetFolderAsync(ExternalRootToken);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>记录用户选择的外部技能根（文件夹选择器授权后调用）。</summary>
        public static void SetExternalRoot(StorageFolder folder)
        {
            if (folder == null)
                return;
            StorageApplicationPermissions.FutureAccessList.AddOrReplace(ExternalRootToken, folder, folder.Path);
            Instance.Invalidate();
        }

        /// <summary>解除外部技能根（不删除其中已有的技能文件）。</summary>
        public static void ClearExternalRoot()
        {
            try { StorageApplicationPermissions.FutureAccessList.Remove(ExternalRootToken); } catch { }
            Instance.Invalidate();
        }

        // ── 清单读取 ────────────────────────────────────────────────────────

        /// <summary>
        /// 返回当前所有技能（官方在前，第三方按用户排序）。已停用的技能仍在列表中，
        /// 但不参与 @ 菜单默认展示与模型可用清单。结果带内存缓存，写操作后需 <see cref="Invalidate"/>。
        /// </summary>
        public async Task<IReadOnlyList<SkillDescriptor>> GetSkillsAsync()
        {
            if (_cache != null)
                return _cache;

            await _gate.WaitAsync();
            try
            {
                if (_cache != null)
                    return _cache;
                _cache = await BuildSkillsAsync();
                return _cache;
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>只要启用中的技能（用于 @ 菜单与模型可用清单）。</summary>
        public async Task<IReadOnlyList<SkillDescriptor>> GetEnabledSkillsAsync()
        {
            IReadOnlyList<SkillDescriptor> skills = await GetSkillsAsync();
            return skills.Where(skill => skill.IsEnabled).ToList();
        }

        public async Task<IReadOnlyList<SkillDescriptor>> GetEnabledSkillsAsync(bool agentMode)
        {
            IReadOnlyList<SkillDescriptor> skills = await GetSkillsAsync();
            return skills.Where(skill => skill.EnabledForMode(agentMode)).ToList();
        }

        /// <summary>丢弃缓存，下次读取重新扫描技能根。</summary>
        public void Invalidate()
        {
            _cache = null;
        }

        private static async Task<List<SkillDescriptor>> BuildSkillsAsync()
        {
            var displayNames = ReadStringMap(RenameMapKey);
            var disabled = ReadStringSet(DisabledSettingsKey);
            var explicitlyEnabled = ReadStringSet(ExplicitlyEnabledSettingsKey);
            var order = ReadStringMap(OrderSettingsKey);

            var result = new List<SkillDescriptor>();
            foreach (SkillDescriptor official in OfficialSkills)
            {
                result.Add(new SkillDescriptor
                {
                    Key = official.Key,
                    DisplayName = displayNames.TryGetValue(official.Key, out string renamed) && !string.IsNullOrWhiteSpace(renamed)
                        ? renamed
                        : official.DisplayName,
                    Description = official.Description,
                    Glyph = official.Glyph,
                    Source = SkillSource.Official,
                    RootKind = SkillRootKind.App,
                    IsEnabled = ResolveEnabled(official.Key, disabled, explicitlyEnabled)
                });
            }

            var installed = new List<SkillDescriptor>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in await Instance.GetRootsAsync())
            {
                try
                {
                    foreach (StorageFolder folder in await root.Item2.GetFoldersAsync())
                    {
                        // 同名技能以先扫描到的根为准（应用内优先），避免外部根覆盖安装包内容
                        if (seen.Contains(folder.Name))
                            continue;
                        SkillDescriptor descriptor = await ReadInstalledAsync(folder, root.Item1);
                        if (descriptor == null || !seen.Add(descriptor.Key))
                            continue;
                        if (displayNames.TryGetValue(descriptor.Key, out string renamed) && !string.IsNullOrWhiteSpace(renamed))
                            descriptor.DisplayName = renamed;
                        descriptor.IsEnabled = ResolveEnabled(descriptor.Key, disabled, explicitlyEnabled);
                        installed.Add(descriptor);
                    }
                }
                catch
                {
                    // 单个根不可读时跳过，不影响其他根与官方技能
                }
            }

            foreach (SkillDescriptor skill in installed)
            {
                skill.Order = order.TryGetValue(skill.Key, out string raw) && int.TryParse(raw, out int parsed)
                    ? parsed
                    : int.MaxValue;
            }
            result.AddRange(installed
                .OrderBy(skill => skill.Order)
                .ThenBy(skill => skill.Key, StringComparer.Ordinal));
            ApplyModePreferences(result);
            return result;
        }

        /// <summary>读取一个已安装技能目录；SKILL.md 缺失或超限时返回 null（视为无效）。</summary>
        private static async Task<SkillDescriptor> ReadInstalledAsync(StorageFolder folder, SkillRootKind rootKind)
        {
            try
            {
                if (await folder.TryGetItemAsync(SkillFileName) is StorageFile file)
                {
                    // 先按字节粗筛（UTF-8 最多 4 字节/字符），避免把超大文件读进内存
                    if ((await file.GetBasicPropertiesAsync()).Size > MaxSkillContentLength * 4L)
                        return null;
                    string content = await FileIO.ReadTextAsync(file);
                    if (string.IsNullOrWhiteSpace(content) ||
                        content.Length < MinSkillContentLength ||
                        content.Length > MaxSkillContentLength)
                        return null;
                    SkillManifest manifest = ParseManifest(content, folder.DisplayName);
                    return new SkillDescriptor
                    {
                        Key = folder.Name,
                        DisplayName = manifest.Name,
                        Description = manifest.Description,
                        Version = manifest.Version,
                        Glyph = SkillGlyph,
                        Source = SkillSource.Installed,
                        RootKind = rootKind,
                        FolderName = folder.Name
                    };
                }
                return null;
            }
            catch
            {
                return null;
            }
        }

        // ── SKILL.md 解析 ───────────────────────────────────────────────────

        private sealed class SkillManifest
        {
            public string Name { get; set; }
            public string Description { get; set; }
            public string Version { get; set; }
        }

        /// <summary>
        /// 解析 SKILL.md 头部的 name / description / version。
        ///
        /// 兼容三种实际写法：
        ///   1. 标准 YAML front matter（--- 包裹）
        ///   2. front matter 缺少结束分隔符（真实仓库里很常见）
        ///   3. 没有 front matter 的「name: value」纯键值头部
        ///
        /// front matter 内以 # 开头的是 YAML 注释（可能夹在字段之间，甚至是装饰性分隔线），
        /// 必须跳过而不是当作头部结束——否则 name/description 会被整段丢弃。
        /// 没有 front matter 时，Markdown 标题才代表头部结束。
        /// </summary>
        private static SkillManifest ParseManifest(string content, string fallbackName)
        {
            var manifest = new SkillManifest
            {
                Name = string.IsNullOrWhiteSpace(fallbackName) ? UiText.T("未命名技能") : fallbackName.Trim()
            };
            if (string.IsNullOrEmpty(content))
                return manifest;

            var lines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            int index = 0;
            while (index < lines.Length && string.IsNullOrWhiteSpace(lines[index]))
                index++;

            bool inFrontMatter = index < lines.Length && lines[index].Trim() == "---";
            if (inFrontMatter)
                index++;

            for (; index < lines.Length; index++)
            {
                string trimmed = lines[index].Trim();
                if (inFrontMatter && trimmed == "---")
                    break;

                if (trimmed.StartsWith("#", StringComparison.Ordinal))
                {
                    // front matter 内的 # 是注释/装饰，继续找字段；
                    // front matter 外的 # 是 Markdown 标题，头部到此结束。
                    if (inFrontMatter)
                        continue;
                    break;
                }

                if (trimmed.Length == 0)
                {
                    // front matter 内的空行可能有装饰性作用，不能据此结束解析；
                    // 纯键值头部遇到空行且已拿到 description 就收工。
                    if (!inFrontMatter && manifest.Description != null)
                        break;
                    continue;
                }

                int colon = trimmed.IndexOf(':');
                if (colon <= 0)
                    continue;
                string field = trimmed.Substring(0, colon).Trim().ToLowerInvariant();
                // 只认已知字段，避免把 tags:/models: 之类的复杂块误当字段
                if (field != "name" && field != "description" && field != "version")
                    continue;
                string value = trimmed.Substring(colon + 1).Trim().Trim('"', '\'').Trim();
                if (value.Length == 0)
                    continue;
                switch (field)
                {
                    case "name":
                        manifest.Name = value;
                        break;
                    case "description":
                        manifest.Description = value.Length > MaxDescriptionLength
                            ? value.Substring(0, MaxDescriptionLength).Trim() + "…"
                            : value;
                        break;
                    case "version":
                        manifest.Version = value;
                        break;
                }
            }

            return manifest;
        }

        // ── 读取正文 ────────────────────────────────────────────────────────

        /// <summary>
        /// 读取技能正文。官方技能从安装包读取；第三方技能从对应技能根读取。
        /// 只有登记在册且启用中的技能才可读，未知名字一律失败（闭合集合）。
        /// </summary>
        public async Task<string> ReadContentAsync(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
                return null;
            string normalized = key.Trim();
            if (IsOfficialKey(normalized))
            {
                try
                {
                    var file = await StorageFile.GetFileFromApplicationUriAsync(
                        new Uri("ms-appx:///Assets/Skills/" + normalized + ".md"));
                    string content = await FileIO.ReadTextAsync(file);
                    return content.Length == 0 || content.Length > MaxSkillContentLength ? null : content;
                }
                catch
                {
                    return null;
                }
            }

            SkillDescriptor descriptor = await FindAsync(normalized);
            if (descriptor == null || descriptor.IsOfficial || !descriptor.IsEnabled)
                return null;

            StorageFolder root = descriptor.RootKind == SkillRootKind.External
                ? await TryGetExternalRootAsync()
                : await TryGetAppRootAsync();
            if (root == null)
                return null;
            try
            {
                StorageFolder folder = await root.GetFolderAsync(descriptor.FolderName);
                if (!(await folder.TryGetItemAsync(SkillFileName) is StorageFile file))
                    return null;
                string content = await FileIO.ReadTextAsync(file);
                return content.Length == 0 || content.Length > MaxSkillContentLength ? null : content;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>按 key 找描述符（不分大小写）。</summary>
        public async Task<SkillDescriptor> FindAsync(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
                return null;
            string normalized = key.Trim();
            IReadOnlyList<SkillDescriptor> skills = await GetSkillsAsync();
            return skills.FirstOrDefault(skill => string.Equals(skill.Key, normalized, StringComparison.OrdinalIgnoreCase));
        }

        // ── 安装 ────────────────────────────────────────────────────────────

        /// <summary>
        /// 从远程直链安装。支持 .zip（内含 SKILL.md）与单个 SKILL.md 文本。
        /// GitHub 的仓库/文件页面地址会自动展开成多个 raw 候选地址并逐个尝试
        /// （默认分支可能是 main 也可能 master，目录地址需要补 SKILL.md）。
        /// </summary>
        public async Task<SkillInstallResult> InstallFromUrlAsync(string url, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(url))
                return SkillInstallResult.Fail(UiText.T("未提供安装地址"));

            IReadOnlyList<string> candidates = BuildDownloadCandidates(url.Trim());
            if (candidates.Count == 0)
                return SkillInstallResult.Fail(UiText.T("不支持的地址格式，请使用 http(s) 直链或 GitHub 仓库/文件地址"));

            var attempted = new List<string>();
            string lastError = null;
            foreach (string candidate in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                attempted.Add(candidate);

                byte[] payload;
                string mediaType;
                SkillInstallResult download = await TryDownloadAsync(candidate, cancellationToken);
                if (!download.Success)
                {
                    // 4xx 说明这个候选不存在，继续试下一个；其他错误（网络/超限）直接返回
                    if (!download.Retryable)
                        return download.Wrap(attempted);
                    lastError = download.Error;
                    continue;
                }
                payload = download.Payload;
                mediaType = download.MediaType;
                if (payload == null || payload.Length == 0)
                {
                    lastError = UiText.T("下载内容为空");
                    continue;
                }

                SkillInstallResult result = IsZip(payload)
                    ? await InstallFromZipBytesAsync(payload, cancellationToken)
                    : await InstallFromTextPayloadAsync(payload, mediaType, cancellationToken);
                // Success 与 Skill 必须同时成立才算装好，避免只信一个标志位导致的空引用
                if (result.Success && result.Skill != null)
                {
                    SetEnabled(result.Skill.Key, true);
                    return result;
                }
                lastError = result.Error ?? UiText.T("技能内容无法解析");
            }

            return SkillInstallResult.Fail(
                UiText.T("下载失败：") + (lastError ?? UiText.T("没有可用的地址"))
                + UiText.T("\n已尝试 ") + attempted.Count + UiText.T(" 个地址：\n") + string.Join("\n", attempted)
                + UiText.T("\n\n如果是 GitHub 仓库首页，请把地址指向具体的技能目录，例如：")
                + UiText.T("\nhttps://github.com/<owner>/<repo>/tree/<分支>/<技能目录>"));
        }

        /// <summary>
        /// 尝试下载一个地址。**总是**返回结果对象：成功时 Success=true 且带 Payload/MediaType，
        /// 失败时 Success=false；4xx（尤其 404）通常是候选路径不对，标记 Retryable 由调用方换下一个候选。
        /// 网络与超限属于硬失败。
        /// </summary>
        private static async Task<SkillInstallResult> TryDownloadAsync(
            string direct, CancellationToken cancellationToken)
        {
            try
            {
                using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) })
                {
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("CX-RAI/1.0");
                    using (HttpResponseMessage response = await http.GetAsync(direct, cancellationToken))
                    {
                        if (!response.IsSuccessStatusCode)
                        {
                            int status = (int)response.StatusCode;
                            bool retryable = status >= 400 && status < 500;
                            return new SkillInstallResult
                            {
                                Success = false,
                                Error = "HTTP " + status,
                                Retryable = retryable
                            };
                        }
                        if (response.Content.Headers.ContentLength > MaxSkillPackageBytes)
                            return SkillInstallResult.Fail(UiText.T("技能包过大，上限 2 MB"));

                        byte[] payload = await response.Content.ReadAsByteArrayAsync();
                        string mediaType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
                        if (payload == null || payload.Length == 0)
                            return SkillInstallResult.Fail(UiText.T("下载内容为空"));
                        if (payload.Length > MaxSkillPackageBytes)
                            return SkillInstallResult.Fail(UiText.T("技能包过大，上限 2 MB"));

                        // 成功：把内容塞进结果对象带回（异步方法无法用 out 参数）
                        return new SkillInstallResult
                        {
                            Success = true,
                            Payload = payload,
                            MediaType = mediaType
                        };
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return SkillInstallResult.Fail(UiText.T("下载已取消"));
            }
            catch
            {
                return SkillInstallResult.Fail(UiText.T("无法连接下载地址"));
            }
        }

        private async Task<SkillInstallResult> InstallFromTextPayloadAsync(byte[] payload, string mediaType, CancellationToken cancellationToken)
        {
            string text;
            try
            {
                text = new UTF8Encoding(false, true).GetString(payload);
            }
            catch
            {
                return SkillInstallResult.Fail(UiText.T("技能内容不是 UTF-8 文本"));
            }
            if (mediaType.IndexOf("html", StringComparison.OrdinalIgnoreCase) >= 0 || LooksLikeHtml(text))
                return SkillInstallResult.Fail(UiText.T("该地址返回的是网页而不是技能文件，请使用 raw 直链"));
            return await InstallFromContentAsync(text, null, cancellationToken);
        }

        /// <summary>导入本地技能：既接受 .zip 也接受单个 .md 文件。</summary>
        public async Task<SkillInstallResult> ImportAsync(StorageFile file, CancellationToken cancellationToken)
        {
            if (file == null)
                return SkillInstallResult.Fail(UiText.T("未选择文件"));
            try
            {
                if ((await file.GetBasicPropertiesAsync()).Size > MaxSkillPackageBytes)
                    return SkillInstallResult.Fail(UiText.T("技能包过大，上限 2 MB"));

                if (string.Equals(file.FileType, ".zip", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] bytes;
                    using (Stream stream = await file.OpenStreamForReadAsync())
                    {
                        using (var memory = new MemoryStream())
                        {
                            await stream.CopyToAsync(memory, 81920, cancellationToken);
                            bytes = memory.ToArray();
                        }
                    }
                    SkillInstallResult zipResult = await InstallFromZipBytesAsync(bytes, cancellationToken);
                    if (zipResult.Success && zipResult.Skill != null)
                        SetEnabled(zipResult.Skill.Key, true);
                    return zipResult;
                }

                string content = await FileIO.ReadTextAsync(file);
                SkillInstallResult result = await InstallFromContentAsync(
                    content, Path.GetFileNameWithoutExtension(file.Name), cancellationToken);
                if (result.Success && result.Skill != null)
                    SetEnabled(result.Skill.Key, true);
                return result;
            }
            catch (OperationCanceledException)
            {
                return SkillInstallResult.Fail(UiText.T("导入已取消"));
            }
            catch
            {
                return SkillInstallResult.Fail(UiText.T("无法读取所选文件"));
            }
        }

        private static bool IsZip(byte[] payload)
        {
            return payload != null && payload.Length > 4 && payload[0] == 0x50 && payload[1] == 0x4B;
        }

        private static bool LooksLikeHtml(string text)
        {
            string head = (text ?? string.Empty).TrimStart();
            return head.StartsWith("<!DOCTYPE", StringComparison.OrdinalIgnoreCase) ||
                   head.StartsWith("<html", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 把 GitHub 页面地址转成 raw 直链；已是 http(s) 直链则原样返回。
        /// 只做「一个确定的候选」，无法确定时返回 null；
        /// 需要多候选回退（main/master、补 SKILL.md）时用 <see cref="BuildDownloadCandidates"/>。
        /// </summary>
        public static string ToDirectDownloadUrl(string url)
        {
            IReadOnlyList<string> candidates = BuildDownloadCandidates(url);
            return candidates.Count > 0 ? candidates[0] : null;
        }

        /// <summary>
        /// 生成按优先级排列的下载候选地址。
        ///
        /// GitHub 的仓库页面有多种形态，且默认分支可能是 main 或 master，
        /// 单靠一次拼接很容易 404。这里把所有合理候选一次性列出来，由下载逻辑逐个尝试：
        ///   owner/repo                     → raw main/SKILL.md, raw master/SKILL.md
        ///   owner/repo/tree/&lt;ref&gt;          → raw ref/SKILL.md（tree 指向目录时补 SKILL.md）
        ///   owner/repo/tree/&lt;ref&gt;/sub/dir  → raw ref/sub/dir/SKILL.md
        ///   owner/repo/blob/&lt;ref&gt;/path     → raw ref/path（文件地址原样）
        ///   owner/repo/archive/...zip      → 直接当压缩包下载
        /// </summary>
        public static IReadOnlyList<string> BuildDownloadCandidates(string url)
        {
            var candidates = new List<string>();
            if (string.IsNullOrWhiteSpace(url))
                return candidates;
            string trimmed = url.Trim();

            if (!trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                !trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                return candidates;

            Uri uri;
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out uri))
                return candidates;

            // 非 GitHub：原样作为唯一候选
            if (!string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
            {
                candidates.Add(trimmed);
                return candidates;
            }

            // 去掉查询串与片段，GitHub 的 ?plain=1 之类对 raw 无意义
            string[] segments = uri.AbsolutePath.Trim('/').Split('/');
            if (segments.Length < 2)
                return candidates;

            string owner = segments[0];
            // 仓库名可能带 .git 后缀（clone 地址），必须剥掉，否则 raw 一定 404
            string repo = segments[1];
            if (repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
                repo = repo.Substring(0, repo.Length - 4);
            if (string.IsNullOrEmpty(owner) || string.IsNullOrEmpty(repo))
                return candidates;

            string rawBase = "https://raw.githubusercontent.com/" + owner + "/" + repo + "/";

            // archive / releases 之类是直接可下载的资源，原样使用
            if (segments.Length >= 3 &&
                (string.Equals(segments[2], "archive", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(segments[2], "releases", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(segments[2], "raw", StringComparison.OrdinalIgnoreCase)))
            {
                candidates.Add(trimmed);
                return candidates;
            }

            if (segments.Length >= 4 &&
                (string.Equals(segments[2], "blob", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(segments[2], "tree", StringComparison.OrdinalIgnoreCase)))
            {
                string reference = segments[3];
                if (string.IsNullOrEmpty(reference))
                    return candidates;
                string tail = segments.Length > 4
                    ? string.Join("/", segments.Skip(4))
                    : string.Empty;

                if (string.Equals(segments[2], "blob", StringComparison.OrdinalIgnoreCase))
                {
                    // 明确指向某个文件：原样取用。没写具体文件时按目录处理，补 SKILL.md。
                    if (!string.IsNullOrEmpty(tail))
                        candidates.Add(rawBase + reference + "/" + tail);
                    else
                        candidates.Add(rawBase + reference + "/" + SkillFileName);
                    return Deduplicate(candidates);
                }

                // tree 通常指向目录：先试 目录/SKILL.md，再试目录本身（可能给的是文件路径）
                if (!string.IsNullOrEmpty(tail))
                {
                    candidates.Add(rawBase + reference + "/" + tail + "/" + SkillFileName);
                    candidates.Add(rawBase + reference + "/" + tail);
                }
                candidates.Add(rawBase + reference + "/" + SkillFileName);
                return Deduplicate(candidates);
            }

            // 只有 owner/repo：默认分支可能是 main 也可能 master，都试一次。
            // 不回退到 README.md —— 仓库首页通常是技能索引而不是技能本体，
            // 拿它当技能会把「地址指错」伪装成「正文超长」。
            if (segments.Length == 2)
            {
                candidates.Add(rawBase + "main/" + SkillFileName);
                candidates.Add(rawBase + "master/" + SkillFileName);
                return Deduplicate(candidates);
            }

            return candidates;
        }

        private static IReadOnlyList<string> Deduplicate(List<string> candidates)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new List<string>(candidates.Count);
            foreach (string candidate in candidates)
                if (!string.IsNullOrEmpty(candidate) && seen.Add(candidate))
                    result.Add(candidate);
            return result;
        }

        private async Task<SkillInstallResult> InstallFromZipBytesAsync(byte[] payload, CancellationToken cancellationToken)
        {
            try
            {
                using (var archive = new ZipArchive(new MemoryStream(payload), ZipArchiveMode.Read))
                {
                    ZipArchiveEntry skillEntry = SelectSkillEntry(archive);
                    if (skillEntry == null)
                        return SkillInstallResult.Fail(UiText.T("压缩包内未找到 ") + SkillFileName);
                    string content;
                    using (var reader = new StreamReader(skillEntry.Open(), Encoding.UTF8, true))
                        content = await reader.ReadToEndAsync();
                    string folderHint = skillEntry.FullName.Contains("/")
                        ? skillEntry.FullName.Substring(0, skillEntry.FullName.IndexOf('/'))
                        : null;
                    return await InstallFromContentAsync(content, folderHint, cancellationToken);
                }
            }
            catch
            {
                return SkillInstallResult.Fail(UiText.T("压缩包无法解析"));
            }
        }

        /// <summary>选择压缩包里作为技能定义的那一个 SKILL.md：优先层级最浅的。</summary>
        private static ZipArchiveEntry SelectSkillEntry(ZipArchive archive)
        {
            return archive.Entries
                .Where(entry => !string.IsNullOrEmpty(entry.Name) &&
                                string.Equals(entry.Name, SkillFileName, StringComparison.OrdinalIgnoreCase))
                .OrderBy(entry => entry.FullName.Count(ch => ch == '/'))
                .ThenBy(entry => entry.FullName.Length)
                .FirstOrDefault();
        }

        /// <summary>
        /// 用 SKILL.md 内容安装到应用内根。目录名取自归一化后的 name（无 name 时用 fallback）。
        /// 已存在同名技能时视为更新，直接覆盖 SKILL.md。
        /// </summary>
        public async Task<SkillInstallResult> InstallFromContentAsync(string content, string fallbackName, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(content))
                return SkillInstallResult.Fail(UiText.T("技能内容为空"));
            if (content.Length < MinSkillContentLength)
                return SkillInstallResult.Fail(UiText.T("技能内容过短（少于 ") + MinSkillContentLength + UiText.T(" 字符），可能不是有效的 SKILL.md"));
            if (content.Length > MaxSkillContentLength)
                return SkillInstallResult.Fail(
                    UiText.T("技能正文 ") + content.Length + UiText.T(" 字符，超过上限 ") + MaxSkillContentLength
                    + UiText.T("。若这是仓库首页/索引页而非单个技能，请把地址指向具体技能目录。"));
            cancellationToken.ThrowIfCancellationRequested();

            SkillManifest manifest = ParseManifest(content, fallbackName);
            string key = NormalizeKey(manifest.Name);
            if (string.IsNullOrEmpty(key))
                key = NormalizeKey(fallbackName);
            if (string.IsNullOrEmpty(key))
                return SkillInstallResult.Fail(UiText.T("无法从内容确定技能名称，请提供 name 字段"));
            if (IsOfficialKey(key))
                return SkillInstallResult.Fail(UiText.T("该名称与内置技能冲突，请改用其他名字"));
            if (string.IsNullOrWhiteSpace(manifest.Description))
                return SkillInstallResult.Fail(UiText.T("技能缺少 description 字段，无法登记"));

            try
            {
                StorageFolder root = await GetAppRootAsync();
                StorageFolder folder = await root.CreateFolderAsync(key, CreationCollisionOption.OpenIfExists);
                StorageFile file = await folder.CreateFileAsync(SkillFileName, CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(file, content);

                // 安装后验证：SKILL.md 必须存在且 description 可读
                if (!(await folder.TryGetItemAsync(SkillFileName) is StorageFile verify))
                    return SkillInstallResult.Fail(UiText.T("安装后未找到 ") + SkillFileName);
                SkillManifest verified = ParseManifest(await FileIO.ReadTextAsync(verify), folder.DisplayName);
                if (string.IsNullOrWhiteSpace(verified.Description))
                    return SkillInstallResult.Fail(UiText.T("安装后无法读回 description"));

                AppendOrder(key);
                Invalidate();
                SkillDescriptor installed = await FindAsync(key);
                if (installed == null)
                    return SkillInstallResult.Fail(UiText.T("技能已写入但未能登记，请检查 ") + SkillFileName + UiText.T(" 的格式"));
                DiagnosticLog.Write("skill", "installed", content.Length);
                return SkillInstallResult.Ok(installed);
            }
            catch
            {
                return SkillInstallResult.Fail(UiText.T("写入技能目录失败"));
            }
        }

        // ── 删除 / 重命名 / 移动 / 排序 / 启用 ──────────────────────────────

        /// <summary>删除第三方技能目录。官方技能只读，返回明确错误。</summary>
        public async Task<string> DeleteAsync(SkillDescriptor skill)
        {
            if (skill == null)
                return UiText.T("未指定技能");
            if (skill.IsOfficial)
                return UiText.T("内置技能不能删除，只能停用");
            try
            {
                StorageFolder root = skill.RootKind == SkillRootKind.External
                    ? await TryGetExternalRootAsync()
                    : await TryGetAppRootAsync();
                if (root == null)
                    return UiText.T("技能目录不可用");
                StorageFolder folder = await root.GetFolderAsync(skill.FolderName);
                await folder.DeleteAsync(StorageDeleteOption.PermanentDelete);
                RemoveSettings(skill.Key);
                Invalidate();
                return null;
            }
            catch
            {
                return UiText.T("删除技能失败");
            }
        }

        /// <summary>
        /// 改显示名。第三方技能会同时改写 SKILL.md 的 name 字段；
        /// 官方技能只写展示别名（安装包内容不可写）。
        /// </summary>
        public async Task<string> RenameAsync(SkillDescriptor skill, string newDisplayName)
        {
            if (skill == null)
                return UiText.T("未指定技能");
            string trimmed = (newDisplayName ?? string.Empty).Trim();
            if (trimmed.Length == 0)
                return UiText.T("名称不能为空");
            if (trimmed.Length > 60)
                return UiText.T("名称过长（上限 60 字符）");

            if (skill.IsOfficial)
            {
                WriteStringMapEntry(RenameMapKey, skill.Key, trimmed);
                Invalidate();
                return null;
            }

            try
            {
                StorageFolder root = skill.RootKind == SkillRootKind.External
                    ? await TryGetExternalRootAsync()
                    : await TryGetAppRootAsync();
                if (root == null)
                    return UiText.T("技能目录不可用");
                StorageFolder folder = await root.GetFolderAsync(skill.FolderName);
                StorageFile file = await folder.GetFileAsync(SkillFileName);
                string content = await FileIO.ReadTextAsync(file);
                await FileIO.WriteTextAsync(file, ReplaceNameField(content, trimmed));
                WriteStringMapEntry(RenameMapKey, skill.Key, trimmed);
                Invalidate();
                return null;
            }
            catch
            {
                return UiText.T("重命名技能失败");
            }
        }

        /// <summary>
        /// 改写 SKILL.md 的 name 字段：front matter 内优先，其次首个 name: 行；
        /// 都没有时在头部插入一行，保证 description 仍可解析。
        /// </summary>
        private static string ReplaceNameField(string content, string newName)
        {
            string normalized = (content ?? string.Empty).Replace("\r\n", "\n");
            var lines = normalized.Split('\n').ToList();
            int firstNonEmpty = 0;
            while (firstNonEmpty < lines.Count && string.IsNullOrWhiteSpace(lines[firstNonEmpty]))
                firstNonEmpty++;

            int frontStart = -1, frontEnd = -1;
            if (firstNonEmpty < lines.Count && lines[firstNonEmpty].Trim() == "---")
            {
                frontStart = firstNonEmpty;
                for (int i = frontStart + 1; i < lines.Count; i++)
                {
                    if (lines[i].Trim() == "---")
                    {
                        frontEnd = i;
                        break;
                    }
                }
            }

            int limit = frontEnd > 0 ? frontEnd : lines.Count;
            int nameIndex = -1;
            for (int i = frontStart >= 0 ? frontStart + 1 : 0; i < limit; i++)
            {
                string trimmed = lines[i].TrimStart();
                if (trimmed.StartsWith("#", StringComparison.Ordinal))
                    break;
                if (trimmed.StartsWith("name:", StringComparison.OrdinalIgnoreCase))
                {
                    nameIndex = i;
                    break;
                }
            }

            if (nameIndex >= 0)
                lines[nameIndex] = "name: " + newName;
            else if (frontStart >= 0 && frontEnd > frontStart)
                lines.Insert(frontStart + 1, "name: " + newName);
            else
                lines.Insert(0, "name: " + newName);
            return string.Join("\n", lines);
        }

        /// <summary>
        /// 把技能搬到另一个技能根。目标根由文件夹选择器授权；写入成功后才删除源目录，
        /// 失败时保留原技能不动。
        /// </summary>
        public async Task<string> MoveToRootAsync(SkillDescriptor skill, StorageFolder destination)
        {
            if (skill == null)
                return UiText.T("未指定技能");
            if (skill.IsOfficial)
                return UiText.T("内置技能在安装包内，无法移动");
            if (destination == null)
                return UiText.T("未选择目标位置");

            StorageFolder sourceRoot = skill.RootKind == SkillRootKind.External
                ? await TryGetExternalRootAsync()
                : await TryGetAppRootAsync();
            if (sourceRoot == null)
                return UiText.T("技能目录不可用");
            if (string.Equals(sourceRoot.Path, destination.Path, StringComparison.OrdinalIgnoreCase))
                return UiText.T("目标位置与当前位置相同");

            try
            {
                StorageFolder folder = await sourceRoot.GetFolderAsync(skill.FolderName);
                StorageFile file = await folder.GetFileAsync(SkillFileName);
                string content = await FileIO.ReadTextAsync(file);

                StorageFolder target = await destination.CreateFolderAsync(skill.Key, CreationCollisionOption.OpenIfExists);
                StorageFile targetFile = await target.CreateFileAsync(SkillFileName, CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(targetFile, content);

                if (!(await target.TryGetItemAsync(SkillFileName) is StorageFile))
                    return UiText.T("目标位置写入失败");

                try { await folder.DeleteAsync(StorageDeleteOption.PermanentDelete); } catch { }

                // 记下目标根，后续启动仍能扫描到搬走的技能
                SetExternalRoot(destination);
                Invalidate();
                return null;
            }
            catch
            {
                return UiText.T("移动技能失败");
            }
        }

        /// <summary>把第三方技能上移/下移一位（direction &lt; 0 上移，&gt; 0 下移）。</summary>
        public async Task<string> MoveOrderAsync(SkillDescriptor skill, int direction)
        {
            if (skill == null || skill.IsOfficial)
                return UiText.T("只有第三方技能可以调整顺序");
            IReadOnlyList<SkillDescriptor> skills = await GetSkillsAsync();
            var installed = skills.Where(item => item.Source == SkillSource.Installed)
                                  .OrderBy(item => item.Order)
                                  .ThenBy(item => item.Key, StringComparer.Ordinal)
                                  .ToList();
            int index = installed.FindIndex(item => string.Equals(item.Key, skill.Key, StringComparison.Ordinal));
            if (index < 0)
                return UiText.T("技能不存在");
            int target = index + (direction < 0 ? -1 : 1);
            if (target < 0 || target >= installed.Count)
                return null;

            installed.RemoveAt(index);
            installed.Insert(target, skill);
            WriteOrderMap(installed);
            Invalidate();
            return null;
        }

        /// <summary>
        /// 启用/停用技能（官方与第三方都支持）。停用后不出现在 @ 菜单与可用清单。
        ///
        /// 此重载保留安装流程的旧版全局偏好；实际可用状态还受模式配置约束。
        /// 保留显式停用偏好；旧版默认关闭但未经用户停用的技能自动恢复可用。
        /// </summary>
        public void SetEnabled(string key, bool enabled)
        {
            if (string.IsNullOrWhiteSpace(key))
                return;
            HashSet<string> disabled = ReadStringSet(DisabledSettingsKey);
            HashSet<string> explicitlyEnabled = ReadStringSet(ExplicitlyEnabledSettingsKey);
            bool changed = enabled ? disabled.Remove(key) : disabled.Add(key);
            changed = explicitlyEnabled.Remove(key) || changed;
            if (changed)
            {
                WriteStringSet(DisabledSettingsKey, disabled);
                WriteStringSet(ExplicitlyEnabledSettingsKey, explicitlyEnabled);
            }
            Invalidate();
        }

        public void SetEnabled(string key, bool enabled, bool agentMode)
        {
            string prefix = agentMode ? "AgentSkill" : "ChatSkill";
            var on = ReadStringSet(prefix + "Enabled");
            var off = ReadStringSet(prefix + "Disabled");
            if (enabled) { on.Add(key); off.Remove(key); }
            else { off.Add(key); on.Remove(key); }
            WriteStringSet(prefix + "Enabled", on);
            WriteStringSet(prefix + "Disabled", off);
            Invalidate();
        }

        private static void ApplyModePreferences(IEnumerable<SkillDescriptor> skills)
        {
            var chatOn = ReadStringSet("ChatSkillEnabled");
            var chatOff = ReadStringSet("ChatSkillDisabled");
            var agentOn = ReadStringSet("AgentSkillEnabled");
            var agentOff = ReadStringSet("AgentSkillDisabled");
            foreach (SkillDescriptor skill in skills)
            {
                bool legacyEnabled = skill.IsEnabled;
                skill.IsChatEnabled = SkillModePolicy.Resolve(skill.Key, false, legacyEnabled, chatOn, chatOff);
                skill.IsAgentEnabled = SkillModePolicy.Resolve(skill.Key, true, legacyEnabled, agentOn, agentOff);
                skill.IsEnabled = skill.IsChatEnabled || skill.IsAgentEnabled;
            }
        }

        /// <summary>兼容旧版全局偏好；Chat/Agent 默认值由 SkillModePolicy 处理。</summary>
        public static bool IsDefaultDisabled(string key)
        {
            return false;
        }

        /// <summary>按默认态 + 用户选择算出最终启用状态。</summary>
        private static bool ResolveEnabled(string key, HashSet<string> disabled, HashSet<string> explicitlyEnabled)
        {
            return !disabled.Contains(key);
        }

        // ── LocalSettings 辅助 ──────────────────────────────────────────────

        private static HashSet<string> ReadStringSet(string settingsKey)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            if (ApplicationData.Current.LocalSettings.Values[settingsKey] is string raw && !string.IsNullOrWhiteSpace(raw))
                foreach (string part in raw.Split('\n'))
                {
                    string trimmed = part.Trim();
                    if (trimmed.Length > 0)
                        result.Add(trimmed);
                }
            return result;
        }

        private static void WriteStringSet(string settingsKey, HashSet<string> values)
        {
            ApplicationData.Current.LocalSettings.Values[settingsKey] =
                string.Join("\n", values.OrderBy(value => value, StringComparer.Ordinal));
        }

        private static Dictionary<string, string> ReadStringMap(string settingsKey)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (ApplicationData.Current.LocalSettings.Values[settingsKey] is string raw && !string.IsNullOrWhiteSpace(raw))
            {
                try
                {
                    var parsed = JsonConvert.DeserializeObject<Dictionary<string, string>>(raw);
                    if (parsed != null)
                        foreach (var pair in parsed)
                            if (!string.IsNullOrEmpty(pair.Key) && pair.Value != null)
                                result[pair.Key] = pair.Value;
                }
                catch
                {
                    // 损坏的设置值按空表处理，不影响技能本体
                }
            }
            return result;
        }

        private static void WriteStringMapEntry(string settingsKey, string key, string value)
        {
            Dictionary<string, string> map = ReadStringMap(settingsKey);
            map[key] = value;
            ApplicationData.Current.LocalSettings.Values[settingsKey] = JsonConvert.SerializeObject(map);
        }

        private static void RemoveSettings(string key)
        {
            Dictionary<string, string> names = ReadStringMap(RenameMapKey);
            if (names.Remove(key))
                ApplicationData.Current.LocalSettings.Values[RenameMapKey] = JsonConvert.SerializeObject(names);
            Dictionary<string, string> orders = ReadStringMap(OrderSettingsKey);
            if (orders.Remove(key))
                ApplicationData.Current.LocalSettings.Values[OrderSettingsKey] = JsonConvert.SerializeObject(orders);
            HashSet<string> disabled = ReadStringSet(DisabledSettingsKey);
            if (disabled.Remove(key))
                WriteStringSet(DisabledSettingsKey, disabled);
            HashSet<string> explicitlyEnabled = ReadStringSet(ExplicitlyEnabledSettingsKey);
            if (explicitlyEnabled.Remove(key))
                WriteStringSet(ExplicitlyEnabledSettingsKey, explicitlyEnabled);
        }

        private static void AppendOrder(string key)
        {
            Dictionary<string, string> orders = ReadStringMap(OrderSettingsKey);
            if (orders.ContainsKey(key))
                return;
            int next = 0;
            foreach (string value in orders.Values)
                if (int.TryParse(value, out int parsed) && parsed >= next)
                    next = parsed + 1;
            orders[key] = next.ToString();
            ApplicationData.Current.LocalSettings.Values[OrderSettingsKey] = JsonConvert.SerializeObject(orders);
        }

        private static void WriteOrderMap(IEnumerable<SkillDescriptor> ordered)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            int index = 0;
            foreach (SkillDescriptor skill in ordered)
                map[skill.Key] = (index++).ToString();
            ApplicationData.Current.LocalSettings.Values[OrderSettingsKey] = JsonConvert.SerializeObject(map);
        }
    }
}
