using System;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using CX_RAI.Services;

namespace CX_RAI.Views
{
    public sealed partial class SettingsAdminPage : Page
    {
        private readonly AdminRuntimeService _api = new AdminRuntimeService();
        private readonly StackPanel _root = new StackPanel { Padding = new Thickness(20) };
        private readonly StackPanel _login = new StackPanel { }, _manage = new StackPanel { }, _models = new StackPanel { };
        private readonly TextBlock _status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        private readonly TextBox _user = new TextBox { Header = "Username" }, _totp = new TextBox { Header = "2FA", MaxLength = 8 };
        private readonly PasswordBox _credential = new PasswordBox { Header = "Password" };
        private readonly ComboBox[] _defaultModels = new ComboBox[3], _defaultEfforts = new ComboBox[3];
        private JArray _catalog = new JArray();
        private bool _busy;

        public SettingsAdminPage()
        {
            InitializeComponent();
            NavigationCacheMode = NavigationCacheMode.Disabled;
            Content = new ScrollViewer { Content = _root, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            _root.Children.Add(Command(UiText.T("返回设置"), () => { if (Frame.CanGoBack) Frame.GoBack(); }));
            _root.Children.Add(new TextBlock { Text = UiText.Get("管理员面板", "Administrator", "管理員面板"), FontSize = 24, Margin = new Thickness(0, 8, 0, 8) });
            _root.Children.Add(_status); _root.Children.Add(_login); _root.Children.Add(_manage);
            _login.Children.Add(_user); _login.Children.Add(_credential); _login.Children.Add(_totp);
            _login.Children.Add(Command(UiText.Get("管理员登录", "Administrator sign in", "管理員登入"), async () => await Run(async () => {
                try { await _api.LoginAsync(_user.Text, _credential.Password, _totp.Text); await LoadAsync(); }
                finally { _credential.Password = ""; _totp.Text = ""; }
            })));
            _manage.Visibility = Visibility.Collapsed;
            var commands = new StackPanel { Orientation = Orientation.Horizontal };
            commands.Children.Add(Command(UiText.T("刷新"), async () => await Run(LoadAsync)));
            commands.Children.Add(Command(UiText.Get("退出管理", "Sign out", "登出管理"), async () => await Run(async () => { await _api.LogoutAsync(); UpdateAuthentication(); })));
            _manage.Children.Add(commands);
            for (int index = 0; index < 3; index++)
            {
                int group = index;
                _defaultModels[index] = new ComboBox { Header = UiText.Get(new[] { "智能默认模型", "关闭思考的快速模型", "显式思考模型" }[index], new[] { "Smart default model", "Fast model with thinking off", "Explicit thinking model" }[index], new[] { "智慧預設模型", "關閉思考的快速模型", "明確思考模型" }[index]), HorizontalAlignment = HorizontalAlignment.Stretch };
                _defaultEfforts[index] = new ComboBox { Header = UiText.Get("思考等级", "Reasoning effort", "思考等級"), HorizontalAlignment = HorizontalAlignment.Stretch };
                _defaultModels[index].SelectionChanged += (sender, args) => PopulateEfforts(group, null);
                _manage.Children.Add(_defaultModels[index]); _manage.Children.Add(_defaultEfforts[index]);
            }
            _manage.Children.Add(Command(UiText.Get("保存默认策略", "Save defaults", "儲存預設策略"), async () => await Run(SaveDefaultsAsync)));
            _manage.Children.Add(new TextBlock { Text = UiText.Get("模型目录", "Model catalog", "模型目錄"), FontSize = 18, Margin = new Thickness(0, 12, 0, 0) });
            _manage.Children.Add(Command(UiText.Get("新增模型", "Add model", "新增模型"), async () => await EditModelAsync(null)));
            _manage.Children.Add(_models);
        }
        private static Button Command(string label, Action action)
        {
            var button = new Button { Content = label, MinHeight = 32, Padding = new Thickness(12, 4, 12, 4), HorizontalAlignment = HorizontalAlignment.Left };
            button.Click += (sender, args) => action(); return button;
        }
        private async Task Run(Func<Task> action)
        {
            if (_busy) return;
            _busy = true; _login.IsHitTestVisible = _manage.IsHitTestVisible = false;
            try { _status.Text = UiText.Get("处理中…", "Working…", "處理中…"); await action(); _status.Text = UiText.Get("已完成", "Done", "已完成"); }
            catch (Exception ex) { _status.Text = ex.Message; }
            finally { _busy = false; _login.IsHitTestVisible = _manage.IsHitTestVisible = true; UpdateAuthentication(); }
        }
        private void UpdateAuthentication() { _login.Visibility = _api.IsAuthenticated ? Visibility.Collapsed : Visibility.Visible; _manage.Visibility = _api.IsAuthenticated ? Visibility.Visible : Visibility.Collapsed; }
        private async Task LoadAsync()
        {
            var data = await _api.SendAsync(HttpMethod.Get, "/api/admin/models");
            var runtime = await _api.SendAsync(HttpMethod.Get, "/api/admin/runtime-settings");
            var settings = runtime["settings"] as JObject ?? runtime;
            _catalog = data["models"] as JArray ?? new JArray();
            _models.Children.Clear();
            foreach (JObject model in _catalog.OfType<JObject>())
            {
                string id = model.Value<string>("id");
                var row = new StackPanel { Margin = new Thickness(0, 6, 0, 8) };
                var toggle = new ToggleSwitch { Header = model.Value<string>("name") ?? id, IsOn = model.Value<bool?>("enabled") ?? true };
                toggle.Toggled += async (sender, args) => await Run(async () => { await _api.SendAsync(HttpMethod.Put, "/api/admin/models/" + Uri.EscapeDataString(id), new JObject { ["enabled"] = toggle.IsOn }); await LoadAsync(); });
                row.Children.Add(toggle);
                row.Children.Add(new TextBlock { Text = id + " · " + model.Value<string>("provider") + " · " + model.Value<int?>("compressionThreshold") + " / " + model.Value<int?>("contextWindow"), TextWrapping = TextWrapping.Wrap, FontSize = 12 });
                if (model.Value<bool?>("builtin") == false) row.Children.Add(Command(UiText.Get("编辑能力与额度", "Edit capabilities and limits", "編輯能力與額度"), async () => await EditModelAsync(model)));
                if (model.Value<bool?>("builtin") == false)
                    row.Children.Add(Command(UiText.Get("删除模型", "Delete model", "刪除模型"), async () => {
                        var confirm = new ContentDialog { Title = UiText.Get("删除模型", "Delete model", "刪除模型"), Content = id, PrimaryButtonText = UiText.T("删除"), SecondaryButtonText = UiText.T("取消") };
                        if (await confirm.ShowAsync() == ContentDialogResult.Primary) await Run(async () => { await _api.SendAsync(HttpMethod.Delete, "/api/admin/models/" + Uri.EscapeDataString(id)); await LoadAsync(); });
                    }));
                _models.Children.Add(row);
            }
            for (int index = 0; index < 3; index++)
            {
                string prefix = new[] { "smart", "fast", "thinking" }[index];
                _defaultModels[index].Items.Clear();
                foreach (JObject model in _catalog.OfType<JObject>().Where(m => m.Value<bool?>("enabled") != false))
                {
                    var item = new ComboBoxItem { Content = model.Value<string>("name") ?? model.Value<string>("id"), Tag = model.Value<string>("id") };
                    _defaultModels[index].Items.Add(item);
                    if ((string)item.Tag == settings.Value<string>(prefix + "_default_model")) _defaultModels[index].SelectedItem = item;
                }
                PopulateEfforts(index, settings.Value<string>(prefix + "_reasoning_profile"));
            }
            await RuntimeModelCatalog.RefreshAsync(true);
        }
        private void PopulateEfforts(int group, string selected)
        {
            var model = _catalog.OfType<JObject>().FirstOrDefault(m => m.Value<string>("id") == ((_defaultModels[group].SelectedItem as ComboBoxItem)?.Tag as string));
            _defaultEfforts[group].Items.Clear();
            var profiles = (model?["thinkingProfiles"] as JArray)?.Values<string>() ?? Enumerable.Empty<string>();
            foreach (string profile in profiles.Concat(model != null && (model.Value<bool?>("canDisableThinking") == true || model.Value<bool?>("supportsThinking") == false) ? new[] { "none" } : new string[0]).Distinct())
            {
                var item = new ComboBoxItem { Content = profile, Tag = profile }; _defaultEfforts[group].Items.Add(item);
                if (profile == selected) _defaultEfforts[group].SelectedItem = item;
            }
            if (_defaultEfforts[group].SelectedItem == null && _defaultEfforts[group].Items.Count > 0)
                _defaultEfforts[group].SelectedIndex = group == 1 && model?.Value<bool?>("canDisableThinking") == true ? _defaultEfforts[group].Items.Count - 1 : 0;
        }
        private async Task SaveDefaultsAsync()
        {
            var settings = new JObject();
            for (int index = 0; index < 3; index++)
            {
                string prefix = new[] { "smart", "fast", "thinking" }[index];
                string model = (_defaultModels[index].SelectedItem as ComboBoxItem)?.Tag as string;
                string effort = (_defaultEfforts[index].SelectedItem as ComboBoxItem)?.Tag as string;
                if (model == null || effort == null) throw new InvalidOperationException(UiText.Get("请选择模型与等级。", "Select a model and effort.", "請選擇模型與等級。"));
                settings[prefix + "_default_model"] = model; settings[prefix + "_reasoning_profile"] = effort;
            }
            await _api.SendAsync(HttpMethod.Put, "/api/admin/runtime-settings", new JObject { ["settings"] = settings });
            await LoadAsync();
        }
        private async Task EditModelAsync(JObject source)
        {
            if (_busy) return;
            var model = source == null ? new JObject { ["enabled"] = true, ["supportsThinking"] = true, ["canDisableThinking"] = true,
                ["provider"] = "rai_fast_gateway", ["thinkingProfiles"] = new JArray("auto", "low", "medium", "high", "max"), ["pointCost"] = 1,
                ["limits"] = new JObject { ["free"] = 0, ["pro"] = 50, ["max"] = 80 }, ["contextWindow"] = 272000, ["compressionThreshold"] = 258000 } : (JObject)source.DeepClone();
            var fields = new StackPanel { };
            var text = new System.Collections.Generic.Dictionary<string, TextBox>();
            string[] keys = { "id", "name", "thinkingProfiles", "contextWindow", "compressionThreshold", "free", "pro", "max", "pointCost" };
            string[] labels = { "模型 ID", "显示名称", "支持的思考等级（逗号分隔）", "上下文硬上限", "自动压缩软阈值", "Free 额度", "Pro 额度", "Max 额度", "每次点数" };
            for (int field = 0; field < keys.Length; field++)
            {
                string key = keys[field];
                JToken value = new[] { "free", "pro", "max" }.Contains(key) ? model["limits"]?[key] : model[key];
                var box = new TextBox { Header = UiText.T(labels[field]), Text = value is JArray ? string.Join(",", value.Values<string>()) : value?.ToString() ?? "", IsReadOnly = key == "id" && source != null };
                fields.Children.Add(box); text[key] = box;
            }
            var provider = new ComboBox { Header = UiText.Get("服务器线路", "Server route", "伺服器線路"), HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (string route in new[] { "rai_gpt_gateway", "rai_fast_gateway", "deepseek" })
            { var item = new ComboBoxItem { Content = route == "rai_gpt_gateway" ? "M / Fast GPT" : route == "rai_fast_gateway" ? "Fast" : "DeepSeek", Tag = route }; provider.Items.Add(item); if (route == model.Value<string>("provider")) provider.SelectedItem = item; }
            if (provider.SelectedItem == null) provider.SelectedIndex = 1;
            fields.Children.Add(provider);
            var flags = new System.Collections.Generic.Dictionary<string, CheckBox>();
            foreach (string key in new[] { "enabled", "vision", "supportsThinking", "canDisableThinking" })
            { var box = new CheckBox { Content = key, IsChecked = model.Value<bool?>(key) ?? false }; flags[key] = box; fields.Children.Add(box); }
            var dialog = new ContentDialog { Title = UiText.Get("模型能力与额度", "Model capabilities and limits", "模型能力與額度"), Content = new ScrollViewer { Content = fields, MaxHeight = 420 }, PrimaryButtonText = UiText.T("保存"), SecondaryButtonText = UiText.T("取消") };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            await Run(async () => {
                foreach (string key in new[] { "id", "name" }) model[key] = text[key].Text.Trim();
                if (string.IsNullOrWhiteSpace((string)model["id"]) || string.IsNullOrWhiteSpace((string)model["name"])) throw new InvalidOperationException(UiText.Get("请填写模型 ID 与显示名称。", "Enter a model ID and display name.", "請填寫模型 ID 與顯示名稱。"));
                model["provider"] = (provider.SelectedItem as ComboBoxItem)?.Tag as string;
                model["thinkingProfiles"] = new JArray(text["thinkingProfiles"].Text.Split(',').Select(p => p.Trim()).Where(p => p.Length > 0));
                foreach (string key in new[] { "contextWindow", "compressionThreshold", "pointCost" })
                { decimal value; if (!decimal.TryParse(text[key].Text, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out value) || value < 0) throw new InvalidOperationException(key + ": " + UiText.Get("请输入有效数字", "Enter a valid number", "請輸入有效數字")); model[key] = value; }
                var limits = new JObject();
                foreach (string key in new[] { "free", "pro", "max" }) { int value; if (!int.TryParse(text[key].Text, out value) || value < 0) throw new InvalidOperationException(key + ": " + UiText.Get("请输入有效额度", "Enter a valid limit", "請輸入有效額度")); limits[key] = value; }
                model["limits"] = limits;
                foreach (var flag in flags) model[flag.Key] = flag.Value.IsChecked == true;
                await _api.SendAsync(HttpMethod.Post, "/api/admin/models", model); await LoadAsync();
            });
        }
        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (!SettingsPageNavigation.IsServerMenuUnlocked) { Frame.Navigate(typeof(SettingsPage)); return; }
            SettingsPageNavigation.SetTitle(UiText.Get("管理员面板", "Administrator", "管理員面板"));
        }
        protected override void OnNavigatedFrom(NavigationEventArgs e) { _ = _api.LogoutAsync(); base.OnNavigatedFrom(e); }
    }
}
