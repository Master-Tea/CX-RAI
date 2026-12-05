using System;
using System.Linq;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using CX_RAI.Models;
using CX_RAI.Services;
using Windows.UI.Xaml.Input;

namespace CX_RAI.Views
{
    public sealed partial class ChatPage
    {
        private bool _refreshingCatalog;
        private TextBlock _contextPolicyLabel;

        private sealed class ModelReasoningChoice
        {
            internal string Model, Effort;
        }

        private MenuFlyoutSubItem CreateModelReasoningMenu(string modelId, string name)
        {
            // The system template owns the arrow, checkmark, focus, touch/keyboard
            // navigation and submenu transitions on desktop and Windows Mobile.
            var menu = new MenuFlyoutSubItem { Text = name, Tag = modelId };
            if (CustomApiConfig.IsCustomModelId(modelId))
            {
                // Imported endpoints provide no reasoning capability contract,
                // and the custom API engine does not send a reasoning tier.
                AddModelReasoningChoice(menu, modelId, "provider-default");
                menu.IsEnabled = CustomApiConfig.HasValidConfiguration(modelId);
                return menu;
            }
            RuntimeModel thinkingModel = RuntimeModelCatalog.ResolveForThinkingMode(modelId, true);
            RuntimeModel offModel = RuntimeModelCatalog.ResolveForThinkingMode(modelId, false);
            if (offModel.CanDisableThinking) AddModelReasoningChoice(menu, modelId, "none");
            if (thinkingModel.SupportsThinking)
                foreach (string effort in thinkingModel.Profiles.Distinct()) AddModelReasoningChoice(menu, modelId, effort);
            menu.IsEnabled = menu.Items.Count > 0 && (!_isCustomLocalChat || CustomApiConfig.IsCustomModelId(modelId));
            return menu;
        }

        private void AddModelReasoningChoice(MenuFlyoutSubItem menu, string model, string effort)
        {
            string label = effort == "provider-default" ? UiText.Get("API 默认", "API defaults", "API 預設") :
                effort == "none" ? UiText.Get("关闭思考", "Thinking off", "關閉思考") :
                effort == "auto" ? UiText.Get("自适应", "Adaptive", "自適應") : effort;
            var item = new ToggleMenuFlyoutItem { Text = label, Tag = new ModelReasoningChoice { Model = model, Effort = effort } };
            item.Click += ModelItem_Click;
            menu.Items.Add(item);
        }

        private void UpdateModelReasoningChecks(MenuFlyoutSubItem menu)
        {
            foreach (var item in menu.Items.OfType<ToggleMenuFlyoutItem>())
            {
                var choice = item.Tag as ModelReasoningChoice;
                item.IsChecked = choice != null && string.Equals(choice.Model, _selectedModel, StringComparison.OrdinalIgnoreCase) &&
                    (choice.Effort == "provider-default" || (choice.Effort == "none" ? !ServerConfig.GetThinkingModeEnabled() :
                        ServerConfig.GetThinkingModeEnabled() && choice.Effort == ServerConfig.GetReasoningProfile()));
            }
        }

        private bool IsModelReasoningChoiceSupported(ModelReasoningChoice choice)
        {
            // A catalog refresh may disable a model while its native menu is open.
            if (CustomApiConfig.IsCustomModelId(choice.Model))
                return choice.Effort == "provider-default" && CustomApiConfig.HasValidConfiguration(choice.Model);
            RuntimeModel model = RuntimeModelCatalog.ResolveForThinkingMode(choice.Model, choice.Effort != "none");
            return RuntimeModelCatalog.Find(model.Id)?.Enabled == true &&
                model.Enabled && (choice.Effort == "none" ? model.CanDisableThinking :
                model.SupportsThinking && model.Profiles.Contains(choice.Effort));
        }

        private void ApplyModelReasoningChoice(ModelReasoningChoice choice)
        {
            if (choice.Effort != "provider-default")
            {
                ApplyThinkingSelection(choice.Effort != "none");
                if (choice.Effort != "none") ServerConfig.SetReasoningProfile(choice.Effort);
            }
            SetThinkingModeToggle(ServerConfig.GetThinkingModeEnabled());
            SynchronizeAttachMenuState();
            UpdateDesktopModelMenuSelection();
        }

        private void SynchronizeRuntimeModels()
        {
            foreach (var item in ModelSelectorFlyout.Items.OfType<MenuFlyoutItemBase>().Where(i =>
                i.Tag is string && !CustomApiConfig.IsCustomModelId(i.Tag as string) && (i.Tag as string) != "research").ToList())
                ModelSelectorFlyout.Items.Remove(item);
            ModelSelectorFlyout.Items.Insert(0, CreateModelReasoningMenu("auto", GetModelDisplayName("auto")));
            foreach (var model in RuntimeModelCatalog.MenuModels)
            {
                var menu = CreateModelReasoningMenu(model.Id, model.DisplayName);
                menu.IsEnabled &= model.Enabled;
                ModelSelectorFlyout.Items.Add(menu);
            }
            if (!_refreshingCatalog) RefreshRuntimeModels();
        }

        private async void RefreshRuntimeModels()
        {
            _refreshingCatalog = true;
            try
            {
                await RuntimeModelCatalog.RefreshAsync();
                if (_isNavigatedAway) return;
                if (_selectedModel == "auto" && !ServerConfig.HasReasoningProfilePreference())
                    ServerConfig.SetReasoningProfile(ServerConfig.GetThinkingModeEnabled() ? RuntimeModelCatalog.SmartEffort : RuntimeModelCatalog.FastEffort);
                SynchronizeRuntimeModels();
                NormalizeSelectedReasoningProfile();
                UpdateDesktopModelMenuSelection();
                if (_contextPolicyLabel != null) _contextPolicyLabel.Text = ContextPolicyDescription();
            }
            finally { _refreshingCatalog = false; }
        }

        private string ContextPolicyDescription()
        {
            var model = RuntimeModelCatalog.Resolve(_selectedModel);
            return UiText.Get("压缩阈值 ", "Compression threshold ", "壓縮閾值 ") + model.SoftLimit.ToString("N0") +
                UiText.Get(" · 上下文上限 ", " · Context limit ", " · 上下文上限 ") + model.HardLimit.ToString("N0");
        }

        private void NormalizeSelectedReasoningProfile()
        {
            if (_selectedModel == "auto" && !ServerConfig.HasReasoningProfilePreference()) return;
            string normalized = RuntimeModelCatalog.NormalizeProfile(_selectedModel, ServerConfig.GetReasoningProfile());
            if (!string.IsNullOrWhiteSpace(normalized)) ServerConfig.SetReasoningProfile(normalized);
        }
    }
}
