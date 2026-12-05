using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Windows.Storage;
using CX_RAI.Models;

namespace CX_RAI.Services
{
    /// <summary>工具敏感操作的用户授权结果。</summary>
    public enum ToolPermissionDecision
    {
        /// <summary>拒绝本次操作。</summary>
        Denied,
        Ignored,
        TimedOut,
        /// <summary>仅允许本次操作（同一请求内相同参数不再询问）。</summary>
        AllowedOnce,
        /// <summary>允许同类操作（当前对话内该工具类型不再询问，自动放行）。</summary>
        AllowedAlways
    }

    /// <summary>
    /// 客户端工具调用引擎：为自定义 API（第三方 OpenAI 兼容接口）提供
    /// 函数调用循环。工具全部在客户端执行（限定在用户授权的工作目录内），
    /// 因此导入模型参数后即可直接干活，无需任何额外配置。
    /// </summary>
    public static class ToolPermissionResult
    {
        public const int TimeoutSeconds = 60;
        public static bool IsAllowed(ToolPermissionDecision decision) =>
            decision == ToolPermissionDecision.AllowedOnce || decision == ToolPermissionDecision.AllowedAlways;

        public static string Serialize(ToolPermissionDecision decision, string scope = "tool")
        {
            string value = decision == ToolPermissionDecision.TimedOut ? "timed_out" :
                decision == ToolPermissionDecision.Ignored ? "ignored" : "denied";
            string message = value == "denied" ? "用户拒绝了本次授权，操作未执行。" :
                value == "ignored" ? "用户忽略或关闭了本次授权，操作未执行。" :
                "用户未在规定时间内回应授权，操作未执行。";
            return new JObject { ["success"] = false, ["error"] = "user_" + value,
                ["permission_decision"] = value, ["executed"] = false, ["retryable"] = false,
                ["message"] = message, ["scope"] = scope }.ToString(Formatting.None);
        }

        public static string FromDirectoryChoice(string choice)
        {
            return Serialize(choice == "permission:timed_out" ? ToolPermissionDecision.TimedOut :
                choice == "permission:ignored" ? ToolPermissionDecision.Ignored : ToolPermissionDecision.Denied, "working_directory");
        }
    }

    internal sealed class ToolCallEngine
    {
        internal string CurrentCallId { get; private set; }
        /// <summary>
        /// 单条用户消息允许的最大工具调用轮次。按「每条消息」而非整个对话累计，
        /// 因此长对话中每条新消息都会重新获得完整的轮次预算。
        /// 单次最多 9999 轮；用户可随时停止，重复操作仍由循环检测终止。
        /// </summary>
        private const int MaxTurns = 9999;

        /// <summary>连续若干轮发起完全相同的工具调用时判定为死循环并提前终止，避免高轮次上限下空耗额度。</summary>
        private const int MaxRepeatedIdenticalTurns = 3;

        /// <summary>单次请求的估算 token 预算，超过时压缩较早的工具调用历史（保留最近若干轮）。</summary>
        private const int MaxRequestEstimateTokens = 250000;

        /// <summary>压缩工具历史时保留的最近工具调用轮数。</summary>
        private const int KeepRecentToolExchanges = 10;

        /// <summary>单条工具结果写入请求时的最大字符数（一次性限长，之后不再修改）。</summary>
        private const int MaxToolResultChars = 20000;

        /// <summary>移动端（Windows 10 Mobile）不支持的工具被调用时返回的哨兵值，主循环据此切断流式传输。</summary>
        private const string UnsupportedMobileStopMarker = "__MOBILE_UNSUPPORTED_STOP__";

        // Retain fixed event type/count/status, never concatenate raw arguments/results/provider errors for logging.
        internal static void LogToolEvent(string kind, long count = 1, long status = 0)
        {
            DiagnosticLog.Write("tool_engine", kind, count, status);
        }

        private readonly HttpClient _httpClient;
        private string _permissionBlockedResult;
        private readonly Func<string, string, string, Task<ToolPermissionDecision>> _permissionCallback;
        private readonly Func<Task<string>> _workingDirectoryCallback;
        private readonly Action<string, string, string, string, string> _progressCallback;
        private readonly bool _officialMode;
        private bool _agentMode;
        private readonly HashSet<string> _grantedPermissions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private SkillReadSession _skillReads;

        internal static bool IsSkillTool(string name)
        {
            return name == "read_skill" || name == "list_skills" || name == "install_skill" || name == "enable_agent_mode";
        }

        internal Task<string> ExecuteSkillAsync(string name, JObject args, CancellationToken cancellationToken)
        {
            if (!IsSkillTool(name)) throw new ArgumentException("Not a skill tool", nameof(name));
            return ExecuteToolAsync(name, args.ToString(Formatting.None), () => Task.FromResult<StorageFolder>(null), cancellationToken);
        }

        public ToolCallEngine(
            HttpClient httpClient,
            Func<string, string, string, Task<ToolPermissionDecision>> permissionCallback,
            Func<Task<string>> workingDirectoryCallback,
            Action<string, string, string, string, string> progressCallback,
            bool officialMode = false,
            bool agentMode = false)
        {
            _httpClient = httpClient;
            _permissionCallback = permissionCallback;
            _workingDirectoryCallback = workingDirectoryCallback;
            _progressCallback = progressCallback;
            _officialMode = officialMode;
            _agentMode = agentMode;
        }

        // ── 工具定义（OpenAI JSON Schema 格式）──────────────────────────────

        private static List<JObject> BuildToolDefinitions()
        {
            return new List<JObject>
            {
                Tool("list_files",
                    "列出目录中的文件和子目录。留空 path = 列出当前工作目录（推荐）。路径由 App 在用户授权的工作目录内管理。",
                    new Dictionary<string, string> { ["path"] = "目录路径，留空表示工作目录；也可传工作目录下的相对子目录路径" },
                    new List<string>()),
                Tool("read_file",
                    "读取工作目录中某个文本文件的内容。路径由 App 在用户授权的工作目录内管理，你只需给出文件名。自动支持常见文档格式（docx/xlsx/pptx/pdf 会提取文本）。",
                    new Dictionary<string, string> { ["name"] = "文件名（含后缀，如 notes.txt、报告.docx），不要包含目录或盘符" },
                    new List<string> { "name" }),
                Tool("read_document",
                    "读取 Office 文档或 PDF 并提取文本内容（支持 docx / xlsx / pptx / pdf）。Excel 会按工作表输出行列文本，PPT 会逐页输出。适合分析、总结、修改文档内容。",
                    new Dictionary<string, string> { ["name"] = "文档文件名（含后缀，如 项目计划.docx），不要包含目录或盘符" },
                    new List<string> { "name" }),
                Tool("write_document",
                    "生成或覆盖写入 Office 文档（支持 docx / xlsx / pptx）。修改文档的流程：先用 read_document 读取内容，改写后用本工具覆盖写入（样式会重置为默认）。" +
                    "内容格式约定——" +
                    "docx：Markdown 风格（# 标题、## 二级标题、- 列表项、**粗体**、*斜体*、空行分段）；" +
                    "xlsx：每行一个数据行、单元格用 Tab 分隔，独立一行 \"### 工作表名\" 开始新工作表；" +
                    "pptx：每页之间用独立一行 --- 分隔，每页第一行为标题、其余为正文。PDF 不支持生成。",
                    new Dictionary<string, string>
                    {
                        ["name"] = "文档文件名（含后缀，如 报告.docx / 数据.xlsx / 演示.pptx）",
                        ["content"] = "按上述格式约定编写的文档内容"
                    },
                    new List<string> { "name", "content" }),
                Tool("write_file",
                    "在用户授权的工作目录中写入文本文件（不存在则创建，存在则覆盖）。路径完全由 App 管理，你只需提供文件名、后缀和内容——不要提供任何目录或盘符。若尚未设置工作目录，会自动请用户选择。",
                    new Dictionary<string, string>
                    {
                        ["name"] = "文件名（不含目录，如 notes 或 notes.md）",
                        ["ext"] = "文件后缀，不含点（如 txt、md、json、cs）。若 name 已含后缀可留空",
                        ["content"] = "要写入的内容"
                    },
                    new List<string> { "name", "content" }),
                Tool("create_folder",
                    "在工作目录内创建文件夹，父级目录不存在会一并创建。",
                    new Dictionary<string, string> { ["path"] = "相对工作目录的文件夹路径，如 docs/2026" },
                    new List<string> { "path" }),
                Tool("delete_file",
                    "删除工作目录内的一个文件。不可撤销，删前先用 list_files 确认路径。",
                    new Dictionary<string, string> { ["path"] = "相对工作目录的文件路径，可含子目录，如 notes/todo.txt" },
                    new List<string> { "path" }),
                Tool("delete_folder",
                    "删除工作目录内的文件夹及其全部内容。不可撤销，务必先确认。",
                    new Dictionary<string, string> { ["path"] = "相对工作目录的文件夹路径" },
                    new List<string> { "path" }),
                Tool("move_file",
                    "在工作目录内移动或重命名文件。目标父目录不存在会自动创建。",
                    new Dictionary<string, string>
                    {
                        ["from"] = "源文件相对路径",
                        ["to"] = "目标相对路径（含新文件名）"
                    },
                    new List<string> { "from", "to" }),
                Tool("set_working_directory",
                    "请用户选择/更换 AI 的工作目录（通过系统文件夹选择器）。read_file、write_file、list_files 都在该目录内操作。当还没有工作目录、或需要切换目录时调用。",
                    new Dictionary<string, string>(),
                    new List<string>()),
                Tool("run_command",
                    "在客户端本机执行 shell 命令（通过 full-trust 辅助进程调用 cmd.exe）。默认在工作目录内执行，可传相对子目录作为 cwd。" +
                    "适合：运行脚本、编译、git 操作、文件处理等。命令输出会返回给你分析。" +
                    "elevated 设为 true 可用管理员权限执行（会弹一次系统授权窗口），仅当操作确实需要管理员权限时使用（如写入系统盘或受保护目录、安装服务、修改系统设置）。" +
                    "注意：命令在用户电脑上真实执行，命令与脚本按客户端当前选择的手动审批、自动审批或完全访问模式授权，未获授权时不得执行。",
                    new JObject
                    {
                        ["command"] = StringProp("要执行的命令，如 git status 或 python build.py"),
                        ["cwd"] = StringProp("执行目录（相对工作目录的子路径），留空 = 工作目录根"),
                        ["output_path"] = StringProp("最终交付文件相对工作目录根的路径；成功后验证并显示文件卡片"),
                        ["timeout_seconds"] = IntegerProp("超时秒数，默认 30，最大 600"),
                        ["elevated"] = BooleanProp("是否以管理员权限执行，默认 false。仅需要提权时使用")
                    },
                    new List<string> { "command" })
            };
        }

