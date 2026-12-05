using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation.Metadata;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Media.SpeechRecognition;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Windows.System.Profile;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Documents;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Markup;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Navigation;
using Windows.UI.ViewManagement;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using CX_RAI.Helpers;
using CX_RAI.Models;
using CX_RAI.Services;

namespace CX_RAI.Views
{
    public sealed partial class ChatPage : Page
    {
        private string _sessionId;
        internal string ActivitySessionId => _sessionId;
        internal Newtonsoft.Json.Linq.JObject ActivityContext => new Newtonsoft.Json.Linq.JObject {
            ["selectedModel"] = _selectedModel, ["thinkingMode"] = ServerConfig.GetThinkingModeEnabled(),
            ["reasoningProfile"] = ServerConfig.GetReasoningProfile(), ["agentMode"] = _workingDirectoryEnabled,
            ["selectedSkills"] = new Newtonsoft.Json.Linq.JArray(_selectedSkills)
        };
        private ResearchOptions _researchOptions;
        private string _researchAccount;
        private bool _researchDialogOpen;
        private ResearchProgressState _researchProgress = new ResearchProgressState();
        private ResearchProgressCard _researchProgressCard;
        private StackPanel _streamActivityPanel;
        private ToolActivityState _toolActivities = new ToolActivityState();
        private readonly Dictionary<string, Tuple<TextBlock, TextBlock>> _streamToolRows = new Dictionary<string, Tuple<TextBlock, TextBlock>>();
        private bool _researchRenderPending;
        private List<ChatMessage> _messages = new List<ChatMessage>();
        private bool _isStreaming = false;
        private bool _isSending;
        private bool _isRecognizingSpeech;
        private bool _isCompressingContext;
        private string _selectedModel = "auto";
        private readonly StringBuilder _currentAiContent = new StringBuilder();
        private readonly AttachmentReplyPolicy _attachmentReplyPolicy = new AttachmentReplyPolicy();
        private bool _streamAnswerReplaced;
        private readonly StringBuilder _currentAiReasoning = new StringBuilder();
        private readonly List<string> _currentSearchImages = new List<string>();
        private bool _showSearchImagesForCurrentRequest;
        private readonly object _streamContentLock = new object();
        private bool _isStreamRenderPending;
        private StackPanel _currentAiContainer;
        private ProgressRing _thinkingRing;
        private FrameworkElement _currentStreamContent;
        private ChatMessage _streamSelectionMessage;
        private Button _currentReasoningToggle;
        private TextBlock _currentReasoningTextBlock;
        private FontIcon _currentReasoningArrow;
        private ChatAttachment _pendingAttachment;
        private Windows.Storage.StorageFile _pendingFile;
        private StorageFolder _sharedFileStagingFolder;
        private StorageFolder _clipboardAttachmentFolder;
        private string _streamError;
        private ChatMessage _customStreamDraft;
        private Task _customDraftSync = Task.CompletedTask;
        private DateTime _customDraftSyncedAt;
        private Guid _finalizingStreamId;
        private bool _importingAttachment;
        private StorageFolder _workingDirectoryFolder;
        private string _pendingWorkingDirectoryToken;
        private bool _workingDirectoryEnabled;
        private StorageFolder _rememberedWorkingDirectoryFolder;
        private bool _isNavigatedAway = false;
        private bool _isTemporaryChat;
        private bool _isCustomLocalChat;
        private string _sessionKind;
        private object _pendingScrollRequest;
        private bool _followingConversation = true;
        private double _lastConversationOffset;
        private bool _isStandaloneSuspensionSubscribed;
        private int _lastRenderedContentLength;
        private const int RichStreamRenderMinIntervalMs = 100;
        private long _lastRichStreamRenderTimestamp;
        private bool _richStreamRenderDirty;
        private bool _previewLayoutPending;
        private readonly StreamTextReveal _streamTextReveal = new StreamTextReveal();
        private ChatTurnDiagnostics _activeTurnDiagnostics;
        private int _sessionLoadVersion;
        private Guid _activeStreamId;
        private TextBlock _thinkingStatusText;
        private Button _thinkingStatusToggle;
        private bool _thinkingStatusExpanded;
        private Border _imageGenerationStatusBubble;
        private ProgressRing _imageGenerationRing;
        private TextBlock _imageGenerationStatusText;
        private string _selectedModelDisplayName = UiText.T("智能模型");
        private ChatMessage _quotedMessage;
        private int _editingMessageIndex = -1;
        private Flyout _skillSuggestionFlyout;
        private bool _skillSuggestionOpen;
        private bool _skillSuggestionUsesFlyout = true;
        private int _skillMentionStart = -1;
        private int _skillMentionCaret;
        private int _skillSuggestionVersion;
        private bool _suppressSkillSuggestions;
        private bool _skillSuggestionsFromMenu;
        private string _dismissedSkillSuggestionText;
        private StackPanel _desktopSkillPanel;
        private readonly StackPanel _skillPickerOptions = new StackPanel();
        private StackPanel _desktopSkillListPanel;
        private TextBlock _desktopSkillHeader;
        private Button _desktopInternetSearchMenuButton;
        private Button _desktopCompressContextMenuButton;
        private Button _desktopAutoCompressMenuButton;
        /// <summary>@ 菜单前缀：技能行的 Tag 用 skill_&lt;name&gt;，与工作模式开关（local/thinking/internet）区分。</summary>
        private const string SkillMenuTagPrefix = "skill_";
        /// <summary>@ 菜单里已建立的技能行（桌面端），用于同步勾选状态。</summary>
        private readonly Dictionary<string, Button> _desktopSkillButtons = new Dictionary<string, Button>(StringComparer.Ordinal);
        /// <summary>
        /// 当前选中的技能键集合（保序）。支持同时选择多个技能，常驻保留直到用户显式取消。
        /// </summary>
        private readonly List<string> _selectedSkills = new List<string>();
        private readonly Dictionary<Button, TextBlock> _desktopMenuLabels = new Dictionary<Button, TextBlock>();
        private readonly Dictionary<Button, FontIcon> _desktopMenuChecks = new Dictionary<Button, FontIcon>();

        /// <summary>重新编辑：被替换的旧用户消息 id（待新回复成功后上报服务端 regeneration 折叠）。</summary>
        private string _regenerationPendingMessageId;
        /// <summary>重新编辑：旧用户消息对应的旧 AI 回复 id（配合记录，可为 null）。</summary>
        private string _regenerationPendingReplyId;
        /// <summary>本次流式对话生成的助手消息 id（服务端 done 事件携带 message_id 时捕获）。</summary>
        private string _newAssistantMessageId;
        private TaskCompletionSource<ToolPermissionDecision> _toolPermissionTcs;
        private string _toolPermissionToolName;
        private readonly HashSet<string> _alwaysAllowedTools = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _sessionArtifacts = new List<string>();
        private readonly HashSet<string> _renderedArtifactFileIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Decoration builders may outlive navigation. Do not snapshot a view while
        // an artifact link is still being resolved; the next visit will rebuild it.
        private int _pendingDecorationBuilds;
        private Dictionary<string, List<string>> _artifactFilesByContent = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        private List<string> _legacyArtifactFileIds = new List<string>();
        private Dictionary<string, List<SettingChange>> _settingChangesByContent = new Dictionary<string, List<SettingChange>>(StringComparer.Ordinal);

        /// <summary>
        /// 会话装饰数据缓存（产物链接映射、设置修改记录）。
        /// 这两份数据原先在 DisplaySessionMessages 里用 .GetAwaiter().GetResult() 同步读取文件，
        /// 在 UI 线程上阻塞磁盘 IO 造成页面切换卡顿；现改为异步预取 + 缓存命中同步使用。
        /// 键为会话 id，页面实例销毁即随之释放；保存后由 InvalidateDecorationCache 显式失效。
        /// </summary>
        private readonly Dictionary<string, Tuple<Dictionary<string, List<string>>, List<string>>> _artifactDecorationCache =
            new Dictionary<string, Tuple<Dictionary<string, List<string>>, List<string>>>(StringComparer.Ordinal);
        private readonly Dictionary<string, Dictionary<string, List<SettingChange>>> _settingChangeDecorationCache =
            new Dictionary<string, Dictionary<string, List<SettingChange>>>(StringComparer.Ordinal);
        /// <summary>正在异步预取装饰数据的会话（防重入，避免同一会话并发预取）。</summary>
        private readonly HashSet<string> _decorationWarmupInFlight = new HashSet<string>(StringComparer.Ordinal);
        private StackPanel _lastReplyWrapper;
        private string _permissionSessionId;
        private readonly Dictionary<ChatMessage, string> _messageFeedback = new Dictionary<ChatMessage, string>();
        private readonly List<ChatMessage> _pendingConversationMessages = new List<ChatMessage>();
        private int _conversationRenderIndex;
        private string _conversationRenderScope;
        private TaskCompletionSource<bool> _conversationRenderCompletion;
        private static readonly Regex MarkdownImageRegex = new Regex(@"!\[([^\]]*)\]\(((?:[^\s()]|\([^()]*\))+)(?:\s+""[^""]*"")?\)", RegexOptions.Compiled);

        private double ChatFontSize => ServerConfig.GetChatFontSize();
        private static bool Uses14393Compatibility => ServerConfig.Is14393CompatibilityModeForced();
        private static bool IsOcrAvailable => !ServerConfig.Get14393CompatibilityModeEnabled();
        private static bool IsTextSelectionAvailable =>
            !ServerConfig.Get14393CompatibilityModeEnabled() &&
            ApiInformation.IsPropertyPresent("Windows.UI.Xaml.Controls.TextBlock", "IsTextSelectionEnabled");
        private static bool IsContextFlyoutAvailable =>
            ApiInformation.IsPropertyPresent("Windows.UI.Xaml.UIElement", "ContextFlyout");

        private sealed class GeneratedImagePreviewContext
        {
            public string ImageUrl { get; set; }
            public bool IsExternalImage { get; set; }
            public Image Image { get; set; }
            public StackPanel LoadingPanel { get; set; }
            public ProgressRing LoadingRing { get; set; }
            public TextBlock LoadingText { get; set; }
            public Button PreviewButton { get; set; }
            public bool IsLoading { get; set; }
            public bool IsLoaded { get; set; }
            public string SessionId { get; set; }
            public string Scope { get; set; }
            public int RenderVersion { get; set; }
        }

        private sealed class SearchImagePreviewState
        {
            public Task<BitmapImage> Loading { get; set; }
            public WeakReference<BitmapImage> Bitmap { get; set; }
            public bool Failed { get; set; }
        }

        private readonly Dictionary<string, SearchImagePreviewState> _searchImagePreviews =
            new Dictionary<string, SearchImagePreviewState>(StringComparer.Ordinal);

        public ChatPage()
        {
            this.InitializeComponent();
            ConfigureMdl2Presentation();
            InitializeDecisionWorkspace();
            InitializeChatTurnNavigation();
            WorkingDirectoryPreview.RegisterPropertyChangedCallback(UIElement.VisibilityProperty,
                (sender, property) => UpdateComposerContextVisibility());
            ConversationSelection.IsSelectionEnabled = true;
            MessagePanel.SizeChanged += UpdateAssistantColumnWidths;
            MessageScrollViewer.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(MessageScrollViewer_WheelChanged), true);
            MessageScrollViewer.SizeChanged += (sender, args) =>
            {
                UpdateChatFlowLayout();
                UpdateAssistantColumnWidths(sender, args);
            };
            ConfigureDesktopMenus();
            AllowDrop = true;
            DragOver += InputTextBox_DragOver;
            Drop += InputTextBox_Drop;
            InputTextBox.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(InputTextBox_KeyDown), true);
            SkillSuggestionSurface.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(SkillSuggestions_KeyDown), true);
            AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(ChatPage_PointerPressed), true);
            MessageArea.SizeChanged += (sender, args) =>
            {
                if (SkillSuggestionSurface.Visibility == Visibility.Visible) PositionSkillSuggestions();
            };
            SizeChanged += ChatPage_SizeChanged;
            VoiceInputButton.Visibility = Visibility.Visible;
            UpdateAttachMenuLabels();
            UpdatePreviewLayout();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            try
            {
                base.OnNavigatedTo(e);
                // A restored/new conversation must explicitly opt in again; never inherit another account/session's cost settings.
                _researchOptions = null;
                _researchAccount = null;

                // Stable pages may be reused. An in-flight turn opts out of the
                // Frame's type cache and keeps its own event/buffer ownership.
                NavigationCacheMode = NavigationCacheMode.Enabled;
                _streamOriginScope = null;
                CancelPendingConversationScroll();
                _followingConversation = true;
                _lastConversationOffset = 0;
                CancelConversationRender();
                EnsurePresentationCacheScope();
                _isNavigatedAway = false;
                HideInitialSessionLoading(++_sessionLoadVersion);
                _isTemporaryChat = false;
                _isCustomLocalChat = false;
                _sessionKind = null;
                _sessionId = null;
                ClearConversationRows();
                SetChatFlowMode(false);
                ResetDecisionWorkspace();
                _editingMessageIndex = -1;
                _regenerationPendingMessageId = null;
                _regenerationPendingReplyId = null;
                _newAssistantMessageId = null;
                _workingDirectoryEnabled = false;
                _workingDirectoryFolder = null;
                _pendingWorkingDirectoryToken = null;
                // 技能是输入栏的偏好，不随会话重置；只有用户显式取消才清空。
                UpdateSelectedSkillPreview();
                _skillMenuSignature = null;
                SetLocalComputerToggle(false);
                WorkingDirectoryPreview.Visibility = Visibility.Collapsed;
                SynchronizeCustomModelMenuItem();
                SetSelectedModel(ServerConfig.GetDefaultModel());
                SetThinkingModeToggle(ServerConfig.GetThinkingModeEnabled());
                // 联网搜索：每个新对话默认开启；用户手动关闭只对当前对话生效
                ServerConfig.SetInternetSearchEnabled(true);
                SetInternetSearchToggle(true);
                SetAutoCompressToggle(ServerConfig.GetAutoContextCompressionEnabled());

                ChatService.Instance.OnEventReceived -= ChatService_OnEventReceived;
                ChatService.Instance.OnEventReceived += ChatService_OnEventReceived;
                ChatService.Instance.OnStreamCompleted -= ChatService_OnStreamCompleted;
                ChatService.Instance.OnStreamCompleted += ChatService_OnStreamCompleted;
                ChatService.Instance.OnError -= ChatService_OnError;
                ChatService.Instance.OnError += ChatService_OnError;
                ChatService.Instance.OnSessionDeleted -= ChatService_OnSessionDeleted;
                ChatService.Instance.OnSessionDeleted += ChatService_OnSessionDeleted;
                ChatService.Instance.OnToolPermissionRequested -= OnToolPermissionRequestedHandler;
                ChatService.Instance.OnToolPermissionRequested += OnToolPermissionRequestedHandler;
                ChatService.Instance.OnWorkingDirectoryRequested -= OnWorkingDirectoryRequestedHandler;
                ChatService.Instance.OnWorkingDirectoryRequested += OnWorkingDirectoryRequestedHandler;
            ChatService.Instance.OnClientArtifactCreated -= ChatService_OnClientArtifactCreated;
            ChatService.Instance.OnSettingChanged -= ChatService_OnSettingChanged;
            ChatService.Instance.OnToolAsk -= ChatService_OnToolAsk;
                ChatService.Instance.OnClientArtifactCreated += ChatService_OnClientArtifactCreated;
                ChatService.Instance.OnSettingChanged -= ChatService_OnSettingChanged;
                ChatService.Instance.OnSettingChanged += ChatService_OnSettingChanged;
                ChatService.Instance.OnToolAsk -= ChatService_OnToolAsk;
                ChatService.Instance.OnToolAsk += ChatService_OnToolAsk;
                ChatService.Instance.OnToolHistoryMessage -= ChatService_OnToolHistoryMessage;
                ChatService.Instance.OnToolHistoryMessage += ChatService_OnToolHistoryMessage;

                // 深浅色模式切换：重建对话气泡以应用新主题颜色（代码创建的画笔是静态的，
                // 不会随主题自动变色，需在主题变化时重建）
                if (ApiInformation.IsEventPresent(typeof(FrameworkElement).FullName, "ActualThemeChanged"))
                {
                    ActualThemeChanged -= ChatPage_ActualThemeChanged;
                    ActualThemeChanged += ChatPage_ActualThemeChanged;
                }

                if (Window.Current.Content is Frame rootFrame && ReferenceEquals(rootFrame.Content, this))
                {
                    Application.Current.Suspending -= StandaloneChatPage_Suspending;
                    Application.Current.Suspending += StandaloneChatPage_Suspending;
                    _isStandaloneSuspensionSubscribed = true;
                }

                var sharedFileRequest = e.Parameter as SharedFileChatRequest;
                if (sharedFileRequest != null)
                {
                    DisplaySessionMessages(new List<ChatMessage>());
                }
                else if (e.Parameter is string sessionId && !string.IsNullOrEmpty(sessionId))
                {
                    _sessionId = sessionId;
                    MarkReplyAsRead();
                    await LoadSessionMessagesAsync();
                }
                else if (e.Parameter is SessionInfo session)
                {
                    _sessionId = session.Id;
                    _sessionKind = session.SessionKind;
                    _isCustomLocalChat = CustomLocalChatService.IsLocalSession(session);
                    _isTemporaryChat = string.Equals(session.SessionKind, "temporary", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(session.SessionKind, "temporary_saved", StringComparison.OrdinalIgnoreCase);
                    if (_isCustomLocalChat || IsImportedOfficialSession() || CustomApiConfig.IsCustomModelId(session.Model))
                        SetSelectedModel(session.Model);
                    var mainFrame = Window.Current.Content as Frame;
                    if (mainFrame?.Content is MainPage mainPage)
                    {
                        mainPage.SetTopBarTitle(session.Title, session.SessionKind);
                    }
                    if (!string.IsNullOrEmpty(_sessionId))
                    {
                        MarkReplyAsRead();
                        await LoadSessionMessagesAsync();
                    }
                }
                else if (e.Parameter is ChatAttachment libraryAttachment)
                {
                    DisplaySessionMessages(new List<ChatMessage>());
                    _pendingAttachment = libraryAttachment;
                    _pendingFile = null;
                    AttachmentTypeText.Text = libraryAttachment.Type == "image" ? UiText.T("图片") : UiText.T("文件");
                    AttachmentNameText.Text = libraryAttachment.FileName;
                    AttachmentThumbnail.Source = null;
                    AttachmentThumbnailBorder.Visibility = Visibility.Collapsed;
                    AttachmentFileIconImage.Glyph = FileIconHelper.GetIconGlyph(libraryAttachment.FileName);
                    AttachmentFileIconImage.Visibility = Visibility.Visible;
                    OcrAttachmentButton.Visibility = Visibility.Collapsed;
                    AttachmentPreview.Visibility = Visibility.Visible;
                    var mainFrame = Window.Current.Content as Frame;
                    if (mainFrame?.Content is MainPage mainPage) mainPage.SetTopBarTitle(UiText.T("新建对话"));
                }
                else
                {
                    DisplaySessionMessages(new List<ChatMessage>());
                }
                SynchronizeCustomModelMenuItem();
                if (!_isCustomLocalChat && !string.IsNullOrWhiteSpace(_sessionId))
                    ServerConfig.SetLastOpenedCloudSessionId(_sessionId);
                SetCurrentChatRefreshEnabled(true);
                if (sharedFileRequest != null || !string.Equals(_permissionSessionId, _sessionId, StringComparison.Ordinal))
                {
                    _alwaysAllowedTools.Clear();
                    _permissionSessionId = _sessionId;
                }
                await RestoreWorkingDirectoryAsync();
                await RefreshSelectedSkillsAsync();
                // 无会话参数进入（启动 / 新建对话）时不会走 LoadSessionMessagesAsync，
                // 需在此显式刷新空态，否则空态（logo + 输入框引导）不会显示
                RefreshEmptyState();
                SubscribeClipboardSuggestion();
                if (sharedFileRequest != null && !_isNavigatedAway)
                {
                    await ClearPendingAttachmentAsync();
                    InputTextBox.Text = sharedFileRequest.Text ?? string.Empty;
                    await AddClipboardFilesAsync(sharedFileRequest.Files);
                    if (!_isNavigatedAway && GetPendingAttachmentItems().Count == sharedFileRequest.Files.Count)
                        await SendQuickAskAsync(sharedFileRequest);
                }
            }
            catch (Exception error) when (e.Parameter is SharedFileChatRequest)
            { ((SharedFileChatRequest)e.Parameter).Prepared?.TrySetException(error); }
            catch { }
            finally { (e.Parameter as SharedFileChatRequest)?.Prepared?.TrySetResult(false); }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            DetachObservedTurn();
            _isNavigatedAway = true;
            ConversationSelection.ResetSelection();
            CloseConversationCopy_Click(null, null);
            CloseSkillSuggestions();
            CloseAttachMenu();
            AttachFlyout.Hide();
            SaveRenderedConversation();
            ResetDecisionWorkspace();
            CancelConversationRender();
            UnsubscribeClipboardSuggestion();
            CompleteToolPermission(ToolPermissionDecision.Ignored);
            HideInitialSessionLoading(++_sessionLoadVersion);
            SetCurrentChatRefreshEnabled(false);

            if (_isStreaming && _activeStreamId != Guid.Empty)
            {
                // 生成中切走页面：不再取消请求，让回复在后台继续生成并落盘。
                // 取消请求会让「回复到一半的内容」凭空消失（切回来时内容已丢）。
                // 这里保留 _sessionId/_messages、事件订阅与 _currentAiContent 累积缓冲，
                // 流结束后由 ChatService_OnStreamCompleted 把内容写回会话存储。
                //
                // 关键：必须停掉离屏的 ProgressRing 动画。动画元素即使页面离屏、不再参与渲染，
                // 其动画时钟仍会持续触发 UI 线程/合成器工作，表现为切换页面卡顿；
                // 而一旦置空引用就再也无法停止它（旧写法靠把气泡移出可视树来间接停动画）。
                // 气泡与引用一并保留：本实例随后可能被回收，但保留不会泄漏 UI 资源，
                // 且若该实例仍被导航栈持有，返回时还能继续渲染生成中的内容。
                try
                {
                    if (_thinkingRing != null)
                        _thinkingRing.IsActive = false;
                    if (_imageGenerationRing != null)
                        _imageGenerationRing.IsActive = false;
                }
                catch
                {
                }
                _lastRenderedContentLength = 0;
                _streamTextReveal.Reset();
                _richStreamRenderDirty = false;
                _lastRichStreamRenderTimestamp = 0;
                _isStreamRenderPending = false;
            }
            else
            {
                ClearStreamState(true);
                _isStreaming = false;
                _activeStreamId = Guid.Empty;
                ChatService.Instance.OnEventReceived -= ChatService_OnEventReceived;
                ChatService.Instance.OnStreamCompleted -= ChatService_OnStreamCompleted;
            }

            ChatService.Instance.OnError -= ChatService_OnError;
            ChatService.Instance.OnSessionDeleted -= ChatService_OnSessionDeleted;
            ChatService.Instance.OnToolPermissionRequested -= OnToolPermissionRequestedHandler;
            ChatService.Instance.OnWorkingDirectoryRequested -= OnWorkingDirectoryRequestedHandler;
            if (!_isStreaming && !_isSending)
                ChatService.Instance.OnClientArtifactCreated -= ChatService_OnClientArtifactCreated;
            if (ApiInformation.IsEventPresent(typeof(FrameworkElement).FullName, "ActualThemeChanged"))
                ActualThemeChanged -= ChatPage_ActualThemeChanged;
            if (_isStandaloneSuspensionSubscribed)
            {
                Application.Current.Suspending -= StandaloneChatPage_Suspending;
                _isStandaloneSuspensionSubscribed = false;
            }
        }

        /// <summary>
        /// 深浅色模式切换：重建已渲染的对话气泡并恢复滚动位置。
        /// 代码创建的静态画刷不会随主题变化自动变色，重建是最可靠的统一修复
        /// （背景、文字、推理区、产物链接等全部跟随新主题）。
        /// </summary>
        private void ChatPage_ActualThemeChanged(FrameworkElement sender, object args)
        {
            try
            {
                // 流式生成中不重建（避免打断正在渲染的回复），下次消息起自然使用新主题
                if (_isNavigatedAway || _isStreaming || _isSending || _messages.Count == 0)
                    return;
                double scrollOffset = MessageScrollViewer.VerticalOffset;
                DisplaySessionMessages(_messages);
                _ = Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
                {
                    if (!_isNavigatedAway)
                    {
                        try
                        {
                            MessageScrollViewer.ChangeView(null, scrollOffset, null, true);
                        }
                        catch
                        {
                        }
                    }
                });
            }
            catch
            {
            }
        }

        private async System.Threading.Tasks.Task LoadSessionMessagesAsync(bool preserveScrollPosition = false)
        {
            int loadVersion = _sessionLoadVersion;
            try
            {
                string sessionId = _sessionId;
                if (await TryRestoreLiveTurnAsync()) return;
                if (!_isCustomLocalChat &&
                    ChatService.Instance.TryGetSessionMessagesFromMemory(sessionId, out List<ChatMessage> memoryMessages) &&
                    memoryMessages.Count > 0)
                {
                    if (preserveScrollPosition || !TryRestoreRenderedConversation(sessionId, memoryMessages))
                        DisplaySessionMessages(memoryMessages, deferRendering: true, preserveScrollPosition: preserveScrollPosition);
                    if (!IsImportedOfficialSession()) _ = RefreshSessionMessagesAsync(sessionId, preserveScrollPosition);
                    return;
                }
                if (await RestoreCustomLocalSessionAsync(sessionId))
                {
                    var localMessages = await CustomLocalChatService.Instance.GetMessagesAsync(sessionId);
                    if (IsCurrentSessionLoad(sessionId, loadVersion))
                    {
                        if (preserveScrollPosition || !TryRestoreRenderedConversation(sessionId, localMessages))
                            DisplaySessionMessages(localMessages, deferRendering: true, preserveScrollPosition: preserveScrollPosition);
                    }
                    return;
                }
                var cachedMessages = await ChatService.Instance.LoadSessionMessagesFromCacheAsync(sessionId);
                if (cachedMessages != null && cachedMessages.Count > 0)
                {
                    if (!IsCurrentSessionLoad(sessionId, loadVersion))
                        return;

                    if (preserveScrollPosition || !TryRestoreRenderedConversation(sessionId, cachedMessages))
                        DisplaySessionMessages(cachedMessages, deferRendering: true, preserveScrollPosition: preserveScrollPosition);
                    if (!IsImportedOfficialSession())
                        _ = RefreshSessionMessagesAsync(sessionId, preserveScrollPosition);
                    return;
                }

                ShowInitialSessionLoading(loadVersion);
                var messages = await ChatService.Instance.GetSessionMessagesAsync(sessionId);
                if (!IsCurrentSessionLoad(sessionId, loadVersion))
                    return;

                if (messages != null)
                {
                    DisplaySessionMessages(messages, deferRendering: true, preserveScrollPosition: preserveScrollPosition);
                    _ = ChatService.Instance.SaveSessionMessagesToCacheAsync(sessionId, messages);
                }
            }
            catch { }
            finally
            {
                HideInitialSessionLoading(loadVersion);
            }
        }

        private void RenderSavedResearchProgress(ResearchProgressRecord record)
        {
            record = ResearchProgressState.Bounded(record);
            if (record == null) return; // Legacy turns have no trace; never invent one.
            var card = new ResearchProgressCard();
            card.Render(record.Summary, record.Steps ?? new ResearchProgressStep[0]);
            AddConversationRow(card.Root);
        }

        private Border CreateToolActivityCard(out Tuple<TextBlock, TextBlock> row)
        {
            var title = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 14 };
            var detail = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12,
                FontFamily = new FontFamily("Consolas"), Margin = new Thickness(10, 0, 10, 12), Visibility = Visibility.Collapsed };
            if (IsTextSelectionAvailable) detail.IsTextSelectionEnabled = true;
            var button = new Button { Content = title, Tag = "TransparentComposerSurface", Style = Resources["ToolActivityButtonStyle"] as Style,
                MinHeight = 44, Padding = new Thickness(10, 6, 10, 6), Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
            if (UiStyleService.IsMdl2) RestoreMdl2Control(button);
            button.Click += (sender, args) => ToggleToolActivityDetails(detail);
            var content = new StackPanel(); content.Children.Add(button); content.Children.Add(detail);
            row = Tuple.Create(title, detail);
            var card = new Border { Child = content, Tag = "TransparentComposerSurface", BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch, Background = new SolidColorBrush(Colors.Transparent) };
            button.Click += (sender, args) => CompleteActivityEntrance(card);
            BeginActivityEntrance(card);
            return card;
        }

        private void RenderSavedToolActivities(ChatMessage message)
        {
            var trace = message.ProcessTrace;
            var activities = ToolActivityState.FromTrace(trace);
            if (activities.Count == 0) return;
            ToolActivityGroup group = null;
            var expanded = _expandedSavedToolGroups.GetOrCreateValue(message);
            string content = ChatPresentationPolicy.VisibleContent(message.Content);
            int finalOffset = SavedFinalAnswerOffset(content, trace), position = 0;
            foreach (var activity in activities)
            {
                int offset = Math.Max(position, Math.Min(finalOffset, activity.ContentOffset));
                if (offset > position)
                {
                    if (AppendToolReport(ConversationRowsHost, content.Substring(position, offset - position))) group = null;
                    position = offset;
                }
                var row = AppendToolRow(ConversationRowsHost, ref group, activity, expanded);
                row.Item1.Text = UiText.T(ChatPresentationPolicy.ToolLabel(activity.Tool)) + " · " + UiText.T(ChatPresentationPolicy.ToolStatus(activity.Status));
                row.Item2.Text = DescribeToolActivity(activity);
            }
            if (finalOffset > position)
                AppendToolReport(ConversationRowsHost, content.Substring(position, finalOffset - position));
        }

        private Newtonsoft.Json.Linq.JObject CaptureToolActivities()
        {
            lock (_streamContentLock) return _toolActivities.Capture(_streamError);
        }

        private bool IsCurrentSessionLoad(string sessionId, int loadVersion)
        {
            return !_isNavigatedAway &&
                loadVersion == _sessionLoadVersion &&
                string.Equals(sessionId, _sessionId, StringComparison.Ordinal);
        }

        private bool IsImportedOfficialSession()
        {
            return string.Equals(_sessionKind, ChatService.ImportedOfficialSessionKind, StringComparison.OrdinalIgnoreCase);
        }

        private void ShowInitialSessionLoading(int loadVersion)
        {
            if (!IsCurrentSessionLoad(_sessionId, loadVersion))
                return;

            // Reapply the native backdrop before showing the cover; a solid theme
            // brush here flashes over the conversation during session navigation.
            Windows11VisualStyleService.RefreshElement(InitialSessionLoadingOverlay);
            InitialSessionLoadingRing.IsActive = true;
            InitialSessionLoadingOverlay.Visibility = Visibility.Visible;
        }

        private void HideInitialSessionLoading(int loadVersion)
        {
            if (loadVersion != _sessionLoadVersion)
                return;

            InitialSessionLoadingRing.IsActive = false;
            InitialSessionLoadingOverlay.Visibility = Visibility.Collapsed;
        }

        private async System.Threading.Tasks.Task<bool> RestoreCustomLocalSessionAsync(string sessionId)
        {
            if (_isCustomLocalChat)
                return true;
            if (_sessionKind == "chat") return false;
            if (!CustomLocalChatService.IsLocalSessionId(sessionId))
                return false;

            var session = await CustomLocalChatService.Instance.GetSessionAsync(sessionId);
            if (_isNavigatedAway || !string.Equals(sessionId, _sessionId, StringComparison.Ordinal))
                return false;

            _isCustomLocalChat = true;
            _sessionKind = CustomLocalChatService.SessionKind;
            if (CustomApiConfig.IsCustomModelId(session?.Model))
                SetSelectedModel(session.Model);
            SynchronizeCustomModelMenuItem();
            return true;
        }

        private async System.Threading.Tasks.Task RefreshSessionMessagesAsync(string sessionId, bool preserveScrollPosition)
        {
            int loadVersion = _sessionLoadVersion;
            try
            {
                if (_isCustomLocalChat || IsImportedOfficialSession())
                    return;
                var messages = await ChatService.Instance.GetSessionMessagesAsync(sessionId);
                if (messages == null)
                    return;

                if (!IsCurrentSessionLoad(sessionId, loadVersion) || _isStreaming || _isSending)
                    return;

                if (!SessionMessageCache.AreEquivalent(_messages, messages))
                {
                    RemoveRenderedConversation(sessionId);
                    DisplaySessionMessages(messages, deferRendering: true, preserveScrollPosition: preserveScrollPosition);
                }
                _ = ChatService.Instance.SaveSessionMessagesToCacheAsync(sessionId, messages);
            }
            catch { }
        }

        private sealed class MessageActionContext
        {
            public ChatMessage Message { get; set; }
            public bool IsAssistant { get; set; }
        }

        private sealed class ReplyDecorationState
        {
            internal ChatMessage Message;
            internal readonly HashSet<string> Files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            internal bool Applying;
            internal bool SettingChangesApplied;
        }

        private sealed class SelectionActionContext
        {
            public ChatMessage Message { get; set; }
            public bool IsAssistant { get; set; }
            public TextBlock TextBlock { get; set; }
            public TextBox TextBox { get; set; }
            public RichTextBlock RichTextBlock { get; set; }
            public MessageSelectionHost MessageSelection { get; set; }
        }

        internal SessionInfo GetExportSession(string title)
        {
            if (_isNavigatedAway || _isStreaming || _isSending || string.IsNullOrWhiteSpace(_sessionId) || _messages.Count == 0)
                return null;
            return new SessionInfo { Id = _sessionId, Title = title, Model = _selectedModel, SessionKind = _sessionKind };
        }

        public async void RefreshCurrentConversation()
        {
            if (_isStreaming || _isSending || string.IsNullOrEmpty(_sessionId))
                return;

            SetCurrentChatRefreshEnabled(false);
            string sessionId = _sessionId;
            int loadVersion = _sessionLoadVersion;
            try
            {
                if (await RestoreCustomLocalSessionAsync(sessionId))
                {
                    var local = await CustomLocalChatService.Instance.GetMessagesAsync(sessionId);
                    if (IsCurrentSessionLoad(sessionId, loadVersion)) DisplaySessionMessages(local);
                    return;
                }
                if (IsImportedOfficialSession())
                {
                    var imported = await ChatService.Instance.LoadSessionMessagesFromCacheAsync(sessionId);
                    if (IsCurrentSessionLoad(sessionId, loadVersion)) DisplaySessionMessages(imported);
                    return;
                }
                var messages = await ChatService.Instance.GetSessionMessagesAsync(sessionId);
                if (messages == null || !IsCurrentSessionLoad(sessionId, loadVersion) || _isStreaming || _isSending)
                    return;
                if (!SessionMessageCache.AreEquivalent(_messages, messages))
                {
                    RemoveRenderedConversation(sessionId);
                    DisplaySessionMessages(messages, preserveScrollPosition: true);
                }
                _ = ChatService.Instance.SaveSessionMessagesToCacheAsync(sessionId, messages);
                await RefreshDecisionPinsAsync();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ChatPage] RefreshCurrentConversation: {ex.Message}");
            }
            finally
            {
                if (!_isNavigatedAway)
                    SetCurrentChatRefreshEnabled(true);
            }
        }

        private void SetCurrentChatRefreshEnabled(bool enabled)
        {
            var mainFrame = Window.Current.Content as Frame;
            if (mainFrame?.Content is MainPage mainPage)
                mainPage.SetCurrentChatRefreshEnabled(enabled && !_isStreaming && !_isSending && !string.IsNullOrEmpty(_sessionId));
        }

        private void DisplaySessionMessages(List<ChatMessage> messages, bool deferRendering = false, bool preserveScrollPosition = false)
        {
            Windows.Foundation.Point? restoreScrollOffset = null;
            if (preserveScrollPosition)
            {
                CancelPendingConversationScroll();
                restoreScrollOffset = new Windows.Foundation.Point(MessageScrollViewer.HorizontalOffset, MessageScrollViewer.VerticalOffset);
            }
            EnsurePresentationCacheScope();
            CancelConversationRender();
            _renderedSessionId = _sessionId;
            ConversationSelection.ResetSelection(retainCopyRange: true);
            ClearConversationRows();
            _renderedArtifactFileIds.Clear();
            // 产物链接映射与设置修改记录改为「缓存命中即用、未命中异步预取」。
            // 原实现用 .GetAwaiter().GetResult() 在此处同步读取两处文件，
            // 每次切换会话/页面都会在 UI 线程上阻塞磁盘 IO，是页面切换卡顿的主因。
            string decorationSessionId = _sessionId ?? string.Empty;
            bool decorationsReady = TryApplyCachedDecorations(decorationSessionId);

            var sourceMessages = messages ?? new List<ChatMessage>();
            _messages = new List<ChatMessage>(sourceMessages);
            TrimMessagesForMobile();
            RebuildDecisionVisuals(_messages);
            var visibleMessages = GetRecentMessages(_messages);
            _pendingConversationMessages.AddRange(visibleMessages);
            _conversationRenderIndex = 0;
            _conversationRenderScope = ServerConfig.GetCacheScope();
            _conversationRenderCompletion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _conversationRenderPending = visibleMessages.Count > 0;
            RefreshEmptyState();
            if (deferRendering && !preserveScrollPosition && _conversationRenderPending)
                ScheduleConversationRender(_messageRenderVersion, decorationSessionId, decorationsReady);
            else
            {
                while (_conversationRenderPending)
                    RenderConversationBatch(_messageRenderVersion, decorationSessionId, decorationsReady, restoreScrollOffset, scheduleNext: false);
                if (visibleMessages.Count == 0)
                    FinishConversationRender(_messageRenderVersion, decorationSessionId, decorationsReady, restoreScrollOffset);
            }
        }

        private void CancelConversationRender()
        {
            ++_messageRenderVersion;
            _conversationRenderPending = false;
            _pendingConversationMessages.Clear();
            _conversationRenderCompletion?.TrySetResult(false);
            _conversationRenderCompletion = null;
        }

        private async void ScheduleConversationRender(int version, string sessionId, bool decorationsReady)
        {
            try
            {
                await Dispatcher.RunAsync(CoreDispatcherPriority.Low,
                    () => RenderConversationBatch(version, sessionId, decorationsReady));
            }
            catch (Exception error)
            {
                if (version != _messageRenderVersion) return;
                CancelConversationRender();
                _renderedSessionId = null;
                DiagnosticLog.Write("chat", "history-render-failed", 0, error.HResult);
            }
        }

        private void RenderConversationBatch(int version, string decorationSessionId, bool decorationsReady,
            Windows.Foundation.Point? restoreScrollOffset = null, bool scheduleNext = true)
        {
            if (version != _messageRenderVersion) return;
            if (_isNavigatedAway || !string.Equals(decorationSessionId, _sessionId ?? string.Empty, StringComparison.Ordinal) ||
                !string.Equals(_conversationRenderScope, ServerConfig.GetCacheScope(), StringComparison.Ordinal))
            {
                CancelConversationRender();
                return;
            }
            // Yield between rich messages so navigation and the existing animations can paint.
            bool scrollToBottom = !restoreScrollOffset.HasValue;
            var budget = System.Diagnostics.Stopwatch.StartNew();
            int end = Math.Min(_conversationRenderIndex + 4, _pendingConversationMessages.Count);
            while (_conversationRenderIndex < end)
            {
                int messageIndex = _conversationRenderIndex++;
                ChatMessage msg = _pendingConversationMessages[messageIndex];
                if (msg.IsContextSummary)
                    AddContextSummaryMessageToUI(msg, scrollToBottom);
                else if (msg.Role == "user")
                {
                    AddUserMessageToUI(msg, scrollToBottom: scrollToBottom);
                    ChatMessage following = null;
                    for (int next = messageIndex + 1; next < _pendingConversationMessages.Count; next++)
                    {
                        if (_pendingConversationMessages[next].Role == "user") break;
                        if (_pendingConversationMessages[next].Role == "assistant") { following = _pendingConversationMessages[next]; break; }
                    }
                    bool hasServerTrace = following != null && ResearchHistoryPolicy.FromServerTrace(following.ProcessTrace) != null;
                    if (!hasServerTrace) RenderSavedResearchProgress(msg.ResearchProgress);
                }
                else
                {
                    RenderSavedResearchProgress(ResearchHistoryPolicy.FromServerTrace(msg.ProcessTrace));
                    RenderSavedToolActivities(msg);
                    _ = AddRenderedAiMessageToUI(msg);
                }
                if (budget.ElapsedMilliseconds >= 8) break;
            }

            if (scrollToBottom) ScrollToBottom();
            if (_conversationRenderIndex >= _pendingConversationMessages.Count)
                FinishConversationRender(version, decorationSessionId, decorationsReady, restoreScrollOffset);
            else if (scheduleNext)
                ScheduleConversationRender(version, decorationSessionId, decorationsReady);
        }

        private void FinishConversationRender(int version, string decorationSessionId, bool decorationsReady,
            Windows.Foundation.Point? restoreScrollOffset)
        {
            if (version != _messageRenderVersion) return;
            _conversationRenderPending = false;
            _pendingConversationMessages.Clear();
            // Legacy/unassociated artifacts are appended after all message rows.
            if (_legacyArtifactFileIds.Count > 0)
                _ = AddArtifactLinksAsync(new List<string>(_legacyArtifactFileIds), scrollToBottom: !restoreScrollOffset.HasValue);
            if (!decorationsReady && !string.IsNullOrEmpty(decorationSessionId))
                _ = WarmUpDecorationsAndRedisplayAsync(decorationSessionId);
            RefreshEmptyState();
            if (restoreScrollOffset.HasValue)
            {
                MessageScrollViewer.UpdateLayout();
                Windows.Foundation.Point offset = restoreScrollOffset.Value;
                MessageScrollViewer.ChangeView(
                    Math.Min(offset.X, MessageScrollViewer.ScrollableWidth),
                    Math.Min(offset.Y, MessageScrollViewer.ScrollableHeight), null, true);
            }
            _conversationRenderCompletion?.TrySetResult(true);
        }

        /// <summary>
        /// 空态显隐：新对话尚无消息时显示首页同款 logo 与欢迎语，一旦有问答即隐藏。
        /// </summary>
        private void RefreshEmptyState()
        {
            try
            {
                bool hasVisibleMessage = false;
                if (_messages != null)
                {
                    foreach (ChatMessage message in _messages)
                    {
                        if (message != null && !message.IsToolHistory)
                        {
                            hasVisibleMessage = true;
                            break;
                        }
                    }
                }
                EmptyStatePanel.Visibility = hasVisibleMessage
                    ? Visibility.Collapsed
                    : Visibility.Visible;
                UpdateChatTurnNavigation();
                if (hasVisibleMessage)
                {
                    ClipboardImageSuggestion.Visibility = Visibility.Collapsed;
                    ClipboardImageSuggestionThumbnail.Source = null;
                }
                else if (_clipboardSuggestionSubscribed) _ = RefreshClipboardSuggestionAsync();
            }
            catch
            {
            }
        }

        /// <summary>
        /// 同步应用缓存的装饰数据（产物链接映射、设置修改记录）：命中时零 IO 并返回 true；
        /// 未命中时置为空映射并返回 false，交由 <see cref="WarmUpDecorationsAndRedisplayAsync"/> 异步补齐。
        /// </summary>
        private bool TryApplyCachedDecorations(string sessionId)
        {
            if (_artifactDecorationCache.TryGetValue(sessionId, out Tuple<Dictionary<string, List<string>>, List<string>> artifacts))
            {
                _artifactFilesByContent = artifacts.Item1;
                _legacyArtifactFileIds = artifacts.Item2;
                _settingChangesByContent = _settingChangeDecorationCache.TryGetValue(sessionId, out Dictionary<string, List<SettingChange>> changes)
                    ? changes
                    : new Dictionary<string, List<SettingChange>>(StringComparer.Ordinal);
                return true;
            }

            _artifactFilesByContent = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            _legacyArtifactFileIds = new List<string>();
            _settingChangesByContent = new Dictionary<string, List<SettingChange>>(StringComparer.Ordinal);
            return false;
        }

        /// <summary>该会话是否存在需要额外渲染的装饰数据（产物链接或设置修改记录）。</summary>
        private static bool HasAnyDecoration(
            Tuple<Dictionary<string, List<string>>, List<string>> artifacts,
            Dictionary<string, List<SettingChange>> settingChangesByContent)
        {
            if (artifacts != null)
            {
                if (artifacts.Item2 != null && artifacts.Item2.Count > 0)
                    return true;
                if (artifacts.Item1 != null)
                {
                    foreach (List<string> files in artifacts.Item1.Values)
                    {
                        if (files != null && files.Count > 0)
                            return true;
                    }
                }
            }

            return settingChangesByContent != null && settingChangesByContent.Count > 0;
        }

        /// <summary>
        /// 异步预取装饰数据并写入缓存；只为现有气泡补齐链接和撤销按钮，保留消息与滚动位置。
        /// </summary>
        private async System.Threading.Tasks.Task WarmUpDecorationsAndRedisplayAsync(string sessionId)
        {
            string scope = _presentationScope;
            int decorationVersion = _decorationCacheVersion;
            int renderVersion = _messageRenderVersion;
            string workKey = scope + "\n" + sessionId + "\n" + decorationVersion;
            if (!_decorationWarmupInFlight.Add(workKey))
                return;

            ++_pendingDecorationBuilds;
            try
            {
                Tuple<Dictionary<string, List<string>>, List<string>> artifacts =
                    await LoadSessionArtifactsAsync(sessionId);
                List<PersistedSettingChange> persistedChanges =
                    await LoadSettingChangesAsync(sessionId);

                if (decorationVersion != _decorationCacheVersion || scope != _presentationScope ||
                    scope != ServerConfig.GetCacheScope()) return;

                var changesByContent = new Dictionary<string, List<SettingChange>>(StringComparer.Ordinal);
                foreach (PersistedSettingChange change in persistedChanges)
                {
                    if (string.IsNullOrWhiteSpace(change.Name))
                        continue;
                    if (!changesByContent.ContainsKey(change.Content ?? string.Empty))
                        changesByContent[change.Content ?? string.Empty] = new List<SettingChange>();
                    changesByContent[change.Content ?? string.Empty].Add(new SettingChange { Name = change.Name, OldValue = change.Old ?? string.Empty });
                }

                _artifactDecorationCache[sessionId] = artifacts;
                _settingChangeDecorationCache[sessionId] = changesByContent;
                _decorationCacheOrder.Remove(sessionId);
                _decorationCacheOrder.AddLast(sessionId);
                while (_decorationCacheOrder.Count > 50)
                {
                    string oldest = _decorationCacheOrder.First.Value;
                    _decorationCacheOrder.RemoveFirst();
                    _artifactDecorationCache.Remove(oldest);
                    _settingChangeDecorationCache.Remove(oldest);
                }

                if (!HasAnyDecoration(artifacts, changesByContent))
                    return;

                if (!_isNavigatedAway && !_isSending && !_isStreaming && renderVersion == _messageRenderVersion &&
                    string.Equals(sessionId, _sessionId, StringComparison.Ordinal))
                {
                    TryApplyCachedDecorations(sessionId);
                    var budget = System.Diagnostics.Stopwatch.StartNew();
                    foreach (StackPanel wrapper in MessagePanel.Children.OfType<StackPanel>().ToArray())
                    {
                        var state = wrapper.Tag as ReplyDecorationState;
                        if (state == null) continue;
                        await ApplyReplyDecorationsAsync(wrapper, state, renderVersion, sessionId, scope);
                        if (!IsCurrentPresentationRender(sessionId, renderVersion, scope)) return;
                        if (budget.ElapsedMilliseconds >= 8)
                        {
                            await Dispatcher.RunAsync(CoreDispatcherPriority.Low, () => { });
                            budget.Restart();
                        }
                    }
                    if (_legacyArtifactFileIds.Count > 0 && IsCurrentPresentationRender(sessionId, renderVersion, scope))
                        await AddArtifactLinksAsync(new List<string>(_legacyArtifactFileIds), scrollToBottom: false);
                }
            }
            catch
            {
            }
            finally
            {
                _decorationWarmupInFlight.Remove(workKey);
                --_pendingDecorationBuilds;
            }
        }

        /// <summary>装饰数据已变化（保存产物/设置修改后）：丢弃缓存，下次显示时重新加载。</summary>
        private void InvalidateDecorationCache(string sessionId)
        {
            ++_decorationCacheVersion;
            RemoveRenderedConversation(sessionId);
            if (string.IsNullOrEmpty(sessionId))
                return;
            _artifactDecorationCache.Remove(sessionId);
            _settingChangeDecorationCache.Remove(sessionId);
            _decorationCacheOrder.Remove(sessionId);
        }

        private static bool IsMobileDevice => DeviceCompatibilityService.IsWindowsMobile;

        private static bool IsDesktopDevice => DeviceCompatibilityService.UseDesktopWinUi;

        // Explicit menus use native flyouts; typed @ suggestions stay in the editor's view.
        private void ConfigureDesktopMenus()
        {
            Resources["ComposerMenuItemCornerRadius"] = new CornerRadius(UiStyleService.IsMdl2 ? 0 : DeviceCompatibilityService.IsWindows11 ? 8 : 0);
            SkillSuggestionScrollViewer.Content = CreateDesktopSkillMenu();
            _skillSuggestionFlyout = new Flyout
            {
                Placement = ApiInformation.IsEnumNamedValuePresent("Windows.UI.Xaml.Controls.Primitives.FlyoutPlacementMode", "TopEdgeAlignedLeft")
                    ? FlyoutPlacementMode.TopEdgeAlignedLeft : FlyoutPlacementMode.Top
            };
            if (UiStyleService.IsMdl2)
                _skillSuggestionFlyout.FlyoutPresenterStyle = Resources["Mdl2SkillSuggestionPresenterStyle"] as Style;
            if (ApiInformation.IsPropertyPresent("Windows.UI.Xaml.Controls.Primitives.FlyoutBase", "AllowFocusOnInteraction"))
                _skillSuggestionFlyout.AllowFocusOnInteraction = false;
            if (ApiInformation.IsPropertyPresent("Windows.UI.Xaml.Controls.Primitives.FlyoutBase", "ShowMode"))
                _skillSuggestionFlyout.ShowMode = FlyoutShowMode.Transient;
            // Parent is still null during construction even though XAML owns the child.
            ChatLayoutRoot.Children.Remove(SkillSuggestionSurface);
            SkillSuggestionSurface.Margin = new Thickness(0);
            SkillSuggestionSurface.HorizontalAlignment = HorizontalAlignment.Stretch;
            SkillSuggestionSurface.VerticalAlignment = VerticalAlignment.Stretch;
            UpdateSkillSuggestionFrame(true);
            _skillSuggestionFlyout.Content = SkillSuggestionSurface;
            _skillSuggestionFlyout.Opened += AttachFlyout_Opened;
            _skillSuggestionFlyout.Closed += (sender, args) =>
            {
                if (!_skillSuggestionUsesFlyout) return;
                _skillSuggestionOpen = false;
                SkillSuggestionSurface.Visibility = Visibility.Collapsed;
                _skillSuggestionsFromMenu = false;
            };
            Windows11VisualStyleService.StyleMenuFlyout(AttachFlyout);
            ConfigureComposerMenus();
        }

        private void UpdateDesktopMenuBounds()
        {
            double width = ActualWidth > 0 ? ActualWidth : Window.Current.Bounds.Width;
            double available = ComposerInputGrid.ActualWidth > 0 ? ComposerInputGrid.ActualWidth : width - 16;
            AttachMenuAnchor.Width = Math.Max(0, Math.Min(260, available));
            UpdateComposerMenuBounds();
            if (SkillSuggestionSurface.Visibility == Visibility.Visible) PositionSkillSuggestions();
        }

        private static TextBlock CreateDesktopMenuHeader(string text)
        {
            return Mdl2ThemeResources.Apply(new TextBlock
            {
                Text = text,
                FontSize = 12,
                FontWeight = Windows.UI.Text.FontWeights.SemiBold,
                Foreground = GetThemeBrush("SystemControlForegroundBaseMediumBrush", Colors.Gray),
                Margin = new Thickness(8, 8, 8, 4)
            }, "Foreground", "SystemControlForegroundBaseMediumBrush");
        }

        private Button CreateDesktopMenuButton(string tag, string text, string glyph, bool showCheck = false)
        {
            var modelRow = ModelSelectorFlyout.Items.OfType<MenuFlyoutItem>().First();
            modelRow.ApplyTemplate();
            var button = new Button
            {
                Tag = tag,
                Style = UiStyleService.IsMdl2 ? null : Resources["InsetMenuButtonStyle"] as Style,
                MinHeight = modelRow.MinHeight,
                FontFamily = modelRow.FontFamily,
                FontSize = modelRow.FontSize,
                Margin = new Thickness(0),
                Padding = modelRow.Padding,
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            if (UiStyleService.IsMdl2) RestoreMdl2Control(button);

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            if (!string.IsNullOrEmpty(glyph))
            {
                FrameworkElement icon = UiStyleService.IsMdl2
                    ? Mdl2ThemeResources.Apply(new FontIcon
                    {
                        Glyph = glyph,
                        FontFamily = new FontFamily("Segoe MDL2 Assets"),
                        FontSize = 16,
                        Width = 16,
                        VerticalAlignment = VerticalAlignment.Center,
                        Foreground = GetThemeBrush("SystemControlForegroundBaseHighBrush", Colors.White)
                    }, "Foreground", "SystemControlForegroundBaseHighBrush")
                    : MaterialSymbols.Create(glyph, GetThemeBrush("SystemControlForegroundBaseHighBrush", Colors.White));
                icon.Margin = new Thickness(0, 0, 12, 0);
                row.Children.Add(icon);
            }

            var label = Mdl2ThemeResources.Apply(new TextBlock
            {
                Text = text,
                FontFamily = modelRow.FontFamily,
                FontSize = modelRow.FontSize,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = GetThemeBrush("SystemControlForegroundBaseHighBrush", Colors.White)
            }, "Foreground", "SystemControlForegroundBaseHighBrush");
            Grid.SetColumn(label, 1);
            row.Children.Add(label);
            _desktopMenuLabels[button] = label;

            var check = Mdl2ThemeResources.Apply(new FontIcon
            {
                Glyph = "\uE73E",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 16,
                Margin = new Thickness(10, 0, 2, 0),
                Visibility = Visibility.Collapsed,
                Foreground = GetThemeBrush("SystemControlForegroundBaseHighBrush", Colors.White),
                VerticalAlignment = VerticalAlignment.Center
            }, "Foreground", "SystemControlForegroundBaseHighBrush");
            Grid.SetColumn(check, 2);
            row.Children.Add(check);
            if (showCheck)
                _desktopMenuChecks[button] = check;

            button.Content = row;
            ToolTipService.SetToolTip(button, text);
            button.Click += LegacyMenuButton_Click;
            return button;
        }

        /// <summary>
        /// Input-owned skill suggestions never take keyboard focus from the native text box.
        /// </summary>
        private FrameworkElement CreateDesktopSkillMenu()
        {
            _desktopSkillPanel = new StackPanel();
            _desktopSkillBackButton = CreateComposerBackAction();
            _desktopSkillBackButton.Visibility = Visibility.Collapsed;
            _desktopSkillPanel.Children.Add(_desktopSkillBackButton);
            ConfigureSkillChatActions();
            _desktopSkillPanel.Children.Add(_skillChatActions);
            _desktopSkillPanel.Children.Add(_skillPickerOptions);
            _desktopSkillHeader = CreateDesktopMenuHeader(UiText.T("选择技能"));
            var skillHeading = new Grid();
            skillHeading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            skillHeading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            skillHeading.Children.Add(_desktopSkillHeader);
            var done = new Button { Content = UiText.T("完成"), MinHeight = 32, Padding = new Thickness(10, 0, 10, 0) };
            RestoreMdl2Command(done);
            done.Click += (sender, args) => { CloseSkillSuggestions(); InputTextBox.Focus(FocusState.Programmatic); };
            Grid.SetColumn(done, 1);
            skillHeading.Children.Add(done);
            _skillPickerOptions.Children.Add(skillHeading);
            _desktopSkillListPanel = new StackPanel();
            ConfigureMdl2SkillList();
            _skillPickerOptions.Children.Add(_desktopSkillListPanel);
            _skillPickerOptions.Children.Add(CreateDesktopMenuHeader(UiText.T("功能")));
            _desktopInternetSearchMenuButton = CreateDesktopMenuButton("internet_toggle", UiText.T("联网搜索"), "\uE774", true);
            _skillPickerOptions.Children.Add(_desktopInternetSearchMenuButton);
            _skillPickerOptions.Children.Add(CreateDesktopMenuHeader(UiText.T("上下文")));
            _contextPolicyLabel = new TextBlock { Text = ContextPolicyDescription(), TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(12, 4, 12, 8) };
            _skillPickerOptions.Children.Add(_contextPolicyLabel);
            _desktopCompressContextMenuButton = CreateDesktopMenuButton("compress", UiText.T("压缩上下文"), "\uE74D");
            _desktopAutoCompressMenuButton = CreateDesktopMenuButton("auto_toggle", UiText.T("自动压缩上下文"), "\uE9D2", true);
            _skillPickerOptions.Children.Add(_desktopCompressContextMenuButton);
            _skillPickerOptions.Children.Add(_desktopAutoCompressMenuButton);
            // 先用官方同步快照建好技能行，保证菜单首次打开就有中文名；
            // 第三方技能由 RefreshDesktopSkillRowsAsync 异步补齐。
            var initial = SkillRegistryService.OfficialSkillsSnapshot().Where(skill => skill.EnabledForMode(_workingDirectoryEnabled)).ToList();
            RememberSkillDisplayNames(initial);
            foreach (SkillDescriptor skill in initial)
            {
                Button button = CreateDesktopMenuButton(SkillMenuTagPrefix + skill.Key, skill.DisplayName, skill.Glyph, true);
                AddSkillMenuRow(button);
                _desktopSkillButtons[skill.Key] = button;
            }
            return _desktopSkillPanel;
        }

        private string _skillMenuSignature;

        /// <summary>
        /// 按当前技能注册表重建桌面 @ 菜单，名称、图标和排序变化也必须刷新。
        /// </summary>
        private async System.Threading.Tasks.Task RefreshDesktopSkillRowsAsync()
        {
            if (_desktopSkillListPanel == null)
                return;
            IReadOnlyList<SkillDescriptor> skills;
            try
            {
                skills = await SkillRegistryService.Instance.GetEnabledSkillsAsync(_workingDirectoryEnabled);
            }
            catch
            {
                return;
            }

            if (_isNavigatedAway)
                return;
            RememberSkillDisplayNames(skills);
            ReconcileSelectedSkills(skills);
            string signature = SkillPresentationPolicy.MenuSignature(skills);
            if (string.Equals(signature, _skillMenuSignature, StringComparison.Ordinal))
            {
                // 清单没变，只刷新勾选状态
                UpdateAttachMenuLabels();
                return;
            }
            _skillMenuSignature = signature;

            ClearSkillMenuRows();
            // 只清掉技能行的登记；+ 菜单与模型菜单共用同一批标签/勾选字典，不能整体清空。
            foreach (Button stale in _desktopSkillButtons.Values)
            {
                _desktopMenuLabels.Remove(stale);
                _desktopMenuChecks.Remove(stale);
            }
            _desktopSkillButtons.Clear();
            foreach (SkillDescriptor skill in skills)
            {
                Button button = CreateDesktopMenuButton(SkillMenuTagPrefix + skill.Key, skill.DisplayName, skill.Glyph, true);
                AddSkillMenuRow(button);
                _desktopSkillButtons[skill.Key] = button;
            }
            // 技能行重建不影响工作模式行；它们仍在上次创建时就登记过。
            UpdateAttachMenuLabels();
        }

        /// <summary>
        /// 只更新勾选态与配色，不改文字。文字由建行时按描述符写入，
        /// 后续刷新调用它就不会用英文 key 覆盖中文显示名。
        /// </summary>
        private void SetDesktopMenuSelected(Button button, bool selected)
        {
            if (button == null)
                return;
            if (_desktopMenuChecks.TryGetValue(button, out FontIcon check))
                check.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            if (UiStyleService.IsMdl2)
            {
                // The ListViewItem owns pointer/pressed/focus states; selection is indicated by its check glyph.
                if (_desktopMenuLabels.TryGetValue(button, out TextBlock mdl2Label))
                    mdl2Label.ClearValue(TextBlock.ForegroundProperty);
                button.ClearValue(Control.BackgroundProperty);
                button.ClearValue(Control.ForegroundProperty);
                return;
            }
            button.Background = selected
                ? GetThemeBrush("SystemControlHighlightAccentBrush", Color.FromArgb(255, 0, 120, 215))
                : new SolidColorBrush(Colors.Transparent);
            Brush foreground = selected
                ? new SolidColorBrush(Colors.White)
                : GetThemeBrush("SystemControlForegroundBaseHighBrush", Colors.White);
            if (_desktopMenuLabels.TryGetValue(button, out TextBlock label))
                label.Foreground = foreground;
            button.Foreground = foreground;
        }

        /// <summary>显示名已确定时（如后台补全完成）同时写入文字与勾选态。</summary>
        private void SetDesktopMenuSelected(Button button, string text, bool selected)
        {
            if (button == null)
                return;
            if (!string.IsNullOrWhiteSpace(text) && _desktopMenuLabels.TryGetValue(button, out TextBlock label))
                label.Text = text;
            SetDesktopMenuSelected(button, selected);
        }

        private void SetDesktopMenuLabel(Button button, string text, bool selected)
        {
            SetDesktopMenuSelected(button, text, selected);
        }

        private void UpdateDesktopModelMenuSelection()
        {
            foreach (var menu in ModelSelectorFlyout.Items.OfType<MenuFlyoutSubItem>()) UpdateModelReasoningChecks(menu);
            foreach (MenuFlyoutItem item in ModelSelectorFlyout.Items.OfType<MenuFlyoutItem>())
            {
                string model = ServerConfig.NormalizeModelId(item.Tag?.ToString());
                bool selected = string.Equals(model, _selectedModel, StringComparison.OrdinalIgnoreCase);
                item.Text = GetModelDisplayName(model) + (selected ? "  ✓" : string.Empty);
            }
            UpdateComposerModelSelection();
        }

        private static bool IsUnsupportedMobileTool(string toolName)
        {
            return string.Equals(toolName, "run_command", StringComparison.OrdinalIgnoreCase)
                || string.Equals(toolName, "sandbox_exec", StringComparison.OrdinalIgnoreCase);
        }

        private static int GetMessageLimit()
        {
            int configuredLimit = ServerConfig.GetChatHistoryLimit();
            return IsMobileDevice ? Math.Min(configuredLimit == 0 ? 100 : configuredLimit, 100) : configuredLimit;
        }

        private static List<ChatMessage> GetRecentMessages(List<ChatMessage> messages)
        {
            if (messages == null || messages.Count == 0)
                return new List<ChatMessage>();

            var visible = new List<ChatMessage>(messages.Count);
            foreach (ChatMessage message in messages)
                if (message != null && !message.IsToolHistory)
                    visible.Add(message);

            int limit = GetMessageLimit();
            if (limit == 0 || visible.Count <= limit)
                return visible;

            return visible.GetRange(visible.Count - limit, limit);
        }

        /// <summary>
        /// 发送用请求序列：包含工具历史。按「块」裁剪而不是每轮滑窗（超 2×上限才裁回上限），
        /// 避免每新增一条消息都移动前缀起点、导致上游前缀缓存全部失效。
        /// </summary>
        private static List<ChatMessage> BuildRequestMessages(List<ChatMessage> messages)
        {
            if (messages == null || messages.Count == 0)
                return new List<ChatMessage>();

            var safe = SanitizeToolHistory(messages);
            int limit = GetMessageLimit();
            if (limit == 0 || safe.Count <= limit * 2)
                return safe;

            var trimmed = safe.GetRange(safe.Count - limit, limit);
            return SanitizeToolHistory(trimmed);
        }

        /// <summary>
        /// 修复工具历史结构：丢弃孤立 tool 结果与未配齐结果的中断工具调用，
        /// 否则 OpenAI 兼容网关会因 assistant.tool_calls 与 tool 结果不匹配直接报 400。
        /// </summary>
        private static List<ChatMessage> SanitizeToolHistory(List<ChatMessage> messages)
        {
            if (messages == null || messages.Count == 0)
                return new List<ChatMessage>();

            var result = new List<ChatMessage>(messages.Count);
            int index = 0;
            while (index < messages.Count)
            {
                ChatMessage message = messages[index];
                if (message == null)
                {
                    index++;
                    continue;
                }

                if (message.ToolCalls != null && message.ToolCalls.Count > 0)
                {
                    int expected = message.ToolCalls.Count;
                    int probe = index + 1;
                    while (probe < messages.Count && !string.IsNullOrEmpty(messages[probe]?.ToolCallId))
                        probe++;

                    if (probe - (index + 1) >= expected)
                    {
                        for (int k = index; k < probe; k++)
                            result.Add(messages[k]);
                    }
                    index = probe;
                    continue;
                }

                if (!string.IsNullOrEmpty(message.ToolCallId))
                {
                    // 孤立的 tool 结果（前置 assistant.tool_calls 已被裁剪/未持久化）：丢弃
                    index++;
                    continue;
                }

                result.Add(message);
                index++;
            }
            return result;
        }

        private void TrimMessagesForMobile()
        {
            if (!IsMobileDevice)
                return;

            // 块式裁剪：超 2×上限才裁，避免每轮移动请求前缀（影响上游缓存命中）
            int limit = GetMessageLimit();
            if (limit > 0 && _messages.Count > limit * 2)
                _messages.RemoveRange(0, _messages.Count - limit);
        }

        private bool ShouldRefreshMessageDisplay()
        {
            int limit = GetMessageLimit();
            return limit > 0 && _messages.Count > limit;
        }

        private async void ModelItem_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is FrameworkElement item)
                {
                    var choice = item.Tag as ModelReasoningChoice;
                    if (choice != null && !IsModelReasoningChoiceSupported(choice)) return;
                    string model = choice?.Model ?? item.Tag?.ToString();
                    if (_isCustomLocalChat && !CustomApiConfig.IsCustomModelId(model))
                        return;

                    if (PromptPolicy.IsResearch(model))
                    {
                        if (_isStreaming || _isSending || _researchDialogOpen) return;
                        try { AttachFlyout.Hide(); } catch { }
                        string account = FileLibraryService.AccountContext;
                        string session = _sessionId;
                        _researchDialogOpen = true;
                        ResearchOptions configured;
                        try { configured = await ResearchSettingsDialog.ShowAsync(account == _researchAccount ? _researchOptions : null, account); }
                        finally { _researchDialogOpen = false; }
                        if (configured == null || _isNavigatedAway || _isStreaming || _isSending || account != FileLibraryService.AccountContext || session != _sessionId) return;
                        _researchOptions = configured.Snapshot();
                        _researchAccount = account;
                        DiagnosticLog.Write("research", "configuration_confirmed", configured.AgentModels.Length, configured.MaxRounds);
                    }

                    // 只有「官方模型 ↔ 第三方 API 模型」之间切换才改变数据流向（隐私边界），此时才新建对话。
                    // 第三方 API 模型之间互切（A → B）数据仍发往用户自建的接口，属于同一隐私边界，
                    // 应保留当前会话上下文继续对话，而不是清空会话另起一轮。
                    bool changingPrivacyBoundary =
                        CustomApiConfig.IsCustomModelId(model) != IsCustomApiConversation();
                    if (changingPrivacyBoundary)
                    {
                        _sessionId = null;
                        _sessionKind = null;
                        _isTemporaryChat = false;
                        _isCustomLocalChat = false;
                        _messages.Clear();
                        ResetDecisionWorkspace();
                        ConversationSelection.ResetSelection();
                        ClearConversationRows();
                        SetChatFlowMode(false);
                        ClearQuotedMessage();
                        // 新对话：联网搜索恢复默认开启
                        SetInternetSearchToggle(true);
                    }
                    string displayName = GetModelDisplayName(model);
                    SetSelectedModel(model, displayName);
                    if (choice != null) ApplyModelReasoningChoice(choice);
                    // Only explicit selection changes the preference. Browsing a shared
                    // or historical conversation must not overwrite the next new chat.
                    ServerConfig.SetDefaultModel(_selectedModel);
                    CloseAttachMenu();
                }
            }
            catch { }
        }

        private void SetSelectedModel(string model, string displayName = null)
        {
            // History/default settings cannot silently reactivate a paid research configuration.
            if (PromptPolicy.IsResearch(model) && (_researchOptions == null || _researchAccount != FileLibraryService.AccountContext))
            { model = "auto"; displayName = null; }
            _selectedModel = ServerConfig.NormalizeModelId(model);
            NormalizeSelectedReasoningProfile();
            if ((_selectedModel == "gpt-6.2-sol" || _selectedModel == "gpt-6.2-astra") && !ServerConfig.GetThinkingModeEnabled())
            {
                ServerConfig.SetReasoningProfile("low");
                ServerConfig.SetThinkingModeEnabled(true);
                SetThinkingModeToggle(true);
            }
            _selectedModelDisplayName = PromptPolicy.IsResearch(_selectedModel)
                ? (_researchOptions.Mode == "deep" ? UiText.T("深度研究") : UiText.T("快速研究")) + " · " + _researchOptions.AgentModels.Length + UiText.T("模型 · ≤") + _researchOptions.MaxRounds + UiText.T("轮")
                : (_selectedModel == model ? displayName : null) ?? GetModelDisplayName(_selectedModel);
            UpdateModelSelectorPresentation();
            UpdateDesktopModelMenuSelection();
            UpdateComposerPlaceholder();
            if (_contextPolicyLabel != null) _contextPolicyLabel.Text = ContextPolicyDescription();
        }

        private async void ChatPage_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            LayoutDecisionWorkspace();
            // Coalesce layout work while the dispatcher is busy; release the guard even
            // when a closing window rejects the queued operation.
            if (_previewLayoutPending)
                return;
            _previewLayoutPending = true;
            try
            {
                await Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
                {
                    if (_isNavigatedAway)
                        return;
                    UpdateModelSelectorPresentation();
                    UpdatePreviewLayout();
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[ChatPage] Preview layout unavailable: " + ex.GetType().Name);
            }
            finally
            {
                _previewLayoutPending = false;
            }
        }

        /// <summary>
        /// 窄屏（移动端）下把工作目录栏与权限确认栏的按钮换行到第二行，
        /// 避免按钮与文本抢占宽度导致显示不全。
        /// </summary>
        private void UpdatePreviewLayout()
        {
            bool narrow = IsMobileDevice || (ActualWidth > 0 && ActualWidth < 480);
            ApplyPreviewLayout(ToolPermissionButtonsPanel, narrow);
            InputTextBox.Margin = new Thickness(narrow ? 4 : 8, 0, 0, 0);
            ComposerInputSurface.Margin = InputTextBox.Margin;
            InputTextBox.VerticalAlignment = VerticalAlignment.Center;
            InputTextBox.MinHeight = 48;
            InputTextBox.MaxHeight = IsMobileDevice ? 104 : 120;
            InputTextBox.Padding = new Thickness(12, 10, UiStyleService.IsMdl2 ? 12 : 104, 10);
            foreach (FrameworkElement control in new FrameworkElement[]
                { AttachButton, VoiceInputButton, SendButton })
            {
                control.VerticalAlignment = VerticalAlignment.Center;
                control.Width = control.Height = 44;
            }
            AttachButton.Margin = narrow ? new Thickness(0) : new Thickness(4, 0, 0, 0);
            UpdateComposerPlaceholder();
            if (Window.Current != null)
                UpdateDesktopMenuBounds();
        }


        private static void ApplyPreviewLayout(StackPanel buttonsPanel, bool narrow)
        {
            if (narrow)
            {
                Grid.SetRow(buttonsPanel, 1);
                Grid.SetColumn(buttonsPanel, 0);
                Grid.SetColumnSpan(buttonsPanel, 3);
                buttonsPanel.HorizontalAlignment = HorizontalAlignment.Right;
                buttonsPanel.VerticalAlignment = VerticalAlignment.Center;
                buttonsPanel.Margin = new Thickness(0, 8, 0, 0);
            }
            else
            {
                Grid.SetRow(buttonsPanel, 0);
                Grid.SetColumn(buttonsPanel, 2);
                Grid.SetColumnSpan(buttonsPanel, 1);
                buttonsPanel.HorizontalAlignment = HorizontalAlignment.Right;
                buttonsPanel.VerticalAlignment = VerticalAlignment.Center;
                buttonsPanel.Margin = new Thickness(8, 0, 0, 0);
            }
        }

        private void UpdateModelSelectorPresentation()
        {
            ModelSelectorFlyout.Text = UiText.T("模型 · ") + _selectedModelDisplayName;
            ToolTipService.SetToolTip(AttachButton, UiText.T("更多功能 · 当前模型: ") + _selectedModelDisplayName);
        }

        private void UpdateComposerPlaceholder()
        {
            InputTextBox.PlaceholderText = IsImageGenerationModel(_selectedModel)
                ? UiText.T("描述想生成的图片...")
                : IsMobileDevice ? UiText.T("输入消息，@ 技能") : UiText.T("输入消息，输入 @ 调用技能；可粘贴文件或图片");
        }

        private static string GetModelDisplayName(string model)
        {
            var runtime = RuntimeModelCatalog.Find(model);
            if (runtime != null) return runtime.Name;
            var customApi = CustomApiConfig.GetByModelId(model);
            if (customApi?.IsConfigured == true)
                return customApi.DisplayName;
            if (CustomApiConfig.IsCustomModelId(model)) return UiText.T("自定义 API");

            switch ((model ?? string.Empty).ToLowerInvariant())
            {
                case "fast": return UiText.T("快速");
                case "thinking": return UiText.T("思考");
                case "research": return UiText.T("深度研究 · 多模型");
                case "gpt-6.2-sol": return "GPT 6.2 Sol";
                case "gpt-6.2-astra": return "GPT 6.2 Astra";
                case "claude-sonnet-5": return "Claude Sonnet 5";
                case "gemini-3.6-flash-low": return "Gemini 3.6";
                case "gpt-image-2": return "GPT Image 2";
                case "gpt-image-2.5": return "GPT Image 2.5";
                case "gpt-image-2.5-flare": return "GPT Image 2.5 Flare";
                case "gpt-image-2.5-sunburst": return "GPT Image 2.5 Sunburst";
                case "gpt-image-2.6": return "GPT Image 2.6";
                case "gpt-image-2.6-flare": return "GPT Image 2.6 Flare";
                case "gpt-image-2.6-sunburst": return "GPT Image 2.6 Sunburst";
                case "deepseek-v4.1-flash": return "DeepSeek V4.1 Flash";
                case "nemotron-3-ultra": return "Nemotron 3 Ultra";
                case "kolors-free": return "Kolors Free";
                default: return UiText.T("智能模型");
            }
        }

        private static bool IsImageGenerationModel(string model)
        {
            return string.Equals(model, "gpt-image-2", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(model, "gpt-image-2.5", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(model, "gpt-image-2.5-flare", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(model, "gpt-image-2.5-sunburst", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(model, "gpt-image-2.6", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(model, "gpt-image-2.6-flare", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(model, "gpt-image-2.6-sunburst", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(model, "kolors-free", StringComparison.OrdinalIgnoreCase);
        }

        private bool IsCustomApiConversation()
        {
            return _isCustomLocalChat || CustomApiConfig.IsCustomModelId(_selectedModel);
        }

        private void SynchronizeCustomModelMenuItem()
        {
            SynchronizeRuntimeModels();
            var mobileCustomItems = ModelSelectorFlyout.Items
                .OfType<MenuFlyoutSubItem>()
                .Where(item => CustomApiConfig.IsCustomModelId(item.Tag?.ToString()))
                .ToList();
            foreach (var item in mobileCustomItems)
                ModelSelectorFlyout.Items.Remove(item);
            if (CustomModelSeparator != null)
                ModelSelectorFlyout.Items.Remove(CustomModelSeparator);

            var customApis = CustomApiConfig.GetAll().Where(config => config.IsConfigured).ToList();
            if (customApis.Count > 0 && CustomModelSeparator != null)
                ModelSelectorFlyout.Items.Add(CustomModelSeparator);
            foreach (var customApi in customApis)
            {
                ModelSelectorFlyout.Items.Add(CreateModelReasoningMenu(customApi.ModelId, customApi.DisplayName));
            }

            foreach (var item in ModelSelectorFlyout.Items.OfType<MenuFlyoutItem>())
                item.IsEnabled = !_isCustomLocalChat || CustomApiConfig.IsCustomModelId(item.Tag?.ToString());
            UpdateDesktopModelMenuSelection();
        }

        private void LegacyMenuButton_Click(object sender, RoutedEventArgs e)
        {
            string tag = (sender as Button)?.Tag?.ToString();
            if (string.IsNullOrEmpty(tag)) return;
            if (!tag.StartsWith(SkillMenuTagPrefix, StringComparison.Ordinal)) CloseAttachMenu();
            if (tag.StartsWith(SkillMenuTagPrefix, StringComparison.Ordinal)) ChooseSuggestedSkill(tag.Substring(SkillMenuTagPrefix.Length));
            else if (tag == "compress") CompressContextMenuItem_Click(sender, e);
            else if (tag == "local" || tag == "internet_toggle" || tag == "auto_toggle")
            {
                string legacyTag = tag == "internet_toggle" ? "internet" :
                    tag == "auto_toggle" ? "auto_compress" : "local";
                // Reuse the original toggle path so both menus share the same saved state.
                AttachToggleMenuItem_Click(new Button { Tag = legacyTag }, e);
            }
        }

        private void InputTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isStreaming)
            {
                bool stop = string.IsNullOrWhiteSpace(InputTextBox.Text);
                SendButton.Content = stop ? "\uE71A" : "\uE724";
                ToolTipService.SetToolTip(SendButton, stop ? UiText.Get("停止生成", "Stop generation", "停止生成") : UiText.Get("发送插话", "Send correction", "傳送插話"));
            }
            _skillSuggestionsFromMenu = false;
            if (!string.Equals(InputTextBox.Text, _dismissedSkillSuggestionText, StringComparison.Ordinal))
                _dismissedSkillSuggestionText = null;
            _ = RefreshSkillSuggestionsAsync();
        }

        private void InputTextBox_SelectionChanged(object sender, RoutedEventArgs e)
        {
            _skillSuggestionsFromMenu = false;
            _ = RefreshSkillSuggestionsAsync();
        }

        private async void SkillsMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (_isNavigatedAway) return;
            try
            {
                CloseAttachMenu();
                if (CanChooseComposerSkills)
                    await Dispatcher.RunAsync(CoreDispatcherPriority.Low, () => InputTextBox.Focus(FocusState.Programmatic));
                _skillSuggestionsFromMenu = true;
                _dismissedSkillSuggestionText = null;
                await RefreshSkillSuggestionsAsync();
            }
            catch { CloseSkillSuggestions(); }
        }

        private bool CanChooseComposerSkills => !_isSending && !_isStreaming && !IsImageGenerationModel(_selectedModel);

        private async Task RefreshSkillSuggestionsAsync()
        {
            if (_suppressSkillSuggestions || _desktopSkillListPanel == null) return;
            int version = ++_skillSuggestionVersion;
            string text = InputTextBox.Text ?? string.Empty;
            int caret = InputTextBox.SelectionStart;
            int start = InputTextBox.SelectionLength == 0 ? SkillMentionPolicy.FindStart(text, caret) : -1;
            bool fromMenu = _skillSuggestionsFromMenu;
            if (_isNavigatedAway || (!fromMenu && !CanChooseComposerSkills)
                || (!fromMenu && !_skillMentionSelectionCommitted && start < 0) || string.Equals(text, _dismissedSkillSuggestionText, StringComparison.Ordinal))
            { CloseSkillSuggestions(); return; }
            try
            {
                if (!CanChooseComposerSkills)
                {
                    PositionSkillSuggestions();
                    ShowSkillSuggestions(true);
                    return;
                }
                await RefreshDesktopSkillRowsAsync();
                if (version != _skillSuggestionVersion || _isNavigatedAway || InputTextBox.Text != text
                    || InputTextBox.SelectionStart != caret) return;
                _skillMentionStart = start;
                _skillMentionCaret = caret;
                string query = fromMenu || _skillMentionSelectionCommitted ? string.Empty : text.Substring(start + 1, caret - start - 1);
                int visible = 0;
                foreach (var pair in _desktopSkillButtons)
                {
                    bool match = SkillMentionPolicy.Matches(pair.Key, GetSkillDisplayNameCached(pair.Key), query);
                    SetSkillMenuRowVisible(pair.Value, match);
                    if (match) visible++;
                }
                _desktopSkillHeader.Text = visible == 0 ? UiText.T("没有匹配技能（Esc 关闭）") : UiText.T("点击指定技能（Esc 关闭）");
                SynchronizeAttachMenuState();
                PositionSkillSuggestions();
                ShowSkillSuggestions(fromMenu);
            }
            catch { CloseSkillSuggestions(); }
        }

        private void ShowSkillSuggestions(bool fromMenu)
        {
            UpdateSkillChatActions(fromMenu);
            _skillPickerOptions.Visibility = CanChooseComposerSkills ? Visibility.Visible : Visibility.Collapsed;
            _desktopSkillBackButton.Visibility = fromMenu ? Visibility.Visible : Visibility.Collapsed;
            if (_skillSuggestionUsesFlyout != fromMenu)
            {
                // A Flyout may focus its first button even in transient mode. Showing
                // in-page suggestions never asks the focus manager to leave the editor.
                _skillSuggestionUsesFlyout = fromMenu;
                _skillSuggestionOpen = false;
                if (fromMenu)
                {
                    ChatLayoutRoot.Children.Remove(SkillSuggestionSurface);
                    SkillSuggestionSurface.Margin = new Thickness(0);
                    SkillSuggestionSurface.HorizontalAlignment = HorizontalAlignment.Stretch;
                    SkillSuggestionSurface.VerticalAlignment = VerticalAlignment.Stretch;
                    _skillSuggestionFlyout.Content = SkillSuggestionSurface;
                }
                else
                {
                    _skillSuggestionFlyout.Hide();
                    _skillSuggestionFlyout.Content = null;
                    SkillSuggestionSurface.Margin = new Thickness(8, 0, 8, 6);
                    SkillSuggestionSurface.HorizontalAlignment = HorizontalAlignment.Left;
                    SkillSuggestionSurface.VerticalAlignment = VerticalAlignment.Bottom;
                    ChatLayoutRoot.Children.Add(SkillSuggestionSurface);
                }
            }
            SkillSuggestionSurface.Visibility = Visibility.Visible;
            UpdateSkillSuggestionFrame(fromMenu);
            if (_skillSuggestionOpen) return;
            _skillSuggestionOpen = true;
            if (fromMenu) _skillSuggestionFlyout.ShowAt(AttachMenuAnchor);
        }

        private void PositionSkillSuggestions()
        {
            double availableWidth = ComposerInputGrid.ActualWidth > 0 ? ComposerInputGrid.ActualWidth : ActualWidth - 16;
            double availableHeight = Math.Max(0, MessageArea.ActualHeight - 12);
            SkillSuggestionSurface.Width = Math.Max(0, Math.Min(260, availableWidth));
            SkillSuggestionSurface.MaxHeight = Math.Min(520, availableHeight);
            SkillSuggestionScrollViewer.MaxHeight = Math.Max(0, Math.Min(510, availableHeight - 10));
        }

        private bool _skillMentionSelectionCommitted;

        private void CloseSkillSuggestions()
        {
            _skillMentionSelectionCommitted = false;
            _skillSuggestionVersion++;
            _skillMentionStart = -1;
            _skillSuggestionsFromMenu = false;
            if (_skillSuggestionOpen)
            {
                _skillSuggestionOpen = false;
                if (_skillSuggestionUsesFlyout) _skillSuggestionFlyout?.Hide();
                else SkillSuggestionSurface.Visibility = Visibility.Collapsed;
            }
        }

        private void SkillSuggestions_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key != VirtualKey.Escape) return;
            _dismissedSkillSuggestionText = InputTextBox.Text;
            CloseSkillSuggestions();
            InputTextBox.Focus(FocusState.Programmatic);
            e.Handled = true;
        }

        private void ChatPage_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            if (SkillSuggestionSurface.Visibility != Visibility.Visible) return;
            DependencyObject node = e.OriginalSource as DependencyObject;
            while (node != null)
            {
                if (node == InputTextBox || node == SkillSuggestionSurface) return;
                node = VisualTreeHelper.GetParent(node);
            }
            _dismissedSkillSuggestionText = InputTextBox.Text;
            CloseSkillSuggestions();
        }

        private void ChooseSuggestedSkill(string key)
        {
            string text = InputTextBox.Text ?? string.Empty;
            int start = _skillMentionStart;
            int caret = _skillMentionCaret;
            bool fromMenu = _skillSuggestionsFromMenu || _skillMentionSelectionCommitted;
            if (!fromMenu && (start < 0 || caret > text.Length || SkillMentionPolicy.FindStart(text, caret) != start)) return;
            if (!IsSkillSelected(key) && _selectedSkills.Count >= SkillPromptPolicy.MaxSelectedSkills)
            {
                ShowModeSwitchHint(UiText.T("每条消息最多指定 8 个技能，请先移除部分技能"));
                return;
            }
            if (fromMenu)
            {
                // The shared picker stays open: check/uncheck several skills, then Done.
                ApplySkillSelection(key);
                return;
            }
            _suppressSkillSuggestions = true;
            try
            {
                if (!fromMenu)
                {
                    InputTextBox.Text = text.Remove(start, caret - start);
                    InputTextBox.SelectionStart = start;
                }
                if (!IsSkillSelected(key)) ApplySkillSelection(key);
                _skillMentionSelectionCommitted = true;
                foreach (var pair in _desktopSkillButtons) SetSkillMenuRowVisible(pair.Value, true);
                InputTextBox.Focus(FocusState.Programmatic);
            }
            finally { _suppressSkillSuggestions = false; }
        }

        /// <summary>
        /// 切换某个技能的选中状态（多选）。选择状态常驻保留（跨消息、跨会话切换），
        /// 只有用户显式取消才清空。
        /// </summary>
        private void ApplySkillSelection(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return;
            string key = name.Trim();
            bool clearing = _selectedSkills.RemoveAll(
                existing => string.Equals(existing, key, StringComparison.OrdinalIgnoreCase)) > 0;
            if (!clearing)
                _selectedSkills.Add(key);

            UpdateSelectedSkillPreview();
            SynchronizeAttachMenuState();
            _ = ReportSkillSelectionAsync(key, clearing);
        }

        /// <summary>提示当前选中技能（用显示名，异步查询避免阻塞点击）。</summary>
        private async System.Threading.Tasks.Task ReportSkillSelectionAsync(string key, bool clearing)
        {
            string displayName = key;
            try { displayName = await LocalSkillService.GetDisplayNameAsync(key); }
            catch { }
            if (clearing)
            {
                ShowModeSwitchHint(UiText.T("已取消技能：") + displayName);
                return;
            }
            ShowModeSwitchHint(UiText.T("已选择技能：") + displayName
                + UiText.T("（共 ") + _selectedSkills.Count + UiText.T(" 个），之后的消息都会带上"));
        }

        /// <summary>清空所有已选技能。</summary>
        private void ClearSelectedSkillButton_Click(object sender, RoutedEventArgs e)
        {
            _selectedSkills.Clear();
            UpdateSelectedSkillPreview();
            SynchronizeAttachMenuState();
        }

        /// <summary>去掉预览条里某一个技能（点对应的 × 时使用）。</summary>
        private void RemoveSelectedSkillButton_Click(object sender, RoutedEventArgs e)
        {
            string key = (sender as FrameworkElement)?.Tag?.ToString();
            if (string.IsNullOrEmpty(key))
                return;
            _selectedSkills.RemoveAll(existing => string.Equals(existing, key, StringComparison.OrdinalIgnoreCase));
            UpdateSelectedSkillPreview();
            SynchronizeAttachMenuState();
        }

        /// <summary>
        /// 已选技能占一条紧凑横向滚动行；每项可移除，窄屏不挤宽输入框。
        /// 未选择任何技能时整条隐藏。
        /// </summary>
        private void UpdateSelectedSkillPreview()
        {
            if (SelectedSkillChipsPanel == null)
                return;
            SelectedSkillCountText.Text = UiText.T("技能") + " " + _selectedSkills.Count;
            if (_desktopSkillHeader != null)
                _desktopSkillHeader.Text = UiText.T("选择技能") + "  " + _selectedSkills.Count + "/" + SkillPromptPolicy.MaxSelectedSkills;
            SelectedSkillChipsPanel.Children.Clear();
            foreach (string key in _selectedSkills.ToList())
            {
                var chip = Mdl2ThemeResources.Apply(new Border
                {
                    Background = GetThemeBrush("SystemControlBackgroundBaseLowBrush", Color.FromArgb(255, 45, 45, 48)),
                    CornerRadius = MessageCorner(4),
                    BorderThickness = new Thickness(1),
                    BorderBrush = GetThemeBrush("SystemControlForegroundBaseLowBrush", Colors.Gray),
                    Padding = new Thickness(8, 0, 0, 0),
                    Margin = new Thickness(0, 0, 4, 0)
                }, "Background", "SystemControlBackgroundBaseLowBrush", "BorderBrush", "SystemControlForegroundBaseLowBrush");
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var label = Mdl2ThemeResources.Apply(new TextBlock
                {
                    Text = GetSkillDisplayNameCached(key),
                    FontSize = 12,
                    MaxWidth = 112,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = GetThemeBrush("SystemControlForegroundBaseHighBrush", Colors.White)
                }, "Foreground", "SystemControlForegroundBaseHighBrush");
                row.Children.Add(label);
                var remove = new Button
                {
                    Content = "\uE711",
                    FontFamily = new FontFamily("Segoe MDL2 Assets"),
                    FontSize = 10,
                    Width = 30,
                    Height = 30,
                    MinWidth = 30,
                    MinHeight = 30,
                    Padding = new Thickness(0),
                    Margin = new Thickness(4, 0, 0, 0),
                    Background = new SolidColorBrush(Colors.Transparent),
                    BorderThickness = new Thickness(0),
                    Tag = key
                };
                ToolTipService.SetToolTip(remove, UiText.T("取消该技能"));
                remove.Click += RemoveSelectedSkillButton_Click;
                if (UiStyleService.IsMdl2)
                {
                    RestoreMdl2Control(remove);
                    remove.Width = remove.Height = 30;
                    remove.MinWidth = remove.MinHeight = 30;
                    remove.FontSize = 12;
                    remove.Padding = new Thickness(0);
                }
                Windows.UI.Xaml.Automation.AutomationProperties.SetName(remove, UiText.T("取消该技能") + " " + label.Text);
                ToolTipService.SetToolTip(label, label.Text);
                Grid.SetColumn(remove, 1);
                row.Children.Add(remove);
                chip.Child = row;
                SelectedSkillChipsPanel.Children.Add(chip);
                _ = SetSkillChipLabelAsync(label, key);
            }
            SelectedSkillPreview.Visibility = _selectedSkills.Count == 0
                ? Visibility.Collapsed
                : Visibility.Visible;
            UpdateComposerContextVisibility();
        }

        private static async System.Threading.Tasks.Task SetSkillChipLabelAsync(TextBlock label, string key)
        {
            try
            {
                string displayName = await LocalSkillService.GetDisplayNameAsync(key);
                if (!string.IsNullOrWhiteSpace(displayName))
                {
                    label.Text = displayName;
                    ToolTipService.SetToolTip(label, displayName);
                }
            }
            catch
            {
            }
        }

        private void AttachButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                SynchronizeAttachMenuState();
                SynchronizeCustomModelMenuItem();
                CloseSkillSuggestions();
                UpdateDesktopMenuBounds();
                OpenComposerAttachMenu();
            }
            catch
            {
            }
        }

        private void CloseAttachMenu()
        {
            StopComposerMenuHover();
            AttachFlyout.Hide();
            _composerAttachFlyout?.Hide();
            _composerModelFlyout?.Hide();
            _composerApprovalFlyout?.Hide();
        }

        private void AttachMenuItem_Click(object sender, RoutedEventArgs e)
        {
            string action = (sender as FrameworkElement)?.Tag?.ToString();
            if (string.Equals(action, "clipboard", StringComparison.OrdinalIgnoreCase))
            {
                ClipboardAttachmentButton_Click(sender, e);
                return;
            }

            if (action == "file" || action == "image")
                AttachActionButton_Click(new Button { Tag = action }, e);
        }

        private void AttachToggleMenuItem_Click(object sender, RoutedEventArgs e)
        {
            string tag = (sender as FrameworkElement)?.Tag?.ToString();
            // Work modes share the @ picker and the original exclusivity/settings path.
            try { CloseAttachMenu(); } catch { }
            CloseSkillSuggestions();
            switch (tag)
            {
                case "local":
                    // 菜单按钮不是 ToggleSwitch，点击前先翻转隐藏状态，避免一直走关闭分支。
                    SetLocalComputerToggle(!LocalComputerToggleSwitch.IsOn);
                    _ = HandleLocalComputerToggleAsync();
                    break;
                case "thinking":
                    ApplyThinkingSelection(!ServerConfig.GetThinkingModeEnabled());
                    break;
                case "internet":
                    ServerConfig.SetInternetSearchEnabled(!ServerConfig.GetInternetSearchEnabled());
                    break;
                case "auto_compress":
                    bool enabled = !ServerConfig.GetAutoContextCompressionEnabled();
                    ServerConfig.SetAutoContextCompressionEnabled(enabled);
                    ShowModeSwitchHint(enabled ? UiText.T("已开启自动压缩上下文") : UiText.T("已关闭自动压缩上下文"));
                    break;
            }
            SynchronizeAttachMenuState();
        }

        /// <summary>
        /// 菜单圆角跟随系统：Win10 直角、Win11 圆角（8px）。Control.CornerRadius 在 14393/移动端
        /// 不存在，只能在运行时按契约检测后设置，避免 XAML 编译期引用导致旧系统解析崩溃。
        /// </summary>
        private void AttachFlyout_Opened(object sender, object e)
        {
            try
            {
                // Popup input is not routed through the page Frame. Attach all three
                // composer menus before any native-material early return.
                if (Window.Current != null)
                    foreach (Windows.UI.Xaml.Controls.Primitives.Popup popup in VisualTreeHelper.GetOpenPopups(Window.Current))
                        PointerLightService.InitializePopup(popup.Child as FrameworkElement);
                if (IsDesktopDevice && Window.Current != null)
                    UpdateDesktopMenuBounds();
                if (ReferenceEquals(sender, _skillSuggestionFlyout))
                {
                    UpdateSkillSuggestionFrame(true);
                    Windows11VisualStyleService.StyleFlyoutPresenter(FindSkillSuggestionPresenter());
                    return;
                }
                if (UiStyleService.IsMdl2 && !MaterialEffectService.ShouldOverrideNativeSurface) return;
                if (Window.Current != null)
                {
                    // Win11 compact content owns its only surface; Win10 retains the native presenter.
                    foreach (Windows.UI.Xaml.Controls.Primitives.Popup popup in VisualTreeHelper.GetOpenPopups(Window.Current))
                    {
                        Control micaPresenter = FindFlyoutPresenter(popup.Child);
                        if (micaPresenter != null)
                        {
                            bool compact = micaPresenter is ContentControl contentPresenter && contentPresenter.Content is Border surface &&
                                surface.Tag as string == "CompactMenuSurface";
                            if (compact) Windows11VisualStyleService.StyleCompactMenuPresenter(micaPresenter);
                            else Windows11VisualStyleService.StyleFlyoutPresenter(micaPresenter);
                        }
                    }
                }

                if (UiStyleService.IsMdl2) return;
                if (Window.Current == null ||
                    !ApiInformation.IsPropertyPresent("Windows.UI.Xaml.Controls.Control", "CornerRadius"))
                    return;

                int build = DeviceCompatibilityService.WindowsBuildNumber;
                if (build < 22000)
                    return; // Win10：保持直角，与系统一致

                foreach (Windows.UI.Xaml.Controls.Primitives.Popup popup in VisualTreeHelper.GetOpenPopups(Window.Current))
                {
                    Control presenter = FindFlyoutPresenter(popup.Child);
                    if (presenter != null)
                        presenter.CornerRadius = new CornerRadius(8);
                }
            }
            catch
            {
            }
        }

        private static Control FindFlyoutPresenter(DependencyObject root)
        {
            var control = root as Control;
            if (control != null && (string.Equals(control.GetType().Name, "FlyoutPresenter", StringComparison.Ordinal) ||
                string.Equals(control.GetType().Name, "MenuFlyoutPresenter", StringComparison.Ordinal)))
                return control;

            if (root == null)
                return null;

            int childCount = VisualTreeHelper.GetChildrenCount(root);
            for (int index = 0; index < childCount; index++)
            {
                Control found = FindFlyoutPresenter(VisualTreeHelper.GetChild(root, index));
                if (found != null)
                    return found;
            }
            return null;
        }

        private bool _syncingAttachMenuToggles;

        /// <summary>打开 + 菜单前同步各开关状态（不触发动作，避免打开菜单就改设置）。</summary>
        private void SynchronizeAttachMenuState()
        {
            _syncingAttachMenuToggles = true;
            try
            {
                LocalComputerToggleSwitch.IsOn = _workingDirectoryEnabled;
                ThinkingModeToggleSwitch.IsOn = ServerConfig.GetThinkingModeEnabled();
                InternetSearchToggleSwitch.IsOn = ServerConfig.GetInternetSearchEnabled();
                AutoCompressToggleSwitch.IsOn = ServerConfig.GetAutoContextCompressionEnabled();
                CompressContextButton.IsEnabled = IsCustomApiConversation() && !_isStreaming && !_isSending && !_isCompressingContext;
            }
            finally
            {
                _syncingAttachMenuToggles = false;
            }

            UpdateAttachMenuLabels();
        }

        private void UpdateAttachMenuLabels()
        {
            bool localEnabled = _workingDirectoryEnabled;
            bool internetEnabled = ServerConfig.GetInternetSearchEnabled();
            bool autoCompressEnabled = ServerConfig.GetAutoContextCompressionEnabled();
            CompressContextButton.IsEnabled = IsCustomApiConversation() && !_isStreaming && !_isSending && !_isCompressingContext;

            SetDesktopMenuLabel(_desktopInternetSearchMenuButton, UiText.T("联网搜索"), internetEnabled);
            SetDesktopMenuLabel(_desktopAutoCompressMenuButton, UiText.T("自动压缩上下文"), autoCompressEnabled);
            ToolTipService.SetToolTip(_desktopAutoCompressMenuButton, ContextPolicyDescription());
            // 技能行只刷新勾选态：文字在建行时已按描述符写入中文名，
            // 这里若再写一次会在显示名缓存未命中时把英文 key 覆盖上去。
            foreach (var pair in _desktopSkillButtons)
                SetDesktopMenuSelected(pair.Value, IsSkillSelected(pair.Key));
            if (_desktopCompressContextMenuButton != null)
                _desktopCompressContextMenuButton.IsEnabled = IsCustomApiConversation() && !_isStreaming && !_isSending && !_isCompressingContext;
        }

        /// <summary>技能显示名缓存：菜单/预览频繁刷新，同步读取时先用缓存，后台异步补全。</summary>
        private readonly Dictionary<string, string> _skillDisplayNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>去掉移动端菜单项末尾的勾选标记，取出纯显示名。</summary>
        private static string StripMobileSkillCheckmark(string text)
        {
            if (string.IsNullOrEmpty(text))
                return string.Empty;
            const string mark = " ✓";
            return text.EndsWith(mark, StringComparison.Ordinal)
                ? text.Substring(0, text.Length - mark.Length)
                : text;
        }

        /// <summary>
        /// 记录一批描述符里自带的显示名。菜单建行与后续刷新都从这里取中文名，
        /// 避免缓存未命中时把英文 key 写回界面。
        /// </summary>
        private void RememberSkillDisplayNames(IEnumerable<SkillDescriptor> skills)
        {
            if (skills == null)
                return;
            foreach (SkillDescriptor skill in skills)
            {
                if (skill == null || string.IsNullOrEmpty(skill.Key))
                    continue;
                if (!string.IsNullOrWhiteSpace(skill.DisplayName))
                    _skillDisplayNames[skill.Key] = skill.DisplayName;
            }
        }

        /// <summary>
        /// 取技能显示名：优先用已知缓存；未知时返回 null，由调用方保留原文本，
        /// 并在后台补全后重刷。绝不用英文 key 覆盖已有中文名。
        /// </summary>
        private string TryGetSkillDisplayName(string key)
        {
            if (string.IsNullOrEmpty(key))
                return null;
            if (_skillDisplayNames.TryGetValue(key, out string cached) && !string.IsNullOrWhiteSpace(cached))
                return cached;
            _ = CacheSkillDisplayNameAsync(key);
            return null;
        }

        /// <summary>显示名（用于消息标注等必须有文字的场合）：未知时退回 key。</summary>
        private string GetSkillDisplayNameCached(string key)
        {
            return TryGetSkillDisplayName(key) ?? key ?? string.Empty;
        }

        private async System.Threading.Tasks.Task CacheSkillDisplayNameAsync(string key)
        {
            try
            {
                string displayName = await LocalSkillService.GetDisplayNameAsync(key);
                if (string.IsNullOrWhiteSpace(displayName))
                    return;
                _skillDisplayNames[key] = displayName;
                if (_desktopSkillButtons.TryGetValue(key, out Button button))
                    SetDesktopMenuSelected(button, displayName, IsSkillSelected(key));
            }
            catch
            {
            }
        }

        private bool IsSkillSelected(string key)
        {
            if (string.IsNullOrEmpty(key))
                return false;
            foreach (string selected in _selectedSkills)
                if (string.Equals(selected, key, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        private void ReconcileSelectedSkills(IReadOnlyList<SkillDescriptor> skills)
        {
            IList<string> enabled = SkillPresentationPolicy.EnabledSelection(_selectedSkills, skills);
            _selectedSkills.RemoveAll(key => !enabled.Contains(key, StringComparer.OrdinalIgnoreCase));
            UpdateSelectedSkillPreview();
        }

        private async System.Threading.Tasks.Task RefreshSelectedSkillsAsync()
        {
            try
            {
                IReadOnlyList<SkillDescriptor> skills = await SkillRegistryService.Instance.GetEnabledSkillsAsync(_workingDirectoryEnabled);
                if (_isNavigatedAway)
                    return;
                RememberSkillDisplayNames(skills);
                ReconcileSelectedSkills(skills);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[ChatPage] Skill selection refresh unavailable: " + ex.GetType().Name);
            }
        }

        private void SetLocalComputerToggle(bool isOn)
        {            bool previous = _syncingAttachMenuToggles;
            _syncingAttachMenuToggles = true;
            try
            {
                LocalComputerToggleSwitch.IsOn = isOn;
            }
            finally
            {
                _syncingAttachMenuToggles = previous;
            }
        }

        private void SetThinkingModeToggle(bool isOn)
        {
            bool previous = _syncingAttachMenuToggles;
            _syncingAttachMenuToggles = true;
            try
            {
                ThinkingModeToggleSwitch.IsOn = isOn;
            }
            finally
            {
                _syncingAttachMenuToggles = previous;
            }
        }

        private void SetInternetSearchToggle(bool isOn)
        {
            bool previous = _syncingAttachMenuToggles;
            _syncingAttachMenuToggles = true;
            try
            {
                InternetSearchToggleSwitch.IsOn = isOn;
            }
            finally
            {
                _syncingAttachMenuToggles = previous;
            }
        }

        private void SetAutoCompressToggle(bool isOn)
        {
            bool previous = _syncingAttachMenuToggles;
            _syncingAttachMenuToggles = true;
            try
            {
                AutoCompressToggleSwitch.IsOn = isOn;
            }
            finally
            {
                _syncingAttachMenuToggles = previous;
            }
        }

        private void LocalComputerToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_syncingAttachMenuToggles)
                return;

            _ = HandleLocalComputerToggleAsync();
        }

        private async System.Threading.Tasks.Task HandleLocalComputerToggleAsync()
        {
            try
            {
                if (_isSending || _isStreaming)
                {
                    SetLocalComputerToggle(_workingDirectoryEnabled);
                    return;
                }

                if (LocalComputerToggleSwitch.IsOn)
                {
                    // 恢复优先级：本次会话内暂存目录 → 最近一次使用目录（跨会话记忆）→ 文件夹选择器
                    StorageFolder folder = _rememberedWorkingDirectoryFolder;
                    if (folder == null)
                        folder = await LocalComputerService.Instance.TryGetLastWorkingDirectoryAsync();
                    if (folder == null)
                    {
                        SetLocalComputerToggle(false);
                        folder = await LocalComputerService.Instance.PickWorkingDirectoryAsync();
                        if (folder == null)
                            return;
                        SetLocalComputerToggle(true);
                    }
                    _rememberedWorkingDirectoryFolder = null;
                    await BindWorkingDirectoryAsync(folder);
                }
                else
                {
                    await ClearWorkingDirectoryAsync();
                }
            }
            catch (NotSupportedException)
            {
                SetLocalComputerToggle(false);
            }
            catch
            {
                SetLocalComputerToggle(_workingDirectoryEnabled);
            }
        }

        private void ThinkingModeToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_syncingAttachMenuToggles)
                return;

            ApplyThinkingSelection(ThinkingModeToggleSwitch.IsOn);
            SynchronizeAttachMenuState();
        }

        private void ApplyThinkingSelection(bool enabled)
        {
            RuntimeModel thinkingModel = RuntimeModelCatalog.ResolveForThinkingMode(_selectedModel, enabled);
            if (enabled && !thinkingModel.SupportsThinking)
            {
                SetThinkingModeToggle(false);
                ShowModeSwitchHint(UiText.Get("该模型不支持思考等级。", "This model does not support reasoning levels.", "此模型不支援思考等級。"));
                return;
            }
            if (!enabled && !RuntimeModelCatalog.Resolve(_selectedModel).CanDisableThinking && _selectedModel != "auto")
            {
                if (!ServerConfig.GetThinkingModeEnabled()) ServerConfig.SetReasoningProfile("low");
                ServerConfig.SetThinkingModeEnabled(true);
                SetThinkingModeToggle(true);
                ShowModeSwitchHint(UiText.T("该模型不支持关闭思考"));
                return;
            }
            if (enabled && !ServerConfig.GetThinkingModeEnabled())
                ServerConfig.SetReasoningProfile(RuntimeModelCatalog.NormalizeProfile(_selectedModel, "auto") ?? "auto");
            ServerConfig.SetThinkingModeEnabled(enabled);
        }

        private void InternetSearchToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_syncingAttachMenuToggles)
                return;
            ServerConfig.SetInternetSearchEnabled(InternetSearchToggleSwitch.IsOn);
        }

        private void AutoCompressToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_syncingAttachMenuToggles)
                return;
            ServerConfig.SetAutoContextCompressionEnabled(AutoCompressToggleSwitch.IsOn);
            ShowModeSwitchHint(AutoCompressToggleSwitch.IsOn ? UiText.T("已开启自动压缩上下文") : UiText.T("已关闭自动压缩上下文"));
        }

        /// <summary>Grid 行没有默认按钮态，手动给悬停/按压反馈。</summary>
        private void AttachMenuRow_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            SetAttachMenuRowBackground(sender as Panel, 0.08);
        }

        private void AttachMenuRow_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            SetAttachMenuRowBackground(sender as Panel, 0);
        }

        private void AttachMenuRow_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            SetAttachMenuRowBackground(sender as Panel, 0.15);
        }

        private void AttachMenuRow_PointerReleased(object sender, PointerRoutedEventArgs e)
        {
            SetAttachMenuRowBackground(sender as Panel, 0.08);
        }

        private static void SetAttachMenuRowBackground(Panel row, double opacity)
        {
            if (row == null)
                return;
            if (opacity <= 0)
            {
                row.Background = new SolidColorBrush(Colors.Transparent);
                return;
            }

            bool isDark = ThemeCompatibilityService.GetElementTheme(row) == ElementTheme.Dark;
            byte alpha = (byte)Math.Round(255 * opacity);
            row.Background = new SolidColorBrush(isDark
                ? Color.FromArgb(alpha, 255, 255, 255)
                : Color.FromArgb(alpha, 0, 0, 0));
        }

        /// <summary>手动压缩上下文：把较早的对话归纳成摘要，保留最近消息继续对话。</summary>
        private async void CompressContextMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (_isCompressingContext)
                return;
            try
            {
                if (_isStreaming || _isSending)
                {
                    ShowRegenerationHint(UiText.T("正在生成回复，请稍后再压缩上下文"));
                    return;
                }
                if (!IsCustomApiConversation())
                {
                    ShowRegenerationHint(UiText.T("仅第三方 API 模型对话支持上下文压缩"));
                    return;
                }

                CustomApiConfig api = CustomApiConfig.GetByModelId(_selectedModel);
                if (api?.IsConfigured != true)
                {
                    ShowRegenerationHint(UiText.T("自定义 API 未配置，无法压缩上下文"));
                    return;
                }
                if (!ContextCompressionService.CanCompress(_messages))
                {
                    ShowRegenerationHint(UiText.T("当前对话消息较少，无需压缩"));
                    return;
                }

                try { CloseAttachMenu(); } catch { }
                _isCompressingContext = true;
                CompressContextButton.IsEnabled = false;
                ShowRegenerationHint(UiText.T("正在压缩上下文，请稍候…"));
                ContextCompressionResult result = await ContextCompressionService.CompressAsync(
                    api, _messages, System.Threading.CancellationToken.None);
                if (!result.Success)
                {
                    ShowRegenerationHint(result.Error ?? UiText.T("上下文压缩失败，请稍后重试"));
                    return;
                }

                _messages = result.Messages;
                DisplaySessionMessages(_messages);
                await SaveCurrentMessagesAsync();
                ShowRegenerationHint(UiText.T("上下文已压缩：") + result.CompressedMessageCount + UiText.T(" 条早期消息已归纳为摘要")
                    + (result.UsedFallback ? UiText.T("（本地摘要）") : ""));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ChatPage] CompressContext: {ex.Message}");
                ShowRegenerationHint(UiText.T("上下文压缩失败，请稍后重试"));
            }
            finally
            {
                _isCompressingContext = false;
                CompressContextButton.IsEnabled = !_isStreaming && !_isSending && IsCustomApiConversation();
            }
        }

        /// <summary>
        /// 发送前自动压缩：第三方 API 会话的估算 token 超过阈值时，把较早消息归纳成摘要。
        /// 成功时已刷新消息显示，调用方无需再追加用户气泡。
        /// </summary>
        private async System.Threading.Tasks.Task<bool> TryAutoCompressContextAsync()
        {
            try
            {
                if (_isCompressingContext || !ServerConfig.GetAutoContextCompressionEnabled() || !IsCustomApiConversation())
                    return false;
                if (!ContextCompressionService.ShouldAutoCompress(_messages, CustomApiConfig.GetByModelId(_selectedModel)?.ModelName))
                    return false;

                CustomApiConfig api = CustomApiConfig.GetByModelId(_selectedModel);
                if (api?.IsConfigured != true)
                    return false;

                _isCompressingContext = true;
                ContextCompressionResult result = await ContextCompressionService.CompressAsync(
                    api, _messages, System.Threading.CancellationToken.None);
                if (!result.Success)
                    return false;

                _messages = result.Messages;
                DisplaySessionMessages(_messages);
                ShowRegenerationHint(UiText.T("上下文较长，已自动归纳 ") + result.CompressedMessageCount + UiText.T(" 条早期消息为摘要")
                    + (result.UsedFallback ? UiText.T("（本地摘要）") : ""));
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ChatPage] AutoCompressContext: {ex.Message}");
                return false;
            }
            finally
            {
                _isCompressingContext = false;
            }
        }

        private async void AttachActionButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_isSending || _isStreaming)
                    return;

                if (sender is FrameworkElement element)
                {
                    string type = element.Tag?.ToString();
                    try { CloseAttachMenu(); } catch { }
                    var picker = new Windows.Storage.Pickers.FileOpenPicker();
                    if (type == "image")
                    {
                        picker.FileTypeFilter.Add(".png");
                        picker.FileTypeFilter.Add(".jpg");
                        picker.FileTypeFilter.Add(".jpeg");
                        picker.FileTypeFilter.Add(".gif");
                        picker.FileTypeFilter.Add(".webp");
                    }
                    else
                    {
                        picker.FileTypeFilter.Add("*");
                    }

                    var files = await picker.PickMultipleFilesAsync();
                    await AddClipboardFilesAsync(files);
                }
            }
            catch { await ShowClipboardAttachmentErrorAsync(UiText.T("无法添加所选附件，请减少选择或更换文件后重试。")); }
        }

        private async System.Threading.Tasks.Task BindWorkingDirectoryAsync(StorageFolder folder)
        {
            _workingDirectoryFolder = folder;
            _workingDirectoryEnabled = true;
            _pendingWorkingDirectoryToken = null;
            if (!string.IsNullOrEmpty(_sessionId))
            {
                LocalComputerService.Instance.SaveWorkingDirectory(_sessionId, folder);
                // 服务端持久化：重启/换设备后列表图标不消失，最近工作目录可复用
                _ = ChatService.Instance.UpdateSessionLocalContextAsync(_sessionId, true, folder.Path);
            }
            else
            {
                _pendingWorkingDirectoryToken = LocalComputerService.Instance.SaveWorkingDirectory(string.Empty, folder);
            }
            SetLocalComputerToggle(true);
            UpdateWorkingDirectoryPreview(folder);
            await RefreshDesktopSkillRowsAsync();
        }

        private async System.Threading.Tasks.Task RestoreWorkingDirectoryAsync()
        {
            if (!LocalComputerService.IsSupported || string.IsNullOrEmpty(_sessionId))
                return;

            StorageFolder folder = await LocalComputerService.Instance.TryGetWorkingDirectoryAsync(_sessionId);
            if (folder == null && LocalComputerService.HasSessionUsedWorkingDirectory(_sessionId))
            {
                // A cloud/native link is not consent to reuse another conversation/account's last root.
                // Legacy bindings have no verifiable scope and must be selected locally once.
                ShowModeSwitchHint(UiText.T("此对话的本地目录权限不可用或需升级确认，请在本机重新选择目录。"));
            }
            if (folder == null)
                return;

            _workingDirectoryFolder = folder;
            _workingDirectoryEnabled = true;
            SetLocalComputerToggle(true);
            UpdateWorkingDirectoryPreview(folder);
            await RefreshDesktopSkillRowsAsync();
        }

        private async void OpenWorkingDirectoryButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_workingDirectoryFolder == null)
                    return;
                await Launcher.LaunchFolderAsync(_workingDirectoryFolder);
            }
            catch
            {
            }
        }

        private async void ReselectWorkingDirectoryButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_isSending || _isStreaming)
                    return;
                StorageFolder folder = await LocalComputerService.Instance.PickWorkingDirectoryAsync();
                if (folder == null)
                    return;
                await BindWorkingDirectoryAsync(folder);
            }
            catch (NotSupportedException)
            {
            }
            catch
            {
            }
        }

        private void ClearWorkingDirectoryButton_Click(object sender, RoutedEventArgs e)
        {
            _ = ClearWorkingDirectoryAsync();
        }

        private async System.Threading.Tasks.Task ClearWorkingDirectoryAsync()
        {
            _workingDirectoryEnabled = false;
            _workingDirectoryFolder = null;
            if (!string.IsNullOrEmpty(_sessionId))
            {
                LocalComputerService.Instance.RemoveWorkingDirectory(_sessionId);
            }
            else if (!string.IsNullOrEmpty(_pendingWorkingDirectoryToken))
            {
                try
                {
                    Windows.Storage.AccessCache.StorageApplicationPermissions.FutureAccessList.Remove(_pendingWorkingDirectoryToken);
                }
                catch
                {
                }
            }
            _pendingWorkingDirectoryToken = null;
            SetLocalComputerToggle(false);
            WorkingDirectoryPreview.Visibility = Visibility.Collapsed;
            await RefreshDesktopSkillRowsAsync();
        }

        /// <summary>顶部短暂提示 + Windows 通知（互斥切换等），3.5 秒后自动消失。</summary>
        private int _modeSwitchHintVersion;

        private async void ShowModeSwitchHint(string message)
        {
            ModeSwitchHintText.Text = message;
            ModeSwitchHint.Visibility = Visibility.Visible;
            ReplyNotificationService.NotifyToolModeSwitch(message);
            int version = ++_modeSwitchHintVersion;
            await System.Threading.Tasks.Task.Delay(3500);
            if (version == _modeSwitchHintVersion)
                ModeSwitchHint.Visibility = Visibility.Collapsed;
        }

        // ── AI 工具权限确认栏（工作路径栏下方的内嵌确认）────────────────────

        private string _toolPermissionFullDetail = string.Empty;

        private async Task<ToolPermissionDecision> OnToolPermissionRequestedHandler(Guid streamId, string toolName, string description, string fullDetail)
        {
            if (streamId != _activeStreamId || _isNavigatedAway || !_isStreaming || !IsOwnedChatScopeCurrent())
                return ToolPermissionDecision.Ignored;
            string scope = ServerConfig.GetCacheScope();
            var decision = await OnToolPermissionRequestedHandler(toolName, description, fullDetail);
            return streamId == _activeStreamId && scope == ServerConfig.GetCacheScope() && !_isNavigatedAway && _isStreaming && IsOwnedChatScopeCurrent()
                ? decision : ToolPermissionDecision.Ignored;
        }

        private async Task<ToolPermissionDecision> OnToolPermissionRequestedHandler(string toolName, string description, string fullDetail)
        {
            if (toolName != "run_command" && toolName != "sandbox_exec")
                return await RequestManualToolPermissionAsync(toolName, description, fullDetail);
            if (_isNavigatedAway || !_isStreaming || !IsOwnedChatScopeCurrent()) return ToolPermissionDecision.Ignored;
            string mode = ServerConfig.GetCommandApprovalMode();
            if (mode == "full") return ToolPermissionDecision.AllowedOnce;
            if (mode == "auto")
            {
                Guid stream = _activeStreamId;
                string scope = ServerConfig.GetCacheScope();
                string reviewMessage;
                try
                {
                    JObject payload = null;
                    await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                    {
                        string task = string.Join("\n", _messages.Where(m => m.Role == "user").Reverse().Take(4).Reverse().Select(m => m.Content));
                        if (task.Length > 16000) task = task.Substring(task.Length - 16000);
                        payload = new JObject { ["reviewId"] = Guid.NewGuid().ToString("N"), ["tool"] = toolName,
                            ["arguments"] = JObject.Parse(fullDetail), ["task"] = task, ["workspace"] = _workingDirectoryFolder?.Path ?? string.Empty };
                        ShowModeSwitchHint(UiText.Get("正在自动审批命令 · codex-auto-review", "Reviewing command · codex-auto-review", "正在自動審批命令 · codex-auto-review"));
                    });
                    JObject review = await ChatService.Instance.ReviewCommandAsync(stream, payload);
                    if (stream != _activeStreamId || scope != ServerConfig.GetCacheScope() || !_isStreaming || mode != ServerConfig.GetCommandApprovalMode()) return ToolPermissionDecision.Ignored;
                    reviewMessage = (review.Value<bool>("allowed") ? UiText.Get("审批通过 · 已扣 1 点：", "Approved · 1 point: ", "審批通過 · 已扣 1 點：")
                        : UiText.Get("自动审批未通过 · 已扣 1 点：", "Review denied · 1 point: ", "自動審批未通過 · 已扣 1 點：")) + review.Value<string>("reason");
                    await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => ShowModeSwitchHint(reviewMessage));
                    if (review.Value<bool>("allowed")) return ToolPermissionDecision.AllowedOnce;
                }
                catch (Exception ex)
                {
                    if (stream != _activeStreamId || scope != ServerConfig.GetCacheScope() || !_isStreaming) return ToolPermissionDecision.Ignored;
                    reviewMessage = ex is OperationCanceledException ? UiText.Get("自动审批超时。", "Automatic review timed out.", "自動審批逾時。") : ex.Message;
                }
                description = reviewMessage + UiText.Get("\n请手动确认本次命令：\n", "\nConfirm this command manually:\n", "\n請手動確認本次命令：\n") + description;
            }
            return await RequestManualToolPermissionAsync(toolName, description, fullDetail);
        }

        private Task<ToolPermissionDecision> RequestManualToolPermissionAsync(string toolName, string description, string fullDetail)
        {
            if (_isNavigatedAway)
                return Task.FromResult(ToolPermissionDecision.Ignored);

            // 已「始终允许」的类型直接放行，不再打扰用户
            if (toolName != "run_command" && toolName != "sandbox_exec" && !string.IsNullOrEmpty(toolName) && _alwaysAllowedTools.Contains(toolName))
                return Task.FromResult(ToolPermissionDecision.AllowedAlways);

            var tcs = new TaskCompletionSource<ToolPermissionDecision>();
            _ = ExpireToolPermissionAsync(tcs);
            _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                if (_isNavigatedAway)
                {
                    tcs.TrySetResult(ToolPermissionDecision.Ignored);
                    return;
                }
                if (tcs.Task.IsCompleted) return;
                bool unsupportedOnMobile = IsMobileDevice && IsUnsupportedMobileTool(toolName);
                ToolPermissionTitle.Text = unsupportedOnMobile
                    ? UiText.T("功能在移动端不可用")
                    : UiText.T("AI 请求执行敏感操作");
                ToolPermissionAlwaysButton.Visibility = unsupportedOnMobile || toolName == "run_command" || toolName == "sandbox_exec"
                    ? Visibility.Collapsed
                    : Visibility.Visible;
                CompleteToolPermission(ToolPermissionDecision.Ignored);
                _toolPermissionTcs = tcs;
                _toolPermissionToolName = toolName ?? string.Empty;
                _toolPermissionFullDetail = fullDetail ?? string.Empty;
                ToolPermissionText.Text = (description ?? string.Empty) + UiText.T("\n60 秒内未操作将返回授权超时，操作不会执行。");
                ToolPermissionFullCommandButton.Visibility = !string.IsNullOrWhiteSpace(_toolPermissionFullDetail)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                ToolPermissionPreview.Visibility = Visibility.Visible;
                ReplyNotificationService.NotifyToolPermissionRequested(toolName, description);
            });
            return tcs.Task;
        }

        private async Task ExpireToolPermissionAsync(TaskCompletionSource<ToolPermissionDecision> pending)
        {
            if (await Task.WhenAny(pending.Task, Task.Delay(TimeSpan.FromSeconds(ToolPermissionResult.TimeoutSeconds))) == pending.Task) return;
            if (!pending.TrySetResult(ToolPermissionDecision.TimedOut)) return;
            try
            {
                await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    if (_toolPermissionTcs == pending) CompleteToolPermission(ToolPermissionDecision.TimedOut);
                });
            }
            catch { }
        }

        private void ToolPermissionIgnoreButton_Click(object sender, RoutedEventArgs e)
        {
            CompleteToolPermission(ToolPermissionDecision.Ignored);
        }

        private void CommandApprovalMode_Click(object sender, RoutedEventArgs e)
        {
            string mode = (sender as MenuFlyoutItem)?.Tag as string;
            if (mode == null) return;
            ServerConfig.SetCommandApprovalMode(mode);
            _alwaysAllowedTools.Remove("run_command");
            _alwaysAllowedTools.Remove("sandbox_exec");
            SynchronizeAttachMenuState();
            ShowModeSwitchHint(mode == "full" ? UiText.Get("完全访问：命令直接执行，系统 UAC 仍生效。", "Full access: commands run directly; system UAC still applies.", "完全存取：命令直接執行，系統 UAC 仍生效。")
                : mode == "auto" ? UiText.Get("自动审批：codex-auto-review，每次有效审批消耗 1 点。", "Automatic review: codex-auto-review, 1 point per valid review.", "自動審批：codex-auto-review，每次有效審批消耗 1 點。")
                : UiText.Get("手动审批：执行命令前由你确认。", "Manual approval: confirm commands before execution.", "手動審批：執行命令前由你確認。"));
        }

        private async void ToolPermissionFullCommandButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(_toolPermissionFullDetail))
                    return;
                var scrollViewer = new ScrollViewer
                {
                    MaxHeight = 420,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                };
                scrollViewer.Content = Mdl2ThemeResources.Apply(new TextBlock
                {
                    Text = _toolPermissionFullDetail,
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 13,
                    TextWrapping = TextWrapping.NoWrap,
                    Foreground = GetThemeBrush("SystemControlForegroundBaseHighBrush", Colors.White)
                }, "Foreground", "SystemControlForegroundBaseHighBrush");
                var dialog = new ContentDialog
                {
                    Title = UiText.T("完整命令预览"),
                    Content = scrollViewer,
                    PrimaryButtonText = UiText.T("关闭"),
                    DefaultButton = ContentDialogButton.Primary
                };
                await dialog.ShowAsync();
            }
            catch
            {
            }
        }

        private Task<string> OnWorkingDirectoryRequestedHandler()
        {
            if (_isNavigatedAway || !LocalComputerService.IsSupported)
                return Task.FromResult("permission:ignored");

            var tcs = new TaskCompletionSource<string>();
            _ = ExpireDirectoryPermissionAsync(tcs);
            _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
            {
                try
                {
                    if (_isNavigatedAway)
                    {
                        tcs.TrySetResult("permission:denied");
                        return;
                    }
                    // A model tool call never launches a system picker without an explicit in-app decision.
                    var permission = await OnToolPermissionRequestedHandler("working_directory", UiText.T("AI 请求访问本机文件。只有选择文件夹后，该目录才会对当前对话可用。"), UiText.T("选择并授权一个工作目录；不会授予整个磁盘访问权。联网搜索和显示图片不需要此权限。"));
                    if (!ToolPermissionResult.IsAllowed(permission) || tcs.Task.IsCompleted) { tcs.TrySetResult("permission:denied"); return; }
                    StorageFolder folder = await LocalComputerService.Instance.PickWorkingDirectoryAsync();
                    if (folder == null)
                    {
                        tcs.TrySetResult("permission:denied");
                        return;
                    }
                    if (tcs.Task.IsCompleted) return;
                    await BindWorkingDirectoryAsync(folder);
                    tcs.TrySetResult(string.IsNullOrEmpty(folder.Path) ? folder.Name : folder.Path);
                }
                catch
                {
                    tcs.TrySetResult("permission:denied");
                }
            });
            return tcs.Task;
        }

        private static async Task ExpireDirectoryPermissionAsync(TaskCompletionSource<string> pending)
        {
            if (await Task.WhenAny(pending.Task, Task.Delay(TimeSpan.FromSeconds(ToolPermissionResult.TimeoutSeconds))) != pending.Task)
                pending.TrySetResult("permission:timed_out");
        }

        private void ToolPermissionAlwaysButton_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(_toolPermissionToolName))
                _alwaysAllowedTools.Add(_toolPermissionToolName);
            CompleteToolPermission(ToolPermissionDecision.AllowedAlways);
        }

        private void ToolPermissionAllowButton_Click(object sender, RoutedEventArgs e)
        {
            CompleteToolPermission(ToolPermissionDecision.AllowedOnce);
        }

        private void ToolPermissionDenyButton_Click(object sender, RoutedEventArgs e)
        {
            CompleteToolPermission(ToolPermissionDecision.Denied);
        }

        private void CompleteToolPermission(ToolPermissionDecision decision)
        {
            ToolPermissionPreview.Visibility = Visibility.Collapsed;
            var pendingTcs = _toolPermissionTcs;
            _toolPermissionTcs = null;
            _toolPermissionToolName = null;
            pendingTcs?.TrySetResult(decision);
        }

        private void InputTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            try
            {
                if (SkillSuggestionSurface.Visibility == Visibility.Visible && e.Key == VirtualKey.Escape)
                {
                    _dismissedSkillSuggestionText = InputTextBox.Text;
                    CloseSkillSuggestions();
                    e.Handled = true;
                    return;
                }
                if (SkillSuggestionSurface.Visibility == Visibility.Visible && (e.Key == VirtualKey.Tab || e.Key == VirtualKey.Down))
                {
                    Button first = _desktopSkillButtons.Values.FirstOrDefault(button => button.IsEnabled && button.Visibility == Visibility.Visible)
                        ?? _desktopSkillPanel?.Children.OfType<Button>().FirstOrDefault(button => button.IsEnabled && button.Visibility == Visibility.Visible);
                    if (first != null) { if (!FocusMdl2SkillRow(first)) first.Focus(FocusState.Keyboard); e.Handled = true; }
                    return;
                }
                if (e.Key == VirtualKey.Enter)
                {
                    bool isShiftDown = false;
                    bool isControlDown = false;
                    var coreWindow = Window.Current?.CoreWindow;
                    if (coreWindow != null)
                    {
                        isShiftDown = (coreWindow.GetKeyState(VirtualKey.Shift) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
                        isControlDown = (coreWindow.GetKeyState(VirtualKey.Control) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
                    }

                    if (!isShiftDown && !isControlDown && ServerConfig.GetEnterToSendEnabled())
                    {
                        SendMessage();
                        e.Handled = true;
                    }
                }
            }
            catch { }
        }

        private async void VoiceInputButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isSending || _isStreaming || _isRecognizingSpeech)
                return;

            _isRecognizingSpeech = true;
            VoiceInputButton.IsEnabled = false;
            try
            {
                using (var recognizer = new SpeechRecognizer())
                {
                    SpeechRecognitionCompilationResult compilationResult = await recognizer.CompileConstraintsAsync();
                    if (compilationResult.Status != SpeechRecognitionResultStatus.Success)
                    {
                        await ShowSpeechInputErrorAsync(UiText.T("Windows 语音识别当前不可用。请确认已启用在线语音识别，并安装了当前语言的语音功能。"));
                        return;
                    }

                    recognizer.UIOptions.AudiblePrompt = UiText.T("请说出要输入的消息");
                    recognizer.UIOptions.ExampleText = UiText.T("例如：帮我总结这段内容");
                    SpeechRecognitionResult result = await recognizer.RecognizeWithUIAsync();
                    if (result.Status != SpeechRecognitionResultStatus.Success || string.IsNullOrWhiteSpace(result.Text))
                        return;

                    string text = result.Text.Trim();
                    InputTextBox.Text = string.IsNullOrWhiteSpace(InputTextBox.Text)
                        ? text
                        : InputTextBox.Text.TrimEnd() + " " + text;
                    InputTextBox.Focus(FocusState.Programmatic);
                    InputTextBox.Select(InputTextBox.Text.Length, 0);
                }
            }
            catch (UnauthorizedAccessException)
            {
                await ShowSpeechInputErrorAsync(UiText.T("麦克风权限未授予。请在 Windows 设置中允许 CX RAI 使用麦克风。"));
            }
            catch
            {
                await ShowSpeechInputErrorAsync(UiText.T("无法启动语音输入。请检查麦克风、网络连接和 Windows 在线语音识别设置。"));
            }
            finally
            {
                _isRecognizingSpeech = false;
                VoiceInputButton.IsEnabled = true;
            }
        }

        private static async System.Threading.Tasks.Task ShowSpeechInputErrorAsync(string message)
        {
            var dialog = new ContentDialog
            {
                Title = UiText.T("语音输入"),
                Content = message + UiText.T("\n\n请在 Windows 设置 - 隐私 - 语音中打开在线语音识别。"),
                PrimaryButtonText = UiText.T("打开设置"),
                CloseButtonText = UiText.T("确定")
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                await Launcher.LaunchUriAsync(new Uri("ms-settings:privacy-speech"));
        }

        private void SendButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_isStreaming && string.IsNullOrWhiteSpace(InputTextBox.Text))
                {
                    ChatService.Instance.CancelStream(_activeStreamId);
                    // 立即反馈：按钮恢复、输入框可用；剩余清理由 OnStreamCompleted 完成
                    SendButton.Content = "\uE724";
                    InputTextBox.IsEnabled = true;
                    SetCurrentChatRefreshEnabled(true);
                }
                else
                {
                    SendMessage();
                }
            }
            catch { }
        }

        private bool _isSubmittingInterjection;
        private readonly List<ChatMessage> _pendingNativeInterjections = new List<ChatMessage>();

        private async Task SubmitStreamingCorrectionAsync()
        {
            if (_isSubmittingInterjection || _isNavigatedAway || !IsOwnedChatScopeCurrent()) return;
            string text = InputTextBox.Text.Trim();
            if (string.IsNullOrEmpty(text)) return;
            Guid stream = _activeStreamId;
            string scope = ServerConfig.GetCacheScope();
            try
            {
                _isSubmittingInterjection = true;
                await ChatService.Instance.SubmitInterjectionAsync(stream, text);
                if (stream != _activeStreamId || scope != ServerConfig.GetCacheScope() || !IsOwnedChatScopeCurrent()) return;
                var message = new ChatMessage { Role = "user", Content = text };
                _messages.Add(message);
                if (IsCustomApiConversation()) _pendingNativeInterjections.Add(message);
                AddUserMessageToUI(message);
                if (InputTextBox.Text.Trim() == text) InputTextBox.Text = string.Empty;
                ShowModeSwitchHint(UiText.Get("插话已发送，将在当前步骤结束后生效。", "Correction sent; it takes effect after the current step.", "插話已傳送，將在目前步驟結束後生效。"));
            }
            catch (Exception ex)
            {
                if (stream == _activeStreamId && scope == ServerConfig.GetCacheScope()) ShowModeSwitchHint(ex.Message);
            }
            finally { _isSubmittingInterjection = false; }
        }

        internal bool HasUnsentComposer => _isSending || _importingAttachment || _pendingAttachment != null || !string.IsNullOrWhiteSpace(InputTextBox.Text);

        private async void SendMessage()
        {
            await SendQuickAskAsync(null);
        }

        private async Task SendQuickAskAsync(SharedFileChatRequest draft)
        {
            if (_isStreaming) { if (draft == null) await SubmitStreamingCorrectionAsync(); return; }
            ChatMessage pendingUiMessage = null;
            AttachmentCacheStore.Lease cachedAttachment = null;
            var cachedAttachments = new List<AttachmentCacheStore.Lease>();
            string submittedText = null;
            bool streamStarted = false;
            bool updateRequestPreparing = false;
            try
            {
                if (_isStreaming || _isSending || _isCompressingContext || _importingAttachment) return;

                string message = InputTextBox.Text.Trim();
                submittedText = message;
                if (string.IsNullOrEmpty(message) && _pendingAttachment == null) return;
                var turnDiagnostics = DiagnosticLog.BeginChatTurn(_selectedModel);

                _isSending = true;
                _followingConversation = true;
                BeginOwnedChatTurn();
                var turnSkills = new List<string>(_selectedSkills);
                string commandSkill = SkillModePolicy.CommandSkill(message);
                if (commandSkill != null)
                {
                    var available = await SkillRegistryService.Instance.GetEnabledSkillsAsync(_workingDirectoryEnabled);
                    if (!IsOwnedChatScopeCurrent()) return;
                    if (!available.Any(skill => skill.Key == commandSkill)
                        && !(await SkillRegistryService.Instance.GetEnabledSkillsAsync(true)).Any(skill => skill.Key == commandSkill))
                    {
                        ShowModeSwitchHint(UiText.T("此命令的技能未在当前模式启用，请开启 Agent 模式或在技能设置中启用。"));
                        return;
                    }
                    if (!turnSkills.Contains(commandSkill)) turnSkills.Add(commandSkill);
                }
                string requestSkill = PromptPolicy.FormatSkills(turnSkills);
                string requestContext = PromptPolicy.UserContext(DateTimeOffset.Now, CommandBridgeService.IsSupported, requestSkill);
                // Finish the initial history projection before appending this turn's UI.
                // Navigation can cancel the projection without cancelling the owned send.
                if (_conversationRenderPending && _conversationRenderCompletion != null)
                    await _conversationRenderCompletion.Task;
                if (!IsOwnedChatScopeCurrent()) return;
                AutomaticUpdateService.Instance.RequestPreparing(true);
                updateRequestPreparing = true;
                CloseSkillSuggestions();
                InputTextBox.Text = string.Empty;

                bool isEditResend = _editingMessageIndex >= 0 && _editingMessageIndex < _messages.Count;

                if (isEditResend && _pendingAttachment != null)
                {
                    InputTextBox.Text = message;
                    var dialog = new ContentDialog
                    {
                        Title = UiText.T("重新编辑不支持附件"),
                        Content = UiText.T("重新编辑消息时暂不支持更换或新增附件，请先移除附件后重试。"),
                        CloseButtonText = UiText.T("确定")
                    };
                    await dialog.ShowAsync();
                    return;
                }

                if (isEditResend)
                {
                    // 重新编辑：就地更新旧用户消息内容（保留 id 与位置），移除旧回复（即时视觉）。
                    // 服务端按三步协议：PUT 更新内容 → 重发生成 → PATCH 折叠旧 AI 回复。
                    ChatMessage editedMessage = _messages[_editingMessageIndex];
                    string originalContent = editedMessage.Content ?? string.Empty;
                    string oldUserMessageId = editedMessage.Id;
                    bool localInterruptedResend = (oldUserMessageId ?? string.Empty).StartsWith("cx-interrupted-", StringComparison.Ordinal);
                    if (localInterruptedResend)
                    {
                        oldUserMessageId = null;
                        editedMessage.Id = null;
                        editedMessage.IsInterrupted = false;
                    }
                    string oldAssistantMessageId = null;
                    if (_editingMessageIndex + 1 < _messages.Count &&
                        string.Equals(_messages[_editingMessageIndex + 1].Role, "assistant", StringComparison.OrdinalIgnoreCase))
                    {
                        oldAssistantMessageId = _messages[_editingMessageIndex + 1].Id;
                        if ((oldAssistantMessageId ?? string.Empty).StartsWith("cx-interrupted-", StringComparison.Ordinal))
                            oldAssistantMessageId = null;
                    }

                    editedMessage.Content = message;
                    editedMessage.RequestContext = requestContext;
                    _messages.RemoveRange(_editingMessageIndex + 1, _messages.Count - _editingMessageIndex - 1);
                    _editingMessageIndex = -1;
                    DisplaySessionMessages(_messages);
                    InputTextBox.IsEnabled = false;
                    SendButton.IsEnabled = false;
                    StartThinkingAnimation();
                    if (_thinkingStatusText != null) _thinkingStatusText.Text = UiText.T("RAI 正在思考中");
                    await System.Threading.Tasks.Task.Yield();

                    // 本次会话内刚生成的消息本地无服务端 id：按原内容从服务端解析
                    if ((string.IsNullOrEmpty(oldUserMessageId) || string.IsNullOrEmpty(oldAssistantMessageId)) &&
                        !string.IsNullOrEmpty(_sessionId) && !_isCustomLocalChat && !_isTemporaryChat &&
                        !CustomApiConfig.IsCustomModelId(_selectedModel) && !localInterruptedResend)
                    {
                        (string resolvedUserId, string resolvedReplyId) = await ResolveEditedMessageIdsAsync(_sessionId, originalContent);
                        if (string.IsNullOrEmpty(oldUserMessageId))
                            oldUserMessageId = resolvedUserId;
                        if (string.IsNullOrEmpty(oldAssistantMessageId))
                            oldAssistantMessageId = resolvedReplyId;
                    }

                    _regenerationPendingMessageId = oldUserMessageId;
                    _regenerationPendingReplyId = oldAssistantMessageId;
                    _newAssistantMessageId = null;

                    await SaveCurrentMessagesAsync();
                }

                // Persist selected names for annotations; the request builder loads only this turn's explicit selections.
                var chatMsg = new ChatMessage { Role = "user", Content = message, RequestContext = requestContext, CreatedAt = DateTimeOffset.UtcNow.ToString("o") };
                bool isCustomApiModel = CustomApiConfig.IsCustomModelId(_selectedModel);

                if (!isEditResend && isCustomApiModel && _pendingAttachment != null)
                {
                    InputTextBox.Text = message;
                    var dialog = new ContentDialog
                    {
                        Title = UiText.T("自定义 API 不支持附件"),
                        Content = UiText.T("当前自定义 API 仅支持文本对话。请移除附件后重试。"),
                        CloseButtonText = UiText.T("确定")
                    };
                    await dialog.ShowAsync();
                    return;
                }

                // Show the user's message before uploads, session creation, cache writes
                // or working-directory scans can yield to slow I/O.
                if (!isEditResend)
                {
                    if (_pendingAttachment != null)
                        chatMsg.Attachments = GetPendingAttachmentItems().Select(item => { item.Attachment.LocalFile = item.File; return item.Attachment; }).ToList();
                    pendingUiMessage = chatMsg;
                    _messages.Add(chatMsg);
                    TrimMessagesForMobile();
                    if (ShouldRefreshMessageDisplay()) DisplaySessionMessages(_messages);
                    else AddUserMessageToUI(chatMsg);
                    InputTextBox.IsEnabled = false;
                    SendButton.IsEnabled = false;
                    SetCurrentChatRefreshEnabled(false);
                    StartThinkingAnimation();
                    if (_thinkingStatusText != null) _thinkingStatusText.Text = UiText.T("RAI 正在思考中");
                    if (string.IsNullOrEmpty(_sessionId) && Window.Current.Content is Frame sendingFrame && sendingFrame.Content is MainPage sendingPage)
                        sendingPage.SetTopBarTitle(message.Length > 20 ? message.Substring(0, 20) + "..." : message, _sessionKind);
                    await System.Threading.Tasks.Task.Yield();
                }

                if (!isEditResend && _pendingAttachment != null)
                {
                    foreach (var pending in GetPendingAttachmentItems())
                    {
                        if (pending.File == null) continue;
                        ChatAttachment attachment = pending.Attachment;
                        StorageFile file = pending.File;
                        cachedAttachment = await AttachmentCacheService.ImportAsync(file);
                        cachedAttachments.Add(cachedAttachment);
                        file = await StorageFile.GetFileFromPathAsync(cachedAttachment.Path);
                        if (!IsOwnedChatScopeCurrent()) return;
                        attachment.LocalPath = file.Path;
                        attachment.LocalFile = file;
                        AttachmentUploadProgress.IsActive = true;
                        AttachmentUploadProgress.Visibility = Visibility.Visible;
                        UploadResult uploadResult;
                        try
                        {
                            uploadResult = await ChatService.Instance.UploadFileAsync(file);
                        }
                        finally
                        {
                            AttachmentUploadProgress.IsActive = false;
                            AttachmentUploadProgress.Visibility = Visibility.Collapsed;
                        }
                        if (!uploadResult.Success)
                        {
                            if (_isNavigatedAway || !IsOwnedChatScopeCurrent()) return;
                            InputTextBox.Text = message;
                            var dialog = new ContentDialog
                            {
                                Title = UiText.T("文件上传失败"),
                                Content = uploadResult.ErrorMessage ?? UiText.T("文件无法上传。请确认网络正常且文件不超过 20 MB 后重试。"),
                                CloseButtonText = UiText.T("确定")
                            };
                            await dialog.ShowAsync();
                            return;
                        }

                        attachment.FileId = uploadResult.Filename;
                        attachment.FilePath = uploadResult.FilePath;
                    }
                    if (!_isNavigatedAway && IsOwnedChatScopeCurrent())
                    {
                        ClearStreamState(true);
                        DisplaySessionMessages(_messages);
                        StartThinkingAnimation();
                        if (_thinkingStatusText != null) _thinkingStatusText.Text = UiText.T("RAI 正在思考中");
                    }
                }

                if (!IsOwnedChatScopeCurrent()) return;
                if (string.IsNullOrEmpty(_sessionId))
                {
                    string title = message.Length > 20 ? message.Substring(0, 20) + "..." : message;
                    if (!_isTemporaryChat)
                    {
                        string createdSessionId = await ChatService.Instance.CreateSessionAsync(title, _selectedModel);
                        if (!IsOwnedChatScopeCurrent()) return;
                        _sessionId = createdSessionId;
                        if (string.IsNullOrEmpty(_sessionId))
                        {
                            if (_isNavigatedAway) return;
                            InputTextBox.Text = message;
                            var dialog = new ContentDialog
                            {
                                Title = UiText.T("创建对话失败"),
                                Content = ChatService.Instance.LastSessionCreationError ?? UiText.T("无法创建对话，请稍后重试。"),
                                CloseButtonText = UiText.T("确定")
                            };
                            await dialog.ShowAsync();
                            return;
                        }
                        if (!_isNavigatedAway) ServerConfig.SetLastOpenedCloudSessionId(_sessionId);
                    }

                    if (!string.IsNullOrEmpty(_sessionId) && IsOwnedChatScopeCurrent())
                        _renderedSessionId = _sessionId;
                    var mainFrame = Window.Current.Content as Frame;
                    if (!_isNavigatedAway && mainFrame?.Content is MainPage mainPage)
                    {
                        mainPage.SetTopBarTitle(title, _sessionKind);
                    }
                }

                if (!IsOwnedChatScopeCurrent()) return;
                if (!string.IsNullOrEmpty(_sessionId) && !string.IsNullOrEmpty(_pendingWorkingDirectoryToken) &&
                    _workingDirectoryFolder != null)
                {
                    LocalComputerService.Instance.SaveWorkingDirectory(_sessionId, _workingDirectoryFolder, _pendingWorkingDirectoryToken);
                    _pendingWorkingDirectoryToken = null;
                    // 会话创建后同步到服务端：图标与工作目录跨重启/跨设备保留（Web 侧边栏同享）
                    _ = ChatService.Instance.UpdateSessionLocalContextAsync(
                        _sessionId, true, _workingDirectoryFolder.Path);
                }

                // 三步协议第 1 步：PUT 更新服务端用户消息内容（先改内容，再重发生成；仅官方会话）
                if (isEditResend && !_isCustomLocalChat && !_isTemporaryChat && !isCustomApiModel)
                {
                    if (!string.IsNullOrEmpty(_sessionId) && !string.IsNullOrWhiteSpace(_regenerationPendingMessageId))
                    {
                        bool contentUpdated = await ChatService.Instance.UpdateSessionMessageContentAsync(
                            _sessionId, _regenerationPendingMessageId, message);
                        if (!contentUpdated && !_isNavigatedAway)
                            ShowRegenerationHint(UiText.T("消息内容更新未能同步到服务器，刷新会话后可能显示编辑前的文本。"));
                    }
                }

                if (isEditResend)
                {
                    ChatMessage editQuotedMessage = _quotedMessage;
                    ClearQuotedMessage();

                    bool editInternetMode = InternetSearchToggleSwitch.IsOn;
                    string editWorkingDirectoryContext = null;
                    if (_workingDirectoryEnabled && _workingDirectoryFolder != null)
                    {
                        WorkingDirectorySummary summary = await LocalComputerService.Instance.GetWorkingDirectorySummaryAsync(_workingDirectoryFolder);
                        editWorkingDirectoryContext = LocalComputerService.BuildWorkingDirectoryContext(summary);
                    }
                    streamStarted = true;
                    await StartMessageStreamAsync(editInternetMode, editQuotedMessage, editWorkingDirectoryContext, turnDiagnostics);
                    return;
                }

                // Compression may rebuild the view, but must not append the user's
                // already-visible message a second time.
                await TryAutoCompressContextAsync();
                await SaveCurrentMessagesAsync();
                ChatMessage quotedMessage = _quotedMessage;
                ClearQuotedMessage();

                bool internetMode = InternetSearchToggleSwitch.IsOn;
                string workingDirectoryContext = null;
                if (_workingDirectoryEnabled && _workingDirectoryFolder != null)
                {
                    WorkingDirectorySummary summary = await LocalComputerService.Instance.GetWorkingDirectorySummaryAsync(_workingDirectoryFolder);
                    workingDirectoryContext = LocalComputerService.BuildWorkingDirectoryContext(summary);
                }
                if (!IsOwnedChatScopeCurrent()) return;
                if (_pendingAttachment != null && chatMsg.Attachments?.Contains(_pendingAttachment) == true)
                    await ClearPendingAttachmentAsync();
                streamStarted = true;
                await StartMessageStreamAsync(internetMode, quotedMessage, workingDirectoryContext, turnDiagnostics);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ChatPage] SendMessage: {ex.Message}");
                _isStreaming = false;
                ClearStreamState(true);
                SendButton.Content = "\uE724";
                InputTextBox.IsEnabled = true;
                _regenerationPendingMessageId = null;
                _regenerationPendingReplyId = null;
                _newAssistantMessageId = null;
            }
            finally
            {
                foreach (var lease in cachedAttachments) lease.Dispose();
                _ = AttachmentCacheService.CleanExpiredAsync();
                if (pendingUiMessage != null && !streamStarted)
                {
                    ClearStreamState(true);
                    _messages.Remove(pendingUiMessage);
                    if (!_isNavigatedAway)
                    {
                        DisplaySessionMessages(_messages);
                        InputTextBox.Text = submittedText ?? string.Empty;
                    }
                }
                _isSending = false;
                draft?.Prepared.TrySetResult(streamStarted);
                if (!streamStarted) CompleteOwnedChatTurn();
                SendButton.IsEnabled = true;
                if (updateRequestPreparing) AutomaticUpdateService.Instance.RequestPreparing(false);
                if (!_isStreaming) InputTextBox.IsEnabled = true;
                SetCurrentChatRefreshEnabled(true);
                RestoreStableChatPageCache();
            }
        }

        private void StartThinkingAnimation()
        {
            try
            {
                lock (_streamContentLock) { _researchProgress = new ResearchProgressState(); _researchRenderPending = false; }
                _researchProgressCard = null;
                _streamToolRows.Clear();
                _expandedStreamToolGroups.Clear();
                _streamExecutionStart = 0;
                _streamFinalStarted = false;
                lock (_streamContentLock) _toolActivities = new ToolActivityState();
                lock (_streamContentLock)
                {
                    _currentAiContent.Clear();
                    _currentAiReasoning.Clear();
                }
                _lastRenderedContentLength = 0;
                _streamTextReveal.Reset();
                _richStreamRenderDirty = false;
                _lastRichStreamRenderTimestamp = 0;
                _isStreamRenderPending = false;
                _currentStreamContent = null;
                _streamSelectionMessage = new ChatMessage { Role = "assistant", Content = string.Empty };
                _currentReasoningToggle = null;
                _currentReasoningTextBlock = null;
                _currentReasoningArrow = null;
                _currentAiContainer = new StackPanel
                {
                    Margin = new Thickness(0, 5, 0, 5),
                    MaxWidth = 600,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Tag = "ai_container"
                };

                var bubble = Mdl2ThemeResources.Apply(new Border
                {
                    Background = GetThemeBrush("SystemControlBackgroundBaseLowBrush", Color.FromArgb(255, 32, 32, 32)),
                    CornerRadius = new CornerRadius(0),
                    Padding = new Thickness(12, 8, 12, 8),
                    MaxWidth = 600
                }, "Background", "SystemControlBackgroundBaseLowBrush");
                Windows11VisualStyleService.StyleAssistantReplyBubble(bubble);

                _thinkingRing = new ProgressRing
                {
                    IsActive = true,
                    Width = 30,
                    Height = 30,
                    Margin = new Thickness(0, 4, 0, 4)
                };

                _thinkingStatusText = Mdl2ThemeResources.Apply(new TextBlock
                {
                    Text = IsImageGenerationModel(_selectedModel)
                        ? UiText.T("正在提交图片提示词...")
                        : UiText.T("RAI 正在思考中"),
                    FontSize = ChatFontSize,
                    Foreground = GetThemeBrush("SystemControlForegroundBaseHighBrush", Colors.White),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    MaxLines = 2,
                    Margin = new Thickness(8, 0, 0, 0)
                }, "Foreground", "SystemControlForegroundBaseHighBrush");

                _thinkingStatusToggle = new Button
                {
                    Content = UiText.T("展开"),
                    FontSize = 11,
                    Height = 24,
                    Padding = new Thickness(6, 0, 6, 0),
                    Margin = new Thickness(8, 0, 12, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Visibility = Visibility.Collapsed,
                    Background = new SolidColorBrush(Color.FromArgb(255, 62, 62, 66)),
                    Foreground = new SolidColorBrush(Colors.White),
                    BorderThickness = new Thickness(0)
                };
                _thinkingStatusToggle.Click += (sender, args) =>
                {
                    _thinkingStatusExpanded = !_thinkingStatusExpanded;
                    _thinkingStatusText.MaxLines = _thinkingStatusExpanded ? 0 : 2;
                    _thinkingStatusToggle.Content = _thinkingStatusExpanded ? UiText.T("收起") : UiText.T("展开");
                };
                if (UiStyleService.IsMdl2)
                {
                    RestoreMdl2Control(_thinkingStatusToggle);
                    _thinkingStatusToggle.ClearValue(Control.ForegroundProperty);
                    _thinkingStatusToggle.Height = double.NaN;
                    _thinkingStatusToggle.MinHeight = 32;
                }

                var loadingPanel = new Grid();
                loadingPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                loadingPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                loadingPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(_thinkingStatusText, 1);
                Grid.SetColumn(_thinkingStatusToggle, 2);
                loadingPanel.Children.Add(_thinkingRing);
                loadingPanel.Children.Add(_thinkingStatusText);
                loadingPanel.Children.Add(_thinkingStatusToggle);
                var contentPanel = new StackPanel();
                contentPanel.Children.Add(loadingPanel);
                bubble.Child = contentPanel;
                _currentAiContainer.Children.Add(bubble);
                _streamActivityPanel = new StackPanel { MaxWidth = 600, HorizontalAlignment = HorizontalAlignment.Left };
                _streamToolGroup = null;
                SetAssistantColumnWidth(_streamActivityPanel);
                SetAssistantColumnWidth(_currentAiContainer);
                BeginActivityEntrance(_currentAiContainer);
                AddConversationRow(_streamActivityPanel);
                AddConversationRow(_currentAiContainer);

                ScrollToBottom();
            }
            catch { }
        }

        private FrameworkElement CreateReasoningSection(string reasoning, bool streaming = false)
        {
            ChatTurnDiagnostics reasoningDiagnostics = streaming ? _activeTurnDiagnostics : null;
            var section = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            var arrow = new FontIcon { Glyph = streaming ? "\uE70E" : "\uE70D", FontSize = 12, Margin = new Thickness(0, 0, 6, 0) };
            var title = Mdl2ThemeResources.Apply(new TextBlock
            {
                Text = UiText.T("推理过程"),
                FontSize = ChatFontSize,
                Foreground = GetThemeBrush("SystemControlForegroundBaseHighBrush", Colors.White),
                VerticalAlignment = VerticalAlignment.Center
            }, "Foreground", "SystemControlForegroundBaseHighBrush");
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            header.Children.Add(arrow);
            header.Children.Add(title);
            var toggle = new Button
            {
                Content = header,
                HorizontalAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(0),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0)
            };
            RestoreMdl2Command(toggle);
            var text = Mdl2ThemeResources.Apply(new TextBlock
            {
                Text = ChatPresentationPolicy.StreamingText(reasoning, UiText.T("\n（问题选项将在生成结束后显示）\n")),
                TextWrapping = TextWrapping.Wrap,
                FontSize = ChatFontSize,
                Foreground = GetThemeBrush("SystemControlForegroundBaseMediumBrush", Colors.Gray),
                Margin = new Thickness(18, 4, 0, 0),
                Visibility = streaming ? Visibility.Visible : Visibility.Collapsed
            }, "Foreground", "SystemControlForegroundBaseMediumBrush");
            toggle.Click += (sender, args) =>
            {
                bool expand = text.Visibility == Visibility.Collapsed;
                text.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
                arrow.Glyph = expand ? "\uE70E" : "\uE70D";
                if (streaming && expand && !string.IsNullOrWhiteSpace(text.Text) && !_isNavigatedAway && Window.Current.CoreWindow.Visible)
                    reasoningDiagnostics?.Visible(true);
            };
            section.Children.Add(toggle);
            section.Children.Add(text);
            _currentReasoningToggle = toggle;
            _currentReasoningTextBlock = text;
            _currentReasoningArrow = arrow;
            return section;
        }

        private void ClearStreamState(bool removeBubble)
        {
            CompleteActivityEntrance(_currentAiContainer);
            // 必须先停动画再置空引用：气泡可能仍留在可视树中（removeBubble=false 或页面已离屏），
            // 离屏的 ProgressRing 动画会持续占用 UI 线程/合成器，表现为切换页面卡顿；
            // 而引用一旦置空就再也无法停止它。
            try
            {
                if (_thinkingRing != null)
                    _thinkingRing.IsActive = false;
                if (_imageGenerationRing != null)
                    _imageGenerationRing.IsActive = false;
            }
            catch
            {
            }

            if (removeBubble && _currentAiContainer != null && _currentAiContainer.Parent != null)
            {
                ConversationSelection.RetainSelection(_currentAiContainer);
                RemoveConversationRow(_currentAiContainer);
            }
            lock (_streamContentLock)
            {
                _currentAiContent.Clear();
                _currentAiReasoning.Clear();
            }
            _currentAiContainer = null;
            _currentStreamContent = null;
            _currentReasoningToggle = null;
            _currentReasoningTextBlock = null;
            _currentReasoningArrow = null;
            _thinkingRing = null;
            _thinkingStatusText = null;
            _imageGenerationStatusBubble = null;
            _imageGenerationRing = null;
            _imageGenerationStatusText = null;
            _lastRenderedContentLength = 0;
            _streamTextReveal.Reset();
            _richStreamRenderDirty = false;
            _lastRichStreamRenderTimestamp = 0;
            _isStreamRenderPending = false;

            // 流结束（完成/取消/出错统一收敛于此）：桌面宠物回到空闲动画
            if (CommandBridgeService.IsSupported)
            {
                _ = CommandBridgeService.Instance.NotifyPetStateAsync("idle");
            }
        }

        private void InputTextBox_DragOver(object sender, DragEventArgs e)
        {
            if (!_isSending && !_isStreaming && (e.DataView.Contains(StandardDataFormats.StorageItems) || e.DataView.Contains(StandardDataFormats.Bitmap)))
            {
                e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
                e.DragUIOverride.Caption = UiText.T("添加到消息");
                e.Handled = true;
            }
        }

        private async void InputTextBox_Drop(object sender, DragEventArgs e)
        {
            var deferral = e.GetDeferral();
            try
            {
                if (_isSending || _isStreaming) return;
                var view = e.DataView;
                if (view.Contains(StandardDataFormats.StorageItems))
                {
                    var items = await view.GetStorageItemsAsync();
                    var files = items.OfType<StorageFile>().ToArray();
                    if (files.Length > 0) { await AddClipboardFilesAsync(files); e.Handled = true; return; }
                }
                if (view.Contains(StandardDataFormats.Bitmap))
                {
                    await SetClipboardBitmapAttachmentAsync(view); e.Handled = true;
                }
            }
            catch { await ShowClipboardAttachmentErrorAsync(UiText.T("无法读取拖入的文件或图片，请重试。")); }
            finally { deferral.Complete(); }
        }

        private async void InputTextBox_Paste(object sender, TextControlPasteEventArgs e)
        {
            try
            {
                if (_isSending || _isStreaming) return;
                var view = Clipboard.GetContent();
                if (view.Contains(StandardDataFormats.StorageItems) || view.Contains(StandardDataFormats.Bitmap))
                {
                    e.Handled = true;
                    if (view.Contains(StandardDataFormats.StorageItems))
                    {
                        var items = await view.GetStorageItemsAsync();
                        var files = items.OfType<StorageFile>().ToArray();
                        if (files.Length > 0) { await AddClipboardFilesAsync(files); return; }
                    }
                    if (view.Contains(StandardDataFormats.Bitmap)) await SetClipboardBitmapAttachmentAsync(view);
                }
                else if (view.Contains(StandardDataFormats.Text))
                {
                    e.Handled = true;
                    string text = await view.GetTextAsync();
                    if (text.Length > LongPasteTextThreshold) await AddPastedTextAttachmentAsync(text);
                    else
                    {
                        int caret = InputTextBox.SelectionStart;
                        InputTextBox.SelectedText = text;
                        InputTextBox.SelectionStart = caret + text.Length;
                        InputTextBox.SelectionLength = 0;
                    }
                }
            }
            catch { await ShowClipboardAttachmentErrorAsync(UiText.T("无法读取剪贴板中的文件或图片，请重试。")); }
        }
        private async void ClipboardAttachmentButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_isSending || _isStreaming)
                    return;

                try { CloseAttachMenu(); } catch { }
                DataPackageView clipboardContent = Clipboard.GetContent();
                if (clipboardContent.Contains(StandardDataFormats.StorageItems))
                {
                    var items = await clipboardContent.GetStorageItemsAsync();
                    var files = items.OfType<StorageFile>().ToArray();
                    if (files.Length > 0)
                    {
                        await AddClipboardFilesAsync(files);
                        return;
                    }
                }

                if (clipboardContent.Contains(StandardDataFormats.Bitmap))
                {
                    await SetClipboardBitmapAttachmentAsync(clipboardContent);
                    return;
                }

                if (clipboardContent.Contains(StandardDataFormats.Text))
                {
                    string text = await clipboardContent.GetTextAsync();
                    if (text.Length > LongPasteTextThreshold)
                    {
                        await AddPastedTextAttachmentAsync(text);
                        return;
                    }
                }

                await ShowClipboardAttachmentErrorAsync(UiText.T("剪贴板中没有可添加的文件或图片。"));
            }
            catch
            {
                await ShowClipboardAttachmentErrorAsync(UiText.T("无法读取剪贴板中的附件，请重新复制后再试。"));
            }
        }

        private System.Threading.Tasks.Task SetClipboardFileAttachmentAsync(StorageFile sourceFile)
        {
            return AddClipboardFilesAsync(new[] { sourceFile });
        }
        private async System.Threading.Tasks.Task SetClipboardBitmapAttachmentAsync(DataPackageView clipboardContent)
        {
            if (_importingAttachment || _isSending || _isStreaming || _isNavigatedAway) return;
            if (GetPendingAttachmentItems().Count >= MaximumAttachments)
            {
                await ShowClipboardAttachmentErrorAsync(UiText.Get("每条消息最多添加 9 个附件，请移除一个后重试。", "A message supports up to 9 attachments. Remove one and try again.", "每則訊息最多新增 9 個附件，請移除一個後重試。"));
                return;
            }
            _importingAttachment = true;
            StorageFolder folder = null;
            bool committed = false;
            try
            {
                folder = await CreateClipboardAttachmentFolderAsync();
                StorageFile file = await folder.CreateFileAsync("ClipboardImage.png", CreationCollisionOption.FailIfExists);
                RandomAccessStreamReference bitmapReference = await clipboardContent.GetBitmapAsync();
                using (IRandomAccessStream input = await bitmapReference.OpenReadAsync())
                using (IRandomAccessStream output = await file.OpenAsync(FileAccessMode.ReadWrite))
                {
                    if (input.Size > 20 * 1024 * 1024) throw new InvalidOperationException("Clipboard image exceeds 20 MB");
                    BitmapDecoder decoder = await BitmapDecoder.CreateAsync(input);
                    if (decoder.PixelWidth == 0 || decoder.PixelHeight == 0 || (long)decoder.PixelWidth * decoder.PixelHeight > 24L * 1024 * 1024)
                        throw new InvalidOperationException("Clipboard image dimensions are too large");
                    using (SoftwareBitmap bitmap = await decoder.GetSoftwareBitmapAsync())
                    {
                    BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
                    encoder.SetSoftwareBitmap(bitmap);
                    await encoder.FlushAsync();
                    }
                }
                if ((await file.GetBasicPropertiesAsync()).Size > 20 * 1024 * 1024) throw new InvalidOperationException("Clipboard image exceeds 20 MB");
                committed = await SetClipboardAttachmentAsync(file, folder);
            }
            finally
            {
                if (!committed && folder != null) await DeleteClipboardAttachmentFolderAsync(folder);
                _importingAttachment = false;
            }
        }

        private async System.Threading.Tasks.Task<bool> SetClipboardAttachmentAsync(StorageFile file, StorageFolder folder)
        {
            var info = await file.GetBasicPropertiesAsync();
            if (_isNavigatedAway || _isSending || _isStreaming || GetPendingAttachmentItems().Count >= MaximumAttachments) return false;
            string attachmentType = IsImageAttachment(file) ? "image" : "file";
            var attachment = new ChatAttachment { Type = attachmentType, FileName = file.Name, OriginalName = file.Name,
                MimeType = file.ContentType, Size = (long)info.Size, LocalFile = file };
            if (_pendingAttachment != null)
            {
                _additionalAttachments.Add(new PendingAttachmentItem { File = file, ClipboardFolder = folder,
                    Attachment = attachment });
            }
            else
            {
                _clipboardAttachmentFolder = folder;
                _pendingAttachment = attachment;
                _pendingFile = file;
            }
            DismissClipboardSuggestion();
            try { await ShowAttachmentPreviewAsync(_pendingFile, _pendingAttachment.Type); }
            catch { /* The committed file remains sendable if its thumbnail cannot load. */ }
            return true;
        }

        private static async System.Threading.Tasks.Task<StorageFolder> CreateClipboardAttachmentFolderAsync()
        {
            StorageFolder cacheFolder = await ApplicationData.Current.LocalCacheFolder.CreateFolderAsync(
                "ClipboardAttachments",
                CreationCollisionOption.OpenIfExists);
            return await cacheFolder.CreateFolderAsync(Guid.NewGuid().ToString("N"), CreationCollisionOption.FailIfExists);
        }

        private static async System.Threading.Tasks.Task DeleteClipboardAttachmentFolderAsync(StorageFolder folder)
        {
            try
            {
                await folder.DeleteAsync(StorageDeleteOption.PermanentDelete);
            }
            catch
            {
            }
        }

        private static async System.Threading.Tasks.Task<StorageFolder> GetClipboardAttachmentFolderAsync(string folderName)
        {
            if (string.IsNullOrWhiteSpace(folderName))
                return null;

            try
            {
                StorageFolder cacheFolder = await ApplicationData.Current.LocalCacheFolder.GetFolderAsync("ClipboardAttachments");
                return await cacheFolder.GetFolderAsync(folderName);
            }
            catch
            {
                return null;
            }
        }

        private async System.Threading.Tasks.Task ShowClipboardAttachmentErrorAsync(string message)
        {
            var dialog = new ContentDialog
            {
                Title = UiText.T("无法添加附件"),
                Content = message,
                CloseButtonText = UiText.T("确定")
            };
            await dialog.ShowAsync();
        }

        private async System.Threading.Tasks.Task ShowAttachmentPreviewAsync(StorageFile file, string attachmentType)
        {
            if (file == null)
            {
                AttachmentTypeText.Text = _pendingAttachment?.Type == "image" ? UiText.T("图片") : UiText.T("文件");
                AttachmentNameText.Text = _pendingAttachment?.FileName;
                AttachmentThumbnail.Source = null;
                AttachmentThumbnailBorder.Visibility = Visibility.Collapsed;
                AttachmentFileIconImage.Glyph = FileIconHelper.GetIconGlyph(_pendingAttachment?.FileName ?? string.Empty);
                AttachmentFileIconImage.Visibility = Visibility.Visible;
                OcrAttachmentButton.Visibility = Visibility.Collapsed;
                AttachmentPreview.Visibility = Visibility.Visible;
                await RefreshMultipleAttachmentPreviewAsync();
                return;
            }
            AttachmentTypeText.Text = attachmentType == "image" ? UiText.T("图片") : UiText.T("文件");
            AttachmentNameText.Text = file.Name;
            AttachmentThumbnail.Source = null;
            AttachmentThumbnailBorder.Visibility = Visibility.Collapsed;
            AttachmentFileIconImage.Glyph = FileIconHelper.GetIconGlyph(file.Name);
            AttachmentFileIconImage.Visibility = Visibility.Visible;
            OcrAttachmentButton.Visibility = attachmentType == "image" && IsOcrAvailable
                ? Visibility.Visible
                : Visibility.Collapsed;

            if (attachmentType == "image")
            {
                try
                {
                    using (IRandomAccessStream stream = await file.OpenAsync(FileAccessMode.Read))
                    {
                        var bitmap = new BitmapImage { DecodePixelWidth = 144 };
                        await bitmap.SetSourceAsync(stream);
                        AttachmentThumbnail.Source = bitmap;
                        AttachmentThumbnailBorder.Visibility = Visibility.Visible;
                        AttachmentFileIconImage.Visibility = Visibility.Collapsed;
                    }
                }
                catch
                {
                    AttachmentFileIconImage.Glyph = FileIconHelper.GetIconGlyph(file.Name);
                }
            }

            AttachmentPreview.Visibility = Visibility.Visible;
            await RefreshMultipleAttachmentPreviewAsync();
        }

        private async void ClearAttachmentButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isSending || _isStreaming || _importingAttachment) return;
            _importingAttachment = true;
            try { await ClearPendingAttachmentAsync(); }
            finally { _importingAttachment = false; }
        }

        private async void OcrAttachmentButton_Click(object sender, RoutedEventArgs e)
        {
            if (!IsOcrAvailable || _isSending || _isStreaming || _pendingFile == null || _pendingAttachment?.Type != "image")
                return;

            OcrAttachmentButton.IsEnabled = false;
            try
            {
                string recognizedText = await RecognizeImageTextAsync(_pendingFile);
                await ShowOcrResultDialogAsync(recognizedText);
            }
            catch (InvalidOperationException ex)
            {
                await ShowOcrErrorDialogAsync(ex.Message);
            }
            catch
            {
                await ShowOcrErrorDialogAsync(UiText.T("无法识别这张图片中的文字。"));
            }
            finally
            {
                OcrAttachmentButton.IsEnabled = true;
            }
        }

        internal static async System.Threading.Tasks.Task<string> RecognizeImageTextAsync(StorageFile file)
        {
            OcrEngine ocrEngine = OcrEngine.TryCreateFromUserProfileLanguages();
            if (ocrEngine == null)
                throw new InvalidOperationException(UiText.T("Windows 未安装可用的 OCR 语言包。"));

            using (SoftwareBitmap bitmap = await LoadOcrBitmapAsync(file))
            {
                OcrResult result = await ocrEngine.RecognizeAsync(bitmap);
                return result?.Text ?? string.Empty;
            }
        }

        private static async System.Threading.Tasks.Task<SoftwareBitmap> LoadOcrBitmapAsync(StorageFile file)
        {
            using (IRandomAccessStream stream = await file.OpenAsync(FileAccessMode.Read))
            {
                BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);
                uint width = decoder.PixelWidth;
                uint height = decoder.PixelHeight;
                uint maximumDimension = OcrEngine.MaxImageDimension;
                BitmapTransform transform = new BitmapTransform();

                if (width > maximumDimension || height > maximumDimension)
                {
                    double scale = Math.Min((double)maximumDimension / width, (double)maximumDimension / height);
                    transform.ScaledWidth = (uint)Math.Max(1, Math.Floor(width * scale));
                    transform.ScaledHeight = (uint)Math.Max(1, Math.Floor(height * scale));
                }

                PixelDataProvider pixels = await decoder.GetPixelDataAsync(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Premultiplied,
                    transform,
                    ExifOrientationMode.RespectExifOrientation,
                    ColorManagementMode.DoNotColorManage);

                uint pixelWidth = transform.ScaledWidth == 0 ? width : transform.ScaledWidth;
                uint pixelHeight = transform.ScaledHeight == 0 ? height : transform.ScaledHeight;
                return SoftwareBitmap.CreateCopyFromBuffer(
                    pixels.DetachPixelData().AsBuffer(),
                    BitmapPixelFormat.Bgra8,
                    (int)pixelWidth,
                    (int)pixelHeight,
                    BitmapAlphaMode.Premultiplied);
            }
        }

        private async System.Threading.Tasks.Task ShowOcrResultDialogAsync(string recognizedText)
        {
            var resultTextBox = new TextBox
            {
                Text = recognizedText,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MinHeight = 180,
                MaxHeight = 420
            };
            ScrollViewer.SetVerticalScrollBarVisibility(resultTextBox, ScrollBarVisibility.Auto);
            var copyButton = new Button
            {
                Content = UiText.T("复制"),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 8, 0, 0)
            };
            copyButton.Click += (sender, args) =>
            {
                var package = new DataPackage();
                package.SetText(resultTextBox.Text ?? string.Empty);
                Clipboard.SetContent(package);
            };

            var content = new StackPanel();
            content.Children.Add(resultTextBox);
            content.Children.Add(copyButton);

            var dialog = new ContentDialog
            {
                Title = UiText.T("图片文字识别"),
                Content = content,
                PrimaryButtonText = UiText.T("发送给 RAI"),
                CloseButtonText = UiText.T("关闭")
            };
            ContentDialogResult dialogResult = await dialog.ShowAsync();
            if (dialogResult != ContentDialogResult.Primary)
                return;

            string text = (resultTextBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(text))
                return;

            InputTextBox.Text = string.IsNullOrWhiteSpace(InputTextBox.Text)
                ? text
                : InputTextBox.Text.TrimEnd() + "\n" + text;
            SendMessage();
        }

        private static async System.Threading.Tasks.Task ShowOcrErrorDialogAsync(string message)
        {
            var dialog = new ContentDialog
            {
                Title = UiText.T("图片文字识别"),
                Content = message,
                CloseButtonText = UiText.T("确定")
            };
            await dialog.ShowAsync();
        }

        public void SaveSuspensionState()
        {
            if (_isStreaming && _activeStreamId != Guid.Empty)
                ChatService.Instance.CancelStream(_activeStreamId);

            if (_currentAiContainer != null && _currentAiContainer.Parent != null)
            {
                ConversationSelection.RetainSelection(_currentAiContainer);
                RemoveConversationRow(_currentAiContainer);
            }
            _currentAiContainer = null;
            _currentStreamContent = null;
            _currentReasoningToggle = null;
            _currentReasoningTextBlock = null;
            _currentReasoningArrow = null;
            _thinkingRing = null;
            _thinkingStatusText = null;
            _imageGenerationStatusBubble = null;
            _imageGenerationRing = null;
            _imageGenerationStatusText = null;
            _isStreamRenderPending = false;
            _isStreaming = false;
            _activeStreamId = Guid.Empty;
            SendButton.Content = "\uE724";
            InputTextBox.IsEnabled = true;
            SuspendedChatStateService.Save(
                _sessionId,
                _sessionKind,
                InputTextBox.Text,
                _pendingFile,
                _sharedFileStagingFolder?.Name,
                _clipboardAttachmentFolder?.Name,
                _isStandaloneSuspensionSubscribed ? ApplicationView.GetForCurrentView().Id : 0,
                _additionalAttachments.Select(item => new SuspendedImageAttachment { File = item.File, ClipboardFolderName = item.ClipboardFolder?.Name }));
        }

        private void StandaloneChatPage_Suspending(object sender, SuspendingEventArgs e)
        {
            SaveSuspensionState();
        }

        public async System.Threading.Tasks.Task RestoreSuspensionStateAsync(SuspendedChatState state)
        {
            if (state == null || _isNavigatedAway || !string.Equals(state.SessionId ?? string.Empty, _sessionId ?? string.Empty, StringComparison.Ordinal))
                return;

            InputTextBox.Text = state.Draft ?? string.Empty;
            if (state.Attachment == null && state.AdditionalAttachments.Count > 0)
            {
                var first = state.AdditionalAttachments[0];
                state.AdditionalAttachments.RemoveAt(0);
                state.Attachment = first.File;
                state.ClipboardAttachmentFolderName = first.ClipboardFolderName;
                state.SharedStagingFolderName = null;
            }
            if (state.Attachment != null)
            {
                if (!string.IsNullOrWhiteSpace(state.SharedStagingFolderName))
                    _sharedFileStagingFolder = await ShareTargetService.Instance.GetStagingFolderAsync(state.SharedStagingFolderName);
                else if (!string.IsNullOrWhiteSpace(state.ClipboardAttachmentFolderName))
                    _clipboardAttachmentFolder = await GetClipboardAttachmentFolderAsync(state.ClipboardAttachmentFolderName);

                string attachmentType = state.Attachment.ContentType != null &&
                    state.Attachment.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
                    ? "image"
                    : "file";
                _pendingAttachment = new ChatAttachment
                {
                    Type = attachmentType,
                    FileName = state.Attachment.Name,
                    OriginalName = state.Attachment.Name,
                    MimeType = state.Attachment.ContentType,
                    Size = (long)(await state.Attachment.GetBasicPropertiesAsync()).Size
                };
                _pendingFile = state.Attachment;
                foreach (var item in state.AdditionalAttachments)
                {
                    if (item.File == null || _additionalAttachments.Count >= MaximumAttachments - 1) continue;
                    _additionalAttachments.Add(new PendingAttachmentItem { File = item.File,
                        ClipboardFolder = await GetClipboardAttachmentFolderAsync(item.ClipboardFolderName),
                        Attachment = new ChatAttachment { Type = IsImageAttachment(item.File) ? "image" : "file", FileName = item.File.Name, OriginalName = item.File.Name,
                            MimeType = item.File.ContentType, Size = (long)(await item.File.GetBasicPropertiesAsync()).Size } });
                }
                await ShowAttachmentPreviewAsync(state.Attachment, attachmentType);
            }
        }

        private async System.Threading.Tasks.Task ClearPendingAttachmentAsync()
        {
            var additional = _additionalAttachments.ToList();
            _additionalAttachments.Clear();
            MultipleAttachmentThumbnails.Children.Clear();
            MultipleAttachmentPreview.Visibility = Visibility.Collapsed;
            _pendingAttachment = null;
            _pendingFile = null;
            AttachmentThumbnail.Source = null;
            AttachmentPreview.Visibility = Visibility.Collapsed;

            StorageFolder stagingFolder = _sharedFileStagingFolder;
            _sharedFileStagingFolder = null;
            StorageFolder clipboardFolder = _clipboardAttachmentFolder;
            _clipboardAttachmentFolder = null;
            if (stagingFolder != null)
            {
                await ShareTargetService.Instance.DeleteStagingFolderAsync(stagingFolder);
            }
            if (clipboardFolder != null)
                await DeleteClipboardAttachmentFolderAsync(clipboardFolder);
            foreach (var item in additional)
                if (item.ClipboardFolder != null) await DeleteClipboardAttachmentFolderAsync(item.ClipboardFolder);
        }


        private async System.Threading.Tasks.Task StartMessageStreamAsync(bool? internetMode = null, ChatMessage quotedMessage = null, string workingDirectoryContext = null, ChatTurnDiagnostics turnDiagnostics = null)
        {
            if (!IsOwnedChatScopeCurrent()) return;
            BeginOwnedChatTurn();
            _customStreamDraft = IsCustomApiConversation() ? new ChatMessage { Role = "assistant", Model = _selectedModel, ClientMessageId = Guid.NewGuid().ToString("N"), Content = string.Empty } : null;
            _customDraftSyncedAt = DateTime.MinValue;
            turnDiagnostics = turnDiagnostics ?? DiagnosticLog.BeginChatTurn(_selectedModel);
            ChatService.Instance.OnEventReceived -= ChatService_OnEventReceived;
            ChatService.Instance.OnEventReceived += ChatService_OnEventReceived;
            ChatService.Instance.OnStreamCompleted -= ChatService_OnStreamCompleted;
            ChatService.Instance.OnStreamCompleted += ChatService_OnStreamCompleted;
            ChatService.Instance.OnClientArtifactCreated -= ChatService_OnClientArtifactCreated;
            ChatService.Instance.OnClientArtifactCreated += ChatService_OnClientArtifactCreated;
            lock (_streamContentLock) _currentSearchImages.Clear();
            bool online = internetMode ?? InternetSearchToggleSwitch.IsOn;
            _decisionTurnModel = _selectedModel;
            _decisionTurnThinking = ServerConfig.GetThinkingModeEnabled();
            _decisionTurnProfile = _decisionTurnThinking ? ServerConfig.GetReasoningProfile() : null;
            _decisionTurnSearch = online && !IsCustomApiConversation();
            string userText = _messages.LastOrDefault(message => string.Equals(message?.Role, "user", StringComparison.OrdinalIgnoreCase))?.Content ?? string.Empty;
            _showSearchImagesForCurrentRequest = online &&
                (userText.Contains("图片") || userText.Contains("照片") || userText.Contains("图像") ||
                 Regex.IsMatch(userText, @"\b(images?|photos?|pictures?)\b", RegexOptions.IgnoreCase));
            _isStreaming = true;
            // The previous renderer may still be suspended in Task.Delay. Give the new
            // turn its own guard and throttle state before it can receive any events.
            lock (_streamContentLock)
            {
                _activeStreamId = turnDiagnostics.OperationId;
                _activeTurnDiagnostics = turnDiagnostics;
                _attachmentReplyPolicy.Reset(_messages.LastOrDefault(message => message?.Role == "user")?.Attachments?.Any(a => a?.Type == "image") == true);
                _streamAnswerReplaced = false;
                _finalizingStreamId = Guid.Empty;
                _streamError = null;
                _lastRenderedContentLength = 0;
                _richStreamRenderDirty = false;
                _lastRichStreamRenderTimestamp = 0;
                _streamTextReveal.Reset();
                _isStreamRenderPending = false;
            }
            lock (_streamContentLock) _sessionArtifacts.Clear();
            _sessionSettingChanges.Clear();
            if (!_isNavigatedAway)
            {
                SendButton.Content = "\uE71A";
                SendButton.IsEnabled = true;
                InputTextBox.IsEnabled = true;
                SetCurrentChatRefreshEnabled(false);
                if (_currentAiContainer == null || _currentAiContainer.Parent == null) StartThinkingAnimation();
                if (_thinkingStatusText != null) _thinkingStatusText.Text = IsImageGenerationModel(_selectedModel) ? UiText.T("正在提交图片提示词...") : UiText.T("RAI 正在思考中");
            }

            // 桌面宠物：本地电脑模式输出时显示 masterteadesktop，普通对话生成显示 masterteachat
            if (CommandBridgeService.IsSupported)
            {
                _ = CommandBridgeService.Instance.NotifyPetStateAsync(_workingDirectoryEnabled ? "desktop" : "chat");
                // 对话生成中：桌宠闲话不冒泡
            }

            var decisionSession = _sessionId;
            var decisionStream = _activeStreamId;
            await _decisionSave;
            if (_activeStreamId != decisionStream || _sessionId != decisionSession || !IsOwnedChatScopeCurrent()) return;
            await ChatService.Instance.SendMessageAsync(
                _activeStreamId,
                _sessionId,
                BuildRequestMessages(_messages),
                _selectedModel,
                online,
                _isTemporaryChat,
                quotedMessage?.Content,
                quotedMessage?.Role,
                workingDirectoryContext,
                _researchAccount == FileLibraryService.AccountContext ? _researchOptions?.Snapshot() : null,
                turnDiagnostics,
                TakeDecisionSummary());
        }

        private async System.Threading.Tasks.Task SaveCurrentMessagesAsync()
        {
            if (string.IsNullOrEmpty(_sessionId) || !IsOwnedChatScopeCurrent())
                return;
            if (IsCustomApiConversation())
                foreach (var message in _messages)
                    if (string.IsNullOrEmpty(message.ClientMessageId)) message.ClientMessageId = Guid.NewGuid().ToString("N");

            if (_isCustomLocalChat)
            {
                if (ServerConfig.GetCustomApiLocalChatSavingEnabled())
                {
                    await CustomLocalChatService.Instance.SaveMessagesAsync(_sessionId, _messages);
                    if (Window.Current.Content is Frame rootFrame && rootFrame.Content is MainPage mainPage)
                        await mainPage.RefreshCustomLocalSessionsAsync();
                }
            }

            await ChatService.Instance.SaveSessionMessagesToCacheAsync(_sessionId, _messages);
            if (IsCustomApiConversation() && !_isTemporaryChat)
            {
                await ChatService.Instance.SyncCustomApiMessagesAsync(_sessionId, _selectedModel, _messages);
                await ChatService.Instance.SaveSessionMessagesToCacheAsync(_sessionId, _messages);
                if (_isCustomLocalChat) await CustomLocalChatService.Instance.SaveMessagesAsync(_sessionId, _messages);
            }
        }

        private async Task SyncCustomStreamDraftAsync()
        {
            try
            {
                if (!IsOwnedChatScopeCurrent() || _customStreamDraft == null) return;
                foreach (var message in _messages)
                    if (string.IsNullOrEmpty(message.ClientMessageId)) message.ClientMessageId = Guid.NewGuid().ToString("N");
                var snapshot = new List<ChatMessage>(_messages) { _customStreamDraft };
                await ChatService.Instance.SaveSessionMessagesToCacheAsync(_sessionId, snapshot);
                await ChatService.Instance.SyncCustomApiMessagesAsync(_sessionId, _selectedModel, snapshot);
                if (IsOwnedChatScopeCurrent()) await ChatService.Instance.SaveSessionMessagesToCacheAsync(_sessionId, snapshot);
            }
            catch { DiagnosticLog.Write("custom_sync", "draft_sync_failed"); }
        }

        /// <summary>上下文压缩摘要：以独立卡片显示，区别于普通问答气泡。</summary>
        private void AddContextSummaryMessageToUI(ChatMessage message, bool scrollToBottom = true)
        {
            try
            {
                RefreshEmptyState();

                var content = new StackPanel();
                content.Children.Add(Mdl2ThemeResources.Apply(new TextBlock
                {
                    Text = UiText.T("上下文已压缩"),
                    FontSize = 12,
                    FontWeight = Windows.UI.Text.FontWeights.SemiBold,
                    Foreground = GetThemeBrush("SystemControlHighlightAccentBrush", Color.FromArgb(255, 0, 120, 215)),
                    Margin = new Thickness(0, 0, 0, 6)
                }, "Foreground", "SystemControlHighlightAccentBrush"));
                content.Children.Add(Mdl2ThemeResources.Apply(new TextBlock
                {
                    Text = message.Content ?? string.Empty,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 13,
                    Foreground = GetThemeBrush("SystemControlForegroundBaseMediumHighBrush", Color.FromArgb(255, 170, 170, 170))
                }, "Foreground", "SystemControlForegroundBaseMediumHighBrush"));

                var wrapper = new StackPanel
                {
                    Margin = new Thickness(0, 8, 0, 8),
                    MaxWidth = 600,
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                wrapper.Children.Add(Mdl2ThemeResources.Apply(new Border
                {
                    Background = GetThemeBrush("SystemControlBackgroundBaseLowBrush", Color.FromArgb(255, 32, 32, 32)),
                    BorderBrush = GetThemeBrush("SystemControlForegroundBaseLowBrush", Color.FromArgb(255, 90, 90, 90)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = MessageCorner(4),
                    Padding = new Thickness(12, 10, 12, 10),
                    MaxWidth = 600,
                    Child = content
                }, "Background", "SystemControlBackgroundBaseLowBrush", "BorderBrush", "SystemControlForegroundBaseLowBrush"));
                AddConversationRow(wrapper);
                if (scrollToBottom) ScrollToBottom();
            }
            catch { }
        }

        private void AddUserMessageToUI(ChatMessage message, string displayContent = null, bool scrollToBottom = true)
        {
            try
            {
                // 已有消息：隐藏空态（logo 欢迎区）
                RefreshEmptyState();

                var wrapper = new StackPanel
                {
                    Margin = new Thickness(0, 5, 0, 5),
                    MaxWidth = 600,
                    HorizontalAlignment = HorizontalAlignment.Right
                };

                var bubble = new Border
                {
                    Background = UiStyleService.IsCurrent
                        ? Windows11VisualStyleService.CreateUserMessageBrush(ThemeCompatibilityService.GetElementTheme(this))
                        : null,
                    CornerRadius = new CornerRadius(0),
                    Padding = new Thickness(12, 8, 12, 8),
                    MaxWidth = 600
                };
                var attachmentCards = CreateUserAttachmentCards(message);
                if (attachmentCards != null) wrapper.Children.Add(attachmentCards);
                Windows11VisualStyleService.StyleUserMessageBubble(bubble);
                StyleMdl2UserMessage(bubble);

                if (!IsTextSelectionAvailable)
                {
                    var text = Mdl2ThemeResources.Apply(new RichTextBlock
                    {
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = GetThemeBrush("SystemControlForegroundBaseHighBrush", Colors.White),
                        FontSize = ChatFontSize,
                        Tag = MessageSelectionHost.ContentTag
                    }, "Foreground", "SystemControlForegroundBaseHighBrush");
                    StyleMdl2MessageText(text);
                    var paragraph = new Paragraph();
                    paragraph.Inlines.Add(new Run { Text = displayContent ?? message.Content ?? string.Empty });
                    text.Blocks.Add(paragraph);
                    EnableSelectionActions(text, message, false);
                    var content = new StackPanel();

                    content.Children.Add(text);
                    bubble.Child = content;
                    if (IsContextFlyoutAvailable)
                        bubble.ContextFlyout = CreateMessageContextMenu(message, false);
                    wrapper.Children.Add(bubble);
                    AddUserMessageSkillLabel(wrapper, message);
                    AddDecisionMessageActions(bubble, wrapper, message);
                    AddConversationRow(wrapper, question: true, indexContent: displayContent ?? message.Content ?? "");
                    if (scrollToBottom) ScrollToBottom(revealChatFlowTurn: true);
                    return;
                }

                var bubbleContent = new StackPanel();

                var textBlock = Mdl2ThemeResources.Apply(new TextBlock
                {
                    Text = displayContent ?? message.Content,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = GetThemeBrush("SystemControlForegroundBaseHighBrush", Colors.White),
                    FontSize = ChatFontSize,
                    Tag = MessageSelectionHost.ContentTag
                }, "Foreground", "SystemControlForegroundBaseHighBrush");
                StyleMdl2MessageText(textBlock);
                EnableSelectionActions(textBlock, message, false);
                bubbleContent.Children.Add(textBlock);
                bubble.Child = bubbleContent;
                if (IsContextFlyoutAvailable)
                    bubble.ContextFlyout = CreateMessageContextMenu(message, false);
                wrapper.Children.Add(bubble);
                AddUserMessageSkillLabel(wrapper, message);
                AddDecisionMessageActions(bubble, wrapper, message);
                AddConversationRow(wrapper, question: true, indexContent: displayContent ?? message.Content ?? "");

                if (scrollToBottom) ScrollToBottom(revealChatFlowTurn: true);
            }
            catch { }
        }

        /// <summary>
        /// 在用户消息下方以灰字标注本轮使用的技能（多选时逗号分隔）。
        /// 技能只存在于该轮的 [ctx] 里，因此历史消息重渲染后仍能显示，不需要额外的持久化字段。
        /// </summary>
        private void AddUserMessageSkillLabel(StackPanel wrapper, ChatMessage message)
        {
            IList<string> skills = PromptPolicy.SkillsFromContext(message?.RequestContext);
            if (skills.Count == 0 || wrapper == null)
                return;
            var label = Mdl2ThemeResources.Apply(new TextBlock
            {
                Text = "@" + string.Join("、", skills.Select(GetSkillDisplayNameCached)),
                FontSize = 12,
                Margin = new Thickness(2, 4, 2, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = GetThemeBrush("SystemControlForegroundBaseMediumBrush", Colors.Gray)
            }, "Foreground", "SystemControlForegroundBaseMediumBrush");
            wrapper.Children.Add(label);
            _ = RefineSkillLabelAsync(label, skills);
        }

        /// <summary>显示名缓存命中后修正标注文字（首帧用 key，避免同步等异步查询）。</summary>
        private async System.Threading.Tasks.Task RefineSkillLabelAsync(TextBlock label, IList<string> skills)
        {
            try
            {
                var names = new List<string>(skills.Count);
                foreach (string key in skills)
                    names.Add(await LocalSkillService.GetDisplayNameAsync(key));
                if (label != null)
                    label.Text = "@" + string.Join("、", names);
            }
            catch
            {
            }
        }

        private async System.Threading.Tasks.Task AddRenderedAiMessageToUI(ChatMessage message)
        {
            if (message == null) return;
            message.Content = ChatPresentationPolicy.VisibleContent(message.Content);
            string finalBody = message.Content.Substring(SavedFinalAnswerOffset(message.Content, message.ProcessTrace));
            bool hasContent = !string.IsNullOrWhiteSpace(finalBody) || message.Attachments?.Count > 0 || !string.IsNullOrWhiteSpace(message.ReasoningContent);
            string error = ToolActivityState.ErrorFromTrace(message.ProcessTrace);
            if (!hasContent && string.IsNullOrWhiteSpace(error)) return;
            int renderVersion = _messageRenderVersion;
            string sessionId = _sessionId;
            string originScope = ServerConfig.GetCacheScope();
            ++_pendingDecorationBuilds;
            try
            {
                var wrapper = new StackPanel
                {
                    Margin = new Thickness(0, 5, 0, 5),
                    MaxWidth = 600,
                    HorizontalAlignment = HorizontalAlignment.Left
                };

                var bubble = Mdl2ThemeResources.Apply(new Border
                {
                    Visibility = hasContent ? Visibility.Visible : Visibility.Collapsed,
                    Background = GetThemeBrush("SystemControlBackgroundBaseLowBrush", Color.FromArgb(255, 32, 32, 32)),
                    CornerRadius = new CornerRadius(0),
                    Padding = new Thickness(12, 8, 12, 8),
                    MaxWidth = 600
                }, "Background", "SystemControlBackgroundBaseLowBrush");
                Windows11VisualStyleService.StyleAssistantReplyBubble(bubble);
                SetAssistantColumnWidth(wrapper);

                FrameworkElement rendered;
                try
                {
                    rendered = RenderDecisionReply(message, finalBody);
                }
                catch
                {
                    rendered = Mdl2ThemeResources.Apply(new TextBlock
                    {
                        Text = NormalizeAiOrdinalEmojis(finalBody, false),
                        TextWrapping = TextWrapping.Wrap,
                        FontSize = ChatFontSize,
                        Foreground = GetThemeBrush("SystemControlForegroundBaseHighBrush", Colors.White)
                    }, "Foreground", "SystemControlForegroundBaseHighBrush");
                }
                rendered.Tag = MessageSelectionHost.ContentTag;
                EnableSelectionActions(rendered, message, true);
                var bubbleContent = new StackPanel();
                AddMessageAttachmentsToUI(bubbleContent, message);
                if (!string.IsNullOrWhiteSpace(message.ReasoningContent))
                    bubbleContent.Children.Add(CreateReasoningSection(message.ReasoningContent));
                bubbleContent.Children.Add(rendered);
                bubble.Child = bubbleContent;
                if (IsContextFlyoutAvailable)
                    bubble.ContextFlyout = CreateMessageContextMenu(message, true);
                wrapper.Children.Add(bubble);
                if (!string.IsNullOrWhiteSpace(error))
                    wrapper.Children.Add(Mdl2ThemeResources.Apply(new TextBlock {
                        Text = UiText.T("生成未完成：") + error, TextWrapping = TextWrapping.Wrap,
                        FontSize = ChatFontSize, Margin = new Thickness(12, 8, 12, 8),
                        Foreground = GetThemeBrush("SystemControlForegroundBaseHighBrush", Colors.White)
                    }, "Foreground", "SystemControlForegroundBaseHighBrush"));

                if (_messageFeedback.TryGetValue(message, out string feedback))
                {
                    wrapper.Children.Add(Mdl2ThemeResources.Apply(new TextBlock
                    {
                        Text = feedback,
                        FontSize = 12,
                        Margin = new Thickness(4, 2, 0, 0),
                        Foreground = GetThemeBrush("SystemControlForegroundBaseMediumBrush", Colors.Gray)
                    }, "Foreground", "SystemControlForegroundBaseMediumBrush"));
                }
                var decorationState = new ReplyDecorationState { Message = message };
                wrapper.Tag = decorationState;
                AddDecisionMessageActions(bubble, wrapper, message);
                AddConversationRow(wrapper, indexContent: finalBody ?? "");
                _lastReplyWrapper = wrapper;
                await ApplyReplyDecorationsAsync(wrapper, decorationState, renderVersion, sessionId, originScope);
            }
            catch { }
            finally
            {
                --_pendingDecorationBuilds;
            }
        }

        private async Task ApplyReplyDecorationsAsync(StackPanel wrapper, ReplyDecorationState state,
            int renderVersion, string sessionId, string originScope)
        {
            if (state.Applying || !IsCurrentPresentationRender(sessionId, renderVersion, originScope)) return;
            state.Applying = true;
            ++_pendingDecorationBuilds;
            try
            {
                bool recorded = (!string.IsNullOrEmpty(state.Message.Id) && _artifactFilesByContent.TryGetValue("id:" + state.Message.Id, out List<string> replyArtifacts)) ||
                    _artifactFilesByContent.TryGetValue(state.Message.Content ?? string.Empty, out replyArtifacts);
                if (!recorded) replyArtifacts = ArtifactDelivery.ReferencedOutputs(state.Message.Content, state.Message.ProcessTrace);
                if (replyArtifacts != null)
                {
                    foreach (string fileId in replyArtifacts)
                    {
                        if (string.IsNullOrWhiteSpace(fileId) || state.Files.Contains(fileId)) continue;
                        FrameworkElement linkButton = await BuildArtifactLinkButtonAsync(fileId, sessionId, existingOnly: !recorded);
                        if (!IsCurrentPresentationRender(sessionId, renderVersion, originScope)) return;
                        if (linkButton != null && state.Files.Add(fileId)) wrapper.Children.Add(linkButton);
                    }
                }
                if (!state.SettingChangesApplied &&
                    _settingChangesByContent.TryGetValue(state.Message.Content ?? string.Empty, out List<SettingChange> changes))
                {
                    state.SettingChangesApplied = true;
                    foreach (SettingChange change in changes)
                    {
                        if (!IsCurrentPresentationRender(sessionId, renderVersion, originScope)) return;
                        await AddSettingUndoButtonAsync(wrapper, change.Name, change.OldValue);
                    }
                }
            }
            finally
            {
                state.Applying = false;
                --_pendingDecorationBuilds;
            }
        }

        /// <summary>把消息附件渲染进气泡（文件类型图标卡片）。</summary>
        private void AddMessageAttachmentsToUI(StackPanel bubbleContent, ChatMessage message, bool lightText = false)
        {
            try
            {
                if (message?.Attachments == null || message.Attachments.Count == 0)
                    return;
                foreach (ChatAttachment attachment in message.Attachments)
                {
                    FrameworkElement control = CreateMessageAttachmentControl(attachment, lightText);
                    if (control != null)
                        bubbleContent.Children.Add(control);
                }
            }
            catch { }
        }

        private FrameworkElement CreateMessageAttachmentControl(ChatAttachment attachment, bool lightText = false)
        {
            try
            {
                if (attachment == null)
                    return null;
                string fileName = !string.IsNullOrWhiteSpace(attachment.OriginalName)
                    ? attachment.OriginalName
                    : attachment.FileName ?? attachment.FileId ?? string.Empty;
                if (string.IsNullOrWhiteSpace(fileName))
                    return null;
                bool isImage = string.Equals(attachment.Type, "image", StringComparison.OrdinalIgnoreCase);

                var card = Mdl2ThemeResources.Apply(new Border
                {
                    Background = GetThemeBrush("SystemControlBackgroundBaseLowBrush", Color.FromArgb(255, 30, 30, 30)),
                    BorderBrush = GetThemeBrush("SystemControlForegroundBaseLowBrush", Color.FromArgb(255, 70, 70, 70)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = MessageCorner(6),
                    Padding = new Thickness(10, 6, 10, 6),
                    Margin = new Thickness(0, 0, 0, 6),
                    MaxWidth = 480,
                    HorizontalAlignment = HorizontalAlignment.Stretch
                }, "Background", "SystemControlBackgroundBaseLowBrush", "BorderBrush", "SystemControlForegroundBaseLowBrush");

                var contentPanel = new StackPanel();

                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var icon = new FontIcon
                {
                    Glyph = FileIconHelper.GetIconGlyph(fileName),
                    FontFamily = new FontFamily("Segoe MDL2 Assets"),
                    FontSize = 20,
                    Width = 20,
                    Height = 20,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0)
                };
                Grid.SetColumn(icon, 0);
                grid.Children.Add(icon);

                var nameText = Mdl2ThemeResources.Apply(new TextBlock
                {
                    Text = fileName,
                    FontSize = ChatFontSize,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = GetThemeBrush("SystemControlForegroundBaseHighBrush", Colors.White)
                }, "Foreground", "SystemControlForegroundBaseHighBrush");
                Grid.SetColumn(nameText, 1);
                grid.Children.Add(nameText);

                string meta = BuildAttachmentMetaText(attachment);
                if (!string.IsNullOrEmpty(meta))
                {
                    var metaText = Mdl2ThemeResources.Apply(new TextBlock
                    {
                        Text = meta,
                        FontSize = 11,
                        Margin = new Thickness(8, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Foreground = GetThemeBrush("SystemControlForegroundBaseMediumBrush", Colors.Gray)
                    }, "Foreground", "SystemControlForegroundBaseMediumBrush");
                    Grid.SetColumn(metaText, 2);
                    grid.Children.Add(metaText);
                }

                contentPanel.Children.Add(grid);

                var saveButton = new Button
                {
                    Content = UiText.T("另存为"),
                    FontSize = 12,
                    Height = 32,
                    Padding = new Thickness(10, 0, 10, 0),
                    Margin = new Thickness(0, 4, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Tag = attachment
                };
                saveButton.Click += MessageAttachmentSaveButton_Click;
                ToolTipService.SetToolTip(saveButton, UiText.T("把附件保存到其他位置"));
                contentPanel.Children.Add(saveButton);

                card.Child = contentPanel;
                return card;
            }
            catch
            {
                return null;
            }
        }

        private async void MessageAttachmentSaveButton_Click(object sender, RoutedEventArgs e)
        {
            var button = sender as Button;
            var attachment = button?.Tag as ChatAttachment;
            if (button == null || attachment == null)
                return;
            int generation = ServerConfig.AuthGeneration;

            string fileName = !string.IsNullOrWhiteSpace(attachment.OriginalName)
                ? attachment.OriginalName
                : attachment.FileName ?? attachment.FileId ?? UiText.T("附件");
            string operation = UiText.T("读取附件");
            StorageFile cachedFile = null;
            StorageFile sourceFile = null;
            try
            {
                button.IsEnabled = false;
                button.Content = UiText.T("正在准备...");
                string filePath = attachment.FilePath?.Trim();
                bool isServerFile = string.IsNullOrEmpty(filePath) ||
                    filePath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    filePath.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                    filePath.StartsWith("/", StringComparison.Ordinal);

                if (isServerFile)
                {
                    string url = ChatService.Instance.ResolveAttachmentUrl(attachment);
                    if (string.IsNullOrEmpty(url))
                    {
                        if (!_isNavigatedAway)
                        {
                            var expiredDialog = new ContentDialog
                            {
                                Title = UiText.T("附件已过期"),
                                Content = UiText.T("该附件仅保留数天，已无法从服务器下载。"),
                                CloseButtonText = UiText.T("确定")
                            };
                            await expiredDialog.ShowAsync();
                        }
                        return;
                    }

                    operation = UiText.T("下载附件");
                    var progress = new Progress<int>(percentage =>
                    {
                        button.Content = UiText.T("正在下载 ") + percentage + "%";
                    });
                    cachedFile = await ChatService.Instance.DownloadFileToCacheAsync(url, fileName, progress);
                    sourceFile = cachedFile;
                }
                else
                {
                    operation = UiText.T("读取本机文件");
                    sourceFile = await LocalComputerService.Instance.ResolveWorkingDirectoryFileAsync(
                        _sessionId ?? string.Empty, filePath);
                    if (sourceFile == null)
                    {
                        if (!_isNavigatedAway)
                        {
                            var missingDialog = new ContentDialog
                            {
                                Title = UiText.T("无法找到本机文件"),
                                Content = UiText.T("该文件已不在工作目录中，可能已被移动或删除。"),
                                CloseButtonText = UiText.T("确定")
                            };
                            await missingDialog.ShowAsync();
                        }
                        return;
                    }
                }

                if (_isNavigatedAway || generation != ServerConfig.AuthGeneration)
                    return;

                button.Content = UiText.T("选择位置...");
                string extension = GetFileSaveExtension(fileName);
                string baseName = GetFileBaseName(fileName);
                var picker = new FileSavePicker
                {
                    SuggestedStartLocation = PickerLocationId.Downloads,
                    SuggestedFileName = baseName
                };
                picker.FileTypeChoices.Add(UiText.T("文件"), new List<string> { extension });

                StorageFile target = await picker.PickSaveFileAsync();
                if (target != null && !_isNavigatedAway && generation == ServerConfig.AuthGeneration)
                {
                    operation = UiText.T("写入文件数据");
                    button.Content = UiText.T("正在保存...");
                    if (!sourceFile.IsEqual(target)) await sourceFile.CopyAndReplaceAsync(target);
                }
            }
            catch (Exception ex)
            {
                if (!_isNavigatedAway)
                {
                    var dialog = new ContentDialog
                    {
                        Title = UiText.T("另存为失败"),
                        Content = operation + UiText.T("时发生错误: ") + ex.Message,
                        CloseButtonText = UiText.T("确定")
                    };
                    await dialog.ShowAsync();
                }
            }
            finally
            {
                try
                {
                    if (cachedFile != null)
                        await cachedFile.DeleteAsync(StorageDeleteOption.PermanentDelete);
                }
                catch
                {
                }
                button.IsEnabled = true;
                button.Content = UiText.T("另存为");
            }
        }

        private static string BuildAttachmentMetaText(ChatAttachment attachment)
        {
            var parts = new System.Collections.Generic.List<string>();
            if (!string.IsNullOrWhiteSpace(attachment.FilePath))
                parts.Add(UiText.T("（本机）"));
            if (attachment.Size > 0)
            {
                long size = attachment.Size;
                if (size >= 1048576)
                    parts.Add((size / 1048576.0).ToString("0.#") + " MB");
                else if (size >= 1024)
                    parts.Add((size / 1024.0).ToString("0.#") + " KB");
                else
                    parts.Add(size + " B");
            }
            return parts.Count == 0 ? string.Empty : string.Join(" ", parts);
        }

        private void EnableSelectionActions(DependencyObject element, ChatMessage message, bool isAssistant, MessageSelectionHost messageSelection = null)
        {
            if (element is ButtonBase || element is FrameworkElement chrome && Equals(chrome.Tag, MarkdownHelper.NonSelectableTag)) return;
            messageSelection = messageSelection ?? ConversationSelection;
            if (element is RichTextBlock richTextBlock)
            {
                var messageMenu = CreateMessageContextMenu(message, isAssistant);
                var selectionMenu = CreateSelectionContextMenu(message, isAssistant, null, richTextBlock: richTextBlock, messageSelection: messageSelection);
                richTextBlock.IsTextSelectionEnabled = true;
                if (IsContextFlyoutAvailable) richTextBlock.ContextFlyout = messageMenu;
                richTextBlock.SelectionChanged += (sender, args) =>
                {
                    if (IsContextFlyoutAvailable)
                        richTextBlock.ContextFlyout = (messageSelection?.HasSelection != true && string.IsNullOrWhiteSpace(richTextBlock.SelectedText))
                            ? messageMenu : selectionMenu;
                };
                return; // Text runs share this owner; do not rescan its internal visual tree.
            }
            if (element is TextBlock textBlock)
            {
                var messageMenu = CreateMessageContextMenu(message, isAssistant);
                if (IsContextFlyoutAvailable)
                    textBlock.ContextFlyout = messageMenu;
                if (IsTextSelectionAvailable)
                {
                    textBlock.IsTextSelectionEnabled = true;
                    var selectionMenu = CreateSelectionContextMenu(message, isAssistant, textBlock, messageSelection: messageSelection);
                    textBlock.SelectionChanged += (sender, args) =>
                    {
                        if (IsContextFlyoutAvailable)
                            textBlock.ContextFlyout = (messageSelection?.HasSelection != true && string.IsNullOrWhiteSpace(textBlock.SelectedText))
                                ? messageMenu
                                : selectionMenu;
                    };
                }
            }

            // This runs before the message is attached and measured. Use the logical
            // children first; an unloaded visual tree can have no children yet.
            if (element is Panel panel)
            {
                foreach (var child in panel.Children) EnableSelectionActions(child, message, isAssistant, messageSelection);
                return;
            }
            if (element is Border border && border.Child != null)
            {
                EnableSelectionActions(border.Child, message, isAssistant, messageSelection);
                return;
            }
            if (element is UserControl userControl && userControl.Content is DependencyObject userContent)
            {
                EnableSelectionActions(userContent, message, isAssistant, messageSelection);
                return;
            }
            if (element is ContentControl contentControl && contentControl.Content is DependencyObject content)
            {
                EnableSelectionActions(content, message, isAssistant, messageSelection);
                return;
            }
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
                EnableSelectionActions(VisualTreeHelper.GetChild(element, index), message, isAssistant, messageSelection);
        }

        private FrameworkElement CreateNativeQuestionCard(JObject ask)
        {
            var panel = new StackPanel();
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
            var questions = ask["questions"] as JArray ?? new JArray(ask.DeepClone());
            var answers = new List<Func<string>>();
            string ownerSession = _sessionId;
            string ownerAccount = FileLibraryService.AccountContext;
            foreach (var question in questions.OfType<JObject>())
            {
                string title = question.Value<string>("question") ?? question.Value<string>("title") ?? UiText.T("请选择");
                panel.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, FontSize = ChatFontSize,
                    FontWeight = Windows.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 6) });
                var options = new List<RadioButton>();
                string group = Guid.NewGuid().ToString("N");
                foreach (var option in question["options"] as JArray ?? new JArray())
                {
                    string label = option.Type == JTokenType.String ? option.Value<string>() : (option as JObject)?.Value<string>("label");
                    if (string.IsNullOrWhiteSpace(label)) continue;
                    var button = new RadioButton { GroupName = group, Tag = label,
                        Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }, HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
                    options.Add(button); panel.Children.Add(button);
                }
                var input = new TextBox { PlaceholderText = question.Value<string>("placeholder") ?? UiText.T("也可以输入自己的回答"), AcceptsReturn = false, Margin = new Thickness(0, 8, 0, 12) };
                Windows.UI.Xaml.Automation.AutomationProperties.SetName(input, title + UiText.T("：自定义回答"));
                foreach (var option in options) option.Checked += (sender, args) => { input.Text = ""; status.Text = UiText.T("已选择，完成全部问题后点击发送回答。"); };
                input.TextChanged += (sender, args) => { if (!string.IsNullOrWhiteSpace(input.Text)) foreach (var option in options) option.IsChecked = false; };
                panel.Children.Add(input);
                answers.Add(() => {
                    string answer = !string.IsNullOrWhiteSpace(input.Text) ? input.Text.Trim() : options.FirstOrDefault(option => option.IsChecked == true)?.Tag as string;
                    return string.IsNullOrWhiteSpace(answer) ? null : title + "：" + answer;
                });
            }
            var send = new Button { Content = UiText.T("发送回答"), Margin = new Thickness(0, 8, 0, 0), IsEnabled = answers.Count > 0 };
            send.Click += (sender, args) => {
                if (_isNavigatedAway || ownerSession != _sessionId || ownerAccount != FileLibraryService.AccountContext) { status.Text = UiText.T("会话或账号已改变，请在原会话中回答。"); return; }
                if (_isStreaming || _isSending) { status.Text = UiText.T("选择已保留；请等待当前生成结束后发送。"); return; }
                var values = answers.Select(read => read()).ToArray();
                if (values.Any(string.IsNullOrWhiteSpace)) { status.Text = UiText.T("请先完成每一个问题，也可以填写自己的回答。"); return; }
                if (!string.IsNullOrWhiteSpace(InputTextBox.Text)) { status.Text = UiText.T("输入框中有未发送的草稿，请先处理草稿；不会覆盖你的文字。"); return; }
                InputTextBox.Text = string.Join("\n", values); SendMessage();
            };
            panel.Children.Add(send); panel.Children.Add(status);
            return Mdl2ThemeResources.Apply(new Border { Child = panel, Padding = new Thickness(16), Margin = new Thickness(0, 8, 0, 8), CornerRadius = MessageCorner(12),
                Background = GetThemeBrush("SystemControlBackgroundBaseLowBrush", Colors.Transparent),
                ChildTransitions = new Windows.UI.Xaml.Media.Animation.TransitionCollection { new Windows.UI.Xaml.Media.Animation.EntranceThemeTransition() } }, "Background", "SystemControlBackgroundBaseLowBrush");
        }

        private FrameworkElement RenderAiMessageContent(string content, bool normalizeCompactMarkdown = false, bool loadSearchImages = true, bool isStreaming = false)
        {
            if (isStreaming) content = InteractiveVisualPolicy.HideStreamingBlocks(content);
            var questions = ChatPresentationPolicy.QuestionBlocks(content);
            if (questions.Count > 0)
            {
                var combined = new StackPanel(); int cursor = 0;
                foreach (var match in questions)
                {
                    if (match.Index > cursor) combined.Children.Add(RenderAiMessageContent(content.Substring(cursor, match.Index - cursor), normalizeCompactMarkdown, loadSearchImages, isStreaming));
                    try { combined.Children.Add(CreateNativeQuestionCard(JObject.Parse(match.Json ?? ""))); }
                    catch { combined.Children.Add(new TextBlock { Text = UiText.T("提问选项未完整生成，请重试本次回答。"), TextWrapping = TextWrapping.Wrap }); }
                    cursor = match.Index + match.Length;
                }
                if (cursor < content.Length) combined.Children.Add(RenderAiMessageContent(content.Substring(cursor), normalizeCompactMarkdown, loadSearchImages, isStreaming));
                return combined;
            }
            content = NormalizeAiOrdinalEmojis(content, true);
            var codeSpans = MarkdownHelper.FindCodeSpans(content ?? string.Empty);
            MatchCollection matches = MarkdownImageRegex.Matches(content ?? string.Empty);
            if (matches.Count == 0)
                return MarkdownHelper.RenderMarkdown(content, ChatFontSize, normalizeCompactMarkdown, isStreaming);

            var panel = new StackPanel();
            int contentIndex = 0;
            foreach (Match match in matches)
            {
                if (MarkdownHelper.IsInsideCodeSpan(codeSpans, match.Index))
                    continue;

                string text = content.Substring(contentIndex, match.Index - contentIndex).Trim();
                if (!string.IsNullOrEmpty(text))
                {
                    var markdown = MarkdownHelper.RenderMarkdown(text, ChatFontSize, normalizeCompactMarkdown, isStreaming);
                    markdown.Margin = new Thickness(0, 0, 0, 8);
                    panel.Children.Add(markdown);
                }

                string altText = match.Groups[1].Value;
                string resourceUrl = match.Groups[2].Value;
                if (altText.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                {
                    var generatedFile = CreateGeneratedFileControl(resourceUrl, altText.Substring(5).Trim());
                    if (generatedFile != null)
                        panel.Children.Add(generatedFile);
                    else
                        panel.Children.Add(MarkdownHelper.RenderMarkdown(match.Value, ChatFontSize, normalizeCompactMarkdown, isStreaming));
                }
                else
                {
                    var generatedImage = CreateGeneratedImageControl(resourceUrl, altText, loadSearchImages || isStreaming);
                    if (generatedImage != null)
                        panel.Children.Add(generatedImage);
                    else
                        panel.Children.Add(MarkdownHelper.RenderMarkdown(match.Value, ChatFontSize, normalizeCompactMarkdown, isStreaming));
                }
                contentIndex = match.Index + match.Length;
            }

            string trailingText = content.Substring(contentIndex).Trim();
            if (!string.IsNullOrEmpty(trailingText))
                panel.Children.Add(MarkdownHelper.RenderMarkdown(trailingText, ChatFontSize, normalizeCompactMarkdown, isStreaming));

            return panel;
        }

        internal static string NormalizeAiOrdinalEmojis(string content, bool useMarkdownBold = true)
        {
            content = ChatPresentationPolicy.VisibleContent(content);
            if (string.IsNullOrEmpty(content))
                return content;

            try
            {
                var result = new StringBuilder(content.Length);
                int index = 0;
                bool atLineStart = true;
                while (index < content.Length)
                {
                    int fenceLength;
                    char fenceCharacter;
                    if (atLineStart && MarkdownHelper.TryGetMarkdownFence(content, index, out fenceCharacter, out fenceLength))
                    {
                        int fenceEnd = MarkdownHelper.FindMarkdownFenceEnd(content, index, fenceCharacter, fenceLength);
                        result.Append(content, index, fenceEnd - index);
                        index = fenceEnd;
                        atLineStart = index == 0 || content[index - 1] == '\n';
                        continue;
                    }

                    if (content[index] == '`')
                    {
                        int tickLength = 1;
                        while (index + tickLength < content.Length && content[index + tickLength] == '`')
                            tickLength++;

                        int closingTick = content.IndexOf(new string('`', tickLength), index + tickLength, StringComparison.Ordinal);
                        if (closingTick < 0)
                        {
                            result.Append(content, index, content.Length - index);
                            break;
                        }

                        int codeEnd = closingTick + tickLength;
                        result.Append(content, index, codeEnd - index);
                        index = codeEnd;
                        atLineStart = index == 0 || content[index - 1] == '\n';
                        continue;
                    }

                    int consumed;
                    int ordinal;
                    if (TryGetOrdinalEmoji(content, index, out consumed, out ordinal))
                    {
                        if (useMarkdownBold)
                            result.Append("**");
                        result.Append(ordinal);
                        if (useMarkdownBold)
                            result.Append("**");
                        index += consumed;
                        atLineStart = false;
                        continue;
                    }

                    char character = content[index++];
                    result.Append(character);
                    atLineStart = character == '\n';
                }

                return result.ToString();
            }
            catch
            {
                return content;
            }
        }

        private static bool TryGetOrdinalEmoji(string content, int index, out int consumed, out int ordinal)
        {
            consumed = 1;
            ordinal = 0;

            if (index + 1 < content.Length && content[index] == '\ud83d' && content[index + 1] == '\udd1f')
            {
                consumed = 2;
                ordinal = 10;
                return true;
            }

            char character = content[index];

            if (character >= '\u2460' && character <= '\u2473')
            {
                ordinal = character - '\u245f';
                return true;
            }
            if (character >= '\u2776' && character <= '\u277f')
            {
                ordinal = character - '\u2775';
                return true;
            }
            if (character >= '\u2780' && character <= '\u2789')
            {
                ordinal = character - '\u277f';
                return true;
            }
            if (character >= '\u278a' && character <= '\u2793')
            {
                ordinal = character - '\u2789';
                return true;
            }
            if (character >= '\u3280' && character <= '\u3289')
            {
                ordinal = character - '\u327f';
                return true;
            }
            if (character >= '\u3220' && character <= '\u3229')
            {
                ordinal = character - '\u321f';
                return true;
            }

            if (character >= '0' && character <= '9' && index + 1 < content.Length)
            {
                int variationOffset = content[index + 1] == '\ufe0f' ? 1 : 0;
                int keycapOffset = index + 1 + variationOffset;
                if (keycapOffset < content.Length && content[keycapOffset] == '\u20e3')
                {
                    ordinal = character - '0';
                    consumed = keycapOffset + 1 - index;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 网页沙箱文件下载控件：识别 ![file:文件名](同源下载地址) 标记。
        /// 「下载」用系统浏览器下载，「保存」经 FileSavePicker 另存（与图片逻辑一致）。
        /// </summary>
        private FrameworkElement CreateGeneratedFileControl(string fileUrl, string fileName)
        {
            string absoluteUrl = ChatMediaUri.Download(ServerConfig.GetServerUrl(), fileUrl);
            if (absoluteUrl == null)
                return null;
            if (string.IsNullOrWhiteSpace(fileName))
                fileName = UiText.T("文件");

            var icon = Mdl2ThemeResources.Apply(new FontIcon
            {
                Glyph = "\uE8A5",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 20,
                Foreground = GetThemeBrush("SystemControlForegroundBaseMediumBrush", Colors.Gray),
                VerticalAlignment = VerticalAlignment.Center
            }, "Foreground", "SystemControlForegroundBaseMediumBrush");
            var nameText = new TextBlock
            {
                Text = fileName,
                FontSize = ChatFontSize,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 260,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 8, 0)
            };
            var downloadButton = new Button
            {
                Content = UiText.T("下载"),
                Tag = new GeneratedFileContext { Url = absoluteUrl, FileName = fileName },
                FontSize = 12,
                Height = 32,
                Padding = new Thickness(10, 0, 10, 0)
            };
            downloadButton.Click += GeneratedFileDownloadButton_Click;
            ToolTipService.SetToolTip(downloadButton, UiText.T("下载 ") + fileName + UiText.T(" 到设备"));

            var panel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 4, 0, 4)
            };
            panel.Children.Add(icon);
            panel.Children.Add(nameText);
            panel.Children.Add(downloadButton);
            return panel;
        }

        private sealed class GeneratedFileContext
        {
            public string Url { get; set; }
            public string FileName { get; set; }
        }

        private async void GeneratedFileDownloadButton_Click(object sender, RoutedEventArgs e)
        {
            var button = sender as Button;
            var context = button?.Tag as GeneratedFileContext;
            if (context == null)
                return;
            int generation = ServerConfig.AuthGeneration;

            string operation = UiText.T("下载文件");
            Windows.Storage.StorageFile cachedFile = null;
            try
            {
                button.IsEnabled = false;
                button.Content = UiText.T("正在下载...");
                operation = UiText.T("下载文件");
                var progress = new Progress<int>(percentage =>
                {
                    button.Content = UiText.T("正在下载 ") + percentage + "%";
                });
                cachedFile = await ChatService.Instance.DownloadFileToCacheAsync(context.Url, context.FileName, progress);
                if (_isNavigatedAway || generation != ServerConfig.AuthGeneration)
                    return;

                // 静默下载完成 → 弹出保存位置选择
                button.Content = UiText.T("选择位置...");
                string extension = GetFileSaveExtension(context.FileName);
                string baseName = GetFileBaseName(context.FileName);
                var picker = new FileSavePicker
                {
                    SuggestedStartLocation = PickerLocationId.Downloads,
                    SuggestedFileName = baseName
                };
                picker.FileTypeChoices.Add(UiText.T("文件"), new List<string> { extension });

                Windows.Storage.StorageFile target = await picker.PickSaveFileAsync();
                if (target != null && !_isNavigatedAway && generation == ServerConfig.AuthGeneration)
                {
                    operation = UiText.T("写入文件数据");
                    button.Content = UiText.T("正在保存...");
                    if (!cachedFile.IsEqual(target)) await cachedFile.CopyAndReplaceAsync(target);
                }
            }
            catch (Exception ex)
            {
                if (!_isNavigatedAway)
                {
                    var dialog = new ContentDialog
                    {
                        Title = UiText.T("下载失败"),
                        Content = operation + UiText.T("时发生错误: ") + ex.Message,
                        CloseButtonText = UiText.T("确定")
                    };
                    await dialog.ShowAsync();
                }
            }
            finally
            {
                try
                {
                    if (cachedFile != null)
                        await cachedFile.DeleteAsync(StorageDeleteOption.PermanentDelete);
                }
                catch
                {
                }
                button.IsEnabled = true;
                button.Content = UiText.T("下载");
            }
        }

        private static string GetFileSaveExtension(string fileName)
        {
            if (!string.IsNullOrWhiteSpace(fileName))
            {
                int dot = fileName.LastIndexOf('.');
                if (dot >= 0 && dot < fileName.Length - 1)
                {
                    string extension = fileName.Substring(dot).ToLowerInvariant();
                    string suffix = extension.TrimStart('.');
                    if (suffix.Length >= 1 && suffix.Length <= 5 && suffix.All(c => char.IsLetterOrDigit(c)))
                        return extension;
                }
            }
            return ".bin";
        }

        private static string GetFileBaseName(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
                return "RAI-file-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            int dot = fileName.LastIndexOf('.');
            string baseName = dot > 0 ? fileName.Substring(0, dot) : fileName;
            return string.IsNullOrWhiteSpace(baseName) ? "RAI-file-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") : baseName;
        }

        private FrameworkElement CreateGeneratedImageControl(string imageUrl, string description, bool loadSearchImages)
        {
            string absoluteImageUrl = GetChatImageUrl(imageUrl);
            if (absoluteImageUrl == null)
                return null;
            bool isExternalImage = GetGeneratedImageUrl(absoluteImageUrl) == null;

            var image = new Image
            {
                MaxWidth = 560,
                MaxHeight = 560,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Left,
                Visibility = Visibility.Collapsed
            };

            var imagePanel = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };
            var loadingRing = new ProgressRing
            {
                IsActive = false,
                Width = 24,
                Height = 24,
                Margin = new Thickness(0, 2, 0, 2)
            };
            var loadingText = new TextBlock
            {
                Text = UiText.T("正在加载图片"),
                FontSize = ChatFontSize,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0)
            };
            var loadingPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Visibility = Visibility.Collapsed
            };
            loadingPanel.Children.Add(loadingRing);
            loadingPanel.Children.Add(loadingText);
            imagePanel.Children.Add(loadingPanel);
            image.Margin = new Thickness(0, 4, 0, 0);
            imagePanel.Children.Add(image);

            var previewButton = new Button
            {
                Content = isExternalImage ? UiText.T("加载图片") : UiText.T("预览"),
                FontSize = 12,
                Height = 32,
                HorizontalAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(10, 0, 10, 0)
            };
            var saveButton = new Button
            {
                Content = UiText.T("保存"),
                Tag = absoluteImageUrl,
                FontSize = 12,
                Height = 32,
                Margin = new Thickness(6, 0, 0, 0),
                Padding = new Thickness(10, 0, 10, 0)
            };
            saveButton.Click += GeneratedImageSaveButton_Click;
            ToolTipService.SetToolTip(previewButton, string.IsNullOrWhiteSpace(description) ? UiText.T("预览图片") : description);
            ToolTipService.SetToolTip(saveButton, UiText.T("保存图片到设备"));

            var previewContext = new GeneratedImagePreviewContext
            {
                ImageUrl = absoluteImageUrl,
                IsExternalImage = isExternalImage,
                Image = image,
                LoadingPanel = loadingPanel,
                LoadingRing = loadingRing,
                LoadingText = loadingText,
                PreviewButton = previewButton,
                SessionId = _sessionId,
                Scope = ServerConfig.GetCacheScope(),
                RenderVersion = _messageRenderVersion
            };
            previewButton.Tag = previewContext;
            previewButton.Click += GeneratedImagePreviewButton_Click;

            var buttonPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            buttonPanel.Children.Add(previewButton);
            buttonPanel.Children.Add(saveButton);
            imagePanel.Children.Add(buttonPanel);

            if (isExternalImage && loadSearchImages)
            {
                bool started = false;
                imagePanel.Loaded += (sender, args) =>
                {
                    if (started) return;
                    started = true;
                    _ = LoadGeneratedImageAsync(previewContext);
                };
            }

            return imagePanel;
        }

        private void GeneratedImagePreviewButton_Click(object sender, RoutedEventArgs e)
        {
            var previewButton = sender as Button;
            var context = previewButton?.Tag as GeneratedImagePreviewContext;
            if (context == null)
                return;

            _ = LoadGeneratedImageAsync(context, retry: true);
        }

        private async Task<BitmapImage> LoadSearchImagePreviewAsync(string imageUrl, IProgress<int> progress)
        {
            var downloadedImage = await ChatService.Instance.GetSearchImageAsync(imageUrl, progress);
            try
            {
                using (IRandomAccessStream stream = await downloadedImage.File.OpenAsync(FileAccessMode.Read))
                {
                    var bitmap = new BitmapImage { DecodePixelWidth = 560 };
                    await bitmap.SetSourceAsync(stream);
                    return bitmap;
                }
            }
            catch
            {
                // A corrupt image must not trap explicit retries in the same disk entry.
                try { await downloadedImage.File.DeleteAsync(StorageDeleteOption.PermanentDelete); }
                catch { }
                throw;
            }
        }

        private async Task<BitmapImage> GetSearchImagePreviewAsync(string imageUrl, IProgress<int> progress, bool retry)
        {
            if (!_searchImagePreviews.TryGetValue(imageUrl, out SearchImagePreviewState state))
            {
                state = new SearchImagePreviewState();
                _searchImagePreviews[imageUrl] = state;
            }
            if (state.Bitmap != null && state.Bitmap.TryGetTarget(out BitmapImage bitmap)) return bitmap;
            if (state.Loading != null) return await state.Loading;
            // Rich streaming rebuilds its tree. A failed URL waits for an explicit retry.
            if (state.Failed && !retry) return null;

            state.Failed = false;
            var loading = LoadSearchImagePreviewAsync(imageUrl, progress);
            state.Loading = loading;
            try
            {
                bitmap = await loading;
                state.Bitmap = new WeakReference<BitmapImage>(bitmap);
                return bitmap;
            }
            catch
            {
                state.Failed = true;
                throw;
            }
            finally
            {
                if (ReferenceEquals(state.Loading, loading)) state.Loading = null;
            }
        }

        private async Task LoadGeneratedImageAsync(GeneratedImagePreviewContext context, bool retry = false)
        {
            if (context == null || context.IsLoading || context.IsLoaded) return;
            bool followBottom = ShouldFollowImageLoad(context);
            context.IsLoading = true;
            context.PreviewButton.Visibility = Visibility.Collapsed;
            context.LoadingPanel.Visibility = Visibility.Visible;
            context.LoadingRing.IsActive = true;
            context.LoadingText.Text = UiText.T("正在下载图片 0%");

            try
            {
                var progress = new Progress<int>(percentage =>
                {
                    context.LoadingText.Text = UiText.T("正在下载图片 ") + percentage + "%";
                });
                BitmapImage bitmap;
                if (context.IsExternalImage)
                {
                    bitmap = await GetSearchImagePreviewAsync(context.ImageUrl, progress, retry);
                    if (bitmap == null) throw new InvalidDataException("Image awaits manual retry.");
                }
                else
                {
                    var downloadedImage = await ChatService.Instance.GetGeneratedImageAsync(context.ImageUrl, progress);
                    using (IRandomAccessStream stream = await downloadedImage.File.OpenAsync(FileAccessMode.Read))
                    {
                        bitmap = new BitmapImage { DecodePixelWidth = 560 };
                        await bitmap.SetSourceAsync(stream);
                    }
                }
                double previousOffset = MessageScrollViewer.VerticalOffset;
                followBottom = followBottom && ShouldFollowImageLoad(context);
                context.Image.Source = bitmap;
                context.Image.Visibility = Visibility.Visible;
                context.IsLoaded = true;
                context.LoadingPanel.Visibility = Visibility.Collapsed;
                if (followBottom) ScrollAfterImageLoad(context, previousOffset);
            }
            catch
            {
                context.LoadingPanel.Visibility = Visibility.Collapsed;
                context.PreviewButton.Content = context.IsExternalImage ? UiText.T("重试加载") : UiText.T("重试预览");
                context.PreviewButton.Visibility = Visibility.Visible;
            }
            finally
            {
                context.IsLoading = false;
                context.LoadingRing.IsActive = false;
            }
        }

        private bool ShouldFollowImageLoad(GeneratedImagePreviewContext context)
        {
            return _followingConversation && !_chatFlowEnabled && IsCurrentPresentationRender(context.SessionId, context.RenderVersion, context.Scope) &&
                !ConversationSelection.IsSelecting &&
                MessageScrollViewer.ScrollableHeight - MessageScrollViewer.VerticalOffset <= 24;
        }

        private void ScrollAfterImageLoad(GeneratedImagePreviewContext context, double previousOffset)
        {
            try
            {
                _ = Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
                {
                    if (!IsCurrentPresentationRender(context.SessionId, context.RenderVersion, context.Scope) ||
                        ConversationSelection.IsSelecting || Math.Abs(MessageScrollViewer.VerticalOffset - previousOffset) > 1) return;
                    MessageScrollViewer.UpdateLayout();
                    if (_followingConversation && !_chatFlowEnabled && Math.Abs(MessageScrollViewer.VerticalOffset - previousOffset) <= 1)
                        MessageScrollViewer.ChangeView(null, MessageScrollViewer.ScrollableHeight, null, true);
                });
            }
            catch { }
        }

        private MenuFlyout CreateMessageContextMenu(ChatMessage message, bool isAssistant)
        {
            var context = new MessageActionContext { Message = message, IsAssistant = isAssistant };
            var menu = new MenuFlyout();
            AddMessageMenuItem(menu, UiText.T("复制消息"), context, CopyMessage_Click);
            AddMessageMenuItem(menu, UiText.Get("消息详情", "Message details", "訊息詳情"), context, MessageDetails_Click);
            if (DecisionDesktop && CanPinDecisionMessage)
                AddMessageMenuItem(menu, UiText.Get("固定消息", "Pin message", "固定訊息"), context, PinDecisionMessage_Click);
            var selectCopy = new MenuFlyoutItem { Text = UiText.T("选择消息复制") };
            selectCopy.Click += CopyConversationMenuItem_Click;
            menu.Items.Add(selectCopy);

            if (isAssistant)
            {
                AddMessageMenuItem(menu, UiText.T("重新生成"), context, RegenerateMessage_Click);
                AddMessageMenuItem(menu, UiText.T("引用消息"), context, QuoteMessage_Click);
                menu.Items.Add(new MenuFlyoutSeparator());
                AddMessageMenuItem(menu, UiText.T("良好回复"), context, GoodFeedback_Click);
                AddMessageMenuItem(menu, UiText.T("较差回复"), context, BadFeedback_Click);
            }
            else
            {
                AddMessageMenuItem(menu, UiText.T("重新编辑"), context, EditMessage_Click);
                AddMessageMenuItem(menu, UiText.T("引用消息"), context, QuoteMessage_Click);
            }

            menu.Items.Add(new MenuFlyoutSeparator());
            AddMessageMenuItem(menu, UiText.T("删除消息"), context, DeleteMessage_Click);
            UserActivityUi.TrackMenu(menu, this);
            return menu;
        }

        private MenuFlyout CreateSelectionContextMenu(ChatMessage message, bool isAssistant, TextBlock textBlock, TextBox textBox = null, RichTextBlock richTextBlock = null, MessageSelectionHost messageSelection = null)
        {
            var context = new SelectionActionContext
            {
                Message = message,
                IsAssistant = isAssistant,
                TextBlock = textBlock,
                TextBox = textBox,
                RichTextBlock = richTextBlock,
                MessageSelection = messageSelection
            };
            var menu = new MenuFlyout();
            AddSelectionMenuItem(menu, UiText.T("复制选择区域"), context, CopySelection_Click);
            AddSelectionMenuItem(menu, UiText.T("引用选择区域"), context, QuoteSelection_Click);
            if (!IsCustomApiConversation())
                AddSelectionMenuItem(menu, UiText.T("询问选择区域"), context, AskSelection_Click);
            UserActivityUi.TrackMenu(menu, this);
            return menu;
        }

        private static void AddMessageMenuItem(MenuFlyout menu, string text, MessageActionContext context, RoutedEventHandler handler)
        {
            menu.Items.Add(new MenuFlyoutItem
            {
                Text = text,
                Name = handler.GetMethodInfo().Name,
                Tag = context
            });
            ((MenuFlyoutItem)menu.Items[menu.Items.Count - 1]).Click += handler;
        }

        private static void AddSelectionMenuItem(MenuFlyout menu, string text, SelectionActionContext context, RoutedEventHandler handler)
        {
            menu.Items.Add(new MenuFlyoutItem
            {
                Text = text,
                Name = handler.GetMethodInfo().Name,
                Tag = context
            });
            ((MenuFlyoutItem)menu.Items[menu.Items.Count - 1]).Click += handler;
        }

        private static string GetSelectedText(SelectionActionContext context)
        {
            return context?.MessageSelection?.SelectedText ?? context?.RichTextBlock?.SelectedText ?? context?.TextBlock?.SelectedText ?? context?.TextBox?.SelectedText;
        }

        private static string GetSelectionContext(SelectionActionContext context, string selectedText)
        {
            string messageText = context?.Message?.Content ?? string.Empty;
            int selectionIndex = messageText.IndexOf(selectedText ?? string.Empty, StringComparison.Ordinal);
            if (selectionIndex < 0)
                return messageText.Length > 1200 ? messageText.Substring(0, 1200) : messageText;

            const int contextLimit = 1200;
            int start = Math.Max(0, selectionIndex - contextLimit / 2);
            int end = Math.Min(messageText.Length, selectionIndex + selectedText.Length + contextLimit / 2);
            if (end - start < contextLimit)
                start = Math.Max(0, end - contextLimit);
            return messageText.Substring(start, end - start);
        }

        private void CopySelection_Click(object sender, RoutedEventArgs e)
        {
            string selectedText = GetSelectedText((sender as MenuFlyoutItem)?.Tag as SelectionActionContext);
            if (string.IsNullOrEmpty(selectedText)) return;

            var dataPackage = new DataPackage();
            dataPackage.SetText(selectedText);
            Clipboard.SetContent(dataPackage);
        }

        private void QuoteSelection_Click(object sender, RoutedEventArgs e)
        {
            var context = (sender as MenuFlyoutItem)?.Tag as SelectionActionContext;
            string selectedText = GetSelectedText(context);
            if (string.IsNullOrEmpty(selectedText)) return;

            _quotedMessage = new ChatMessage
            {
                Role = context.IsAssistant ? "assistant" : "user",
                Content = selectedText
            };
            QuotedMessageLabel.Text = context.IsAssistant ? UiText.T("引用 AI 选区") : UiText.T("引用消息选区");
            QuotedMessageText.Text = GetMessagePreview(selectedText);
            QuotedMessagePreview.Visibility = Visibility.Visible;
            InputTextBox.Focus(FocusState.Programmatic);
        }

        private async void AskSelection_Click(object sender, RoutedEventArgs e)
        {
            var selectionContext = (sender as MenuFlyoutItem)?.Tag as SelectionActionContext;
            string selectedText = GetSelectedText(selectionContext);
            if (string.IsNullOrEmpty(selectedText)) return;

            if (Uses14393Compatibility)
            {
                var rootFrame = Window.Current.Content as Frame;
                if (rootFrame?.Content is MainPage mainPage && !string.IsNullOrWhiteSpace(_sessionId))
                {
                    mainPage.ShowExplanationPage(new ExplanationPageRequest
                    {
                        Session = new SessionInfo { Id = _sessionId, SessionKind = _sessionKind },
                        SelectedText = selectedText,
                        Context = GetSelectionContext(selectionContext, selectedText)
                    });
                }
                return;
            }

            try
            {
                bool dialogClosed = false;
                var answerPanel = new StackPanel();
                answerPanel.Children.Add(Mdl2ThemeResources.Apply(new TextBlock
                {
                    Text = UiText.T("正在询问..."),
                    FontSize = ChatFontSize,
                    Foreground = GetThemeBrush("SystemControlForegroundBaseMediumBrush", Colors.Gray),
                    Margin = new Thickness(0, 0, 0, 12)
                }, "Foreground", "SystemControlForegroundBaseMediumBrush"));
                var dialog = new ContentDialog
                {
                    Title = UiText.T("询问选区"),
                    Content = new ScrollViewer
                    {
                        Content = answerPanel,
                        MaxHeight = 480,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                    },
                    CloseButtonText = UiText.T("取消")
                };
                dialog.Closed += (s, args) => dialogClosed = true;
                var showTask = dialog.ShowAsync();
                var result = await ChatService.Instance.GetSelectionExplanationAsync(
                    selectedText,
                    GetSelectionContext(selectionContext, selectedText),
                    _sessionId);
                if (_isNavigatedAway || dialogClosed)
                    return;

                answerPanel.Children.Clear();
                if (result.Success)
                {
                    try
                    {
                        var renderedAnswer = MarkdownHelper.RenderMarkdown(
                            NormalizeAiOrdinalEmojis(result.Content, true),
                            ChatFontSize);
                        renderedAnswer.Margin = new Thickness(0, 0, 0, 12);
                        answerPanel.Children.Add(renderedAnswer);
                    }
                    catch
                    {
                        answerPanel.Children.Add(new TextBlock
                        {
                            Text = NormalizeAiOrdinalEmojis(result.Content, false),
                            TextWrapping = TextWrapping.Wrap,
                            FontSize = ChatFontSize,
                            Margin = new Thickness(0, 0, 0, 12)
                        });
                    }
                    dialog.CloseButtonText = UiText.T("关闭");
                }
                else
                {
                    answerPanel.Children.Add(Mdl2ThemeResources.Apply(new TextBlock
                    {
                        Text = result.Message,
                        TextWrapping = TextWrapping.Wrap,
                        FontSize = ChatFontSize,
                        Foreground = GetThemeBrush("SystemControlForegroundBaseHighBrush", Colors.White),
                        Margin = new Thickness(0, 0, 0, 12)
                    }, "Foreground", "SystemControlForegroundBaseHighBrush"));
                    dialog.CloseButtonText = UiText.T("关闭");
                }

                await showTask;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ChatPage] AskSelection: {ex.Message}");
            }
        }

        private void CopyMessage_Click(object sender, RoutedEventArgs e)
        {
            var context = (sender as MenuFlyoutItem)?.Tag as MessageActionContext;
            if (context?.Message == null) return;

            var dataPackage = new DataPackage();
            dataPackage.SetText(context.Message.Content ?? string.Empty);
            Clipboard.SetContent(dataPackage);
        }

        private void CopyConversationMenuItem_Click(object sender, RoutedEventArgs e)
        {
            CloseAttachMenu();
            CloseSkillSuggestions();
            ConversationSelection.ResetSelection();
            string text = ConversationSelection.CopyableText;
            if (string.IsNullOrEmpty(text))
                text = string.Join("\n\n", _messages.Where(message => message?.Role == "user" || message?.Role == "assistant")
                    .Select(message => message.Content ?? string.Empty));
            ConversationCopyTextBox.Text = text;
            ConversationCopyTextBox.FontSize = ChatFontSize;
            ConversationCopyOverlay.Visibility = Visibility.Visible;
            ConversationCopyTextBox.Focus(FocusState.Programmatic);
            ConversationCopyTextBox.Select(0, 0);
        }

        private void CloseConversationCopy_Click(object sender, RoutedEventArgs e)
        {
            ConversationCopyOverlay.Visibility = Visibility.Collapsed;
            ConversationCopyTextBox.Text = string.Empty;
        }

        private void QuoteMessage_Click(object sender, RoutedEventArgs e)
        {
            var context = (sender as MenuFlyoutItem)?.Tag as MessageActionContext;
            if (context?.Message == null) return;
            QuoteMessage(context.Message, context.IsAssistant);
        }

        private void QuoteMessage(ChatMessage message, bool assistant)
        {
            _quotedMessage = message;
            QuotedMessageLabel.Text = assistant ? UiText.T("引用 AI") : UiText.T("引用消息");
            QuotedMessageText.Text = GetMessagePreview(message.Content);
            QuotedMessagePreview.Visibility = Visibility.Visible;
            InputTextBox.Focus(FocusState.Programmatic);
        }

        private void ClearQuotedMessageButton_Click(object sender, RoutedEventArgs e)
        {
            ClearQuotedMessage();
        }

        private void ClearQuotedMessage()
        {
            _quotedMessage = null;
            QuotedMessagePreview.Visibility = Visibility.Collapsed;
            QuotedMessageText.Text = string.Empty;
        }

        private static string GetMessagePreview(string content)
        {
            string preview = Regex.Replace(content ?? string.Empty, @"\s+", " ").Trim();
            return preview.Length > 180 ? preview.Substring(0, 180) + "..." : preview;
        }

        private void EditMessage_Click(object sender, RoutedEventArgs e)
        {
            var context = (sender as MenuFlyoutItem)?.Tag as MessageActionContext;
            if (_isStreaming || _isSending || context?.Message == null) return;

            int messageIndex = _messages.IndexOf(context.Message);
            if (messageIndex < 0) return;

            _editingMessageIndex = messageIndex;
            InputTextBox.Text = context.Message.Content ?? string.Empty;
            ClearQuotedMessage();
            InputTextBox.Focus(FocusState.Programmatic);
        }

        private async void RegenerateMessage_Click(object sender, RoutedEventArgs e)
        {
            var context = (sender as MenuFlyoutItem)?.Tag as MessageActionContext;
            if (_isStreaming || _isSending || context?.Message == null) return;

            int messageIndex = _messages.IndexOf(context.Message);
            if (messageIndex <= 0) return;

            // 重新生成与重新编辑是不同操作：清掉可能遗留的编辑折叠待上报，避免错误关联
            _regenerationPendingMessageId = null;
            _regenerationPendingReplyId = null;
            _newAssistantMessageId = null;

            _messages.RemoveRange(messageIndex, _messages.Count - messageIndex);
            DisplaySessionMessages(_messages);
            await SaveCurrentMessagesAsync();

            try
            {
                await StartMessageStreamAsync();
            }
            catch
            {
                _isStreaming = false;
                SendButton.Content = "\uE724";
                InputTextBox.IsEnabled = true;
            }
        }

        private void GoodFeedback_Click(object sender, RoutedEventArgs e)
        {
            SetMessageFeedback((sender as MenuFlyoutItem)?.Tag as MessageActionContext, UiText.T("已标记为良好回复"));
        }

        private void BadFeedback_Click(object sender, RoutedEventArgs e)
        {
            SetMessageFeedback((sender as MenuFlyoutItem)?.Tag as MessageActionContext, UiText.T("已标记为较差回复"));
        }

        private void SetMessageFeedback(MessageActionContext context, string feedback)
        {
            if (context?.Message == null) return;

            _messageFeedback[context.Message] = feedback;
            DisplaySessionMessages(_messages);
        }

        private async void DeleteMessage_Click(object sender, RoutedEventArgs e)
        {
            var context = (sender as MenuFlyoutItem)?.Tag as MessageActionContext;
            if (_isStreaming || _isSending || context?.Message == null) return;

            var dialog = new ContentDialog
            {
                Title = UiText.T("删除消息"),
                Content = _isCustomLocalChat ? UiText.T("确定要删除这条消息吗？此操作不可撤销。") : UiText.T("确定要删除这条消息吗？此操作会同步删除服务器上的消息。"),
                PrimaryButtonText = UiText.T("删除"),
                CloseButtonText = UiText.T("取消")
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            int messageIndex = _messages.IndexOf(context.Message);
            if (messageIndex < 0) return;

            if (!string.IsNullOrEmpty(_sessionId) && !_isCustomLocalChat &&
                !(context.Message.Id ?? string.Empty).StartsWith("cx-interrupted-", StringComparison.Ordinal))
            {
                if (string.IsNullOrWhiteSpace(context.Message.Id))
                {
                    await ShowMessageDeleteErrorAsync(UiText.T("服务器未返回此消息的标识，无法安全同步删除。请刷新会话后重试。"));
                    return;
                }

                bool deleted = await ChatService.Instance.DeleteSessionMessageAsync(_sessionId, context.Message.Id);
                if (!deleted)
                {
                    await ShowMessageDeleteErrorAsync(UiText.T("服务器未能删除该消息。请检查网络后重试。"));
                    return;
                }
            }

            if (context.Message.Role == "user" && context.Message.IsInterrupted && messageIndex + 1 < _messages.Count &&
                _messages[messageIndex + 1].IsInterrupted && _messages[messageIndex + 1].Role == "assistant")
                _messages.RemoveAt(messageIndex + 1);
            _messages.RemoveAt(messageIndex);
            _messageFeedback.Remove(context.Message);
            if (ReferenceEquals(_quotedMessage, context.Message))
                ClearQuotedMessage();
            if (_editingMessageIndex == messageIndex)
                _editingMessageIndex = -1;
            else if (_editingMessageIndex > messageIndex)
                _editingMessageIndex--;
            if ((!string.IsNullOrEmpty(_regenerationPendingMessageId) &&
                 string.Equals(_regenerationPendingMessageId, context.Message.Id, StringComparison.Ordinal)) ||
                (!string.IsNullOrEmpty(_regenerationPendingReplyId) &&
                 string.Equals(_regenerationPendingReplyId, context.Message.Id, StringComparison.Ordinal)))
            {
                _regenerationPendingMessageId = null;
                _regenerationPendingReplyId = null;
            }

            DisplaySessionMessages(_messages);
            await SaveCurrentMessagesAsync();
            await RefreshDecisionPinsAsync();
        }

        private async System.Threading.Tasks.Task ShowMessageDeleteErrorAsync(string message)
        {
            var dialog = new ContentDialog
            {
                Title = UiText.T("删除消息失败"),
                Content = message,
                CloseButtonText = UiText.T("确定")
            };
            await dialog.ShowAsync();
        }

        private static string GetGeneratedImageUrl(string imageUrl)
        {
            string server = ServerConfig.GetServerUrl();
            Uri uri = ChatMediaUri.Web(server, imageUrl);
            return ChatMediaUri.IsPrivateImage(server, uri) ? uri.AbsoluteUri : null;
        }

        private static string GetChatImageUrl(string imageUrl)
        {
            return ChatMediaUri.Image(ServerConfig.GetServerUrl(), imageUrl)?.AbsoluteUri;
        }

        private async void GeneratedImageSaveButton_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is Button button) || !(button.Tag is string imageUrl))
                return;
            int generation = ServerConfig.AuthGeneration;

            string operation = UiText.T("下载图片");
            try
            {
                button.IsEnabled = false;
                button.Content = UiText.T("正在准备...");
                var image = GetGeneratedImageUrl(imageUrl) == null
                    ? await ChatService.Instance.GetSearchImageAsync(imageUrl)
                    : await ChatService.Instance.GetGeneratedImageAsync(imageUrl);
                if (image?.File == null)
                    throw new InvalidDataException(UiText.T("服务器没有返回图片数据。"));
                if (_isNavigatedAway || generation != ServerConfig.AuthGeneration) return;

                string extension = GetImageExtension(image.ContentType);
                operation = UiText.T("打开保存位置");
                var picker = new FileSavePicker
                {
                    SuggestedStartLocation = PickerLocationId.PicturesLibrary,
                    SuggestedFileName = "RAI-image-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"),
                    DefaultFileExtension = extension
                };
                picker.FileTypeChoices.Add(UiText.T("图片"), new List<string> { extension });

                StorageFile file = await picker.PickSaveFileAsync();
                if (file != null && !_isNavigatedAway && generation == ServerConfig.AuthGeneration)
                {
                    operation = UiText.T("写入图片数据");
                    using (IRandomAccessStream input = await image.File.OpenReadAsync())
                    using (IRandomAccessStream output = await file.OpenAsync(FileAccessMode.ReadWrite))
                    {
                        output.Size = 0;
                        await RandomAccessStream.CopyAsync(input, output);
                        await output.FlushAsync();
                    }
                }
            }
            catch (Exception ex)
            {
                if (!_isNavigatedAway)
                {
                    var dialog = new ContentDialog
                    {
                        Title = UiText.T("图片保存失败"),
                        Content = operation + UiText.T("时发生错误: ") + ex.Message,
                        CloseButtonText = UiText.T("确定")
                    };
                    await dialog.ShowAsync();
                }
            }
            finally
            {
                button.IsEnabled = true;
                button.Content = UiText.T("保存");
            }
        }

        private static string GetImageExtension(string contentType)
        {
            switch ((contentType ?? string.Empty).ToLowerInvariant())
            {
                case "image/jpeg": return ".jpg";
                case "image/gif": return ".gif";
                case "image/webp": return ".webp";
                case "image/bmp": return ".bmp";
                default: return ".png";
            }
        }

        private static Brush GetThemeBrush(string resourceKey, Color fallbackColor)
        {
            return Application.Current.Resources[resourceKey] as Brush ?? new SolidColorBrush(fallbackColor);
        }

        private void MessageScrollViewer_WheelChanged(object sender, PointerRoutedEventArgs args)
        {
            var point = args.GetCurrentPoint(MessageScrollViewer).Properties;
            if (!_chatFlowEnabled && MessageScrollViewer.VerticalOffset > 0 && !point.IsHorizontalMouseWheel && point.MouseWheelDelta > 0 &&
                (args.KeyModifiers & Windows.System.VirtualKeyModifiers.Control) == 0)
                PauseConversationFollow();
        }

        private void MessageScrollViewer_ViewChanging(object sender, ScrollViewerViewChangingEventArgs args)
        {
            if (_isNavigatedAway || _changingChatView || _chatFlowEnabled || args.NextView.ZoomFactor != 1) return;
            UpdateConversationFollow(MessageScrollViewer.VerticalOffset, args.NextView.VerticalOffset);
        }

        private void UpdateConversationFollow(double current, double next)
        {
            if (next < current && next < MessageScrollViewer.ScrollableHeight - 1) PauseConversationFollow();
            else if (next > current && next >= MessageScrollViewer.ScrollableHeight - 1)
            {
                _followingConversation = true;
                _chatNavigationTarget = null;
            }
        }

        private void PauseConversationFollow()
        {
            _followingConversation = false;
            CancelPendingConversationScroll();
        }

        private void CancelPendingConversationScroll()
        {
            _pendingScrollRequest = null;
            _revealChatFlowTurn = false;
        }

        private void ScrollToBottom(bool revealChatFlowTurn = false)
        {
            try
            {
                if (ConversationSelection.IsSelecting || (!_chatFlowEnabled && !_followingConversation)) return;
                if (revealChatFlowTurn) _chatNavigationTarget = null;
                if (_chatNavigationTarget != null) return;
                if (_chatFlowEnabled)
                {
                    _revealChatFlowTurn |= revealChatFlowTurn;
                    if (!_revealChatFlowTurn) return;
                }
                if (_pendingScrollRequest != null) return;
                var request = new object();
                _pendingScrollRequest = request;
                _ = Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
                {
                    if (!ReferenceEquals(_pendingScrollRequest, request)) return;
                    if (_isNavigatedAway)
                    {
                        CancelPendingConversationScroll();
                        return;
                    }

                    MessageScrollViewer.UpdateLayout();
                    _ = Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
                    {
                        if (!ReferenceEquals(_pendingScrollRequest, request)) return;
                        try
                        {
                            if (!_isNavigatedAway && _chatNavigationTarget == null && !ConversationSelection.IsSelecting)
                            {
                                MessageScrollViewer.UpdateLayout();
                                if (!ReferenceEquals(_pendingScrollRequest, request)) return;
                                if (_chatFlowEnabled)
                                {
                                    if (_revealChatFlowTurn && ConversationOverviewTurns.Children.LastOrDefault() is FrameworkElement card)
                                    {
                                        double top = card.TransformToVisual(ConversationSelection).TransformPoint(new Windows.Foundation.Point()).Y;
                                        MessageScrollViewer.ChangeView(null, Math.Max(0, top), null, true);
                                    }
                                }
                                else if (_followingConversation && MessageScrollViewer.ScrollableHeight - MessageScrollViewer.VerticalOffset > 1)
                                    MessageScrollViewer.ChangeView(null, MessageScrollViewer.ScrollableHeight, null, true);
                            }
                        }
                        finally
                        {
                            if (ReferenceEquals(_pendingScrollRequest, request)) CancelPendingConversationScroll();
                        }
                    });
                });
            }
            catch
            {
                CancelPendingConversationScroll();
            }
        }

        private static string ContextCompressionNotice(ChatEvent chatEvent, string policyDescription)
        {
            return chatEvent.TruncatedToolResults > 0
                ? UiText.Get("工具输出过长，发送给模型的内容已截取；任务将继续，已执行的操作不会自动重放。", "The tool output was too long and has been shortened for the model. The task will continue without automatically repeating completed operations.", "工具輸出過長，傳送給模型的內容已截取；任務將繼續，已執行的操作不會自動重放。")
                : UiText.Get("上下文已自动压缩，原始历史仍然保留。", "Context was compressed; original history is preserved.", "上下文已自動壓縮，原始歷史仍然保留。") + " " + policyDescription;
        }

        private void ChatService_OnEventReceived(Guid streamId, ChatEvent chatEvent)
        {
            if (_observedStreamOwner != null)
            {
                if (streamId == _observedStreamOwner._activeStreamId) ScheduleObservedTurnRefresh();
                return;
            }
            // 只按流 id 过滤：页面切走后（_isNavigatedAway）仍要继续累积内容，
            // 后台流结束时才能把已生成的部分落盘。各 UI 渲染分支自身带有 _isNavigatedAway 守卫。
            if (streamId != _activeStreamId || chatEvent == null || !IsOwnedChatScopeCurrent()) return;
            if (chatEvent.Type == "context_compressed")
            {
                _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => ShowRegenerationHint(ContextCompressionNotice(chatEvent, ContextPolicyDescription())));
                return;
            }
            if (chatEvent.Type == "user_interjection") return;
            if (chatEvent.Type == "tool_round")
            {
                lock (_streamContentLock) _toolActivities.MarkCompletedToolRound(_currentAiContent.Length);
                return;
            }
            if (ResearchProgressState.IsProgressEvent(chatEvent.Type))
            {
                lock (_streamContentLock) _researchProgress.Apply(new ResearchProgressUpdate {
                    Type = chatEvent.Type, StepId = chatEvent.StepId, Role = chatEvent.AgentRole, Status = chatEvent.Status,
                    Detail = chatEvent.Detail ?? chatEvent.Message, Content = chatEvent.Content ?? chatEvent.Delta ?? chatEvent.Text,
                    MasterModel = chatEvent.MasterModel, SelectedModels = chatEvent.SelectedModels, Round = chatEvent.Round,
                    DiscussionRounds = chatEvent.DiscussionRounds, Reset = chatEvent.Reset });
                ScheduleResearchRender(streamId);
                return; // Research drafts/progress are not the final assistant answer.
            }
            if (chatEvent.Type == "search_images" && chatEvent.Images != null)
            {
                lock (_streamContentLock)
                {
                    foreach (string imageUrl in chatEvent.Images)
                    {
                        if (Uri.TryCreate(imageUrl, UriKind.Absolute, out Uri uri) &&
                            (uri.Scheme == "http" || uri.Scheme == "https") &&
                            !_currentSearchImages.Contains(uri.AbsoluteUri))
                            _currentSearchImages.Add(uri.AbsoluteUri);
                    }
                }
            }

            // 服务端事件携带 message_id 时（通常为 done 事件）记录本次新回复 id，供 regeneration 回传
            if (!string.IsNullOrEmpty(chatEvent?.MessageId))
                _newAssistantMessageId = chatEvent.MessageId;
            if (!string.IsNullOrWhiteSpace(chatEvent.ActualModel)) _decisionTurnModel = chatEvent.ActualModel;
            else if (chatEvent.Type == "model_info" && !string.IsNullOrWhiteSpace(chatEvent.Model)) _decisionTurnModel = chatEvent.Model;

            bool isReasoningEvent = string.Equals(chatEvent.Type, "reasoning", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(chatEvent.Type, "thinking", StringComparison.OrdinalIgnoreCase);
            string reasoningContent = chatEvent.ReasoningContent;
            if (string.IsNullOrEmpty(reasoningContent))
                reasoningContent = chatEvent.Reasoning;
            if (string.IsNullOrEmpty(reasoningContent))
                reasoningContent = chatEvent.Thinking;
            string eventContent = !string.IsNullOrEmpty(chatEvent.Content)
                ? chatEvent.Content
                : !string.IsNullOrEmpty(chatEvent.Delta) ? chatEvent.Delta : chatEvent.Text;

            if (string.IsNullOrEmpty(reasoningContent) && isReasoningEvent)
                reasoningContent = eventContent;

            bool hasAnswerContent = !isReasoningEvent && !(chatEvent.Type ?? "").StartsWith("tool", StringComparison.OrdinalIgnoreCase) &&
                chatEvent.Type != "search_status" && chatEvent.Type != "sources" && !string.IsNullOrEmpty(eventContent);
            _activeTurnDiagnostics?.Received(!string.IsNullOrWhiteSpace(reasoningContent), hasAnswerContent && !string.IsNullOrWhiteSpace(eventContent));

            if (!string.IsNullOrEmpty(reasoningContent))
            {
                lock (_streamContentLock)
                {
                    _currentAiReasoning.Append(reasoningContent);
                }
                ScheduleStreamRender();
            }

            if (hasAnswerContent)
            {
                AppendStreamAnswerContent(eventContent);
                ScheduleStreamRender();
            }

            // Keep bounded tool records even while the page is away so the reply
            // can restore its execution UI from the durable message cache.
            ToolActivity activity = null;
            string activityDetail = null;
            int eventContentOffset;
            lock (_streamContentLock)
            {
                if (chatEvent.Type == "answer_start")
                    _toolActivities.MarkFinalAnswer(chatEvent.ContentOffset ?? ChatPresentationPolicy.VisibleContent(_currentAiContent.ToString()).Length);
                int contentOffset = eventContentOffset = chatEvent.ContentOffset ?? ChatPresentationPolicy.VisibleContent(_currentAiContent.ToString()).Length;
                if (chatEvent.Type == "search_status")
                    activity = _toolActivities.RecordSearch(chatEvent.Status, chatEvent.Query, chatEvent.ToolCallId,
                        chatEvent.Message ?? chatEvent.Detail, chatEvent.ResultCount, contentOffset);
                else if (chatEvent.Type == "sources") activity = _toolActivities.RecordSearchSources(chatEvent.Sources);
                else if (chatEvent.Type == "tool_status" || chatEvent.Type == "tool" || chatEvent.Type == "tool_pending_client")
                {
                    activity = _toolActivities.Record(chatEvent.Tool, chatEvent.ToolCallId,
                        chatEvent.Status ?? chatEvent.Type, chatEvent.Message ?? chatEvent.Detail,
                        ToolActivityState.Payload(chatEvent.Parameters, 8000), ToolActivityState.Payload(chatEvent.ToolResult, 12000), contentOffset);
                }
                if (activity != null) { _attachmentReplyPolicy.ObserveTool(); activityDetail = DescribeToolActivity(activity); }
            }

            // 页面已切走：只累积内容（供流结束后落盘），不再为 UI 事件排队任何 Dispatcher 任务，
            // 避免离屏页面持续占用 UI 线程造成切换卡顿
            if (_isNavigatedAway) return;

            if (chatEvent.Type == "title" && !string.IsNullOrEmpty(chatEvent.Title))
            {
                _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    if (_isNavigatedAway) return;
                    var mainFrame = Window.Current.Content as Frame;
                    if (mainFrame?.Content is MainPage mainPage)
                    {
                        mainPage.SetTopBarTitle(chatEvent.Title, _sessionKind);
                    }
                });
            }
            if (chatEvent.Type == "tool_status" && string.Equals(chatEvent.Tool, "generate_image", StringComparison.OrdinalIgnoreCase))
            {
                _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    if (_isNavigatedAway) return;
                    UpdateImageGenerationStatus(chatEvent.Status, chatEvent.Message);
                });
            }
            if (activity != null || chatEvent.Type == "stream_warning" || chatEvent.Type == "stream_retry")
            {
                _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    if (_isNavigatedAway || streamId != _activeStreamId || _streamActivityPanel == null) return;
                    string key = chatEvent.Type == "stream_retry" ? "retry" : (chatEvent.Type == "stream_warning" ? "warning" : activity?.Id);
                    if (key == null) return;
                    Tuple<TextBlock, TextBlock> row;
                    if (!_streamToolRows.TryGetValue(key, out row))
                    {
                        if (_streamToolRows.Count >= 64) return;
                        FlushStreamProgress(activity?.ContentOffset ?? eventContentOffset);
                        if (activity != null) row = AppendToolRow(_streamActivityPanel, ref _streamToolGroup, activity, _expandedStreamToolGroups);
                        else
                        {
                            _streamToolGroup = null;
                            _streamActivityPanel.Children.Add(CreateToolActivityCard(out row));
                        }
                        _streamToolRows.Add(key, row);
                    }
                    row.Item1.Text = chatEvent.Type == "stream_retry" ? UiText.T("正在自动重试") : (chatEvent.Type == "stream_warning" ? UiText.T("生成未完成") : UiText.T(ChatPresentationPolicy.ToolLabel(activity.Tool)) + " · " + UiText.T(ChatPresentationPolicy.ToolStatus(activity.Status)));
                    row.Item2.Text = activityDetail ?? chatEvent.Message ?? UiText.T("状态更新");
                    if (chatEvent.Type == "stream_retry" && _thinkingStatusText != null) _thinkingStatusText.Text = chatEvent.Message;

                });
            }
            if (chatEvent.Type == "tool")
            {
                string toolName = chatEvent.Tool ?? string.Empty;
                string toolStatus = chatEvent.Status ?? string.Empty;
                string toolDetail = chatEvent.Message ?? string.Empty;
                _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    if (_isNavigatedAway || _thinkingStatusText == null) return;
                    if (string.Equals(toolStatus, "calling", StringComparison.OrdinalIgnoreCase))
                    {
                        string statusText = UiText.T(ChatPresentationPolicy.ToolLabel(toolName)) + (string.IsNullOrEmpty(toolDetail) ? "..." : " " + toolDetail);
                        _thinkingStatusText.Text = statusText;
                        UpdateThinkingStatusCollapse(statusText);
                    }
                    else if (string.Equals(toolStatus, "result", StringComparison.OrdinalIgnoreCase))
                    {
                        _thinkingStatusText.Text = UiText.T(ChatPresentationPolicy.ToolLabel(toolName)) + " - " + UiText.T("已完成");
                        UpdateThinkingStatusCollapse(_thinkingStatusText.Text);
                    }
                    else if (string.Equals(toolStatus, "error", StringComparison.OrdinalIgnoreCase))
                    {
                        _thinkingStatusText.Text = UiText.T(ChatPresentationPolicy.ToolLabel(toolName)) + " - " + UiText.T("未完成");
                        UpdateThinkingStatusCollapse(_thinkingStatusText.Text);
                    }
                });
            }
        }

        /// <summary>状态文本过长时显示「展开/收起」折叠按钮。</summary>
        private void UpdateThinkingStatusCollapse(string text)
        {
            if (_thinkingStatusToggle == null)
                return;
            bool isLong = !string.IsNullOrEmpty(text) && text.Length > 100;
            _thinkingStatusToggle.Visibility = isLong ? Visibility.Visible : Visibility.Collapsed;
            if (!isLong)
            {
                _thinkingStatusExpanded = false;
                _thinkingStatusText.MaxLines = 2;
                _thinkingStatusToggle.Content = UiText.T("展开");
            }
        }

        private async void ScheduleResearchRender(Guid streamId)
        {
            ResearchProgressState state;
            lock (_streamContentLock)
            {
                if (_researchRenderPending || _isNavigatedAway) return;
                _researchRenderPending = true; state = _researchProgress;
            }
            try
            {
                await Task.Delay(100);
                await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => {
                    if (state != _researchProgress || streamId != _activeStreamId) return;
                    lock (_streamContentLock) _researchRenderPending = false;
                    RenderResearchProgress();
                });
            }
            catch { lock (_streamContentLock) if (state == _researchProgress) _researchRenderPending = false; }
        }

        private void RenderResearchProgress()
        {
            if (_isNavigatedAway || _streamActivityPanel == null) return;
            lock (_streamContentLock)
            {
                if (!_researchProgress.HasData) return;
                if (_researchProgressCard == null)
                {
                    _researchProgressCard = new ResearchProgressCard();
                    _streamActivityPanel.Children.Insert(0, _researchProgressCard.Root);
                }
                _researchProgressCard.Render(_researchProgress.Summary, _researchProgress.Snapshot());
            }
        }

        private async void ScheduleStreamRender()
        {
            Guid streamId;
            lock (_streamContentLock)
            {
                if (_isNavigatedAway || _isStreamRenderPending) return;
                _isStreamRenderPending = true;
                streamId = _activeStreamId;
            }
            try
            {
                await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
                {
                    try
                    {
                        do
                        {
                            if (_isNavigatedAway || !_isStreaming || streamId != _activeStreamId) return;
                            bool pendingReveal = RenderStreamContent();
                            // Second check only matters when content arrived while the render ran (its own
                            // schedule call was swallowed by the in-flight guard); it is skipped while typing.
                            // A deferred rich swap (_richStreamRenderDirty) must still run before the loop ends.
                            if (!pendingReveal && !HasPendingStreamReveal() && !_richStreamRenderDirty) break;
                            await Task.Delay(20);
                        } while (true);
                    }
                    finally
                    {
                        // An old queued renderer must not clear the new turn's render guard.
                        if (streamId == _activeStreamId)
                        {
                            lock (_streamContentLock) _isStreamRenderPending = false;
                            if (!_isNavigatedAway && _isStreaming && (_richStreamRenderDirty || HasPendingStreamReveal())) ScheduleStreamRender();
                        }
                    }
                });
            }
            catch (Exception ex)
            {
                // A rejected dispatcher operation never enters the callback's finally.
                // Never release a guard now owned by another turn.
                lock (_streamContentLock)
                {
                    if (streamId == _activeStreamId)
                        _isStreamRenderPending = false;
                }
                System.Diagnostics.Debug.WriteLine("[ChatPage] Stream dispatch unavailable: " + ex.GetType().Name);
            }
        }

        private void AppendStreamAnswerContent(string content)
        {
            lock (_streamContentLock)
            {
                if (_attachmentReplyPolicy.Append(_currentAiContent, content, _toolActivities.HasActivities)) _streamAnswerReplaced = true;
                _toolActivities.ObserveContent(_currentAiContent.ToString());
            }
        }

        private bool HasPendingStreamReveal()
        {
            lock (_streamContentLock)
            {
                return _streamTextReveal.HasPending(ChatPresentationPolicy.StreamingText(_currentAiContent.ToString(), UiText.T("\n（问题选项将在生成结束后显示）\n")));
            }
        }

        private bool TryBeginRichStreamRender(long timestamp)
        {
            long interval = System.Diagnostics.Stopwatch.Frequency * RichStreamRenderMinIntervalMs / 1000;
            if (_lastRichStreamRenderTimestamp != 0 && timestamp - _lastRichStreamRenderTimestamp < interval)
                return false;
            _lastRichStreamRenderTimestamp = timestamp;
            return true;
        }

        private bool RenderStreamContent(bool forceRichRender = false)
        {
            if (_isNavigatedAway)
                return false;

            string content;
            string reasoning;
            lock (_streamContentLock)
            {
                if (_streamAnswerReplaced)
                {
                    // Reset the UI-owned reveal cursor on the UI thread. A tool can
                    // replace image analysis with an answer of the very same length.
                    _streamTextReveal.Reset();
                    _lastRenderedContentLength = 0;
                    _richStreamRenderDirty = true;
                    _streamAnswerReplaced = false;
                }
                content = _currentAiContent.ToString();
                reasoning = _currentAiReasoning.ToString();
            }
            if (_customStreamDraft != null && !_isTemporaryChat && !string.IsNullOrEmpty(_sessionId)
                && _finalizingStreamId == Guid.Empty && _customDraftSync.IsCompleted && (DateTime.UtcNow - _customDraftSyncedAt).TotalSeconds >= 2)
            {
                _customDraftSyncedAt = DateTime.UtcNow;
                _customStreamDraft.Content = content;
                _customStreamDraft.ReasoningContent = reasoning;
                _customStreamDraft.IsInterrupted = true;
                _customDraftSync = SyncCustomStreamDraftAsync();
            }

            if (string.IsNullOrEmpty(content) && string.IsNullOrEmpty(reasoning)) return false;
            CompleteActivityEntrance(_currentAiContainer);
            // Project the growing buffer once per tick. The old path rebuilt this full-string
            // projection up to three times per 20 ms tick (question-block scan + copy each time).
            string projectedContent = ChatPresentationPolicy.StreamingText(content, UiText.T("\n（问题选项将在生成结束后显示）\n"));
            BeginFinalAnswer(projectedContent);
            string projectedReasoning = ChatPresentationPolicy.StreamingText(reasoning, UiText.T("\n（问题选项将在生成结束后显示）\n"));
            if (!_richStreamRenderDirty && !_streamTextReveal.HasPending(projectedContent) && content.Length == _lastRenderedContentLength &&
                _currentReasoningTextBlock != null &&
                _currentReasoningTextBlock.Text == projectedReasoning) return false;

            _lastRenderedContentLength = content.Length;
            content = _streamTextReveal.Advance(projectedContent);
            content = content.Substring(Math.Min(_streamExecutionStart, content.Length));

            var parentBorder = _currentAiContainer?.Children.Count > 0
                ? _currentAiContainer.Children[0] as Border
                : null;
            if (parentBorder != null && !string.IsNullOrEmpty(reasoning) && _currentReasoningTextBlock == null)
            {
                if (parentBorder.Child is StackPanel contentPanel)
                    contentPanel.Children.Insert(0, CreateReasoningSection(reasoning, streaming: true));
            }

            if (_currentReasoningTextBlock != null && _currentReasoningTextBlock.Text != projectedReasoning)
                _currentReasoningTextBlock.Text = projectedReasoning;
            if (!string.IsNullOrWhiteSpace(projectedReasoning) && _currentReasoningTextBlock?.Visibility == Visibility.Visible && Window.Current.CoreWindow.Visible)
                _activeTurnDiagnostics?.Visible(true);

            if (_thinkingRing != null && _currentStreamContent == null && parentBorder != null && !string.IsNullOrEmpty(content))
            {
                _thinkingStatusText.Text = UiText.T("生成回答");
                if (parentBorder.Child is StackPanel contentPanel)
                {
                    _currentStreamContent = RenderAiMessageContent(content, IsCustomApiConversation(), false, isStreaming: true);
                    EnableStreamSelection(_currentStreamContent, content);
                    TryBeginRichStreamRender(System.Diagnostics.Stopwatch.GetTimestamp());
                    _currentStreamContent.Margin = new Thickness(0, 8, 0, 0);
                    contentPanel.Children.Add(_currentStreamContent);
                    if (!string.IsNullOrWhiteSpace(content) && Window.Current.CoreWindow.Visible) _activeTurnDiagnostics?.Visible(false);
                }
            }
            else if (_currentStreamContent != null && parentBorder?.Child is StackPanel contentPanel)
            {
                // Official and custom endpoints share the same live Markdown renderer.
                // Bound rich-tree work without losing a throttled final delta.
                if (!forceRichRender && !TryBeginRichStreamRender(System.Diagnostics.Stopwatch.GetTimestamp()))
                {
                    _richStreamRenderDirty = true;
                    return _streamTextReveal.HasPending(projectedContent);
                }
                _richStreamRenderDirty = false;
                int contentIndex = contentPanel.Children.IndexOf(_currentStreamContent);
                if (contentIndex >= 0)
                {
                    var renderedContent = RenderAiMessageContent(content, IsCustomApiConversation(), false, isStreaming: true);
                    EnableStreamSelection(renderedContent, content);
                    renderedContent.Margin = _currentStreamContent.Margin;
                    // Retain the exact copy range before replacing its native text owners.
                    ConversationSelection.RetainSelection(_currentStreamContent);
                    contentPanel.Children.RemoveAt(contentIndex);
                    contentPanel.Children.Insert(contentIndex, renderedContent);
                    _currentStreamContent = renderedContent;
                    if (!string.IsNullOrWhiteSpace(content) && Window.Current.CoreWindow.Visible) _activeTurnDiagnostics?.Visible(false);
                }
            }
            ScrollToBottom();
            return _streamTextReveal.HasPending(projectedContent);
        }

        private void EnableStreamSelection(FrameworkElement content, string text)
        {
            _streamSelectionMessage = _streamSelectionMessage ?? new ChatMessage { Role = "assistant" };
            _streamSelectionMessage.Content = text;
            content.Tag = MessageSelectionHost.ContentTag;
            EnableSelectionActions(content, _streamSelectionMessage, true);
        }

        private void UpdateImageGenerationStatus(string status, string message)
        {
            string displayMessage = string.IsNullOrWhiteSpace(message) ? UiText.T("正在生成图片中...") : message;
            bool isRunning = !string.Equals(status, "complete", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(status, "rejected", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(status, "cancelled", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(status, "failed", StringComparison.OrdinalIgnoreCase);

            if (_thinkingStatusText != null)
            {
                _thinkingStatusText.Text = displayMessage;
                if (_thinkingRing != null)
                    _thinkingRing.IsActive = isRunning;
                return;
            }

            if (_currentAiContainer == null) return;
            if (_imageGenerationStatusBubble == null)
            {
                _imageGenerationRing = new ProgressRing
                {
                    IsActive = isRunning,
                    Width = 24,
                    Height = 24,
                    Margin = new Thickness(0, 2, 0, 2)
                };
                _imageGenerationStatusText = new TextBlock
                {
                    FontSize = ChatFontSize,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 0, 0)
                };
                var panel = new StackPanel { Orientation = Orientation.Horizontal };
                panel.Children.Add(_imageGenerationRing);
                panel.Children.Add(_imageGenerationStatusText);
                _imageGenerationStatusBubble = Mdl2ThemeResources.Apply(new Border
                {
                    Background = GetThemeBrush("SystemControlBackgroundBaseLowBrush", Color.FromArgb(255, 32, 32, 32)),
                    CornerRadius = new CornerRadius(0),
                    Padding = new Thickness(12, 8, 12, 8),
                    Margin = new Thickness(0, 4, 0, 0),
                    Child = panel
                }, "Background", "SystemControlBackgroundBaseLowBrush");
                _currentAiContainer.Children.Add(_imageGenerationStatusBubble);
            }

            _imageGenerationRing.IsActive = isRunning;
            _imageGenerationStatusText.Text = displayMessage;
            ScrollToBottom();
        }

        /// <summary>
        /// 页面已切走时流结束：把已生成的内容作为一条助手回复写回会话存储，
        /// 用户返回该会话时仍能看到这条回复（而不是内容凭空消失）。只落盘，不触碰 UI。
        /// </summary>
        private async System.Threading.Tasks.Task PersistBackgroundReplyAsync(string content, string reasoning)
        {
            if (string.IsNullOrEmpty(_sessionId) || !IsOwnedChatScopeCurrent())
                return;

            try
            {
                bool interrupted = _messages.LastOrDefault(m => m?.Role == "user")?.IsInterrupted == true;
                if (!string.IsNullOrEmpty(content) || (interrupted && (!string.IsNullOrEmpty(reasoning) || CaptureToolActivities() != null)))
                {
                    var reply = _customStreamDraft ?? new ChatMessage();
                    reply.Role = "assistant";
                    reply.Id = interrupted ? "cx-interrupted-" + Guid.NewGuid().ToString("N") : _newAssistantMessageId;
                    reply.IsInterrupted = interrupted;
                    reply.Content = content;
                    reply.ReasoningContent = reasoning;
                    reply.ProcessTrace = CaptureToolActivities();
                    ApplyDecisionTurnMetadata(reply);
                    _messages.Add(reply);
                }
                TrimMessagesForMobile();

                await SaveCurrentMessagesAsync();
            }
            catch
            {
            }
        }

        /// <summary>
        /// 本页面不是该流的发起者，但该流属于当前正在查看的会话：
        /// 说明后台生成刚结束，稍后重新加载会话消息即可看到完整回复。
        /// </summary>
        private void RefreshSessionAfterBackgroundStream(Guid streamId)
        {
            try
            {
                string sessionId = _sessionId;
                if (string.IsNullOrEmpty(sessionId) || _isNavigatedAway)
                    return;
                if (!string.Equals(ChatService.Instance.GetStreamSessionId(streamId), sessionId, StringComparison.Ordinal))
                    return;

                _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
                {
                    // 发起方（被切走的那个页面实例）在同一个完成事件里异步落盘，晚一点再读缓存
                    await System.Threading.Tasks.Task.Delay(400);
                    if (_isStreaming || _isNavigatedAway || !string.Equals(sessionId, _sessionId, StringComparison.Ordinal))
                        return;
                    await LoadSessionMessagesAsync(preserveScrollPosition: true);
                });
            }
            catch
            {
            }
        }

        private string AddSearchedImagesWhenMissing(string content)
        {
            if (!_showSearchImagesForCurrentRequest)
                return content;

            List<string> images;
            lock (_streamContentLock) images = _currentSearchImages.Take(3).ToList();
            if (images.Count == 0) return content;
            if (MarkdownImageRegex.IsMatch(content ?? string.Empty))
                return content;

            // The model normally chooses image placement. This covers a tool result that it ignores.
            bool refused = Regex.IsMatch(content ?? string.Empty,
                @"(无法|不能|没有).{0,40}(图片|照片)|(图片|照片).{0,40}(无法|不能)");
            var answer = new StringBuilder(refused ? UiText.T("找到这些网络图片：") : (content ?? string.Empty).TrimEnd() + UiText.T("\n\n相关网络图片："));
            for (int i = 0; i < images.Count; i++)
                answer.Append(UiText.T("\n\n![网络图片")).Append(i + 1).Append("](").Append(images[i]).Append(')');
            return answer.ToString();
        }

        private void ChatService_OnStreamCompleted(Guid streamId, bool completed)
        {
            if (streamId == _activeStreamId) UserActivityLog.Record("stream", "completion_received", ActivitySessionId, "ChatPage",
                stage: completed ? "completed" : "interrupted", metrics: new Dictionary<string,long> {
                    ["uiStreaming"] = _isStreaming ? 1 : 0, ["uiSending"] = _isSending ? 1 : 0,
                    ["contentChars"] = _currentAiContent?.Length ?? 0, ["reasoningChars"] = _currentAiReasoning?.Length ?? 0
                });
            if (_observedStreamOwner != null)
            {
                if (streamId == _activeStreamId || ChatService.Instance.GetStreamSessionId(streamId) == _sessionId)
                {
                    ChatPage owner = _observedStreamOwner;
                    _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () => await FinishObservingTurnAsync(owner));
                }
                return;
            }
            // 不是本实例发起的流（生成中被切走、由另一个页面实例继续跑完）：若该流属于当前会话，
            // 说明后台回复已结束，刷新消息列表即可看到完整回复。
            if (!_isStreaming)
            {
                RefreshSessionAfterBackgroundStream(streamId);
                return;
            }

            if (streamId != _activeStreamId) return;

            _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
            {
                if (!_isStreaming || streamId != _activeStreamId || _finalizingStreamId == streamId) return;
                _finalizingStreamId = streamId;
                try
                {
                if (!IsOwnedChatScopeCurrent())
                {
                    _isStreaming = false;
                    _activeStreamId = Guid.Empty;
                    ChatService.Instance.OnStreamCompleted -= ChatService_OnStreamCompleted;
                    ChatService.Instance.OnEventReceived -= ChatService_OnEventReceived;
                    ChatService.Instance.OnClientArtifactCreated -= ChatService_OnClientArtifactCreated;
                    ChatService.Instance.OnToolHistoryMessage -= ChatService_OnToolHistoryMessage;
                    ChatService.Instance.OnSettingChanged -= ChatService_OnSettingChanged;
                    ChatService.Instance.OnToolAsk -= ChatService_OnToolAsk;
                    ClearStreamState(false);
                    return;
                }

                if (completed && (_isNavigatedAway || !Window.Current.CoreWindow.Visible))
                {
                    if (Window.Current.Content is Frame rootFrame && rootFrame.Content is MainPage mainPage)
                        mainPage.NotifyUnviewedAiReply(_sessionId);
                    else
                        ReplyNotificationService.NotifyUnviewedReply(_sessionId);
                }

                RenderStreamContent();
                // Keep revealing already received text before replacing the bubble with final Markdown.
                // Do not add a typing delay to errors, hidden pages or a different turn.
                while (completed && !_isNavigatedAway && Window.Current.CoreWindow.Visible && HasPendingStreamReveal())
                {
                    await Task.Delay(20);
                    if (!_isStreaming || streamId != _activeStreamId || !IsOwnedChatScopeCurrent()) return;
                    RenderStreamContent();
                }
                // Reveal can be caught up while the last rich-tree swap is throttled.
                // Flush once without adding a completion delay (also on cancellation).
                if (_richStreamRenderDirty)
                    RenderStreamContent(forceRichRender: true);
                ResearchProgressRecord researchRecord;
                lock (_streamContentLock)
                {
                    _researchProgress.Finish(completed);
                    researchRecord = _researchProgress.Capture();
                }
                if (researchRecord != null)
                {
                    // Even an interrupted/no-answer stream belongs to the user turn, not model context.
                    var originatingTurn = _messages.LastOrDefault(m => m?.Role == "user");
                    if (originatingTurn != null) originatingTurn.ResearchProgress = researchRecord;
                }
                RenderResearchProgress();

                string aiContent;
                string aiReasoning;
                await _customDraftSync;
                lock (_streamContentLock)
                {
                    aiContent = ChatPresentationPolicy.VisibleContent(_currentAiContent.ToString());
                    aiReasoning = _currentAiReasoning.ToString();
                    if (!string.IsNullOrWhiteSpace(_streamError)) completed = false;
                    if (completed && string.IsNullOrWhiteSpace(aiContent))
                    {
                        completed = false;
                        _streamError = UiText.T("模型未返回有效回复，请重试。");
                    }
                    bool wasStopped = !completed && string.IsNullOrWhiteSpace(_streamError);
                    if (wasStopped) _streamError = UiText.T("已停止");
                    _toolActivities.Finish(completed ? "unrecorded" : wasStopped ? "cancelled" : "interrupted");
                }
                if (completed)
                    aiContent = AddSearchedImagesWhenMissing(aiContent);

                if (!completed)
                {
                    CompleteToolPermission(ToolPermissionDecision.Ignored);
                    var interruptedTurn = _messages.LastOrDefault(m => m?.Role == "user");
                    if (interruptedTurn != null)
                    {
                        interruptedTurn.IsInterrupted = true;
                        if (string.IsNullOrEmpty(interruptedTurn.Id)) interruptedTurn.Id = "cx-interrupted-" + Guid.NewGuid().ToString("N");
                    }
                    _regenerationPendingMessageId = null;
                    _regenerationPendingReplyId = null;
                    _newAssistantMessageId = null;
                }

                List<string> delivered;
                lock (_streamContentLock)
                {
                    delivered = _sessionArtifacts.ToList();
                    _sessionArtifacts.Clear();
                }
                if (delivered.Count > 0)
                {
                    string key = !string.IsNullOrWhiteSpace(_newAssistantMessageId) ? "id:" + _newAssistantMessageId : aiContent ?? string.Empty;
                    await SaveSessionArtifactBatchAsync(_sessionId, key, delivered);
                    if (!IsOwnedChatScopeCurrent()) return;
                    InvalidateDecorationCache(_sessionId);
                    _artifactFilesByContent[key] = delivered;
                    string cacheKey = _sessionId ?? string.Empty;
                    _artifactDecorationCache[cacheKey] = Tuple.Create(_artifactFilesByContent, _legacyArtifactFileIds);
                    _settingChangeDecorationCache[cacheKey] = _settingChangesByContent;
                    _decorationCacheOrder.AddLast(cacheKey);
                }

                if (_isNavigatedAway)
                {
                    _isStreaming = false;
                    _activeStreamId = Guid.Empty;
                    ChatService.Instance.OnStreamCompleted -= ChatService_OnStreamCompleted;
                    ChatService.Instance.OnEventReceived -= ChatService_OnEventReceived;
                    ChatService.Instance.OnClientArtifactCreated -= ChatService_OnClientArtifactCreated;
                    ChatService.Instance.OnToolHistoryMessage -= ChatService_OnToolHistoryMessage;
                    ChatService.Instance.OnSettingChanged -= ChatService_OnSettingChanged;
                    ChatService.Instance.OnToolAsk -= ChatService_OnToolAsk;
                    // 复位流式渲染状态（含桌宠动画复位）并清空累积缓冲；内容已取到局部变量，不影响落盘
                    // Capture tool details before clearing the owning stream's presentation state.
                    await PersistBackgroundReplyAsync(aiContent, aiReasoning);
                    ClearStreamState(false);
                    try
                    {
                        SetCurrentChatRefreshEnabled(true);
                    }
                    catch
                    {
                    }
                    // 新回复已生成：即使已离开页面也照常上报服务端折叠标记
                    if (completed && !string.IsNullOrEmpty(aiContent))
                        _ = MarkRegeneratedPairIfPendingAsync(aiContent);
                    return;
                }

                // A queued live scroll must not run against the finalized reply.
                CancelPendingConversationScroll();
                if (_currentAiContainer != null && _currentAiContainer.Parent != null)
                {
                    ConversationSelection.RetainSelection(_currentAiContainer);
                    RemoveConversationRow(_currentAiContainer);
                }

                bool reloadMessagesFromServer = completed && string.IsNullOrEmpty(aiContent) && !string.IsNullOrEmpty(_sessionId);
                if (_streamActivityPanel?.Parent != null) RemoveConversationRow(_streamActivityPanel);

                // Reasoning without a final answer is transient stream state,
                // not an assistant message and must not enter the next request.
                if (!string.IsNullOrEmpty(aiContent) || (!completed && (!string.IsNullOrEmpty(aiReasoning) || CaptureToolActivities() != null)))
                {
                    var assistantMessage = _customStreamDraft ?? new ChatMessage();
                    assistantMessage.Role = "assistant";
                    assistantMessage.Id = completed ? _newAssistantMessageId : "cx-interrupted-" + Guid.NewGuid().ToString("N");
                    assistantMessage.IsInterrupted = !completed;
                    assistantMessage.Content = aiContent;
                    assistantMessage.ReasoningContent = aiReasoning;
                    assistantMessage.ProcessTrace = CaptureToolActivities();
                    RememberExpandedToolGroups(assistantMessage);
                    ApplyDecisionTurnMetadata(assistantMessage);
                    _messages.Add(assistantMessage);
                    TrimMessagesForMobile();

                    TrackDecisionVisuals(assistantMessage);
                    LayoutDecisionWorkspace();
                    if (ShouldRefreshMessageDisplay())
                        DisplaySessionMessages(_messages, preserveScrollPosition: true);
                    else
                    {
                        RenderSavedToolActivities(assistantMessage);
                        AddRenderedAiMessageToUI(assistantMessage);
                    }
                }
                if (!completed || !string.IsNullOrEmpty(aiContent) || researchRecord != null)
                {
                    try { await SaveCurrentMessagesAsync(); }
                    catch
                    {
                        ShowModeSwitchHint(UiText.T("本轮内容仍保留在页面中，本机保存或服务器同步失败。请检查网络和存储后重试。"));
                    }
                }

                lock (_streamContentLock)
                {
                    _currentAiContent.Clear();
                    _currentAiReasoning.Clear();
                }
                _currentAiContainer = null;
                _currentStreamContent = null;
                _currentReasoningToggle = null;
                _currentReasoningTextBlock = null;
                _currentReasoningArrow = null;
                _thinkingRing = null;
                _thinkingStatusText = null;
                _thinkingStatusToggle = null;
                _imageGenerationStatusBubble = null;
                _imageGenerationRing = null;
                _imageGenerationStatusText = null;
                _lastRenderedContentLength = 0;
                _streamTextReveal.Reset();
                _richStreamRenderDirty = false;
                _lastRichStreamRenderTimestamp = 0;
                _isStreamRenderPending = false;
                _isStreaming = false;
                _activeStreamId = Guid.Empty;
                SendButton.Content = "\uE724";
                InputTextBox.IsEnabled = true;
                SetCurrentChatRefreshEnabled(true);
                InputTextBox.Focus(FocusState.Programmatic);

                CompleteToolPermission(ToolPermissionDecision.Ignored);

                if (delivered.Count > 0 && string.IsNullOrWhiteSpace(aiContent) && string.IsNullOrWhiteSpace(_newAssistantMessageId))
                    _ = AddArtifactLinksAsync(delivered, scrollToBottom: false);

                // 设置修改：持久化 + 在本次回复下方渲染「撤销更改」按钮
                if (_sessionSettingChanges.Count > 0)
                {
                    List<PersistedSettingChange> changes = await LoadSettingChangesAsync();
                    foreach (SettingChange change in _sessionSettingChanges)
                    {
                        changes.Add(new PersistedSettingChange { Content = aiContent ?? string.Empty, Name = change.Name, Old = change.OldValue });
                    }
                    await SaveSettingChangesAsync(_sessionId ?? string.Empty, changes);
                    InvalidateDecorationCache(_sessionId ?? string.Empty);
                    if (!_isNavigatedAway)
                    {
                        foreach (SettingChange change in _sessionSettingChanges)
                            _ = AddSettingUndoButtonAsync(_lastReplyWrapper, change.Name, change.OldValue);
                    }
                    _sessionSettingChanges.Clear();
                }

                if (completed && !_isCustomLocalChat && (reloadMessagesFromServer || (IsMobileDevice && !_isTemporaryChat && !string.IsNullOrEmpty(_sessionId))))
                    _ = ReloadSessionMessagesAfterStreamAsync(_sessionId);

                // 重新编辑后新回复已生成：上报服务端 regeneration，把旧的「用户消息+回复」标记折叠。
                // 标记失败仅提示，不影响对话继续。
                if (completed && !string.IsNullOrEmpty(aiContent))
                    await MarkRegeneratedPairIfPendingAsync(aiContent);
                RestoreStableChatPageCache();
                }
                finally { CompleteOwnedChatTurn(); }
            });
        }

        /// <summary>
        /// 重新编辑后的新回复已生成：把待上报的旧 AI 回复通过服务端 regeneration 协议标记折叠
        /// （PATCH 目标为旧 assistant 消息 id）。replacementMessageId 优先取流事件携带的 message_id，
        /// 取不到则从服务端消息列表匹配本次回复，仍取不到时传 null（协议允许「未生成先 null」）。
        /// 标记失败仅提示，不阻塞对话。
        /// </summary>
        private async System.Threading.Tasks.Task MarkRegeneratedPairIfPendingAsync(string aiContent)
        {
            string oldAssistantMessageId = _regenerationPendingReplyId;
            _regenerationPendingMessageId = null;
            _regenerationPendingReplyId = null;
            string capturedNewMessageId = _newAssistantMessageId;
            _newAssistantMessageId = null;

            if (string.IsNullOrEmpty(oldAssistantMessageId) || string.IsNullOrWhiteSpace(_sessionId) ||
                _isCustomLocalChat || _isTemporaryChat || CustomApiConfig.IsCustomModelId(_selectedModel))
                return;

            string replacementId = capturedNewMessageId;
            if (string.IsNullOrEmpty(replacementId))
                replacementId = await ResolveNewAssistantMessageIdAsync(_sessionId, aiContent ?? string.Empty);

            bool marked = await ChatService.Instance.MarkMessageRegeneratedAsync(_sessionId, oldAssistantMessageId, replacementId);
            if (!marked && !_isNavigatedAway)
                ShowRegenerationHint(UiText.T("旧回复的折叠标记未能同步到服务器，刷新会话后可能仍会显示旧回复。"));
            else if (marked && !_isNavigatedAway)
                await RefreshDecisionPinsAsync();
        }

        /// <summary>
        /// 从服务端消息列表解析本次新回复的 message id：按内容从尾部匹配刚生成的助手回复。
        /// 服务端持久化可能异步完成，做几次短重试；仍找不到返回 null。
        /// </summary>
        private async System.Threading.Tasks.Task<string> ResolveNewAssistantMessageIdAsync(string sessionId, string aiContent)
        {
            try
            {
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    await System.Threading.Tasks.Task.Delay(500);
                    var messages = await ChatService.Instance.GetSessionMessagesAsync(sessionId);
                    if (messages == null)
                        continue;

                    for (int i = messages.Count - 1; i >= 0; i--)
                    {
                        ChatMessage message = messages[i];
                        if (message == null || !string.Equals(message.Role, "assistant", StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (!string.IsNullOrEmpty(message.Content) &&
                            string.Equals(message.Content.Trim(), (aiContent ?? string.Empty).Trim(), StringComparison.Ordinal))
                            return message.Id;
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        /// <summary>
        /// 重新编辑时按原内容从服务端定位被替换的旧消息：
        /// 返回 (旧用户消息 id, 紧随其后的旧 AI 回复 id)。服务端持久化可能异步完成，做几次短重试。
        /// </summary>
        private async System.Threading.Tasks.Task<(string UserId, string ReplyId)> ResolveEditedMessageIdsAsync(string sessionId, string originalContent)
        {
            try
            {
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    await System.Threading.Tasks.Task.Delay(400);
                    var messages = await ChatService.Instance.GetSessionMessagesAsync(sessionId);
                    if (messages == null)
                        continue;

                    for (int i = messages.Count - 1; i >= 0; i--)
                    {
                        ChatMessage message = messages[i];
                        if (message == null || !string.Equals(message.Role, "user", StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (!string.IsNullOrEmpty(message.Content) &&
                            string.Equals(message.Content.Trim(), (originalContent ?? string.Empty).Trim(), StringComparison.Ordinal))
                        {
                            string replyId = null;
                            if (i + 1 < messages.Count &&
                                string.Equals(messages[i + 1].Role, "assistant", StringComparison.OrdinalIgnoreCase))
                                replyId = messages[i + 1].Id;
                            return (message.Id, replyId);
                        }
                    }
                }
            }
            catch
            {
            }
            return (null, null);
        }

        /// <summary>顶部短暂提示（不触发 Windows 通知），3.5 秒后自动消失。</summary>
        private async void ShowRegenerationHint(string message)
        {
            ModeSwitchHintText.Text = message;
            ModeSwitchHint.Visibility = Visibility.Visible;
            int version = ++_modeSwitchHintVersion;
            await System.Threading.Tasks.Task.Delay(3500);
            if (version == _modeSwitchHintVersion)
                ModeSwitchHint.Visibility = Visibility.Collapsed;
        }

        private async System.Threading.Tasks.Task ReloadSessionMessagesAfterStreamAsync(string sessionId)
        {
            try
            {
                int messageCountBeforeReply = _messages.Count;

                // The server persists completed replies after the stream closes. Retry briefly for servers that commit asynchronously.
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    await System.Threading.Tasks.Task.Delay(500);
                    var messages = await ChatService.Instance.GetSessionMessagesAsync(sessionId);
                    if (messages == null || _isNavigatedAway || _isStreaming ||
                        !string.Equals(sessionId, _sessionId, StringComparison.Ordinal))
                        return;

                    if (messages.Count > messageCountBeforeReply)
                    {
                        await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                        {
                            if (_isNavigatedAway || _isStreaming || !string.Equals(sessionId, _sessionId, StringComparison.Ordinal))
                                return;

                            DisplaySessionMessages(messages, preserveScrollPosition: true);
                            _ = ChatService.Instance.SaveSessionMessagesToCacheAsync(sessionId, messages);
                        });
                        return;
                    }
                }
            }
            catch { }
        }

        private void MarkReplyAsRead()
        {
            var rootFrame = Window.Current.Content as Frame;
            if (rootFrame?.Content is MainPage mainPage)
            {
                mainPage.MarkChatReplyRead(_sessionId);
            }
        }

        private void ChatService_OnSessionDeleted(string sessionId)
        {
            _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => RemoveRenderedConversation(sessionId));
            if (!string.Equals(sessionId, _sessionId, StringComparison.Ordinal))
                return;

            _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                if (!string.Equals(sessionId, _sessionId, StringComparison.Ordinal))
                    return;

                _isNavigatedAway = true;
                ClearStreamState(true);
                _isStreaming = false;
                _activeStreamId = Guid.Empty;
                ChatService.Instance.OnEventReceived -= ChatService_OnEventReceived;
                ChatService.Instance.OnStreamCompleted -= ChatService_OnStreamCompleted;
                ChatService.Instance.OnError -= ChatService_OnError;
                ChatService.Instance.OnSessionDeleted -= ChatService_OnSessionDeleted;

                var rootFrame = Window.Current.Content as Frame;
                if (rootFrame?.Content is MainPage mainPage)
                    mainPage.ShowWelcomeAfterSessionDeleted(sessionId);
                else
                    Window.Current.Close();
                ServerConfig.ClearLastOpenedCloudSessionId();
            });
        }

        private void ChatService_OnClientArtifactCreated(Guid streamId, string fileId, string sourcePath)
        {
            // Hidden owners keep their stream id; another visible conversation may
            // now generate concurrently and must not receive this owner's artifacts.
            if (streamId != _activeStreamId || !IsOwnedChatScopeCurrent() || string.IsNullOrWhiteSpace(fileId))
                return;
            lock (_streamContentLock)
            {
                if (!string.IsNullOrEmpty(sourcePath)) _sessionArtifacts.RemoveAll(path => string.Equals(path, sourcePath, StringComparison.OrdinalIgnoreCase));
                if (!_sessionArtifacts.Contains(fileId, StringComparer.OrdinalIgnoreCase)) _sessionArtifacts.Add(fileId);
            }
        }

        // ── 设置修改「撤销更改」：事件收集 + 持久化 + 渲染 ─────────────────────

        private readonly List<SettingChange> _sessionSettingChanges = new List<SettingChange>();

        private sealed class SettingChange
        {
            public string Name;
            public string OldValue;
        }

        private sealed class PersistedSettingChange
        {
            [JsonProperty("content")]
            public string Content { get; set; }

            [JsonProperty("name")]
            public string Name { get; set; }

            [JsonProperty("old")]
            public string Old { get; set; }
        }

        private void ChatService_OnSettingChanged(Guid streamId, string name, string oldValue)
        {
            if (streamId != _activeStreamId || !IsOwnedChatScopeCurrent() || _isNavigatedAway || string.IsNullOrWhiteSpace(name))
                return;
            _sessionSettingChanges.Add(new SettingChange { Name = name, OldValue = oldValue ?? string.Empty });
        }

        /// <summary>工具返回结构化「询问」→ 在对话中渲染选项按钮卡片（点击以用户消息继续）。</summary>
        /// <summary>
        /// 持久化 agent 循环产生的工具历史（隐藏消息）。下一轮请求会原样重放这些消息，
        /// 使请求保持 append-only，命中上游前缀缓存；不显示在聊天界面。
        /// </summary>
        private void ChatService_OnToolHistoryMessage(Guid streamId, ChatMessage message)
        {
            if (message == null || streamId == Guid.Empty || streamId != _activeStreamId || !IsOwnedChatScopeCurrent())
                return;
            _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                if (streamId != _activeStreamId || !IsOwnedChatScopeCurrent())
                    return;
                if (message.Role == "user")
                {
                    var pending = _pendingNativeInterjections.FirstOrDefault(m => m.Content == message.Content);
                    if (pending != null)
                    {
                        _pendingNativeInterjections.Remove(pending);
                        _messages.Remove(pending);
                        _messages.Add(pending);
                        return;
                    }
                }
                _messages.Add(message);
            });
        }

        private void ChatService_OnToolAsk(Guid streamId, JObject ask)
        {
            if (streamId != _activeStreamId || !IsOwnedChatScopeCurrent() || _isNavigatedAway || ask == null)
                return;
            _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                try
                {
                    if (_isNavigatedAway || streamId != _activeStreamId || !IsOwnedChatScopeCurrent() || _streamActivityPanel == null)
                        return;
                    var card = CreateNativeQuestionCard(ask);
                    _streamActivityPanel.Children.Add(card);
                }
                catch
                {
                }
            });
        }

        /// <param name="sessionId">目标会话；传 null 时使用当前会话（保持既有调用点不变）。
        /// 显式传参是必要的：异步预取完成时当前会话可能已切换，按 <c>_sessionId</c> 读取会取到别的会话的文件。</param>
        private async System.Threading.Tasks.Task<List<PersistedSettingChange>> LoadSettingChangesAsync(string sessionId = null)
        {
            try
            {
                string targetSessionId = sessionId ?? _sessionId ?? string.Empty;
                StorageFolder folder = await ApplicationData.Current.LocalCacheFolder.CreateFolderAsync("SettingChanges", CreationCollisionOption.OpenIfExists).AsTask().ConfigureAwait(false);
                StorageFile file = await folder.GetFileAsync(SanitizeSessionFileName(targetSessionId) + ".json").AsTask().ConfigureAwait(false);
                string json = await FileIO.ReadTextAsync(file).AsTask().ConfigureAwait(false);
                return JsonConvert.DeserializeObject<List<PersistedSettingChange>>(json) ?? new List<PersistedSettingChange>();
            }
            catch
            {
                return new List<PersistedSettingChange>();
            }
        }

        private static async System.Threading.Tasks.Task SaveSettingChangesAsync(string sessionId, List<PersistedSettingChange> changes)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(sessionId) || changes == null)
                    return;
                StorageFolder folder = await ApplicationData.Current.LocalCacheFolder.CreateFolderAsync("SettingChanges", CreationCollisionOption.OpenIfExists).AsTask().ConfigureAwait(false);
                StorageFile file = await folder.CreateFileAsync(SanitizeSessionFileName(sessionId) + ".json", CreationCollisionOption.ReplaceExisting).AsTask().ConfigureAwait(false);
                await FileIO.WriteTextAsync(file, JsonConvert.SerializeObject(changes)).AsTask().ConfigureAwait(false);
            }
            catch
            {
            }
        }

        /// <summary>在指定气泡下方渲染「撤销更改」按钮。</summary>
        private async System.Threading.Tasks.Task AddSettingUndoButtonAsync(StackPanel wrapper, string name, string oldValue)
        {
            if (_isNavigatedAway || string.IsNullOrWhiteSpace(name))
                return;
            var undoButton = new Button
            {
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(12, 2, 0, 0)
            };
            RestoreMdl2Command(undoButton);
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(Mdl2ThemeResources.Apply(new TextBlock
            {
                Text = UiText.T("撤销更改"),
                FontSize = ChatFontSize,
                Foreground = GetThemeBrush("SystemControlHyperlinkTextBrush", Color.FromArgb(255, 0, 120, 215)),
                VerticalAlignment = VerticalAlignment.Center
            }, "Foreground", "SystemControlHyperlinkTextBrush"));
            undoButton.Content = panel;
            if (UiStyleService.IsCurrent && ApiInformation.IsPropertyPresent("Windows.UI.Xaml.Controls.TextBlock", "TextDecorations"))
                (panel.Children[0] as TextBlock).TextDecorations = Windows.UI.Text.TextDecorations.Underline;
            if (UiStyleService.IsMdl2)
            {
                panel.Children[0].ClearValue(FrameworkElement.StyleProperty);
                panel.Children[0].ClearValue(TextBlock.ForegroundProperty);
            }
            string settingName = name;
            string oldSetting = oldValue;
            string owningSessionId = _sessionId;
            string owningScope = ServerConfig.GetCacheScope();
            undoButton.Click += async (sender, args) =>
            {
                undoButton.IsEnabled = false;
                string undoResult = await SettingsToolService.UndoAsync(settingName, oldSetting, System.Threading.CancellationToken.None);
                await RemoveSettingChangeAsync(settingName, owningSessionId, owningScope);
                undoButton.Visibility = Visibility.Collapsed;
                var status = Mdl2ThemeResources.Apply(new TextBlock
                {
                    Text = UiText.T("已撤销"),
                    FontSize = 12,
                    Margin = new Thickness(12, 2, 0, 0),
                    Foreground = GetThemeBrush("SystemControlForegroundBaseMediumBrush", Colors.Gray)
                }, "Foreground", "SystemControlForegroundBaseMediumBrush");
                wrapper.Children.Add(status);
                System.Diagnostics.Debug.WriteLine("[SettingsTool] undo: " + undoResult);
            };
            wrapper.Children.Add(undoButton);
        }

        private async System.Threading.Tasks.Task RemoveSettingChangeAsync(string name, string sessionId, string scope)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(sessionId) || !string.Equals(scope, ServerConfig.GetCacheScope(), StringComparison.Ordinal))
                    return;
                List<PersistedSettingChange> changes = await LoadSettingChangesAsync(sessionId);
                if (!string.Equals(scope, ServerConfig.GetCacheScope(), StringComparison.Ordinal))
                    return;
                changes.RemoveAll(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
                await SaveSettingChangesAsync(sessionId, changes);
                // 撤销后数据已变：丢弃缓存，避免下次显示仍渲染出旧的「撤销更改」按钮
                InvalidateDecorationCache(sessionId);
            }
            catch
            {
            }
        }

        // ── 会话产物（生成文件）持久化：重开/刷新对话后链接仍跟随对应回复 ───────

        private sealed class ArtifactBatch
        {
            [JsonProperty("content")]
            public string Content { get; set; }

            [JsonProperty("files")]
            public List<string> Files { get; set; }
        }

        private static string SanitizeSessionFileName(string sessionId)
        {
            var builder = new StringBuilder();
            foreach (char c in sessionId ?? string.Empty)
                builder.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
            return builder.ToString();
        }

        /// <summary>加载会话产物：按回复内容分组的批次 + 旧版扁平清单（无内容关联，追加到末尾）。</summary>
        private static async Task<Tuple<Dictionary<string, List<string>>, List<string>>> LoadSessionArtifactsAsync(string sessionId, StorageFolder store = null)
        {
            try
            {
                string owner = SafeWorkspaceService.ScopeName;
                StorageFolder folder = await ApplicationData.Current.LocalCacheFolder.CreateFolderAsync("SessionArtifacts", CreationCollisionOption.OpenIfExists).AsTask().ConfigureAwait(false);
                store = store ?? await folder.CreateFolderAsync(owner, CreationCollisionOption.OpenIfExists).AsTask().ConfigureAwait(false);
                string name = SanitizeSessionFileName(sessionId) + ".json";
                StorageFile file = await store.TryGetItemAsync(name) as StorageFile;
                bool unscoped = file == null;
                bool ownedLegacy = unscoped && LocalComputerService.HasSessionUsedWorkingDirectory(sessionId);
                if (unscoped) file = await folder.GetFileAsync(name);
                string json = await FileIO.ReadTextAsync(file).AsTask().ConfigureAwait(false);
                var batches = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                var legacy = new List<string>();
                if (string.IsNullOrWhiteSpace(json))
                    return Tuple.Create(batches, legacy);

                JToken root = JToken.Parse(json);
                if (root is JArray array && array.Count > 0 && array[0] is JObject)
                {
                    foreach (JToken token in array)
                    {
                        string content = token.Value<string>("content") ?? string.Empty;
                        if (unscoped && !ownedLegacy && string.IsNullOrWhiteSpace(content)) continue;
                        var files = new List<string>();
                        if (token["files"] is JArray filesArray)
                        {
                            foreach (JToken fileToken in filesArray)
                            {
                                string fileId = fileToken?.Value<string>();
                                if (!string.IsNullOrWhiteSpace(fileId) && (!unscoped || !Path.IsPathRooted(fileId)))
                                    files.Add(fileId);
                            }
                        }
                        if (files.Count == 0)
                            continue;
                        if (string.IsNullOrWhiteSpace(content))
                            legacy.AddRange(files);
                        else if (!batches.ContainsKey(content))
                            batches[content] = files;
                        else
                            batches[content].AddRange(files);
                    }
                }
                else if ((!unscoped || ownedLegacy) && root is JArray flatArray)
                {
                    foreach (JToken token in flatArray)
                    {
                        string fileId = token?.Value<string>();
                        if (!string.IsNullOrWhiteSpace(fileId) && (!unscoped || !Path.IsPathRooted(fileId)))
                            legacy.Add(fileId);
                    }
                }
                return Tuple.Create(batches, legacy);
            }
            catch
            {
                return Tuple.Create(new Dictionary<string, List<string>>(StringComparer.Ordinal), new List<string>());
            }
        }

        private static async System.Threading.Tasks.Task SaveSessionArtifactBatchAsync(string sessionId, string content, List<string> fileIds)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(sessionId) || fileIds == null || fileIds.Count == 0)
                    return;
                string owner = SafeWorkspaceService.ScopeName;
                StorageFolder root = await ApplicationData.Current.LocalCacheFolder.CreateFolderAsync("SessionArtifacts", CreationCollisionOption.OpenIfExists).AsTask().ConfigureAwait(false);
                StorageFolder folder = await root.CreateFolderAsync(owner, CreationCollisionOption.OpenIfExists).AsTask().ConfigureAwait(false);
                Tuple<Dictionary<string, List<string>>, List<string>> existing = await LoadSessionArtifactsAsync(sessionId, folder);
                Dictionary<string, List<string>> batches = existing.Item1;
                List<string> legacy = existing.Item2;
                string key = content ?? string.Empty;
                var merged = new List<string>();
                if (batches.ContainsKey(key))
                    merged.AddRange(batches[key]);
                merged.AddRange(fileIds);
                batches[key] = merged.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

                var store = new List<ArtifactBatch>();
                foreach (var pair in batches)
                    store.Add(new ArtifactBatch { Content = pair.Key, Files = pair.Value });
                if (legacy.Count > 0)
                    store.Add(new ArtifactBatch { Content = string.Empty, Files = legacy });

                StorageFile file = await folder.CreateFileAsync(SanitizeSessionFileName(sessionId) + ".json", CreationCollisionOption.ReplaceExisting).AsTask().ConfigureAwait(false);
                await FileIO.WriteTextAsync(file, JsonConvert.SerializeObject(store)).AsTask().ConfigureAwait(false);
            }
            catch
            {
            }
        }

        /// <summary>构建「查看文件」链接按钮（文件类型图标 + 文件名，点击用默认应用打开）。</summary>
        private async System.Threading.Tasks.Task<FrameworkElement> BuildArtifactLinkButtonAsync(string fileId, string sessionId = null, bool existingOnly = false)
        {
            if (string.IsNullOrWhiteSpace(fileId) || _isNavigatedAway)
                return null;
            string targetSessionId = sessionId ?? _sessionId;
            StorageFile file = null;
            try
            {
                var workspace = await LocalComputerService.Instance.GetToolWorkingDirectoryAsync(targetSessionId);
                file = await ArtifactDelivery.ResolveAsync(workspace, fileId);
            }
            catch
            {
            }
            if (file == null && (existingOnly || !Path.IsPathRooted(fileId))) return null;
            string name = file?.Name ?? fileId.Split('\\', '/').Last();
            var body = new StackPanel();
            var header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition());
            header.Children.Add(new FontIcon { Glyph = FileIconHelper.GetIconGlyph(name), FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 20, Margin = new Thickness(0, 0, 8, 0) });
            var title = new TextBlock { Text = name, FontSize = ChatFontSize, TextWrapping = TextWrapping.Wrap, FontWeight = Windows.UI.Text.FontWeights.SemiBold };
            Grid.SetColumn(title, 1);
            header.Children.Add(title);
            body.Children.Add(header);
            body.Children.Add(new TextBlock { Text = file?.Path ?? UiText.Get("文件已移动、删除或目录授权已更改。", "The file was moved, deleted, or is no longer accessible.", "檔案已移動、刪除或目錄授權已變更。"), FontSize = 12,
                TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Margin = new Thickness(0, 4, 0, 4) });
            if (file != null)
            {
                var actions = new Grid();
                foreach (string label in new[] { UiText.T("打开"), UiText.Get("打开位置", "Show in folder", "開啟位置"), UiText.T("另存为") })
                {
                    int index = actions.Children.Count;
                    actions.ColumnDefinitions.Add(new ColumnDefinition());
                    var button = new Button { Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }, Padding = new Thickness(4), HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 2, 4, 0), Tag = file };
                    Windows.UI.Xaml.Automation.AutomationProperties.SetName(button, label + " " + name);
                    if (index == 2) button.Click += ArtifactSaveButton_Click;
                    else
                    {
                        button.IsEnabled = index == 1 || ArtifactDelivery.CanOpen(name);
                        button.Click += async (sender, args) =>
                        {
                            try { if (index == 1 ? await ArtifactDelivery.RevealAsync(file) : await Launcher.LaunchFileAsync(file)) return; }
                            catch (Exception ex) { System.Diagnostics.Debug.WriteLine("[ArtifactOpen] " + ex.HResult); }
                            ShowModeSwitchHint(UiText.Get("Windows 未能打开文件或位置，请检查文件是否仍在原处或使用另存为。", "Windows could not open this item. Check its location or use Save as.", "Windows 無法開啟檔案或位置，請檢查檔案或使用另存新檔。"));
                        };
                    }
                    Grid.SetColumn(button, index);
                    actions.Children.Add(button);
                }
                body.Children.Add(actions);
            }
            return Mdl2ThemeResources.Apply(new Border { Child = body, MaxWidth = 550, Padding = new Thickness(10), Margin = new Thickness(4, 6, 4, 2),
                BorderThickness = new Thickness(1), BorderBrush = GetThemeBrush("SystemControlForegroundBaseMediumLowBrush", Colors.Gray) }, "BorderBrush", "SystemControlForegroundBaseMediumLowBrush");
        }

        private async void ArtifactSaveButton_Click(object sender, RoutedEventArgs e)
        {
            var button = sender as Button;
            var file = button?.Tag as StorageFile;
            if (button == null || file == null)
                return;

            string operation = UiText.T("写入文件数据");
            try
            {
                button.IsEnabled = false;
                string extension = GetFileSaveExtension(file.Name);
                string baseName = GetFileBaseName(file.Name);
                var picker = new FileSavePicker
                {
                    SuggestedStartLocation = PickerLocationId.Downloads,
                    SuggestedFileName = baseName
                };
                picker.FileTypeChoices.Add(UiText.T("文件"), new List<string> { extension });

                StorageFile target = await picker.PickSaveFileAsync();
                if (target == null)
                    return;

                operation = UiText.T("写入文件数据");
                if (!file.IsEqual(target)) await file.CopyAndReplaceAsync(target);
            }
            catch (Exception ex)
            {
                if (!_isNavigatedAway)
                {
                    var dialog = new ContentDialog
                    {
                        Title = UiText.T("另存为失败"),
                        Content = operation + UiText.T("时发生错误: ") + ex.Message,
                        CloseButtonText = UiText.T("确定")
                    };
                    await dialog.ShowAsync();
                }
            }
            finally
            {
                button.IsEnabled = true;
            }
        }

        /// <summary>
        /// 对话流结束后，在 AI 回复末尾追加本地文档的打开链接（点击用默认应用打开）。
        /// 已按回复内容持久化的产物由 AddRenderedAiMessageToUI 内联渲染，这里只兜底。
        /// </summary>
        private async System.Threading.Tasks.Task AddArtifactLinksAsync(List<string> fileIds, bool scrollToBottom = true)
        {
            if (_isNavigatedAway || fileIds == null || fileIds.Count == 0)
                return;

            int renderVersion = _messageRenderVersion;
            string sessionId = _sessionId;
            string originScope = ServerConfig.GetCacheScope();
            var wrappers = new List<Tuple<string, StackPanel>>();
            ++_pendingDecorationBuilds;
            try
            {
                foreach (string fileId in fileIds)
                {
                    if (!IsCurrentPresentationRender(sessionId, renderVersion, originScope))
                        return;
                    // 已渲染过的链接跳过（流结束渲染与加载恢复会先后触发）
                    if (string.IsNullOrWhiteSpace(fileId) || _renderedArtifactFileIds.Contains(fileId))
                        continue;
                    FrameworkElement linkButton = await BuildArtifactLinkButtonAsync(fileId, sessionId);
                    if (!IsCurrentPresentationRender(sessionId, renderVersion, originScope))
                        return;
                    if (linkButton == null)
                        continue;

                    var wrapper = new StackPanel
                    {
                        Margin = new Thickness(0, 2, 0, 2),
                        MaxWidth = 600,
                        HorizontalAlignment = HorizontalAlignment.Left
                    };
                    wrapper.Children.Add(linkButton);
                    wrappers.Add(Tuple.Create(fileId, wrapper));
                }

                if (wrappers.Count == 0 || !IsCurrentPresentationRender(sessionId, renderVersion, originScope))
                    return;

                await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    if (!IsCurrentPresentationRender(sessionId, renderVersion, originScope))
                        return;
                    foreach (Tuple<string, StackPanel> item in wrappers)
                    {
                        if (_renderedArtifactFileIds.Add(item.Item1))
                            AddConversationRow(item.Item2);
                    }
                    if (scrollToBottom) ScrollToBottom();
                });
            }
            finally
            {
                --_pendingDecorationBuilds;
            }
        }

        private void ChatService_OnError(Guid streamId, string error)
        {
            if (!_isStreaming || streamId != _activeStreamId || !IsOwnedChatScopeCurrent()) return;
            lock (_streamContentLock) _streamError = error;
            ChatService_OnStreamCompleted(streamId, false);
        }
    }
}
