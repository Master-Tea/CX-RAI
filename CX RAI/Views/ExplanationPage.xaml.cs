using System;
using System.Threading.Tasks;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;
using CX_RAI.Helpers;
using CX_RAI.Models;
using CX_RAI.Services;

namespace CX_RAI.Views
{
    public sealed class ExplanationPageRequest
    {
        public SessionInfo Session { get; set; }
        public string SelectedText { get; set; }
        public string Context { get; set; }

        public bool IsSelection => !string.IsNullOrWhiteSpace(SelectedText);
    }

    public sealed partial class ExplanationPage : Page
    {
        private ExplanationPageRequest _request;
        private bool _isNavigatedAway;

        public ExplanationPage()
        {
            InitializeComponent();
            if (DeviceCompatibilityService.UseDesktopWinUi) InlineBackButton.Visibility = Visibility.Collapsed;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _isNavigatedAway = false;
            _request = e.Parameter as ExplanationPageRequest;
            bool isSelection = _request?.IsSelection == true;
            TitleTextBlock.Text = isSelection ? UiText.T("选区解释") : UiText.T("本对话解释");
            SelectedTextBlock.Text = _request?.SelectedText ?? string.Empty;
            SelectedTextBlock.Visibility = isSelection ? Visibility.Visible : Visibility.Collapsed;
            _ = LoadAsync();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            _isNavigatedAway = true;
        }

        private async Task LoadAsync()
        {
            if (_request == null || _request.Session == null || string.IsNullOrWhiteSpace(_request.Session.Id))
            {
                StatusTextBlock.Text = UiText.T("缺少解释所需的对话信息。");
                return;
            }

            if (_request.IsSelection)
            {
                var result = await ChatService.Instance.GetSelectionExplanationAsync(
                    _request.SelectedText, _request.Context, _request.Session.Id);
                if (_isNavigatedAway)
                    return;

                ContentPanel.Children.Clear();
                if (!result.Success)
                {
                    StatusTextBlock.Text = result.Message ?? UiText.T("无法加载解释。");
                    return;
                }

                StatusTextBlock.Text = string.Empty;
                AddMarkdown(result.Content);
                return;
            }

            var history = await ChatService.Instance.GetSessionSelectionExplanationsAsync(_request.Session.Id);
            if (_isNavigatedAway)
                return;

            ContentPanel.Children.Clear();
            if (!history.Success)
            {
                StatusTextBlock.Text = history.Message ?? UiText.T("无法加载解释记录。");
                return;
            }
            if (history.Cards.Count == 0)
            {
                StatusTextBlock.Text = UiText.T("本对话还没有选词解释记录。");
                return;
            }

            StatusTextBlock.Text = string.Empty;
            foreach (var card in history.Cards)
            {
                var cardPanel = new StackPanel();
                if (!string.IsNullOrWhiteSpace(card.SelectedText))
                {
                    cardPanel.Children.Add(new TextBlock
                    {
                        Text = card.SelectedText,
                        TextWrapping = TextWrapping.Wrap,
                        FontWeight = Windows.UI.Text.FontWeights.SemiBold,
                        Margin = new Thickness(0, 0, 0, 8)
                    });
                }

                var rendered = MarkdownHelper.RenderMarkdown(
                    ChatPage.NormalizeAiOrdinalEmojis(card.Content, true), ServerConfig.GetChatFontSize());
                rendered.Margin = new Thickness(0, 0, 0, 8);
                cardPanel.Children.Add(rendered);
                if (!string.IsNullOrWhiteSpace(card.CreatedAt))
                {
                    cardPanel.Children.Add(new TextBlock
                    {
                        Text = card.CreatedAt,
                        FontSize = 12,
                        Foreground = new SolidColorBrush(Colors.Gray)
                    });
                }

                ContentPanel.Children.Add(new Border
                {
                    Padding = new Thickness(10),
                    Margin = new Thickness(0, 0, 0, 12),
                    BorderThickness = new Thickness(1),
                    BorderBrush = Application.Current.Resources["SystemControlForegroundBaseLowBrush"] as Brush,
                    Child = cardPanel
                });
            }
        }

        private void AddMarkdown(string content)
        {
            try
            {
                ContentPanel.Children.Add(MarkdownHelper.RenderMarkdown(
                    ChatPage.NormalizeAiOrdinalEmojis(content, true), ServerConfig.GetChatFontSize()));
            }
            catch
            {
                ContentPanel.Children.Add(new TextBlock
                {
                    Text = ChatPage.NormalizeAiOrdinalEmojis(content, false),
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = ServerConfig.GetChatFontSize()
                });
            }
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame.CanGoBack)
                Frame.GoBack();
        }
    }
}
