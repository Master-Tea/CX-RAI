using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using CX_RAI.Views;
using Windows.Storage;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Path = Windows.UI.Xaml.Shapes.Path;

namespace CX_RAI
{
    internal static class MainPageStartupNativeProbe
    {
        internal static async Task RunAsync()
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var log = new StringBuilder("Actual authenticated MainPage constructor/Loaded and production login navigation; isolated synthetic session, no network capability.\n");
            var original = Window.Current.Content;
            var root = new Frame();
            try
            {
                Window.Current.Content = root;
                var imageDescriptor = await CX_RAI.Services.SkillRegistryService.Instance.FindAsync("image_generation");
                string imageSkill = await CX_RAI.Services.SkillRegistryService.Instance.ReadContentAsync("image_generation");
                if (imageDescriptor == null || !imageDescriptor.IsOfficial || !imageDescriptor.IsEnabled ||
                    imageSkill == null || !imageSkill.Contains("gpt-image-2.6-sunburst") || !imageSkill.Contains("2048x2048") || !imageSkill.Contains("reference_image_file_ids"))
                    throw new Exception("Bundled image_generation skill was not readable through the production registry");
                log.AppendLine("PASS production skill registry and packaged image_generation content: 2.6 models, 2K and references");
                for (int pass = 0; pass < 3; pass++)
                {
                    if (!root.Navigate(typeof(LoginPage))) throw new Exception("LoginPage navigation failed");
                    var login = (LoginPage)root.Content;
                    bool opened = await (Task<bool>)typeof(LoginPage).GetMethod("OpenMainPageAsync", flags).Invoke(login, null);
                    if (!opened || !(root.Content is MainPage)) throw new Exception("Authenticated login handoff failed");
                    var main = (MainPage)root.Content;
                    for (int tick = 0; tick < 100 && !(bool)typeof(MainPage).GetField("_initialized", flags).GetValue(main); tick++)
                        await Task.Delay(50);
                    if (!(bool)typeof(MainPage).GetField("_initialized", flags).GetValue(main)) throw new Exception("MainPage Loaded did not complete");
                    var factory = typeof(MainPage).GetMethod("CreateSidebarQrScannerIcon", flags);
                    var first = (Path)factory.Invoke(main, null);
                    var second = (Path)typeof(MainPage).GetMethod("CloneCompactSidebarIcon", flags).Invoke(main, new object[] { first, 6 });
                    var container = new Grid();
                    container.Children.Add(first); container.Children.Add(second);
                    if (ReferenceEquals(first.Data, second.Data)) throw new Exception("Shared Geometry owner");
                    log.AppendLine("PASS login handoff, authenticated constructor, Loaded, independent QR/animation Geometry: " + pass);
                }
                root.Navigate(typeof(LoginPage));
                log.AppendLine("PASS TOTAL 3 production login/main navigation cycles");
            }
            catch (Exception error) { log.AppendLine("FAIL " + error); }
            finally
            {
                Window.Current.Content = original;
                File.WriteAllText(System.IO.Path.Combine(ApplicationData.Current.LocalFolder.Path, "qa-main-startup-results.txt"), log.ToString());
            }
        }
    }
}
