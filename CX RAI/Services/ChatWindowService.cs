using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Windows.ApplicationModel.Core;
using Windows.System.Profile;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using CX_RAI.Models;
using CX_RAI.Views;

namespace CX_RAI.Services
{
    public static class ChatWindowService
    {
        private static readonly object OpenViewsLock = new object();
        private static readonly Dictionary<int, CoreDispatcher> OpenViewDispatchers = new Dictionary<int, CoreDispatcher>();

        public static bool IsSupported => DeviceCompatibilityService.UseDesktopWinUi;

        public static bool HasOpenWindows { get { lock (OpenViewsLock) return OpenViewDispatchers.Count > 0; } }

        public static async Task<bool> OpenAsync(SessionInfo session)
        {
            if (!IsSupported || string.IsNullOrEmpty(session?.Id))
                return false;

            int viewId = 0;
            try
            {
                var newView = CoreApplication.CreateNewView();
                await newView.Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    App.EnsureAppearanceResources();
                    var frame = new Frame();
                    Window.Current.Content = frame;
                    UserActivityUi.Attach(frame);
                    AppThemeService.Apply(frame);
                    Windows11VisualStyleService.InitializeWindow(frame);
                    BackgroundPersonalizationService.Initialize(frame);
                    frame.Navigate(typeof(ChatPage), session);
                    ApplicationView.GetForCurrentView().Title = string.IsNullOrWhiteSpace(session.Title)
                        ? "CX RAI"
                        : session.Title;
                    viewId = ApplicationView.GetForCurrentView().Id;
                    lock (OpenViewsLock)
                        OpenViewDispatchers[viewId] = Window.Current.Dispatcher;
                    ApplicationView.GetForCurrentView().Consolidated += (sender, args) =>
                    {
                        lock (OpenViewsLock)
                            OpenViewDispatchers.Remove(viewId);
                        Window.Current.Close();
                    };
                    Window.Current.Activate();
                });

                // 小窗口：以独立视图显示，随后调整为小尺寸并再次激活，
                // 确保小窗口位于所有应用之上（宠物点击场景下主窗口可能被遮挡）
                int anchorViewId = ApplicationView.GetForCurrentView().Id;
                bool shown = await ApplicationViewSwitcher.TryShowAsStandaloneAsync(
                    viewId, ViewSizePreference.UseNone, anchorViewId, ViewSizePreference.UseNone);
                if (shown)
                {
                    await ResizeViewAsync(viewId, new Windows.Foundation.Size(460, 680));
                    await ActivateViewForegroundAsync(viewId);
                }
                else
                    await CloseViewAsync(viewId);
                return shown;
            }
            catch
            {
                if (viewId != 0)
                    await CloseViewAsync(viewId);
                return false;
            }
        }

        /// <summary>调整独立视图的窗口尺寸（小窗口）。</summary>
        private static async Task ResizeViewAsync(int viewId, Windows.Foundation.Size size)
        {
            CoreDispatcher dispatcher;
            lock (OpenViewsLock)
            {
                if (!OpenViewDispatchers.TryGetValue(viewId, out dispatcher))
                    return;
            }
            try
            {
                await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    try
                    {
                        // TryResizeView 在 14393 上不存在：先做 API 存在性检查（低版本跳过缩放）
                        if (Windows.Foundation.Metadata.ApiInformation.IsMethodPresent(
                            "Windows.UI.ViewManagement.ApplicationView", "TryResizeView"))
                            ApplicationView.GetForCurrentView().TryResizeView(size);
                    }
                    catch
                    {
                    }
                });
            }
            catch
            {
            }
        }

        /// <summary>窗口显示完成后再次激活，确保其位于前台（最上层）。</summary>
        private static async Task ActivateViewForegroundAsync(int viewId)
        {
            CoreDispatcher dispatcher;
            lock (OpenViewsLock)
            {
                if (!OpenViewDispatchers.TryGetValue(viewId, out dispatcher))
                    return;
            }
            // 等窗口完成首次显示后再激活，避免激活被显示流程覆盖
            await Task.Delay(200);
            try
            {
                await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    try
                    {
                        Window.Current.Activate();
                    }
                    catch
                    {
                    }
                });
            }
            catch
            {
            }
        }

        public static async Task CloseAllAsync()
        {
            List<int> viewIds;
            lock (OpenViewsLock)
                viewIds = new List<int>(OpenViewDispatchers.Keys);

            foreach (int viewId in viewIds)
                await CloseViewAsync(viewId);
        }

        private static async Task CloseViewAsync(int viewId)
        {
            CoreDispatcher dispatcher;
            lock (OpenViewsLock)
            {
                if (!OpenViewDispatchers.TryGetValue(viewId, out dispatcher))
                    return;
                OpenViewDispatchers.Remove(viewId);
            }

            try
            {
                await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => Window.Current.Close());
            }
            catch
            {
                // The view may already have been closed by the user or the system.
            }
        }
    }
}
