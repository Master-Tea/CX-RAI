using System;
using Windows.ApplicationModel.Core;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using CX_RAI.Models;

namespace CX_RAI.Services
{
    /// <summary>
    /// 应用内显示模式：默认跟随系统，可强制浅色/深色。
    /// UWP 无法在运行时修改 Application.RequestedTheme，改为覆盖根 Frame 的 ElementTheme，
    /// 主题变化会沿可视树继承并触发 ActualThemeChanged，供视觉/云母服务刷新材质。
    /// </summary>
    public static class AppThemeService
    {
        public static ElementTheme GetRequestedTheme()
        {
            switch (ServerConfig.GetAppThemeMode())
            {
                case "light": return ElementTheme.Light;
                case "dark": return ElementTheme.Dark;
                default: return ElementTheme.Default;
            }
        }

        /// <summary>当前是否处于深色显示（无显式设置时回退系统主题）。</summary>
        public static bool IsDarkThemeActive()
        {
            switch (ServerConfig.GetAppThemeMode())
            {
                case "dark": return true;
                case "light": return false;
                default: return Application.Current.RequestedTheme == ApplicationTheme.Dark;
            }
        }

        /// <summary>启动/创建窗口时应用；需在页面加载前调用，保证首帧主题正确。</summary>
        public static void Apply(Frame rootFrame)
        {
            if (rootFrame == null)
                return;

            rootFrame.RequestedTheme = GetRequestedTheme();
        }

        /// <summary>切换显示模式后立即应用到所有窗口（含小窗口）。</summary>
        public static void ApplyToAllWindows()
        {
            try
            {
                foreach (CoreApplicationView view in CoreApplication.Views)
                {
                    if (view.Dispatcher.HasThreadAccess)
                        ApplyToCurrentWindow();
                    else
                        _ = view.Dispatcher.RunAsync(CoreDispatcherPriority.Normal, ApplyToCurrentWindow);
                }
            }
            catch
            {
            }
        }

        private static void ApplyToCurrentWindow()
        {
            Apply(Window.Current?.Content as Frame);
        }
    }
}