        // ── 官方对话工具集（网页版服务端契约，UWP 客户端执行）────────────────

        private static List<JObject> BuildOfficialToolDefinitions()
        {
            var tools = new List<JObject>
            {
                Tool("enable_agent_mode", "Chat 中遇到需要本机代码、文件或命令的任务时按需启用 Agent 模式。已有授权目录可复用；否则客户端询问用户并选择目录。成功后返回 Agent 技能与流程，不得绕过已停用的技能或用户拒绝。",
                    new JObject(), new List<string>()),
                Tool("read_skill", "按需读取一个技能。长正文分页返回 next_offset，仅需要后续流程才继续读取；正文仍在本轮上下文时勿重复读取。",
                    new JObject { ["name"] = StringProp("技能 key"), ["offset"] = IntegerProp("可选字符偏移，默认 0；续读使用 next_offset") }, new List<string> { "name" }),
                Tool("list_skills", "分页列出本机技能名称、用途和启用状态，不含正文。未知技能或目录被截断时调用；更多使用 next_offset。",
                    new JObject { ["offset"] = IntegerProp("可选列表偏移，默认 0；续页使用 next_offset") }, new List<string>()),
                Tool("install_skill", "从远程直链或压缩包安装/更新一个 Skill，写入本机技能目录并登记到可用技能表。url 支持 http(s) 直链（.md 或 .zip）与 GitHub 仓库/文件页面地址。用户要求“安装/导入技能”时调用；安装成功后该技能即可用 read_skill 读取。",
                    new Dictionary<string, string>
                    {
                        ["url"] = "技能下载地址（http/https 直链，或 github.com 的仓库/文件地址）"
                    },
                    new List<string> { "url" }),
                Tool("read_file",
                    "读取工作目录内的文件。file_id 为相对工作目录的文件路径（可含子目录）。" +
                    "mode：metadata 返回文件大小与修改时间；text 返回文本内容（Word/Excel/PPT/PDF 自动提取文本）；markdown 返回适合阅读的 Markdown 内容。",
                    new Dictionary<string, string>
                    {
                        ["file_id"] = "相对工作目录的文件路径，如 notes.txt 或 docs/报告.docx",
                        ["mode"] = "metadata / text / markdown，默认 text"
                    },
                    new List<string> { "file_id" }),
                Tool("transform_file",
                    "将工作目录内的文件转换为文本格式。operation：extract_markdown（提取为 Markdown）、csv_to_markdown（CSV 转 Markdown 表格）、json_pretty（JSON 美化）、text_to_markdown（文本转 Markdown）。返回转换后的内容。",
                    new Dictionary<string, string>
                    {
                        ["file_id"] = "相对工作目录的文件路径",
                        ["operation"] = "extract_markdown / csv_to_markdown / json_pretty / text_to_markdown"
                    },
                    new List<string> { "file_id", "operation" }),
                Tool("edit_file",
                    "在工作目录内的文件中做精确文本替换（支持文本文件与 Word/PPT/Excel 文档）。replacements 为 1-32 组 {old_text, new_text}，每组精确匹配替换。Word/PPT/Excel 中在文本段落/单元格内匹配。修改会覆盖原文件。",
                    new JObject
                    {
                        ["file_id"] = StringProp("相对工作目录的文件路径"),
                        ["replacements"] = ArrayProp(
                            "替换组数组：[{old_text:\"原文\",new_text:\"新文\"},...]，1-32 组",
                            new JObject
                            {
                                ["type"] = "object",
                                ["properties"] = new JObject
                                {
                                    ["old_text"] = StringProp("要精确匹配的原文"),
                                    ["new_text"] = StringProp("替换后的新文本")
                                },
                                ["required"] = new JArray("old_text", "new_text")
                            })
                    },
                    new List<string> { "file_id", "replacements" }),
                Tool("create_artifact",
                    "在授权工作目录创建文件，返回真实 file_id。Office 详细格式先按需读取 documents/spreadsheets/presentations 对应技能；不要加载不相关格式。",
                    new Dictionary<string, string>
                    {
                        ["format"] = "text / markdown / json / csv / docx / xlsx / pptx",
                        ["content"] = "文件内容；Office 格式约定见对应技能",
                        ["file_name"] = "文件名（可选，如 报告.docx），未指定则自动命名"
                    },
                    new List<string> { "format", "content" }),
                Tool("cxrai_setting",
                    "对话式设置管理：查看/修改本机 CX RAI 设置（通知开关、开机自启、清除缓存、自定义 API 列表等）。" +
                    "action 为 resolve（推荐：传一句自然语言意图描述，如「清图片缓存」「关通知」，客户端自动映射到对应设置项并直接执行，映射不到会返回可用设置项清单）/ list（列出当前端可用设置项）/ get（读取某项当前值）/ set（修改某项）。" +
                    "当用户要求关闭/修改通知等一类设置时，先用 list 列出所有相关子项并询问用户要处理第几个还是全部；" +
                    "修改成功会返回真实效果（如清理的 MB 数、开关状态）并可撤销。设置类请求一律优先调用本工具，不要教用户手动操作。",
                    new JObject
                    {
                        ["action"] = StringProp("resolve / list / get / set"),
                        ["name"] = StringProp("resolve 时传意图描述；list 可留空列全部或传分类（如 notifications）；get/set 传设置项名"),
                        ["value"] = AnyProp("set 时的值（bool/字符串/数字/对象；clear_cache 传缓存类别；custom_api 传 {\"action\":\"add|remove\",...}）")
                    },
                    new List<string> { "action" })
            };

            // sandbox_exec 依赖 full-trust 辅助进程执行 PowerShell，仅桌面端可用；
            // 移动端（Windows 10 Mobile）不提供该工具。
            if (CommandBridgeService.IsSupported)
            {
                tools.Add(Tool("sandbox_exec",
                    "在客户端本机执行 PowerShell 脚本（Windows PowerShell，区别于网页版的 POSIX shell）。脚本在用户授权的工作目录内运行，file_ids 为脚本可访问的文件（相对路径，可选），output_path 为脚本输出文件（相对路径，可选），执行后其内容会一并返回。适合文件批量处理、格式化、调用本机工具等。timeout_seconds 为超时秒数（可选，默认 180，最大 600）。" +
                    "elevated 设为 true 可用管理员权限执行（会弹一次系统授权窗口），仅当脚本确实需要管理员权限时使用（如修改系统设置、访问受保护目录）。普通权限执行因权限不足失败时会自动以管理员权限重试一次。" +
                    "Office 任务优先读取适用技能，使用随技能提供的脚本/CLI；基础操作也可用 create_artifact / edit_file / insert_image。技能命令按当前 Windows 环境执行，输出写入授权工作目录。",
                    new JObject
                    {
                        ["script"] = StringProp("PowerShell 脚本内容"),
                        ["file_ids"] = ArrayProp("脚本可访问的文件路径数组（可选）", StringProp("相对工作目录的文件路径")),
                        ["output_path"] = StringProp("脚本输出文件相对路径（可选），执行后返回其内容"),
                        ["timeout_seconds"] = IntegerProp("超时秒数（可选，默认 180，最大 600）"),
                        ["elevated"] = BooleanProp("是否以管理员权限执行，默认 false。仅需要提权时使用")
                    },
                    new List<string> { "script" }));
            }

            tools.Add(Tool("insert_image",
                "向文档插入一张图片，支持 Word（docx）与 PPT（pptx）。file_id 为文档路径（相对工作目录），image_file 为工作目录内已有图片（png/jpg/jpeg/gif/bmp）。docx 插入到文档末尾；pptx 插入到 slide 参数指定页（1-based，不传则最后一页），请根据内容逻辑选择合适的页码。图片会自动缩放以适配页面。" +
                "如果工作目录里没有图片，请先让用户放置图片——图片必须来自工作目录内已有文件。不要用 sandbox_exec 的 PowerShell 处理文档图片。",
                new JObject
                {
                    ["file_id"] = StringProp("文档路径（相对工作目录，docx 或 pptx）"),
                    ["image_file"] = StringProp("图片文件路径（相对工作目录）"),
                    ["slide"] = IntegerProp("PPT 页码（可选，1-based，默认最后一页，按内容选择合适页码）")
                },
                new List<string> { "file_id", "image_file" }));
            tools.Add(Tool("update_sheet",
                "定向写入已有 XLSX 的单元格、公式和图表，会覆盖指定单元格；详细约定按需读取 spreadsheets。成功即完成，不再用脚本重复操作。",
                new JObject
                {
                    ["file_id"] = StringProp("xlsx 文件路径（相对工作目录）"),
                    ["sheet"] = StringProp("工作表名或序号（可选，默认第一个）"),
                    ["cells"] = ObjectProp("单元格写入对象：{\"A1\":\"文本\",\"B2\":123,\"B3\":\"=SUM(B1:B2)\"}"),
                    ["charts"] = ArrayProp(
                        "图表数组（可选）：[{type,range,title,position}]，position 可省略（自动避让数据区）",
                        ObjectProp("图表配置对象"))
                },
                new List<string> { "file_id", "cells" }));
            tools.Add(Tool("list_files",
                "列出工作目录内容（path 可选，默认根目录），返回目录与文件（含大小）。",
                new Dictionary<string, string> { ["path"] = "相对子目录，留空 = 工作目录根" },
                new List<string>()));
            tools.Add(Tool("write_file",
                "写入（覆盖）工作目录内的文本文件，file_id 为相对路径，父目录不存在会自动创建。" +
                "如需写入工作目录之外的位置（如 C:\\ 盘符或系统目录），可直接传完整路径（如 C:\\Test.txt），应用会自动以管理员权限写入（会弹一次系统授权窗口，用户确认后完成）。",
                new Dictionary<string, string>
                {
                    ["file_id"] = "相对工作目录的文件路径（如 notes/todo.txt），或工作目录外的完整路径（如 C:\\Test.txt）",
                    ["content"] = "要写入的内容"
                },
                new List<string> { "file_id", "content" }));
            tools.Add(Tool("copy_file",
                "在工作目录内复制文件（from 源路径，to 目标路径，目标已存在则覆盖）。",
                new Dictionary<string, string>
                {
                    ["from"] = "源文件相对路径",
                    ["to"] = "目标相对路径（含文件名）"
                },
                new List<string> { "from", "to" }));
            tools.Add(Tool("move_file",
                "在工作目录内移动/重命名文件（from 源路径，to 目标路径）。",
                new Dictionary<string, string>
                {
                    ["from"] = "源文件相对路径",
                    ["to"] = "目标相对路径（含文件名）"
                },
                new List<string> { "from", "to" }));
            tools.Add(Tool("delete_file",
                "删除工作目录内的文件，不可撤销。",
                new Dictionary<string, string> { ["file_id"] = "相对工作目录的文件路径" },
                new List<string> { "file_id" }));
            return tools;
        }

