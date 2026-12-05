using System.Runtime.CompilerServices;
using CX_RAI.Services;
using Windows.Foundation.Metadata;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Media;

namespace CX_RAI.Controls
{
    // Keep the OS TextBox template, IME, caret, scrolling and animations.
    public sealed class ChatInputTextBox : TextBox
    {
        private readonly ResourceDictionary _composerResources = new ResourceDictionary();
        private readonly AccessibilitySettings _accessibility = new AccessibilitySettings();
        private readonly SolidColorBrush _placeholderForeground;
        private bool _observingHighContrast;

        public ChatInputTextBox()
        {
            DefaultStyleKey = typeof(TextBox);
            var transparent = new SolidColorBrush(Colors.Transparent);
            foreach (string key in new[]
            {
                "TextControlBackground", "TextControlBackgroundPointerOver",
                "TextControlBackgroundFocused", "TextControlBackgroundDisabled",
                "TextBoxBackgroundThemeBrush", "TextBoxDisabledBackgroundThemeBrush",
                "SystemControlBackgroundChromeWhiteBrush", "SystemControlBackgroundAltMediumLowBrush",
                "SystemControlBackgroundAltMediumBrush", "SystemControlBackgroundBaseLowBrush"
            }) _composerResources[key] = transparent;

            // Native focus forces the inner editor to Light; bind ink to the owner instead.
            var foreground = CreateOwnerForegroundBrush(1);
            foreach (string key in new[]
            {
                "TextControlForegroundPointerOver", "TextControlForegroundFocused",
                "SystemControlForegroundChromeBlackHighBrush"
            }) _composerResources[key] = foreground;
            _placeholderForeground = CreateOwnerForegroundBrush(0.55);
            _composerResources["TextControlPlaceholderForegroundFocused"] = _placeholderForeground;
            _composerResources["SystemControlPageTextChromeBlackMediumLowBrush"] = _placeholderForeground;

            UpdateComposerResources();
            Loaded += Composer_Loaded;
            Unloaded += Composer_Unloaded;
        }

        private SolidColorBrush CreateOwnerForegroundBrush(double opacity)
        {
            var brush = new SolidColorBrush { Opacity = opacity };
            BindingOperations.SetBinding(brush, SolidColorBrush.ColorProperty, new Binding
            {
                Source = this,
                Path = new PropertyPath("Foreground.Color")
            });
            return brush;
        }

        private void Composer_Loaded(object sender, RoutedEventArgs e)
        {
            if (!_observingHighContrast)
            {
                _accessibility.HighContrastChanged += Composer_HighContrastChanged;
                _observingHighContrast = true;
            }
            UpdateComposerResources();
        }

        private void Composer_Unloaded(object sender, RoutedEventArgs e)
        {
            _accessibility.HighContrastChanged -= Composer_HighContrastChanged;
            _observingHighContrast = false;
        }

        private void Composer_HighContrastChanged(AccessibilitySettings sender, object args)
        {
            if (Dispatcher.HasThreadAccess) UpdateComposerResources();
            else _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                if (_observingHighContrast) UpdateComposerResources();
            });
        }

        private void UpdateComposerResources()
        {
            bool enabled = !_accessibility.HighContrast;
            if (ApiInformation.IsPropertyPresent("Windows.UI.Xaml.Controls.TextBox", "PlaceholderForeground"))
                UpdatePlaceholderForeground(enabled);
            bool active = Resources.MergedDictionaries.Contains(_composerResources);
            if (active == enabled) return;
            if (active) Resources.MergedDictionaries.Remove(_composerResources);
            else Resources.MergedDictionaries.Add(_composerResources);

            // Re-evaluate native state brushes without replacing the editor or its IME.
            if (VisualTreeHelper.GetChildrenCount(this) == 0) return;
            var root = VisualTreeHelper.GetChild(this, 0) as FrameworkElement;
            if (root == null) return;
            foreach (var group in VisualStateManager.GetVisualStateGroups(root))
            {
                if (group.Name != "CommonStates" || group.CurrentState == null) continue;
                string state = group.CurrentState.Name;
                VisualStateManager.GoToState(this, "Normal", false);
                if (state != "Normal") VisualStateManager.GoToState(this, state, false);
                break;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void UpdatePlaceholderForeground(bool enabled)
        {
            object local = ReadLocalValue(PlaceholderForegroundProperty);
            if (enabled)
            {
                // Modern templates resolve TargetNullValue outside the instance resource scope.
                if (local == DependencyProperty.UnsetValue && PlaceholderForeground == null)
                    PlaceholderForeground = _placeholderForeground;
            }
            else if (ReferenceEquals(local, _placeholderForeground))
                ClearValue(PlaceholderForegroundProperty);
        }

        protected override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            var placeholder = GetTemplateChild("PlaceholderTextContentPresenter") as FrameworkElement;
            if (placeholder == null) return;
            // Keep the native line box and padding shared with ContentElement/caret.
            placeholder.VerticalAlignment = VerticalAlignment.Stretch;
            placeholder.HorizontalAlignment = HorizontalAlignment.Stretch;
            if (placeholder is TextBlock text)
            {
                text.TextAlignment = TextAlignment.Left;
                // A wrapped hint must not make an empty phone composer two lines tall.
                text.TextWrapping = TextWrapping.NoWrap;
                text.TextTrimming = TextTrimming.CharacterEllipsis;
                text.MaxLines = 1;
            }
            else if (placeholder is ContentControl content)
            {
                content.HorizontalContentAlignment = HorizontalAlignment.Left;
                content.VerticalContentAlignment = VerticalAlignment.Top;
            }
        }
    }
}
