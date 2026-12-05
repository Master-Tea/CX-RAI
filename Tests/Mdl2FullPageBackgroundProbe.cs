using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Markup;
using Windows.UI.Xaml.Media;
using CX_RAI.Models;
using CX_RAI.Services;
using CX_RAI.Views;

namespace CX_RAI
{
    internal sealed class FullPageBackgroundProbe
    {
        private static readonly string[] PreferenceKeys =
        {
            "RAI_AppThemeMode", "RAI_BackgroundMode", "RAI_BackgroundBrightness",
            "RAI_BackgroundBlurRadius", "RAI_BackgroundImageFile", "RAI_BackgroundShowInSidebar",
            "RAI_BackgroundShowInTitleBar", "RAI_SidebarAcrylicEnabled", "RAI_MaterialEffectMode"
        };
        private readonly StringBuilder results = new StringBuilder();
        private int assertions;
        private int failures;
        private int skipped;

        internal static Task RunAsync(Page qaRoot, Frame host, Action<Type> navigate, Action<string> report)
        {
            return new FullPageBackgroundProbe().RunCoreAsync(qaRoot, host, navigate, report);
        }

        private async Task RunCoreAsync(Page qaRoot, Frame host, Action<Type> navigate, Action<string> report)
        {
            var settings = ApplicationData.Current.LocalSettings.Values;
            var saved = new Dictionary<string, object>();
            foreach (string key in PreferenceKeys)
                if (settings.ContainsKey(key)) saved[key] = settings[key];
            Type previousPage = host.Content?.GetType() ?? typeof(MainPage);
            string previousImage = BackgroundPersonalizationService.GetImageFileName();
            StorageFile imageBackup = null;
            bool probeStarted = false;
            results.AppendLine("Native UWP background recovery probe " + DateTimeOffset.Now.ToString("o"));
            results.AppendLine("Actual MainPage and SettingsPersonalizationPage; production registration, SetImageAsync, SetMode, RefreshAll and theme service.");
            results.AppendLine("Reference brushes are independent native ThemeResource expressions in the same visual tree. No Style is assigned by this probe.");
            try
            {
                if (!UiStyleService.IsMdl2)
                {
                    Skip("The process uses Current. Launch the MDL2 QA identity to execute native recovery assertions.");
                    return;
                }
                report("Background probe running: native image, Acrylic and light/dark recovery...");
                if (!string.IsNullOrEmpty(previousImage))
                {
                    var original = await ApplicationData.Current.LocalFolder.TryGetItemAsync(previousImage) as StorageFile;
                    if (original != null)
                        imageBackup = await original.CopyAsync(ApplicationData.Current.TemporaryFolder, "qa-background-backup-" + Guid.NewGuid().ToString("N") + ".png");
                }
                StorageFile fixture = await CreateFixtureAsync();
                probeStarted = true;
                foreach (Type pageType in new[] { typeof(MainPage), typeof(SettingsPersonalizationPage) })
                {
                    BackgroundPersonalizationService.SetMode(BackgroundPersonalizationService.ModeDefault);
                    ServerConfig.SetSidebarAcrylicEnabled(false);
                    ServerConfig.SetMaterialEffectMode("off");
                    ServerConfig.SetBackgroundShowInSidebar(true);
                    ServerConfig.SetBackgroundShowInTitleBar(true);
                    BackgroundPersonalizationService.SetBrightness(1);
                    await BackgroundPersonalizationService.SetBackgroundBlurRadiusAsync(0);
                    SetTheme("light");
                    navigate(pageType);
                    await SettleAsync();
                    var page = host.Content as Page;
                    if (page == null || page.GetType() != pageType)
                        throw new InvalidOperationException("Could not navigate actual production page: " + pageType.Name);
                    var parent = page.Content as Panel;
                    if (parent == null) throw new InvalidOperationException("Production page content is no longer a Panel: " + pageType.Name);
                    var fixtureTree = (Grid)XamlReader.Load(@"<Grid xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                        xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' Width='8' Height='8' Opacity='0.01' IsHitTestVisible='False'
                        HorizontalAlignment='Right' VerticalAlignment='Bottom'>
                        <Grid x:Name='GridHeader' Tag='PageHeaderSurface' Background='{ThemeResource ApplicationPageBackgroundThemeBrush}'/>
                        <Border x:Name='BorderHeader' Tag='PageHeaderSurface' Background='{ThemeResource ApplicationPageBackgroundThemeBrush}'/>
                        <StackPanel x:Name='StackPanelHeader' Tag='PageHeaderSurface' Background='{ThemeResource ApplicationPageBackgroundThemeBrush}'/>
                        <Grid x:Name='GridSidebar' Tag='PageHeaderSurface' Background='{ThemeResource SystemControlBackgroundChromeMediumBrush}'/>
                        <Border x:Name='BorderSidebar' Tag='PageHeaderSurface' Background='{ThemeResource SystemControlBackgroundChromeMediumBrush}'/>
                        <StackPanel x:Name='StackPanelSidebar' Tag='PageHeaderSurface' Background='{ThemeResource SystemControlBackgroundChromeMediumBrush}'/>
                        <Border x:Name='PageReference' Background='{ThemeResource ApplicationPageBackgroundThemeBrush}'/>
                        <Border x:Name='ChromeReference' Background='{ThemeResource SystemControlBackgroundChromeMediumBrush}'/>
                    </Grid>");
                    parent.Children.Add(fixtureTree);
                    try
                    {
                        var targets = new List<Target>
                        {
                            new Target("Shell root Page", qaRoot, "page", false),
                            new Target(pageType.Name, page, "page", false)
                        };
                        foreach (string shape in new[] { "Grid", "Border", "StackPanel" })
                        {
                            var header = (FrameworkElement)fixtureTree.FindName(shape + "Header");
                            targets.Add(new Target(shape + " header", header, "header", false));
                            var sidebar = (FrameworkElement)fixtureTree.FindName(shape + "Sidebar");
                            BackgroundPersonalizationService.RegisterSidebarSurface(sidebar);
                            targets.Add(new Target(shape + " sidebar", sidebar, "sidebar", true));
                        }
                        if (page is MainPage)
                        {
                            foreach (string name in new[] { "SidebarPanel", "SidebarFooter" })
                            {
                                var sidebar = page.FindName(name) as FrameworkElement;
                                Check(sidebar != null && BackgroundPersonalizationService.IsSidebarSurface(sidebar), pageType.Name + "/" + name + " actual registered sidebar exists");
                                if (sidebar != null) targets.Add(new Target("Actual " + name, sidebar, "sidebar", true));
                            }
                            var title = page.FindName("TopBar") as FrameworkElement;
                            Check(title != null && BackgroundPersonalizationService.IsTitleBarSurface(title), "Actual MainPage title bar is registered");
                            if (title != null) targets.Add(new Target("Actual TopBar", title, "titlebar", true));
                        }
                        else
                        {
                            foreach (var child in parent.Children)
                                if (child is FrameworkElement element && (element.Tag as string) == "PageHeaderSurface")
                                    targets.Add(new Target("Actual personalization header", element, "header", false));
                        }
                        var pageReference = (Border)fixtureTree.FindName("PageReference");
                        var chromeReference = (Border)fixtureTree.FindName("ChromeReference");
                        results.AppendLine("PAGE " + pageType.Name + "; targets=" + targets.Count);
                        BackgroundPersonalizationService.RefreshHeaderSurfaces(page);
                        BackgroundPersonalizationService.RefreshAll();
                        await SettleAsync();
                        CheckRestored(targets, pageReference, chromeReference, "light baseline");
                        Color lightPage = NativeColor(pageReference.Background);
                        Color lightChrome = NativeColor(chromeReference.Background);

                        Check(await BackgroundPersonalizationService.SetImageAsync(fixture), pageType.Name + " production SetImageAsync accepted local PNG");
                        BackgroundPersonalizationService.SetMode(BackgroundPersonalizationService.ModeImage);
                        BackgroundPersonalizationService.RefreshAll();
                        await SettleAsync();
                        CheckImageState(targets, pageReference, chromeReference, "light image");
                        SetTheme("dark");
                        await SettleAsync();
                        CheckImageState(targets, pageReference, chromeReference, "dark image");
                        BackgroundPersonalizationService.SetMode(BackgroundPersonalizationService.ModeDefault);
                        BackgroundPersonalizationService.RefreshAll();
                        await SettleAsync();
                        CheckRestored(targets, pageReference, chromeReference, "dark after image opt-out");
                        if (!MaterialEffectService.IsHighContrastActive())
                        {
                            Check(!NativeColor(pageReference.Background).Equals(lightPage), "Native Page ThemeResource changes from light to dark");
                            Check(!NativeColor(chromeReference.Background).Equals(lightChrome), "Native Chrome ThemeResource changes from light to dark");
                        }
                        else Skip("High contrast owns the native palette; light/dark distinct-color assertions do not apply.");

                        SetTheme("light");
                        ServerConfig.SetMaterialEffectMode("on");
                        ServerConfig.SetSidebarAcrylicEnabled(true);
                        BackgroundPersonalizationService.RefreshAll();
                        await SettleAsync();
                        bool nativeAcrylic = BackgroundPersonalizationService.IsSidebarAcrylicSupported && MaterialEffectService.IsEnabled;
                        foreach (Target target in targets)
                            if (target.Kind == "sidebar")
                            {
                                if (nativeAcrylic)
                                    Check(GetBrush(target.Element) is AcrylicBrush, target.Name + " uses native AcrylicBrush");
                                else
                                    Check(GetBrush(target.Element) is SolidColorBrush, target.Name + " retains system-required solid fallback");
                            }
                        if (!nativeAcrylic) Skip("Native Acrylic is unavailable or disabled by system/high contrast; solid fallback checked.");
                        SetTheme("dark");
                        await SettleAsync();
                        ServerConfig.SetSidebarAcrylicEnabled(false);
                        ServerConfig.SetMaterialEffectMode("off");
                        BackgroundPersonalizationService.RefreshAll();
                        await SettleAsync();
                        CheckRestored(targets, pageReference, chromeReference, "dark after Acrylic opt-out");
                        SetTheme("light");
                        await SettleAsync();
                        CheckRestored(targets, pageReference, chromeReference, "light after all local backgrounds cleared");
                    }
                    finally { parent.Children.Remove(fixtureTree); }
                }
            }
            catch (Exception error)
            {
                failures++;
                results.AppendLine("FATAL " + error);
            }
            finally
            {
                try
                {
                    if (probeStarted)
                    {
                        BackgroundPersonalizationService.SetMode(BackgroundPersonalizationService.ModeDefault);
                        await BackgroundPersonalizationService.ClearImageAsync();
                        if (imageBackup != null && !string.IsNullOrEmpty(previousImage))
                            await imageBackup.CopyAsync(ApplicationData.Current.LocalFolder, previousImage, NameCollisionOption.ReplaceExisting);
                        foreach (string key in PreferenceKeys)
                        {
                            if (saved.TryGetValue(key, out object value)) settings[key] = value;
                            else settings.Remove(key);
                        }
                        AppThemeService.ApplyToAllWindows();
                        BackgroundPersonalizationService.RefreshForSystemEffectsChange();
                        navigate(previousPage);
                        await SettleAsync();
                    }
                    if (imageBackup != null) await imageBackup.DeleteAsync();
                }
                catch (Exception error) { failures++; results.AppendLine("CLEANUP FAILURE " + error); }
                string outcome = failures == 0 ? (assertions == 0 ? "SKIP" : "PASS") : "FAIL";
                results.AppendLine("RESULT=" + outcome + "; assertions=" + assertions + "; failures=" + failures + "; skipped=" + skipped);
                var resultFile = await ApplicationData.Current.LocalFolder.CreateFileAsync("qa-background-results.txt", CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(resultFile, results.ToString());
                report("Background probe " + outcome + ": " + assertions + " assertions, " + failures + " failures. " + resultFile.Path);
            }
        }

        private void CheckRestored(List<Target> targets, Border pageReference, Border chromeReference, string phase)
        {
            foreach (Target target in targets)
            {
                Color expected = NativeColor((target.Chrome ? chromeReference : pageReference).Background);
                Brush actual = GetBrush(target.Element);
                Check(actual is SolidColorBrush solid && solid.Color.Equals(expected), phase + "/" + target.Name + " native color expected=" + Format(expected) + " actual=" + Describe(actual));
                Check(ReferenceEquals(target.Element.ReadLocalValue(BackgroundProperty(target.Element)), DependencyProperty.UnsetValue), phase + "/" + target.Name + " Background local value is UnsetValue");
                Check(IsNativeState(target), phase + "/" + target.Name + " production NativeStyle state is true");
            }
        }

        private void CheckImageState(List<Target> targets, Border pageReference, Border chromeReference, string phase)
        {
            if (MaterialEffectService.IsHighContrastActive())
            {
                Check(!BackgroundPersonalizationService.IsCustomActive(), phase + " high contrast blocks the active image without clearing the preference");
                Check(BackgroundPersonalizationService.GetMode() == BackgroundPersonalizationService.ModeImage, phase + " image preference survives high contrast");
                CheckRestored(targets, pageReference, chromeReference, phase + " high contrast fallback");
                return;
            }
            Check(BackgroundPersonalizationService.IsCustomActive(), phase + " real image mode is active");
            foreach (Target target in targets)
            {
                Brush brush = GetBrush(target.Element);
                bool root = target.Element is Page page && BackgroundPersonalizationService.IsRootPage(page);
                Check(root ? brush is ImageBrush : brush is SolidColorBrush solid && solid.Color.A == 0,
                    phase + "/" + target.Name + (root ? " root owns ImageBrush" : " nested surface is transparent"));
            }
        }

        private static bool IsNativeState(Target target)
        {
            string fieldName = target.Kind == "page" ? "OriginalBackgrounds" : target.Kind == "sidebar"
                ? "OriginalSidebarBackgrounds" : target.Kind == "titlebar" ? "OriginalTitleBarBackgrounds" : "OriginalHeaderBackgrounds";
            var field = typeof(BackgroundPersonalizationService).GetField(fieldName, BindingFlags.Static | BindingFlags.NonPublic);
            object table = field?.GetValue(null);
            if (table == null) return false;
            object[] arguments = { target.Element, null };
            if (!(bool)table.GetType().GetMethod("TryGetValue").Invoke(table, arguments)) return false;
            return (bool)arguments[1].GetType().GetProperty("NativeStyle").GetValue(arguments[1]);
        }

        private static void SetTheme(string theme)
        {
            ServerConfig.SetAppThemeMode(theme);
            AppThemeService.ApplyToAllWindows();
            BackgroundPersonalizationService.RefreshAll();
        }

        private static async Task SettleAsync()
        {
            await Window.Current.Dispatcher.RunAsync(CoreDispatcherPriority.Low, () => { });
            await Task.Delay(100);
            BackgroundPersonalizationService.RefreshAll();
            (Window.Current.Content as FrameworkElement)?.UpdateLayout();
            await Task.Delay(60);
        }

        private static async Task<StorageFile> CreateFixtureAsync()
        {
            var file = await ApplicationData.Current.LocalFolder.CreateFileAsync("qa-background-fixture.png", CreationCollisionOption.ReplaceExisting);
            using (var stream = await file.OpenAsync(FileAccessMode.ReadWrite))
            {
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                var pixels = new byte[8 * 8 * 4];
                for (int index = 0; index < pixels.Length; index += 4)
                { pixels[index] = 160; pixels[index + 1] = 100; pixels[index + 2] = 40; pixels[index + 3] = 255; }
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, 8, 8, 96, 96, pixels);
                await encoder.FlushAsync();
            }
            return file;
        }

        private void Check(bool condition, string message)
        {
            assertions++;
            if (!condition) failures++;
            results.AppendLine((condition ? "PASS " : "FAIL ") + message);
        }
        private void Skip(string reason) { skipped++; results.AppendLine("SKIP " + reason); }
        private static Brush GetBrush(FrameworkElement element)
        {
            if (element is Page page) return page.Background;
            if (element is Border border) return border.Background;
            return (element as Panel)?.Background;
        }
        private static DependencyProperty BackgroundProperty(FrameworkElement element)
        {
            if (element is Page) return Control.BackgroundProperty;
            if (element is Border) return Border.BackgroundProperty;
            return Panel.BackgroundProperty;
        }
        private static Color NativeColor(Brush brush)
        {
            if (brush is SolidColorBrush solid) return solid.Color;
            throw new InvalidOperationException("Native reference did not resolve to a SolidColorBrush: " + Describe(brush));
        }
        private static string Describe(Brush brush) => brush is SolidColorBrush solid ? Format(solid.Color) : brush?.GetType().FullName ?? "null";
        private static string Format(Color color) => "#" + color.A.ToString("X2") + color.R.ToString("X2") + color.G.ToString("X2") + color.B.ToString("X2");
        private sealed class Target
        {
            internal readonly string Name;
            internal readonly FrameworkElement Element;
            internal readonly string Kind;
            internal readonly bool Chrome;
            internal Target(string name, FrameworkElement element, string kind, bool chrome)
            { Name = name; Element = element; Kind = kind; Chrome = chrome; }
        }
    }
}