        // ── 第三方模型工具集（官方 12 能力 + 目录选择）────────────────────────

        private static List<JObject> BuildThirdPartyToolDefinitions()
        {
            var tools = BuildOfficialToolDefinitions();
            tools.Add(Tool("set_working_directory",
                "请用户选择/更换 AI 的工作目录（通过系统文件夹选择器）。read_file、write_file、list_files 等都在该目录内操作。当还没有工作目录、或需要切换目录时调用。",
                new Dictionary<string, string>(),
                new List<string>()));
            return tools;
        }

        private static JObject Tool(string name, string description, Dictionary<string, string> properties, List<string> required)
        {
            var props = new JObject();
            foreach (var pair in properties)
            {
                props[pair.Key] = new JObject
                {
                    ["type"] = "string",
                    ["description"] = pair.Value
                };
            }
            return Tool(name, description, props, required);
        }

        private static JObject Tool(string name, string description, JObject properties, List<string> required)
        {
            return new JObject
            {
                ["type"] = "function",
                ["function"] = new JObject
                {
                    ["name"] = name,
                    ["description"] = description,
                    ["parameters"] = new JObject
                    {
                        ["type"] = "object",
                        ["properties"] = properties,
                        ["required"] = new JArray(required)
                    }
                }
            };
        }

        private static JObject StringProp(string description)
        {
            return new JObject { ["type"] = "string", ["description"] = description };
        }

        private static JObject IntegerProp(string description)
        {
            return new JObject { ["type"] = "integer", ["description"] = description };
        }

        private static JObject BooleanProp(string description)
        {
            return new JObject { ["type"] = "boolean", ["description"] = description };
        }

        private static JObject ObjectProp(string description)
        {
            return new JObject { ["type"] = "object", ["description"] = description };
        }

        private static JObject ArrayProp(string description, JObject items)
        {
            return new JObject { ["type"] = "array", ["description"] = description, ["items"] = items };
        }

        private static JObject AnyProp(string description)
        {
            return new JObject
            {
                ["description"] = description,
                ["anyOf"] = new JArray(
                    new JObject { ["type"] = "string" },
                    new JObject { ["type"] = "boolean" },
                    new JObject { ["type"] = "number" },
                    new JObject { ["type"] = "object" })
            };
        }

        // ── 主循环 ───────────────────────────────────────────────────────────

