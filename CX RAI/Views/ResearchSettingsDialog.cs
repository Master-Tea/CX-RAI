using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Automation;
using CX_RAI.Models;
using CX_RAI.Services;

namespace CX_RAI.Views
{
    internal static class ResearchSettingsDialog
    {
        public static async Task<ResearchOptions> ShowAsync(ResearchOptions previous, string account)
        {
            var initial = previous ?? ResearchOptions.Default();
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock { Text = UiText.Get("研究配置只对当前会话生效。", "Research settings apply only to this conversation.", "研究設定只對目前對話生效。"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
            var mode = new ComboBox { Header = UiText.Get("研究方式", "Research mode", "研究方式"), HorizontalAlignment = HorizontalAlignment.Stretch };
            mode.Items.Add(new ComboBoxItem { Content = UiText.Get("快速研究", "Quick research", "快速研究"), Tag = "fast" });
            mode.Items.Add(new ComboBoxItem { Content = UiText.Get("深度研究", "Deep research", "深度研究"), Tag = "deep" });
            mode.SelectedIndex = initial.Mode == "deep" ? 1 : 0;
            panel.Children.Add(mode);
            var master = new ComboBox { Header = UiText.Get("主控（整理最终回答）", "Coordinator (prepares the final answer)", "主控（整理最終回答）"), HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 12, 0, 0) };
            panel.Children.Add(master);
            panel.Children.Add(new TextBlock { Text = UiText.Get("参与讨论的子模型（1–4 个）", "Discussion models (1–4)", "參與討論的子模型（1–4 個）"), Margin = new Thickness(0, 14, 0, 4) });
            var choices = new StackPanel(); panel.Children.Add(choices);
            var checks = new List<CheckBox>();
            var roundLabel = new TextBlock(); panel.Children.Add(roundLabel);
            var rounds = new Slider { Minimum = 1, Maximum = 50, StepFrequency = 1, Value = initial.MaxRounds };
            AutomationProperties.SetName(rounds, UiText.Get("研究轮次上限，1至50轮", "Research round limit, 1 to 50 rounds", "研究輪次上限，1 至 50 輪"));
            Action updateRounds = () => roundLabel.Text = UiText.FormatLanguages("最多 {0} 轮讨论（主控可提前结束）", "Up to {0} discussion rounds (the coordinator may finish early)", "最多 {0} 輪討論（主控可提前結束）", (int)rounds.Value);
            rounds.ValueChanged += (s, e) => updateRounds(); updateRounds(); panel.Children.Add(rounds);
            var output = new ComboBox { Header = UiText.Get("最终回答输出长度上限", "Final answer token limit", "最終回答輸出長度上限"), HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (int tokens in new[] { 1000, 2000, 4000, 6000, 8000 }.Concat(new[] { initial.MaxOutputTokens }).Distinct().OrderBy(n => n))
            {
                var item = new ComboBoxItem { Content = UiText.FormatLanguages("{0} token", "{0} tokens", "{0} token", tokens), Tag = tokens }; output.Items.Add(item);
                if (tokens == initial.MaxOutputTokens) output.SelectedItem = item;
            }
            panel.Children.Add(output);
            panel.Children.Add(new TextBlock { Text = UiText.Get("每个模型的发言、主控判断和最终回答都会消耗额度；轮次越多通常花费越高。输出长度不是总费用上限。服务端在模型不可用时可能使用备用模型，实际过程会显示在研究进度中。", "Each model contribution, coordinator decision and final answer consumes usage; more rounds usually cost more. The output limit is not a total spending limit. The server may use a fallback when a model is unavailable; the actual process appears in research progress.", "每個模型的發言、主控判斷和最終回答都會消耗額度；輪次越多通常花費越高。輸出長度不是總費用上限。伺服器在模型無法使用時可能使用備用模型，實際過程會顯示在研究進度中。"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 8) });
            var consent = new CheckBox { Content = new TextBlock { Text = UiText.Get("我已确认模型、轮次及额外用量", "I acknowledge the models, round limit and additional usage", "我已確認模型、輪次及額外用量"), TextWrapping = TextWrapping.Wrap } }; panel.Children.Add(consent);
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) }; panel.Children.Add(status);
            var retry = new Button { Content = UiText.Get("重新检查模型", "Check models again", "重新檢查模型"), Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 0) }; panel.Children.Add(retry);
            var dialog = new ContentDialog { Title = UiText.Get("配置研究模式", "Configure research", "設定研究模式"), PrimaryButtonText = UiText.Get("应用研究配置", "Apply research settings", "套用研究設定"), SecondaryButtonText = UiText.Get("取消", "Cancel", "取消"), IsPrimaryButtonEnabled = false,
                Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = Math.Max(200, Window.Current.Bounds.Height - 220) } };
            ResearchOptions selected = null;
            bool loaded = false;
            using (var cts = new CancellationTokenSource())
            {
                Action validate = () => {
                    int count = checks.Count(c => c.IsChecked == true);
                    dialog.IsPrimaryButtonEnabled = loaded && count >= 1 && count <= 4 && master.SelectedItem != null && consent.IsChecked == true;
                    if (loaded) status.Text = count > 4 ? UiText.Get("最多选择 4 个子模型，请取消多余选择。", "Choose up to 4 discussion models. Deselect the extras.", "最多選擇 4 個子模型，請取消多餘選擇。") : count == 0 ? UiText.Get("至少选择一个子模型，不会自动替换为 Pro。", "Select at least one discussion model. Pro will not be substituted automatically.", "至少選擇一個子模型，不會自動替換為 Pro。") : UiText.FormatLanguages("已选 {0} 个子模型；取消不会更改当前模式。", "Selected {0} discussion model(s); cancelling will not change the current mode.", "已選 {0} 個子模型；取消不會變更目前模式。", count);
                };
                consent.Checked += (s, e) => validate(); consent.Unchecked += (s, e) => validate();
                master.SelectionChanged += (s, e) => validate();
                Func<Task> load = async () => {
                    loaded = false; validate(); retry.IsEnabled = false; status.Text = UiText.Get("正在检查服务器模型状态…", "Checking server model availability…", "正在檢查伺服器模型狀態…");
                    try
                    {
                        string server = ServerConfig.GetServerUrl().TrimEnd('/');
                        using (var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(15) })
                        using (var response = await client.GetAsync(server + "/api/model-availability", cts.Token))
                        {
                            response.EnsureSuccessStatusCode();
                            var data = JObject.Parse(await response.Content.ReadAsStringAsync());
                            cts.Token.ThrowIfCancellationRequested();
                            if (account != FileLibraryService.AccountContext) throw new OperationCanceledException();
                            var disabledValues = data["disabledModels"] as JArray;
                            if (disabledValues == null) throw new InvalidOperationException();
                            var disabled = new HashSet<string>(disabledValues.Values<string>(), StringComparer.Ordinal);
                            var listed = data["models"] as JArray;
                            if (listed == null) throw new InvalidOperationException();
                            var available = new HashSet<string>(listed.OfType<JObject>().Where(item => item.Value<bool?>("enabled") != false).Select(item => item.Value<string>("id")), StringComparer.Ordinal);
                            checks.Clear(); choices.Children.Clear(); master.Items.Clear();
                            foreach (string id in ResearchOptions.AllowedModels.Where(id => available.Contains(id) && !disabled.Contains(id)))
                            {
                                var check = new CheckBox { Tag = id, Content = ResearchOptions.Label(id), IsChecked = initial.AgentModels.Contains(id) };
                                check.Checked += (s, e) => validate(); check.Unchecked += (s, e) => validate();
                                checks.Add(check); choices.Children.Add(check);
                                var item = new ComboBoxItem { Tag = id, Content = ResearchOptions.Label(id) }; master.Items.Add(item);
                                if (id == initial.MasterModel) master.SelectedItem = item;
                            }
                            loaded = true; retry.Visibility = Visibility.Collapsed; validate();
                        }
                    }
                    catch (OperationCanceledException) { if (!cts.IsCancellationRequested) { status.Text = UiText.Get("账号或服务器已改变，请取消后重新配置。", "The account or server has changed. Cancel and configure research again.", "帳號或伺服器已變更，請取消後重新設定。"); retry.Visibility = Visibility.Visible; } }
                    catch { status.Text = UiText.Get("无法检查模型状态，未启用研究。请重试或取消。", "Unable to check model availability. Research has not been enabled. Retry or cancel.", "無法檢查模型狀態，尚未啟用研究。請重試或取消。"); retry.Visibility = Visibility.Visible; }
                    finally { retry.IsEnabled = true; }
                };
                retry.Click += async (s, e) => await load();
                dialog.Opened += async (s, e) => await load();
                dialog.Closed += (s, e) => cts.Cancel();
                dialog.PrimaryButtonClick += (s, e) => {
                    try
                    {
                        if (!loaded || consent.IsChecked != true || account != FileLibraryService.AccountContext) throw new ArgumentException(UiText.Get("账号或服务器已改变，请重新打开配置。", "The account or server has changed. Reopen research settings.", "帳號或伺服器已變更，請重新開啟設定。"));
                        selected = new ResearchOptions((string)((ComboBoxItem)mode.SelectedItem).Tag,
                            checks.Where(c => c.IsChecked == true).Select(c => (string)c.Tag),
                            (string)((ComboBoxItem)master.SelectedItem).Tag, (int)rounds.Value, (int)((ComboBoxItem)output.SelectedItem).Tag);
                    }
                    catch (Exception error) { e.Cancel = true; selected = null; status.Text = error is ArgumentException ? UiText.Get("研究配置无效，请检查选择或重新打开配置。", "Invalid research settings. Review your choices or reopen settings.", "研究設定無效，請檢查選擇或重新開啟設定。") : UiText.Get("请检查研究配置。", "Please review the research settings.", "請檢查研究設定。"); }
                };
                return await dialog.ShowAsync() == ContentDialogResult.Primary ? selected : null;
            }
        }
    }
}
