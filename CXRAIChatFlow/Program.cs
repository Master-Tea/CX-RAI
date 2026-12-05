using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Windows.Storage;

namespace CXRAIChatFlow
{
    internal static class Program
    {
        private const string RaiOrigin = "https://rai.rick.sarl";
        private const string WindowTitle = "CX RAI · ChatFlow";

        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                string cache = ApplicationData.Current.LocalCacheFolder.Path;
                string[] context = ReadContext(Path.Combine(cache, "chatflow-request.json"));
                using (var window = new Form { Text = WindowTitle, ClientSize = new Size(1240, 800), StartPosition = FormStartPosition.CenterScreen })
                using (var web = new WebView2 { Dock = DockStyle.Fill })
                {
                    window.Controls.Add(web);
                    window.Shown += async (sender, args) =>
                    {
                        try { await OpenCanvasAsync(web, Path.Combine(cache, "ChatFlowWebView"), context); }
                        catch (Exception) when (window.IsDisposed || window.Disposing) { }
                        catch (Exception error)
                        {
                            string message = error is WebView2RuntimeNotFoundException
                                ? "Microsoft Edge WebView2 Runtime is required to open ChatFlow."
                                : "ChatFlow could not open. " + error.Message;
                            MessageBox.Show(window, message, WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            window.Close();
                        }
                    };
                    Application.Run(window);
                }
            }
            catch (IOException error)
            {
                MessageBox.Show(error.Message, WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private static string[] ReadContext(string path)
        {
            if (!File.Exists(path)) return new[] { "", "" };
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Delete, 4096, FileOptions.DeleteOnClose))
            using (var reader = new StreamReader(stream))
            {
                if (stream.Length > 4096) return new[] { "", "" };
                var context = new JavaScriptSerializer().Deserialize<string[]>(reader.ReadToEnd());
                return context != null && context.Length == 2 ? context : new[] { "", "" };
            }
        }

        private static async Task OpenCanvasAsync(WebView2 web, string dataPath, string[] context)
        {
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: dataPath);
            if (web.IsDisposed) return;
            await web.EnsureCoreWebView2Async(environment);
            if (web.IsDisposed) return;
            var core = web.CoreWebView2;
            core.Settings.IsWebMessageEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            string selection = new JavaScriptSerializer().Serialize(context);
            await core.AddScriptToExecuteOnDocumentCreatedAsync(@"(() => {
                if (window !== window.top || location.origin !== 'https://rai.rick.sarl' || location.pathname !== '/') return;
                const [sessionId, email] = " + selection + @";
                document.addEventListener('DOMContentLoaded', () => {
                    if (typeof loadSession !== 'function' || typeof toggleSessionCanvas !== 'function') return;
                    let notified = false;
                    const open = async () => {
                        if (!appState.user || !appState.confirmedCacheUserId ||
                            !document.body.classList.contains('home-screen-active') ||
                            document.documentElement.dataset.raiAuthState !== 'authenticated') return;
                        if (appState.currentSession) { observer.disconnect(); return; }
                        if (email && String(appState.user.email || '').toLowerCase() !== email.toLowerCase()) {
                            if (!notified) {
                                notified = true;
                                showToast(isChineseLanguage(appState.language)
                                    ? '请登录 CX RAI 当前使用的账号以打开原对话。'
                                    : 'Sign in to the same account as CX RAI to open this conversation.');
                            }
                            return;
                        }
                        observer.disconnect();
                        if (sessionId) await loadSession(sessionId);
                        if (!sessionId || String(appState.currentSession?.id || '') === sessionId) await toggleSessionCanvas(true);
                    };
                    const observer = new MutationObserver(() => { void open(); });
                    observer.observe(document.body, { attributes: true, attributeFilter: ['class'] });
                    observer.observe(document.documentElement, { attributes: true, attributeFilter: ['data-rai-auth-state'] });
                    void open();
                }, { once: true });
            })();");
            if (!web.IsDisposed) core.Navigate(RaiOrigin + "/");
        }
    }
}