        /// <summary>
        /// 运行一轮完整的对话（含工具调用循环）。
        /// content/reasoning 增量经 deltaCallback/reasoningCallback 实时上报，
        /// 工具执行结果经 toolResultCallback 回填（key 为 tool_call_id）。
        /// </summary>
        public async Task<ConversationResult> RunAsync(
            string apiUrl,
            string apiKey,
            string model,
            List<JObject> messages,
            Func<Task<StorageFolder>> workingFolderResolver,
            Action<string, string> deltaCallback,
            Action<string, string> reasoningCallback,
            Action<string, string, string, string, string> toolResultCallback,
            CancellationToken cancellationToken,
            JObject extraBodyFields = null,
            Action<HttpRequestMessage> requestConfigurator = null,
            Action<JObject> historyCallback = null,
            JArray selectedSkills = null,
            JObject selectedSkillAnchor = null,
            bool? includeUsage = null,
            Func<List<string>> interjections = null)
        {
            bool useTools = true;
            bool toolsRejected = false;
            var allMessages = new List<JObject>(messages);
            _skillReads = new SkillReadSession(allMessages, selectedSkills, selectedSkillAnchor);
            string lastToolSignature = null;
            int repeatedTurns = 0;
            int completedRounds = 0;

            for (int turn = 0; turn < MaxTurns; turn++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                AppendInterjections(allMessages, interjections, historyCallback);

                await AuthService.Instance.RequireCustomApiAccountAsync(cancellationToken).ConfigureAwait(false);

                // 长任务中工具结果会不断累积：超过 token 预算时压缩较早的工具调用历史
                CompactToolHistory(allMessages);

                bool sendTools = useTools && !toolsRejected;
                var requestBody = new JObject
                {
                    ["model"] = model,
                    ["messages"] = new JArray(allMessages),
                    ["stream"] = true
                };
                if (sendTools)
                {
                    requestBody["tools"] = new JArray(_officialMode ? BuildOfficialToolDefinitions() : BuildThirdPartyToolDefinitions());
                    foreach (JObject tool in AgentFileTools.Definitions()) ((JArray)requestBody["tools"]).Add(tool);
                    requestBody["tool_choice"] = "auto";
                    LogToolEvent("tools_sent", ((JArray)requestBody["tools"]).Count);
                }
                else
                {
                    LogToolEvent("tools_skipped");
                }
                if (extraBodyFields != null)
                {
                    foreach (var pair in extraBodyFields)
                        requestBody[pair.Key] = pair.Value.DeepClone();
                }
                // Some compatible providers reject stream_options. Keep this opt-in,
                // and never replay a submitted request to obtain diagnostics.
                bool requestUsage = includeUsage ?? (ServerConfig.GetDeveloperRequestUsageEnabled() || PromptCachePolicy.IsOfficial(apiUrl));
                if (requestUsage)
                {
                    var options = requestBody["stream_options"] as JObject ?? new JObject();
                    options["include_usage"] = true;
                    requestBody["stream_options"] = options;
                }

                StreamRoundResult round = null;
                var partialContent = new StringBuilder();
                var partialReasoning = new StringBuilder();
                for (int retry = 0; retry <= 3; retry++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var retryBody = (JObject)requestBody.DeepClone();
                    if (partialContent.Length > 0)
                    {
                        ((JArray)retryBody["messages"]).Add(new JObject { ["role"] = "assistant", ["content"] = partialContent.ToString() });
                        ((JArray)retryBody["messages"]).Add(new JObject { ["role"] = "user", ["content"] = "Continue the interrupted response. Do not repeat received text or rerun completed tool operations; their results remain authoritative." });
                    }
                    using (var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                    using (var request = new HttpRequestMessage(HttpMethod.Post, apiUrl))
                    {
                        attemptCts.CancelAfter(TimeSpan.FromSeconds(150));
                        request.Properties["rai.requested-model"] = model;
                        UserActivityLog.ConfigureRequest(request, UserActivityLog.CurrentTrace.Value?.SessionId, new JObject {
                            ["actualModel"] = model, ["actualReasoningProfile"] = requestBody["reasoning_effort"] ?? requestBody["reasoning"]?["effort"],
                            ["provider"] = PromptCachePolicy.IsOfficial(apiUrl) ? "openai_official" : "custom_api", ["cacheTtl"] = "provider_default"
                        });
                        if (!string.IsNullOrEmpty(apiKey)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                        request.Content = new StringContent(retryBody.ToString(Formatting.None), Encoding.UTF8, "application/json");
                        requestConfigurator?.Invoke(request);
                        try
                        {
                            using (HttpResponseMessage response = await DiagnosticTransport.SendAsync(_httpClient, request, HttpCompletionOption.ResponseHeadersRead, attemptCts.Token).ConfigureAwait(false))
                            {
                                if (!response.IsSuccessStatusCode)
                                {
                                    string errorBody = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                                    int statusCode = (int)response.StatusCode;
                                    if (DiagnosticPolicy.RetryWithoutTools(sendTools, statusCode, requestUsage))
                                    {
                                        toolsRejected = true;
                                        LogToolEvent("tools_rejected", status: statusCode);
                                        break;
                                    }
                                    round = new StreamRoundResult { Error = "自定义 API 返回 " + statusCode + ": " + ExtractApiErrorMessage(errorBody),
                                        Retryable = statusCode == 408 || statusCode == 429 || statusCode >= 500 && statusCode <= 599 };
                                }
                                else round = await ReadStreamRoundAsync(response, deltaCallback, reasoningCallback, attemptCts.Token).ConfigureAwait(false);
                            }
                        }
                        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                        {
                            round = new StreamRoundResult { Error = "模型响应超时。", Retryable = true };
                        }
                        catch (HttpRequestException ex)
                        {
                            round = new StreamRoundResult { Error = "模型连接中断：" + ex.Message, Retryable = true };
                        }
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    partialContent.Append(round.Content);
                    partialReasoning.Append(round.Reasoning);
                    if (string.IsNullOrEmpty(round.Error)) break;
                    if (!ChatPresentationPolicy.CanRetryToolStream(round.Retryable, retry, round.Content, round.Reasoning))
                        return new ConversationResult { Success = false, Error = round.Error };
                    deltaCallback?.Invoke("生成中断，正在自动重试（" + (retry + 1) + "/3）", "stream_retry");
                    LogToolEvent("stream_retry", retry + 1);
                    await Task.Delay(1000, cancellationToken).ConfigureAwait(false);
                }
                if (toolsRejected && sendTools) continue;
                round.Content = partialContent.ToString();
                round.Reasoning = partialReasoning.ToString();

                if (round.ToolCalls == null || round.ToolCalls.Count == 0)
                {
                    if (string.IsNullOrWhiteSpace(round.Content))
                        return new ConversationResult { Success = false, Error = "模型未返回有效回复，请重试。" };
                    var answer = new JObject { ["role"] = "assistant", ["content"] = round.Content ?? string.Empty };
                    if (!string.IsNullOrWhiteSpace(round.Reasoning)) answer["reasoning_content"] = round.Reasoning;
                    allMessages.Add(answer);
                    if (AppendInterjections(allMessages, interjections, historyCallback)) continue;
                    return new ConversationResult { Success = true, Error = null };
                }

                // 死循环保护：连续多轮发起完全相同的工具调用说明模型陷入循环，
                // 在高轮次上限下会白白消耗额度，直接终止并给出可操作的提示。
                string signature = BuildToolSignature(round.ToolCalls);
                if (string.Equals(signature, lastToolSignature, StringComparison.Ordinal))
                    repeatedTurns++;
                else
                {
                    lastToolSignature = signature;
                    repeatedTurns = 1;
                }
                if (repeatedTurns >= MaxRepeatedIdenticalTurns)
                {
                    LogToolEvent("tool_loop_stopped", repeatedTurns);
                    return new ConversationResult
                    {
                        Success = false,
                        Error = "检测到工具调用陷入重复循环（相同操作已连续执行 " + MaxRepeatedIdenticalTurns + " 轮），已自动停止以免空耗。请调整任务描述后重试。"
                    };
                }

                var assistantMessage = new JObject
                {
                    ["role"] = "assistant",
                    ["content"] = round.Content ?? string.Empty
                };
                if (!string.IsNullOrWhiteSpace(round.Reasoning))
                    assistantMessage["reasoning_content"] = round.Reasoning;
                var callsArray = new JArray();
                for (int index = 0; index < round.ToolCalls.Count; index++)
                {
                    var call = round.ToolCalls[index];
                    callsArray.Add(new JObject
                    {
                        ["id"] = string.IsNullOrEmpty(call.Id) ? "call_" + index : call.Id,
                        ["type"] = "function",
                        ["function"] = new JObject
                        {
                            ["name"] = call.Name ?? string.Empty,
                            ["arguments"] = call.Arguments ?? "{}"
                        }
                    });
                }
                assistantMessage["tool_calls"] = callsArray;
                allMessages.Add(assistantMessage);
                historyCallback?.Invoke((JObject)assistantMessage.DeepClone());

                // 顺序执行所有工具（权限确认与文件夹选择共用 UI，并行会互相覆盖）
                for (int index = 0; index < round.ToolCalls.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var call = round.ToolCalls[index];
                    string callId = string.IsNullOrEmpty(call.Id) ? "call_" + index : call.Id;
                    string name = call.Name ?? string.Empty;
                    string args = call.Arguments ?? "{}";
                    string resultText;
                    CurrentCallId = callId;
                    try { resultText = await ExecuteToolAsync(name, args, workingFolderResolver, cancellationToken).ConfigureAwait(false); }
                    finally { CurrentCallId = null; }

                    // 移动端调用了不支持的功能：已在权限通知栏提示用户并得到确认，切断流式传输
                    if (string.Equals(resultText, UnsupportedMobileStopMarker, StringComparison.Ordinal))
                        return new ConversationResult { Success = true, Error = null };

                    toolResultCallback?.Invoke(callId, name, args, resultText, string.Empty);

                    // 结果在写入时一次性限长；此后不再修改，保证请求前缀 append-only（缓存命中）。
                    if (name != "enable_agent_mode") resultText = CapToolResult(resultText);
                    var toolMessage = new JObject
                    {
                        ["role"] = "tool",
                        ["tool_call_id"] = callId,
                        ["content"] = resultText
                    };
                    allMessages.Add(toolMessage);
                    JObject savedToolMessage = (JObject)toolMessage.DeepClone();
                    if (name == "read_skill" || name == "enable_agent_mode") savedToolMessage["content"] = SkillPromptPolicy.CompactResult(resultText);
                    historyCallback?.Invoke(savedToolMessage);
                }
                completedRounds++;
                deltaCallback?.Invoke(null, "tool_round");
                allMessages.Add(new JObject
                {
                    ["role"] = "assistant", ["name"] = "rai_tool_round_status",
                    ["content"] = ChatPresentationPolicy.ToolRoundInstruction(completedRounds)
                });
            }

            return new ConversationResult
            {
                Success = false,
                Error = "已达到最大工具调用轮次（单条消息最多 " + MaxTurns + " 轮），请简化你的请求或拆分为多条消息。"
            };
        }

        private static bool AppendInterjections(List<JObject> messages, Func<List<string>> read, Action<JObject> history)
        {
            var pending = read?.Invoke();
            if (pending == null || pending.Count == 0) return false;
            foreach (string text in pending)
            {
                var message = new JObject { ["role"] = "user", ["content"] = text };
                messages.Add(message);
                history?.Invoke((JObject)message.DeepClone());
            }
            return true;
        }

        // ── 单轮流式读取（SSE / JSON）────────────────────────────────────────

        private async Task<StreamRoundResult> ReadStreamRoundAsync(
            HttpResponseMessage response,
            Action<string, string> deltaCallback,
            Action<string, string> reasoningCallback,
            CancellationToken cancellationToken)
        {
            var contentBuilder = new StringBuilder();
            var reasoningBuilder = new StringBuilder();
            var toolAccumulators = new SortedDictionary<int, ToolCallAccumulator>();

            var diagnosticTrace = DiagnosticTrace.FromResponse(response); diagnosticTrace.Model = "custom";
            var diagnostic = DiagnosticLog.Stream(diagnosticTrace, cancellationToken);
            string mediaType = response.Content.Headers.ContentType?.MediaType;
            bool isJsonResponse = !string.IsNullOrEmpty(mediaType) && mediaType.IndexOf("json", StringComparison.OrdinalIgnoreCase) >= 0;

            string streamError = null;
            bool retryable = false;
            bool sawTerminal = false;
            string finishReason = null;
            try
            {
                if (isJsonResponse)
                {
                    string body = await TaskCancellation.WaitAsync(response.Content.ReadAsStringAsync(), cancellationToken).ConfigureAwait(false);
                    if (body.IndexOf("data:", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        foreach (string line in body.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            diagnostic.ObserveLine(line);
                            string data = line.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                                ? line.Substring(5).TrimStart()
                                : line;
                            if (string.Equals(data, "[DONE]", StringComparison.OrdinalIgnoreCase)) { sawTerminal = true; break; }
                            if (line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                                finishReason = ParseChunk(data, contentBuilder, reasoningBuilder, toolAccumulators, deltaCallback, reasoningCallback) ?? finishReason;
                        }
                    }
                    else if (!string.IsNullOrWhiteSpace(body))
                    {
                        diagnostic.ObservePayload(body, true);
                        finishReason = ParseChunk(body, contentBuilder, reasoningBuilder, toolAccumulators, deltaCallback, reasoningCallback);
                        sawTerminal = true;
                    }
                }
                else
                {
                    using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var reader = new System.IO.StreamReader(stream, Encoding.UTF8))
                    {
                        while (!cancellationToken.IsCancellationRequested)
                        {
                            string line = await SseLineReader.ReadAsync(reader, cancellationToken).ConfigureAwait(false);
                            if (line == null) break;
                            diagnostic.ObserveLine(line);
                            if (string.IsNullOrWhiteSpace(line) || line.StartsWith(":", StringComparison.Ordinal) ||
                                line.StartsWith("event:", StringComparison.Ordinal) || line.StartsWith("id:", StringComparison.Ordinal) ||
                                line.StartsWith("retry:", StringComparison.Ordinal))
                                continue;
                            string data = line.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                                ? line.Substring(5).TrimStart()
                                : line;
                            if (string.Equals(data, "[DONE]", StringComparison.OrdinalIgnoreCase)) { sawTerminal = true; break; }
                            finishReason = ParseChunk(data, contentBuilder, reasoningBuilder, toolAccumulators, deltaCallback, reasoningCallback) ?? finishReason;
                        }
                    }
                }
                sawTerminal |= !string.IsNullOrEmpty(finishReason);
                if (finishReason == "length" || finishReason == "content_filter" || finishReason == "error")
                    throw new ToolApiException("模型未完整返回回复或工具参数（" + finishReason + "），已停止执行。已有内容已保留。");
            }
            catch (ToolApiException apiError)
            {
                diagnostic.Fail();
                streamError = apiError.Message;
            }
            catch (OperationCanceledException)
            {
                diagnostic.Fail(true);
                streamError = "模型响应中断或超时。";
                retryable = true;
            }
            catch (Exception ex)
            {
                diagnostic.Fail();
                streamError = "读取响应失败: " + ex.Message;
                retryable = ex is System.IO.IOException || ex is HttpRequestException;
            }
            finally { diagnostic.Dispose(); }

            var result = new StreamRoundResult
            {
                Content = contentBuilder.ToString(),
                Reasoning = reasoningBuilder.ToString(),
                Error = streamError ?? (sawTerminal ? null : "模型连接中断，未收到完成标记。"),
                Retryable = retryable || streamError == null && !sawTerminal
            };
            if (!string.IsNullOrEmpty(result.Error)) return result;
            foreach (var pair in toolAccumulators)
            {
                var accumulator = pair.Value;
                if (string.IsNullOrEmpty(accumulator.Name))
                    continue;
                string arguments = NormalizeToolArguments(accumulator.Arguments.ToString());
                try { JObject.Parse(arguments); }
                catch (JsonException) { result.Error = "模型返回的工具参数不完整，操作未执行，请重试。"; result.ToolCalls.Clear(); return result; }
                result.ToolCalls.Add(new ToolCallInfo
                {
                    Id = string.IsNullOrEmpty(accumulator.Id) ? "call_" + Guid.NewGuid().ToString("N") : accumulator.Id,
                    Name = accumulator.Name,
                    Arguments = arguments
                });
            }
            return result;
        }

        private static string ParseChunk(
            string data,
            StringBuilder contentBuilder,
            StringBuilder reasoningBuilder,
            SortedDictionary<int, ToolCallAccumulator> toolAccumulators,
            Action<string, string> deltaCallback,
            Action<string, string> reasoningCallback)
        {
            JObject chunk;
            try
            {
                chunk = JObject.Parse(data);
            }
            catch (JsonException)
            {
                throw new ToolApiException("服务端返回了无法识别的响应，已停止执行。已有内容已保留。");
            }

            string error = chunk.SelectToken("error.message")?.Value<string>() ?? chunk.SelectToken("message")?.Value<string>();
            if (!string.IsNullOrEmpty(error))
                throw new ToolApiException(error);

            var choice = chunk.SelectToken("choices[0]") as JObject;
            if (choice == null)
                return null;
            string finishReason = choice.Value<string>("finish_reason");

            string reasoning = GetFirstText(
                choice.SelectToken("delta.reasoning_content"),
                choice.SelectToken("message.reasoning_content"),
                choice.SelectToken("delta.reasoning"),
                choice.SelectToken("message.reasoning"),
                choice.SelectToken("delta.thinking"),
                choice.SelectToken("message.thinking"),
                choice.SelectToken("reasoning_content"),
                choice.SelectToken("reasoning"),
                choice.SelectToken("thinking"));
            if (!string.IsNullOrEmpty(reasoning))
            {
                reasoningBuilder.Append(reasoning);
                reasoningCallback?.Invoke(reasoning, "reasoning");
            }

            string content = GetFirstText(
                choice.SelectToken("delta.content"),
                choice.SelectToken("message.content"),
                choice.SelectToken("text"),
                chunk.SelectToken("output_text"),
                chunk.SelectToken("response.output_text"),
                chunk.SelectToken("text"),
                chunk.SelectToken("generated_text"),
                chunk.SelectToken("response"),
                chunk.SelectToken("output"),
                chunk.SelectToken("data"),
                chunk.SelectToken("content"),
                chunk.SelectToken("completion"),
                chunk.SelectToken("answer"),
                chunk.SelectToken("result"));
            if (!string.IsNullOrEmpty(content))
            {
                contentBuilder.Append(content);
                deltaCallback?.Invoke(content, "content");
            }

            JToken toolCallsToken = choice.SelectToken("delta.tool_calls");
            if (toolCallsToken == null || toolCallsToken.Type == JTokenType.Null)
                toolCallsToken = choice.SelectToken("message.tool_calls");
            if (!(toolCallsToken is JArray toolCalls))
                return finishReason;

            foreach (JToken item in toolCalls)
            {
                if (!(item is JObject toolCallObject))
                    continue;
                int? explicitIndex = toolCallObject["index"]?.Value<int?>();
                string id = toolCallObject.Value<string>("id");
                int index = explicitIndex ?? -1;
                if (index < 0 && !string.IsNullOrEmpty(id))
                {
                    foreach (var pair in toolAccumulators)
                    {
                        if (string.Equals(pair.Value.Id, id, StringComparison.Ordinal))
                        {
                            index = pair.Key;
                            break;
                        }
                    }
                }
                if (index < 0)
                {
                    // 缺少 index：带新 id 视为新调用；不带 id 的分片是上一调用的参数续传。
                    if (toolAccumulators.Count == 0)
                        index = 0;
                    else if (!string.IsNullOrEmpty(id))
                        index = toolAccumulators.Keys.Max() + 1;
                    else
                        index = toolAccumulators.Keys.Max();
                }
                if (!toolAccumulators.TryGetValue(index, out ToolCallAccumulator accumulator))
                {
                    accumulator = new ToolCallAccumulator();
                    toolAccumulators[index] = accumulator;
                }
                if (!string.IsNullOrEmpty(id))
                    accumulator.Id = id;
                var functionToken = toolCallObject.SelectToken("function");
                if (functionToken is JObject function)
                {
                    string functionName = function.Value<string>("name");
                    if (!string.IsNullOrEmpty(functionName))
                        accumulator.Name = functionName;
                    JToken argumentsToken = function["arguments"];
                    if (argumentsToken != null && argumentsToken.Type != JTokenType.Null)
                    {
                        string arguments = argumentsToken.Type == JTokenType.String
                            ? argumentsToken.Value<string>()
                            : argumentsToken.ToString(Formatting.None);
                        if (!string.IsNullOrEmpty(arguments))
                            accumulator.Arguments.Append(arguments);
                    }
                }
            }
            return finishReason;
        }

        private static string NormalizeToolArguments(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return "{}";
            string value = raw.Trim();
            try
            {
                JToken token = JToken.Parse(value);
                if (token.Type == JTokenType.Object)
                    return token.ToString(Formatting.None);
                if (token.Type == JTokenType.String)
                {
                    string nested = token.Value<string>();
                    return string.IsNullOrWhiteSpace(nested) ? "{}" : NormalizeToolArguments(nested);
                }
            }
            catch (JsonException)
            {
                // Some gateways split JSON at an escaped boundary. Keep the raw value for the next round.
            }
            return value;
        }
        private static string ExtractApiErrorMessage(string responseBody)
        {
            if (string.IsNullOrWhiteSpace(responseBody))
                return "请求失败，服务未返回错误详情。";
            try
            {
                var payload = JObject.Parse(responseBody);
                return payload.SelectToken("error.message")?.Value<string>() ??
                    payload.SelectToken("message")?.Value<string>() ?? responseBody;
            }
            catch (JsonException)
            {
                return responseBody;
            }
        }

        private static string GetFirstText(params JToken[] tokens)
        {
            foreach (JToken token in tokens)
            {
                string text = GetText(token);
                if (!string.IsNullOrEmpty(text))
                    return text;
            }
            return null;
        }

        private static string GetText(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null)
                return null;
            if (token.Type == JTokenType.String)
                return token.Value<string>();
            if (token.Type == JTokenType.Array)
            {
                var parts = new List<string>();
                foreach (JToken item in token)
                {
                    string text = GetText(item.SelectToken("text") ?? item.SelectToken("content") ?? item);
                    if (!string.IsNullOrEmpty(text))
                        parts.Add(text);
                }
                return parts.Count == 0 ? null : string.Join(string.Empty, parts);
            }
            if (token.Type == JTokenType.Object)
                return GetText(token.SelectToken("text") ?? token.SelectToken("content"));
            return token.ToString();
        }

        // ── 工具执行（全部限定在授权工作目录内）──────────────────────────────

        private async Task<string> ExecuteToolAsync(string name, string argsJson, Func<Task<StorageFolder>> workingFolderResolver, CancellationToken cancellationToken)
        {
            LogToolEvent("tool_call");
            string result = await ExecuteToolCoreAsync(name, argsJson, workingFolderResolver, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            JObject args;
            try { args = JObject.Parse(argsJson ?? "{}"); }
            catch (JsonException) { args = new JObject(); }
            ReportToolProgress(FallbackToolStatus(result), name, SummarizeArgs(name, args), argsJson, result);
            LogToolEvent("tool_result");
            return result;
        }

        private void ReportToolProgress(string status, string name, string detail, string args, string result)
        {
            _progressCallback?.Invoke(status, name, detail, args, result);
        }

        private static string FallbackToolStatus(string result)
        {
            try
            {
                var data = JObject.Parse(result ?? "{}");
                string error = data["error"]?.Type == JTokenType.String ? (string)data["error"] : null;
                if (error == "user_timed_out") return "timeout";
                if (error == "user_denied") return "denied";
                if (error == "user_ignored" || error == "user_cancelled") return "cancelled";
                if (!string.IsNullOrEmpty(error) || data.Value<bool?>("success") == false) return "error";
                if (data["success"]?.Type == JTokenType.Boolean && (bool)data["success"]) return "result";
            }
            catch (JsonException) { }
            if ((result ?? string.Empty).Contains("已被取消")) return "cancelled";
            if (result == null || result == UnsupportedMobileStopMarker ||
                result.StartsWith("错误", StringComparison.Ordinal) || result.StartsWith("工具执行出错", StringComparison.Ordinal) ||
                result.StartsWith("权限不足", StringComparison.Ordinal) || result.StartsWith("用户拒绝", StringComparison.Ordinal) ||
                result.StartsWith("命令执行失败", StringComparison.Ordinal) || result.StartsWith("设置工作目录出错", StringComparison.Ordinal) ||
                result.StartsWith("尚未设置工作目录", StringComparison.Ordinal) || result == "当前对话不支持该工具。" || result == "当前环境不支持选择文件夹") return "error";
            return "result";
        }

        private async Task<string> ExecuteToolCoreAsync(string name, string argsJson, Func<Task<StorageFolder>> workingFolderResolver, CancellationToken cancellationToken)
        {
            UserActivityLog.Record("stream", "tool_requested", control: name, stage: "dispatch");
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                JObject args;
                try
                {
                    args = JObject.Parse(argsJson ?? "{}");
                }
                catch (JsonException)
                {
                    return "错误：工具参数不是有效的 JSON";
                }

                ReportToolProgress("calling", name, SummarizeArgs(name, args), argsJson, string.Empty);

                if (string.Equals(name, "read_skill", StringComparison.Ordinal))
                {
                    string skillName = args.Value<string>("name");
                    int offset = args.Value<int?>("offset") ?? 0;
                    if (!await LocalSkillService.IsKnownSkillAsync(skillName, _agentMode))
                        return await LocalSkillService.ReadAsync(skillName, offset, _agentMode);
                    string skillResult = _skillReads == null
                        ? await LocalSkillService.ReadAsync(skillName, offset, _agentMode)
                        : await _skillReads.ReadAsync(skillName, offset, () => LocalSkillService.ReadAsync(skillName, offset, _agentMode));
                    return skillResult;
                }

                if (string.Equals(name, "list_skills", StringComparison.Ordinal))
                {
                    string listed = await BuildSkillListResultAsync(args.Value<int?>("offset") ?? 0);
                    return listed;
                }

                if (string.Equals(name, "install_skill", StringComparison.Ordinal))
                {
                    string url = args.Value<string>("url");
                    // 联网安装会写本机磁盘，任何模式都必须先取得用户确认（install_skill 属敏感工具）。
                    if (_permissionBlockedResult != null) return _permissionBlockedResult;
                    string permissionKey = BuildPermissionKey(name, args);
                    if (!_grantedPermissions.Contains(permissionKey))
                    {
                        if (_permissionCallback == null)
                            return _permissionBlockedResult = ToolPermissionResult.Serialize(ToolPermissionDecision.Ignored);
                        ToolPermissionDecision decision = await TaskCancellation.WaitAsync(_permissionCallback(
                            name, BuildPermissionDescription(name, args), BuildPermissionFullDetail(name, args)), cancellationToken);
                        if (!ToolPermissionResult.IsAllowed(decision))
                            return _permissionBlockedResult = ToolPermissionResult.Serialize(decision);
                        _grantedPermissions.Add(permissionKey);
                    }

                    SkillInstallResult install = await SkillRegistryService.Instance.InstallFromUrlAsync(
                        url, cancellationToken);
                    string installed = (!install.Success
                        ? new JObject { ["success"] = false, ["error"] = install.Error ?? "install_failed" }
                        : new JObject
                    {
                        ["success"] = true,
                        ["name"] = install.Skill.Key,
                        ["display_name"] = install.Skill.DisplayName,
                        ["description"] = install.Skill.Description ?? string.Empty,
                        ["message"] = "技能已安装，可直接用 read_skill 读取正文"
                    }).ToString(Formatting.None);
                    return installed;
                }

                // 移动端不支持执行命令/脚本：直接在权限通知栏提示用户，用户确认后由主循环切断流式传输，
                // 避免 AI 因混淆桌面端记忆反复调用无法执行的功能。
                if (name == "enable_agent_mode")
                {
                    if (_permissionBlockedResult != null) return _permissionBlockedResult;
                    if (!CommandBridgeService.IsSupported) return new JObject { ["success"] = false, ["error"] = "unsupported_device" }.ToString(Formatting.None);
                    var root = await GetWorkingFolderAsync(workingFolderResolver);
                    if (root == null && _workingDirectoryCallback != null)
                    {
                        string choice = await TaskCancellation.WaitAsync(_workingDirectoryCallback(), cancellationToken);
                        if (string.IsNullOrEmpty(choice) || choice.StartsWith("permission:", StringComparison.Ordinal))
                            return _permissionBlockedResult = ToolPermissionResult.FromDirectoryChoice(choice);
                        root = await GetWorkingFolderAsync(workingFolderResolver);
                    }
                    if (root == null) return _permissionBlockedResult = ToolPermissionResult.FromDirectoryChoice(null);
                    _agentMode = true;
                    return new JObject { ["success"] = true, ["agent_mode"] = true,
                        ["guidance"] = AgentFileTools.Guidance,
                        ["client_skills"] = await LocalSkillService.BuildRequestContextAsync(null, cancellationToken, true) }.ToString(Formatting.None);
                }
                if (!CommandBridgeService.IsSupported && IsUnsupportedMobileTool(name))
                    return await PromptUnsupportedMobileToolAsync(name, args);

                if (AgentFileTools.IsTool(name) && !_agentMode)
                    return new JObject { ["success"] = false, ["error"] = "agent_mode_required",
                        ["message"] = "Call enable_agent_mode before using code tools." }.ToString(Formatting.None);

                var resolvedFolder = await GetWorkingFolderAsync(workingFolderResolver);
                bool safeWorkspaceCall = SafeWorkspaceService.CanExecute(resolvedFolder, name, args);
                bool requiresPermission = !safeWorkspaceCall && (IsSensitiveTool(name, args) ||
                    (SafeWorkspaceService.IsDefault(resolvedFolder) && name != "cxrai_setting"));
                if (_officialMode)
                {
                    if (string.Equals(name, "set_working_directory", StringComparison.OrdinalIgnoreCase))
                        return "当前对话不支持该工具。";

                    if (requiresPermission)
                    {
                        if (_permissionBlockedResult != null) return _permissionBlockedResult;
                        string permissionKey = BuildPermissionKey(name, args);
                        if (name == "run_command" || name == "sandbox_exec" || !_grantedPermissions.Contains(permissionKey))
                        {
                            if (_permissionCallback == null)
                                return _permissionBlockedResult = ToolPermissionResult.Serialize(ToolPermissionDecision.Ignored);
                            string description = BuildPermissionDescription(name, args);
                            string fullDetail = BuildPermissionFullDetail(name, args);
                            ToolPermissionDecision decision = await TaskCancellation.WaitAsync(_permissionCallback(name, description, fullDetail), cancellationToken);
                            if (!ToolPermissionResult.IsAllowed(decision))
                                return _permissionBlockedResult = ToolPermissionResult.Serialize(decision);
                            _grantedPermissions.Add(permissionKey);
                        }
                    }

                    var officialFolder = resolvedFolder;
                    if (officialFolder == null)
                        return "尚未设置工作目录。请先在 + 菜单中开启「Agent 模式」并选择工作目录。";
                    cancellationToken.ThrowIfCancellationRequested();
                    string officialResult = await OfficialTools.ExecuteAsync(name, args, officialFolder, cancellationToken, localDelivery: true);
                    return officialResult;
                }

                if (string.Equals(name, "set_working_directory", StringComparison.OrdinalIgnoreCase))
                {
                    if (_permissionBlockedResult != null) return _permissionBlockedResult;
                    if (_workingDirectoryCallback == null)
                        return "当前环境不支持选择文件夹";
                    try
                    {
                        string path = await TaskCancellation.WaitAsync(_workingDirectoryCallback(), cancellationToken);
                        if (string.IsNullOrEmpty(path) || path.StartsWith("permission:", StringComparison.Ordinal))
                            return _permissionBlockedResult = ToolPermissionResult.FromDirectoryChoice(path);
                        return "已设置工作目录：" + path + "。read_file / write_file / list_files 等工具都将在此目录内操作。";
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        return "设置工作目录出错: " + ex.Message;
                    }
                }

                if (requiresPermission)
                {
                    if (_permissionBlockedResult != null) return _permissionBlockedResult;
                    string permissionKey = BuildPermissionKey(name, args);
                    if (name == "run_command" || name == "sandbox_exec" || !_grantedPermissions.Contains(permissionKey))
                    {
                        if (_permissionCallback == null)
                            return _permissionBlockedResult = ToolPermissionResult.Serialize(ToolPermissionDecision.Ignored);
                        string description = BuildPermissionDescription(name, args);
                        string fullDetail = BuildPermissionFullDetail(name, args);
                        ToolPermissionDecision decision = await TaskCancellation.WaitAsync(_permissionCallback(name, description, fullDetail), cancellationToken);
                        if (!ToolPermissionResult.IsAllowed(decision))
                            return _permissionBlockedResult = ToolPermissionResult.Serialize(decision);
                        _grantedPermissions.Add(permissionKey);
                    }
                }

                cancellationToken.ThrowIfCancellationRequested();
                // cxrai_setting 不涉及文件，无需工作目录
                if (string.Equals(name, "cxrai_setting", StringComparison.OrdinalIgnoreCase))
                {
                    string officialResult = await OfficialTools.ExecuteAsync(name, args, null, cancellationToken);
                    return officialResult;
                }

                var workingFolder = resolvedFolder;
                if (workingFolder == null)
                    return "尚未设置工作目录。请先调用 set_working_directory 让用户选择一个目录。";

                // 官方 12 种能力：统一走 OfficialTools（文件/文档/脚本/图表全部在客户端执行）
                if (IsOfficialToolName(name))
                {
                    string officialResult = await OfficialTools.ExecuteAsync(name, args, workingFolder, cancellationToken, localDelivery: true);
                    return officialResult;
                }

                string result;
                switch (name)
                {
                    case "read_document":
                        result = await LocalComputerService.Instance.ReadDocumentAsync(workingFolder, Value(args, "name"));
                        break;
                    case "write_document":
                        string documentName = Value(args, "name");
                        result = await OfficialTools.ExecuteAsync("create_artifact", new JObject { ["file_name"] = documentName,
                            ["format"] = System.IO.Path.GetExtension(documentName).TrimStart('.').ToLowerInvariant(), ["content"] = Value(args, "content") }, workingFolder, cancellationToken, localDelivery: true);
                        break;
                    case "create_folder":
                        result = await LocalComputerService.Instance.CreateFolderAsync(workingFolder, Value(args, "path"));
                        break;
                    case "delete_folder":
                        result = await LocalComputerService.Instance.DeleteFolderAsync(workingFolder, Value(args, "path"));
                        break;
                    case "run_command":
                        result = await ExecuteRunCommandAsync(args, workingFolder, cancellationToken);
                        break;
                    default:
                        result = "错误：未知工具 \"" + name + "\"";
                        break;
                }

                return result;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                return "工具执行出错：" + ex.Message;
            }
        }

        /// <summary>仅能通过 full-trust 辅助进程执行、移动端不支持的客户端工具。</summary>
        private static bool IsUnsupportedMobileTool(string name)
        {
            return string.Equals(name, "run_command", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "sandbox_exec", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 移动端不支持的功能：在权限通知栏向用户说明并征得确认，返回哨兵值让主循环切断流式传输。
        /// </summary>
        private async Task<string> PromptUnsupportedMobileToolAsync(string name, JObject args)
        {
            string toolLabel = string.Equals(name, "run_command", StringComparison.OrdinalIgnoreCase)
                ? "执行命令"
                : "执行脚本";
            string description = "AI 请求「" + toolLabel + "」，但当前设备（移动端）不支持此功能，无法执行。" +
                "是否停止本次回复？如需在电脑上使用该功能，请在其他设备上打开同一对话。";

            if (_permissionCallback != null)
            {
                try
                {
                    await _permissionCallback(name, description, string.Empty);
                }
                catch
                {
                }
            }

            return UnsupportedMobileStopMarker;
        }

        private static async Task<StorageFolder> GetWorkingFolderAsync(Func<Task<StorageFolder>> workingFolderResolver)
        {
            if (workingFolderResolver == null)
                return null;
            try
            {
                return await workingFolderResolver();
            }
            catch
            {
                return null;
            }
        }

        private static async Task<string> ExecuteRunCommandAsync(JObject args, StorageFolder workingFolder, CancellationToken cancellationToken)
        {
            if (!CommandBridgeService.IsSupported)
                return "当前环境（移动端）不支持执行命令。";

            string command = Value(args, "command");
            if (string.IsNullOrWhiteSpace(command))
                return "错误：command 不能为空";

            string cwd = null;
            string relativeCwd = Value(args, "cwd");
            if (!string.IsNullOrWhiteSpace(relativeCwd))
            {
                var segments = SafeRelativeSegments(relativeCwd);
                if (segments == null)
                    return "错误：cwd 无效（不允许绝对路径、盘符或 .. 穿越）";
                cwd = workingFolder.Path.TrimEnd('\\') + "\\" + string.Join("\\", segments);
            }
            else
            {
                cwd = workingFolder.Path;
            }

            int timeoutMs = 30000;
            string timeoutText = Value(args, "timeout_seconds");
            if (!string.IsNullOrWhiteSpace(timeoutText) && int.TryParse(timeoutText, out int timeoutSeconds))
                timeoutMs = timeoutSeconds * 1000;

            bool elevated = false;
            JToken elevatedToken = args?["elevated"];
            if (elevatedToken != null)
            {
                if (elevatedToken.Type == JTokenType.Boolean)
                    elevated = elevatedToken.Value<bool>();
                else
                    bool.TryParse(elevatedToken.Value<string>(), out elevated);
            }

            try
            {
                if (!elevated && string.IsNullOrWhiteSpace(relativeCwd))
                {
                    string opened = await ArtifactDelivery.TryOpenAsync(command, workingFolder, cancellationToken);
                    if (opened != null) return opened;
                }
                // 权限不足时 RunCommandAsync 已自动以管理员权限重试（弹 UAC），此处只需呈现结果
                var result = await CommandBridgeService.Instance.RunCommandAsync(command, cwd, timeoutMs, cancellationToken, elevated);

                var builder = new StringBuilder();
                if (!result.Success)
                {
                    builder.Append("命令执行失败");
                    if (!string.IsNullOrEmpty(result.Error))
                        builder.Append("：" + result.Error);
                    if (result.ElevationRequired)
                        builder.Append("（需要管理员权限，请在系统授权窗口点击\"是\"后重试）");
                    return builder.ToString();
                }

                string privilegeNote = elevated
                    ? "，管理员权限"
                    : (result.RetriedElevated ? "，已自动以管理员权限重试成功" : "");
                builder.Append("命令已执行（退出码 " + result.ExitCode + "，目录 " + cwd + privilegeNote + "）");
                if (!string.IsNullOrWhiteSpace(result.Stdout))
                    builder.Append("\n【输出】\n").Append(result.Stdout.TrimEnd());
                if (!string.IsNullOrWhiteSpace(result.Stderr))
                    builder.Append("\n【错误输出】\n").Append(result.Stderr.TrimEnd());
                if (result.ExitCode != 0 && string.IsNullOrWhiteSpace(result.Stdout) && string.IsNullOrWhiteSpace(result.Stderr))
                    builder.Append("\n（命令无输出）");

                string output = builder.ToString();
                if (output.Length > 6000) output = output.Substring(0, 6000) + "\n…[输出过长，已截断]";
                string declared = Value(args, "output_path");
                if (result.ExitCode == 0 && !string.IsNullOrEmpty(declared))
                {
                    var receipt = new JObject { ["success"] = true, ["exit_code"] = 0, ["output"] = output };
                    await ArtifactDelivery.RecordOutputAsync(receipt, workingFolder, declared, true);
                    if (receipt["artifact_path"] == null) { receipt["success"] = false; receipt["artifact_error"] = "声明的交付文件不存在或不在授权目录中。"; }
                    return receipt.ToString(Formatting.None);
                }
                return output;
            }
            catch (OperationCanceledException)
            {
                return "命令执行已被取消。";
            }
            catch (Exception ex)
            {
                return "命令执行失败: " + ex.Message;
            }
        }

        private static List<string> SafeRelativeSegments(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;
            path = path.Replace('\\', '/').Trim();
            if (path.StartsWith("/") || path.Contains(":"))
                return null;

            var segments = new List<string>();
            foreach (string raw in path.Split('/'))
            {
                string segment = raw.Trim();
                if (segment.Length == 0 || segment == ".")
                    continue;
                if (segment == "..")
                    return null;
                segment = segment.TrimStart('.');
                char[] invalid = { '<', '>', ':', '"', '/', '\\', '|', '?', '*' };
                foreach (char c in invalid)
                    segment = segment.Replace(c.ToString(), string.Empty);
                segment = segment.Trim();
                if (segment.Length == 0)
                    return null;
                segments.Add(segment);
            }
            return segments.Count > 0 ? segments : null;
        }

        private static string Value(JObject args, string key)
        {
            return args?[key]?.Value<string>() ?? string.Empty;
        }

        /// <summary>有界分页目录，不把全部安装技能的大段描述一次返回。</summary>
        private async System.Threading.Tasks.Task<string> BuildSkillListResultAsync(int offset)
        {
            IReadOnlyList<SkillDescriptor> skills = await SkillRegistryService.Instance.GetSkillsAsync();
            return SkillPromptPolicy.ListResult(skills.Select(skill => new SkillDescriptor
            {
                Key = skill.Key, DisplayName = skill.DisplayName, Description = skill.Description,
                IsEnabled = skill.EnabledForMode(_agentMode)
            }).ToList(), offset);
        }

        private static string SummarizeArgs(string toolName, JObject args)
        {
            if (args == null)
                return string.Empty;
            foreach (string key in new[] { "query", "path", "name", "file_id", "from", "command", "url", "title" })
            {
                string value = Value(args, key);
                if (!string.IsNullOrEmpty(value))
                    return "\"" + value + "\"";
            }
            return string.Empty;
        }

        private static bool IsOfficialToolName(string name)
        {
            if (AgentFileTools.IsTool(name)) return true;
            // cxrai_setting：工具名大小写不敏感
            if (string.Equals(name, "cxrai_setting", StringComparison.OrdinalIgnoreCase))
                return true;
            switch (name)
            {
                case "read_file":
                case "transform_file":
                case "edit_file":
                case "create_artifact":
                case "sandbox_exec":
                case "list_files":
                case "write_file":
                case "copy_file":
                case "move_file":
                case "delete_file":
                case "insert_image":
                case "update_sheet":
                case "cxrai_setting":
                    return true;
                default:
                    return false;
            }
        }

        private static bool IsSensitiveTool(string name, JObject args)
        {
            // cxrai_setting：仅对「联网同步 / 删除后果」的 set 与 action 弹权限栏
            if (string.Equals(name, "cxrai_setting", StringComparison.OrdinalIgnoreCase))
            {
                string action = Value(args, "action");
                string settingName = Value(args, "name");
                return SettingsToolService.IsSensitiveAction(action, settingName);
            }
            if (string.Equals(name, "edit_code", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "edit_file", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "create_artifact", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "sandbox_exec", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "insert_image", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "update_sheet", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "copy_file", StringComparison.OrdinalIgnoreCase)
                // 安装技能会联网下载并写入本机技能目录，属于改变本机状态的操作
                || string.Equals(name, "install_skill", StringComparison.OrdinalIgnoreCase))
                return true;
            return string.Equals(name, "write_file", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "write_document", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "delete_file", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "delete_folder", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "move_file", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "run_command", StringComparison.OrdinalIgnoreCase);
        }

        private static string BuildPermissionKey(string name, JObject args)
        {
            if (name == "edit_code") return "edit_code:" + args.ToString(Formatting.None);
            switch (name)
            {
                case "write_file":
                    return "write_file:" + Value(args, "file_id");
                case "write_document":
                    return "write_document:" + Value(args, "name");
                case "delete_file":
                case "delete_folder":
                    return name + ":" + Value(args, "file_id") + "|" + Value(args, "path");
                case "copy_file":
                    return "copy_file:" + args.ToString(Formatting.None);
                case "move_file":
                    return "move_file:" + Value(args, "from");
                case "edit_file":
                    return "edit_file:" + Value(args, "file_id");
                case "create_artifact":
                    return "create_artifact:" + Value(args, "format");
                case "sandbox_exec":
                    return name + ":" + args.ToString(Formatting.None);
                case "install_skill":
                    return "install_skill:" + Value(args, "url");
                case "insert_image":
                    return "insert_image:" + args.ToString(Formatting.None);
                case "update_sheet":
                    return "update_sheet:" + Value(args, "file_id");
                case "run_command":
                    return name + ":" + args.ToString(Formatting.None);
                default:
                    return name;
            }
        }

        /// <summary>权限弹窗「查看完整命令」的内容：sandbox_exec / run_command 返回完整脚本/命令，其余为空。</summary>
        private static string BuildPermissionFullDetail(string name, JObject args)
        {
            if (name == "edit_code") return args.ToString(Formatting.Indented);
            if (string.Equals(name, "sandbox_exec", StringComparison.OrdinalIgnoreCase))
                return args.ToString(Formatting.Indented);
            if (string.Equals(name, "run_command", StringComparison.OrdinalIgnoreCase))
                return args.ToString(Formatting.Indented);
            if (string.Equals(name, "cxrai_setting", StringComparison.OrdinalIgnoreCase))
                return args?["value"]?.ToString() ?? string.Empty;
            if (string.Equals(name, "install_skill", StringComparison.OrdinalIgnoreCase))
                return "技能安装地址：\n" + Value(args, "url")
                    + "\n将从该地址下载 SKILL.md 并写入本机技能目录，安装后该技能可被 read_skill 读取。";
            return string.Empty;
        }

        private static string BuildPermissionDescription(string name, JObject args)
        {
            if (name == "edit_code") return "修改源码：" + Value(args, "path");
            switch (name)
            {
                case "cxrai_setting":
                {
                    string action = Value(args, "action");
                    string settingName = Value(args, "name");
                    string value = args?["value"]?.ToString() ?? string.Empty;
                    if (string.Equals(action, "action", StringComparison.OrdinalIgnoreCase))
                        return "执行应用设置操作：" + settingName + "（涉及删除/清理后果，请确认）";
                    if (string.Equals(action, "set", StringComparison.OrdinalIgnoreCase))
                        return "修改应用设置：" + settingName + (string.IsNullOrEmpty(value) ? "" : " = " + value) + "（涉及联网同步，请确认）";
                    return "操作应用设置：" + action + " " + settingName;
                }
                case "write_file":
                {
                    string fileName = Value(args, "file_id");
                    string content = Value(args, "content");
                    int preview = Math.Min(content.Length, 80);
                    string snippet = preview > 0
                        ? content.Substring(0, preview) + (content.Length > 80 ? "…" : string.Empty)
                        : string.Empty;
                    return "写入文件：" + fileName + "（工作目录）\n内容预览：" + snippet;
                }
                case "write_document":
                {
                    string fileName = Value(args, "name");
                    string content = Value(args, "content");
                    int preview = Math.Min(content.Length, 80);
                    string snippet = preview > 0
                        ? content.Substring(0, preview) + (content.Length > 80 ? "…" : string.Empty)
                        : string.Empty;
                    return "生成/覆盖写入文档：" + fileName + "（工作目录）\n内容预览：" + snippet;
                }
                case "edit_file":
                {
                    int count = 0;
                    if (args?["replacements"] is JArray replacements)
                        count = replacements.Count;
                    return "修改文件：" + Value(args, "file_id") + "（工作目录）\n共 " + count + " 组文本替换，会覆盖原文件";
                }
                case "create_artifact":
                    return "创建工作区文件（" + Value(args, "format") + " 格式，工作目录）\n内容预览：" + Truncate(Value(args, "content"), 80);
                case "sandbox_exec":
                    return "执行 PowerShell 脚本：\n" + Truncate(Value(args, "script"), 80) + "\n（在客户端电脑上真实执行，请确认脚本安全）";
                case "insert_image":
                    return "向 Word/PPT 文档插入图片：\n文档 " + Value(args, "file_id") + "\n图片 " + Value(args, "image_file") + "（工作目录，会覆盖保存）";
                case "update_sheet":
                    return "更新 Excel：" + Value(args, "file_id") + "（写入单元格/公式/图表，会覆盖保存）";
                case "copy_file":
                    return "复制文件：\n" + Value(args, "from") + "\n→ " + Value(args, "to") + "（工作目录）";
                case "delete_file":
                    return "删除文件：" + Value(args, "file_id") + "（工作目录内，不可撤销）";
                case "delete_folder":
                    return "删除文件夹及其全部内容：" + Value(args, "path") + "（工作目录内，不可撤销）";
                case "move_file":
                    return "移动/重命名文件：\n" + Value(args, "from") + "\n→ " + Value(args, "to");
                case "run_command":
                    return "执行命令：\n" + Value(args, "command") + "\n（在客户端电脑上真实执行，请确认命令安全）";
                case "install_skill":
                    return "安装技能：\n" + Value(args, "url") + "\n（联网下载并写入本机技能目录）";
                default:
                    return name;
            }
        }

        private static string Truncate(string value, int length)
        {
            if (value == null)
                return string.Empty;
            if (value.Length <= length)
                return value;
            return value.Substring(0, length) + "…";
        }

        /// <summary>把一轮工具调用归一化为签名，用于识别完全重复的循环调用。</summary>
        private static string BuildToolSignature(List<ToolCallInfo> toolCalls)
        {
            var parts = new List<string>(toolCalls.Count);
            foreach (ToolCallInfo call in toolCalls)
                parts.Add((call.Name ?? string.Empty) + "|" + (call.Arguments ?? string.Empty));
            parts.Sort(StringComparer.Ordinal);
            return string.Join(";;", parts);
        }

        /// <summary>
        /// 请求体超过估算 token 预算时，删除较早的「assistant tool_calls + tool 结果」整块历史
        /// （保留最近 <see cref="KeepRecentToolExchanges"/> 轮），在原位插入一条系统说明。
        /// 必须成块删除：只删 tool 结果会留下没有对应 tool_call 的孤儿消息，部分网关会直接报 400。
        /// </summary>
        private static void CompactToolHistory(List<JObject> messages)
        {
            if (messages == null || messages.Count == 0)
                return;
            if (ContextCompressionService.EstimateTokens(messages) <= MaxRequestEstimateTokens)
                return;

            var exchangeStarts = new List<int>();
            for (int index = 0; index < messages.Count; index++)
            {
                var toolCalls = messages[index]["tool_calls"] as JArray;
                if (toolCalls != null && toolCalls.Count > 0)
                    exchangeStarts.Add(index);
            }

            if (exchangeStarts.Count <= KeepRecentToolExchanges + 1)
                return;

            int removeFrom = exchangeStarts[0];
            int removeToIndex = exchangeStarts.Count - KeepRecentToolExchanges;
            int removeTo = exchangeStarts[removeToIndex];
            if (removeTo <= removeFrom)
                return;

            int removedExchanges = removeToIndex;
            messages.RemoveRange(removeFrom, removeTo - removeFrom);
            messages.Insert(removeFrom, new JObject
            {
                ["role"] = "system",
                ["content"] = "（为节省上下文，此前的 " + removedExchanges + " 轮工具调用及其结果已省略；这些操作均已在本机实际执行完成。如确实需要旧结果，请重新调用相关工具。）"
            });
            LogToolEvent("context_compacted", removedExchanges);
        }

        /// <summary>
        /// 工具结果写入请求前一次性限长。此后所有请求不再回改历史消息，
        /// 保证请求前缀 append-only，命中上游前缀缓存（旧实现会每轮渐进截断旧结果，导致缓存全失效）。
        /// </summary>
        private static string CapToolResult(string result)
        {
            if (string.IsNullOrEmpty(result) || result.Length <= MaxToolResultChars)
                return result;
            return result.Substring(0, MaxToolResultChars) + "\n…[结果过长，已截断]";
        }

        // ── 内部类型 ─────────────────────────────────────────────────────────

        private sealed class ToolApiException : Exception
        {
            public ToolApiException(string message) : base(message)
            {
            }
        }

        private sealed class ToolCallAccumulator
        {
            public string Id;
            public string Name;
            public readonly StringBuilder Arguments = new StringBuilder();
        }

        private sealed class ToolCallInfo
        {
            public string Id;
            public string Name;
            public string Arguments;
        }

        private sealed class StreamRoundResult
        {
            public string Content;
            public string Reasoning;
            public string Error;
            public bool Retryable;
            public List<ToolCallInfo> ToolCalls = new List<ToolCallInfo>();
        }

        public sealed class ConversationResult
        {
            public bool Success { get; set; }
            public string Error { get; set; }
        }
    }
}
