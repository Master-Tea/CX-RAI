using System.Collections.Generic;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Automation;
using CX_RAI.Services;

namespace CX_RAI.Views
{
    internal sealed class ResearchProgressCard
    {
        public StackPanel Root { get; } = new StackPanel { Margin = new Thickness(0, 8, 0, 12) };
        private readonly TextBlock summary = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) };
        private readonly Dictionary<string, TextBlock> labels = new Dictionary<string, TextBlock>();
        private readonly Dictionary<string, TextBlock> details = new Dictionary<string, TextBlock>();
        public ResearchProgressCard()
        {
            Root.Children.Add(new TextBlock { Text = UiText.T("研究与任务进度"), FontSize = 16 });
            Root.Children.Add(summary);
        }
        private static string StatusLabel(string status)
        {
            switch (status)
            {
                case "done": return UiText.T("完成");
                case "ended": return UiText.T("已结束");
                case "failed": case "error": return UiText.T("失败");
                case "stopped": return UiText.T("已停止");
                case "pending": case "queued": return UiText.T("等待中");
                default: return UiText.T("进行中");
            }
        }
        public void Render(string text, ResearchProgressStep[] steps)
        {
            summary.Text = UiText.ProgressSummary(text) ?? UiText.T("正在准备研究任务…");
            foreach (var step in steps)
            {
                if (!labels.ContainsKey(step.Key))
                {
                    var label = new TextBlock { TextWrapping = TextWrapping.Wrap };
                    var detail = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(8), IsTextSelectionEnabled = true };
                    var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
                    button.Click += (s, e) => { detail.Visibility = detail.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible; AutomationProperties.SetHelpText(button, detail.Visibility == Visibility.Visible ? UiText.T("已展开，点击收起") : UiText.T("已收起，点击展开")); };
                    AutomationProperties.SetHelpText(button, UiText.T("点击展开模型发言和状态"));
                    Root.Children.Add(button); Root.Children.Add(detail);
                    labels[step.Key] = label; details[step.Key] = detail;
                }
                string role = step.Role == "master" ? UiText.T("主控") : string.IsNullOrEmpty(step.Role) ? UiText.T("任务") : step.Role;
                labels[step.Key].Text = role + (step.Round > 0 ? UiText.Format(" · 第 {0} 轮", step.Round) : "") + " · " + StatusLabel(step.Status);
                details[step.Key].Text = step.Detail + (string.IsNullOrEmpty(step.Content) ? "" : "\n\n" + step.Content);
            }
        }
    }
}
