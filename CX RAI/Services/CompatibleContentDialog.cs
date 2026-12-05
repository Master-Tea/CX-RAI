using System;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using CX_RAI.Models;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Media;

namespace CX_RAI
{
    public sealed class ContentDialog : Windows.UI.Xaml.Controls.ContentDialog
    {
        private static readonly SemaphoreSlim CompatibleDialogLock = new SemaphoreSlim(1, 1);
        private string _compatibleCloseButtonText;
        private ContentDialogButton _compatibleDefaultButton;
        private Button _compatibleCloseButton;

        private static bool Uses14393Compatibility => ServerConfig.Is14393CompatibilityModeForced();

        public new event EventHandler<object> Closed;

        public new string CloseButtonText
        {
            get
            {
                return Uses14393Compatibility
                    ? _compatibleCloseButtonText
                    : base.CloseButtonText;
            }
            set
            {
                if (Uses14393Compatibility)
                {
                    _compatibleCloseButtonText = value;
                    if (_compatibleCloseButton != null)
                        _compatibleCloseButton.Content = value;
                    return;
                }

                base.CloseButtonText = value;
            }
        }

        public new ContentDialogButton DefaultButton
        {
            get
            {
                return Uses14393Compatibility
                    ? _compatibleDefaultButton
                    : base.DefaultButton;
            }
            set
            {
                if (Uses14393Compatibility)
                    _compatibleDefaultButton = value;
                else
                    base.DefaultButton = value;
            }
        }

        public new IAsyncOperation<ContentDialogResult> ShowAsync()
        {
            return Uses14393Compatibility
                ? ShowCompatibleAsync().AsAsyncOperation()
                : base.ShowAsync();
        }

        private async Task<ContentDialogResult> ShowCompatibleAsync()
        {
            await CompatibleDialogLock.WaitAsync();
            try
            {
                return await ShowCompatibleCoreAsync();
            }
            finally
            {
                CompatibleDialogLock.Release();
            }
        }

        private Task<ContentDialogResult> ShowCompatibleCoreAsync()
        {
            var completion = new TaskCompletionSource<ContentDialogResult>();
            var popup = new Popup { IsLightDismissEnabled = false };
            var overlay = new Grid
            {
                Background = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0))
            };
            var dialogPanel = new Grid
            {
                Background = GetThemeBrush("SystemControlBackgroundChromeMediumLowBrush", Colors.White),
                BorderBrush = GetThemeBrush("SystemControlForegroundBaseLowBrush", Colors.Gray),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(20),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 560
            };
            dialogPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            dialogPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            dialogPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var titleBlock = new TextBlock
            {
                Text = Title?.ToString() ?? string.Empty,
                FontSize = 20,
                FontWeight = Windows.UI.Text.FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 14)
            };
            dialogPanel.Children.Add(titleBlock);

            var contentHost = new ScrollViewer
            {
                Content = CreateCompatibleContent(),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            Grid.SetRow(contentHost, 1);
            dialogPanel.Children.Add(contentHost);

            var buttons = new Grid { Margin = new Thickness(0, 18, 0, 0) };
            Grid.SetRow(buttons, 2);
            dialogPanel.Children.Add(buttons);

            bool completed = false;
            SystemNavigationManager navigationManager = null;
            EventHandler<BackRequestedEventArgs> backHandler = null;
            WindowSizeChangedEventHandler sizeHandler = null;

            Action<ContentDialogResult> close = result =>
            {
                if (completed)
                    return;
                completed = true;
                popup.IsOpen = false;
                if (navigationManager != null && backHandler != null)
                    navigationManager.BackRequested -= backHandler;
                if (Window.Current != null && sizeHandler != null)
                    Window.Current.SizeChanged -= sizeHandler;
                _compatibleCloseButton = null;
                Closed?.Invoke(this, null);
                completion.TrySetResult(result);
            };

            Button primaryButton = AddButton(buttons, PrimaryButtonText, ContentDialogResult.Primary, close);
            Button secondaryButton = AddButton(buttons, SecondaryButtonText, ContentDialogResult.Secondary, close);
            _compatibleCloseButton = AddButton(buttons, CloseButtonText, ContentDialogResult.None, close);
            if (buttons.Children.Count == 0)
                _compatibleCloseButton = AddButton(buttons, Services.UiText.T("确定"), ContentDialogResult.None, close);

            overlay.Children.Add(dialogPanel);
            popup.Child = overlay;

            Action updateSize = () =>
            {
                if (Window.Current == null)
                    return;
                double width = Math.Max(1, Window.Current.Bounds.Width);
                double height = Math.Max(1, Window.Current.Bounds.Height);
                overlay.Width = width;
                overlay.Height = height;
                dialogPanel.Width = Math.Max(1, Math.Min(560, width - 32));
                dialogPanel.MaxHeight = Math.Max(1, height - 32);
            };
            updateSize();
            sizeHandler = (sender, args) => updateSize();
            Window.Current.SizeChanged += sizeHandler;

            try
            {
                navigationManager = SystemNavigationManager.GetForCurrentView();
                backHandler = (sender, args) =>
                {
                    args.Handled = true;
                    close(ContentDialogResult.None);
                };
                navigationManager.BackRequested += backHandler;
            }
            catch
            {
            }

            popup.IsOpen = true;
            Button defaultButton = _compatibleDefaultButton == ContentDialogButton.Primary
                ? primaryButton
                : _compatibleDefaultButton == ContentDialogButton.Secondary
                    ? secondaryButton
                    : _compatibleCloseButton ?? secondaryButton ?? primaryButton;
            defaultButton?.Focus(FocusState.Programmatic);
            return completion.Task;
        }

        private FrameworkElement CreateCompatibleContent()
        {
            if (Content is FrameworkElement element)
                return element;

            return new TextBlock
            {
                Text = Content?.ToString() ?? string.Empty,
                FontSize = 15,
                TextWrapping = TextWrapping.Wrap
            };
        }

        private static Button AddButton(
            Grid host,
            string text,
            ContentDialogResult result,
            Action<ContentDialogResult> close)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;

            int column = host.ColumnDefinitions.Count;
            host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var button = new Button
            {
                Content = text,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(column == 0 ? 0 : 6, 0, 0, 0),
                MinHeight = 38
            };
            button.Click += (sender, args) => close(result);
            Grid.SetColumn(button, column);
            host.Children.Add(button);
            return button;
        }

        private static Brush GetThemeBrush(string resourceKey, Color fallback)
        {
            return Application.Current.Resources[resourceKey] as Brush ?? new SolidColorBrush(fallback);
        }
    }
}
