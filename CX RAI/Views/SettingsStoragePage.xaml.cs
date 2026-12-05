using System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using CX_RAI.Services;

namespace CX_RAI.Views
{
    public sealed partial class SettingsStoragePage : Page
    {
        public SettingsStoragePage() { InitializeComponent(); NavigationCacheMode = NavigationCacheMode.Enabled; }
        private bool _loadingAttachmentCache;
        private int _attachmentCacheLoad;
        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (SettingsPageNavigation.IsPreloading) return;
            SettingsPageNavigation.SetTitle(UiText.T("缓存与存储"));
            SafeWorkspaceHeading.Text = UiText.Get("默认安全工作区", "Default safe workspace", "預設安全工作區");
            SafeWorkspaceDescription.Text = UiText.Get("未选择其他目录时，AI 可在此目录内读写、生成、编辑和删除文件，无需逐次确认。命令、脚本、提权及目录外操作仍需授权。工作区文件不会随缓存自动清理；每个账号和服务器独立保存。",
                "AI can read, write, create, edit and delete files here without repeated confirmation when no other folder is selected. Commands, scripts, elevation and operations outside it still require permission. Workspace files are kept separately for each account and server, and are not removed by cache cleanup.",
                "未選擇其他目錄時，AI 可在此目錄內操作檔案，無需逐次確認。命令、指令碼、提權及目錄外操作仍需授權。工作區不會隨快取自動清理。");
            OpenSafeWorkspaceButton.Content = UiText.Get("打开工作区", "Open workspace", "開啟工作區");
            try { SafeWorkspacePath.Text = (await SafeWorkspaceService.GetDefaultFolderAsync()).Path; }
            catch { SafeWorkspacePath.Text = UiText.Get("暂时无法打开工作区，请检查可用存储空间。", "Workspace is unavailable. Check free storage space.", "暫時無法開啟工作區，請檢查可用儲存空間。"); }
            _loadingAttachmentCache = true;
            AttachmentCacheAutoClean.IsOn = AttachmentCacheService.AutoClean;
            _loadingAttachmentCache = false;
            await LoadAttachmentCacheAsync();
        }
        private async void OpenSafeWorkspaceButton_Click(object sender, RoutedEventArgs e)
        {
            try { await Windows.System.Launcher.LaunchFolderAsync(await SafeWorkspaceService.GetDefaultFolderAsync()); }
            catch { await ShowMessageAsync(UiText.Get("默认安全工作区", "Default safe workspace", "預設安全工作區"), UiText.Get("暂时无法打开工作区，请检查可用存储空间。", "Workspace is unavailable. Check free storage space.", "暫時無法開啟工作區，請檢查可用儲存空間。")); }
        }
        private async System.Threading.Tasks.Task LoadAttachmentCacheAsync()
        {
            int version = ++_attachmentCacheLoad;
            string path = AttachmentCacheService.FolderPath;
            try
            {
                long bytes = await AttachmentCacheService.SizeAsync();
                if (version != _attachmentCacheLoad || path != AttachmentCacheService.FolderPath) return;
                AttachmentCachePathText.Text = path;
                AttachmentCacheSizeText.Text = UiText.Format("附件缓存：{0:F1} MB", bytes / (1024.0 * 1024.0));
            }
            catch { if (version == _attachmentCacheLoad) AttachmentCacheSizeText.Text = UiText.T("暂时无法读取附件缓存大小。"); }
        }
        private void AttachmentCacheAutoClean_Toggled(object sender, RoutedEventArgs e)
        {
            if (_loadingAttachmentCache || SettingsPageNavigation.IsPreloading) return;
            AttachmentCacheService.AutoClean = AttachmentCacheAutoClean.IsOn;
            if (AttachmentCacheAutoClean.IsOn) _ = AttachmentCacheService.CleanExpiredAsync();
        }
        private async void ClearAttachmentCacheButton_Click(object sender, RoutedEventArgs e)
        {
            if (await ConfirmAsync(UiText.T("清除附件缓存"), UiText.T("仅清除此账号的本机附件副本，不删除原始文件或服务器附件。正在生成或使用的文件会保留。"), UiText.T("清除")) != ContentDialogResult.Primary) return;
            ClearAttachmentCacheButton.IsEnabled = false;
            try
            {
                int count = await AttachmentCacheService.ClearAsync();
                await LoadAttachmentCacheAsync();
                await ShowMessageAsync(UiText.T("附件缓存已清除"), UiText.T("已清除 ") + count + UiText.T(" 个本地缓存文件。"));
            }
            catch { await ShowMessageAsync(UiText.T("清除附件缓存"), UiText.T("部分附件暂时无法清除，请稍后重试。")); }
            finally { ClearAttachmentCacheButton.IsEnabled = true; }
        }
        private async void ClearImageCacheButton_Click(object sender, RoutedEventArgs e)
        {
            if (await ConfirmAsync(UiText.T("清除图片缓存"), UiText.Get("将删除联网搜索图片、生成图片和 Mermaid 图表缓存。已保存的下载图片不受影响。", "Remove cached search images, generated images and Mermaid diagrams. Saved downloads are unaffected.", "將刪除搜尋圖片、生成圖片和 Mermaid 圖表快取。已儲存的下載圖片不受影響。"), UiText.T("清除")) != ContentDialogResult.Primary) return;
            ClearImageCacheButton.IsEnabled = false; ClearImageCacheButton.Content = UiText.T("正在清除...");
            try { int count = await ChatService.Instance.ClearGeneratedImageCacheAsync(); count += await Helpers.MermaidRenderer.ClearCacheAsync(); await ShowMessageAsync(UiText.T("图片缓存已清除"), UiText.T("已清除 ") + count + UiText.T(" 个本地缓存文件。")); }
            finally { ClearImageCacheButton.IsEnabled = true; ClearImageCacheButton.Content = UiText.T("清除图片缓存"); }
        }
        private async void ClearTextCacheButton_Click(object sender, RoutedEventArgs e)
        {
            if (await ConfirmAsync(UiText.T("清除文字消息缓存"), UiText.T("将删除本机缓存的历史对话消息，不会删除服务器上的对话。"), UiText.T("清除")) != ContentDialogResult.Primary) return;
            ClearTextCacheButton.IsEnabled = false; ClearTextCacheButton.Content = UiText.T("正在清除...");
            try { int count = await ChatService.Instance.ClearSessionMessagesCacheAsync(); await ShowMessageAsync(UiText.T("文字消息缓存已清除"), UiText.T("已清除 ") + count + UiText.T(" 个本地缓存文件。")); }
            finally { ClearTextCacheButton.IsEnabled = true; ClearTextCacheButton.Content = UiText.T("清除文字消息缓存"); }
        }
        private async void ClearCustomLocalChatCacheButton_Click(object sender, RoutedEventArgs e)
        {
            if (await ConfirmAsync(UiText.T("清除第三方模型对话缓存"), UiText.T("将删除本机保存的所有第三方模型对话。此操作不会访问 RAI 服务器。"), UiText.T("清除")) != ContentDialogResult.Primary) return;
            ClearCustomLocalChatCacheButton.IsEnabled = false; ClearCustomLocalChatCacheButton.Content = UiText.T("正在清除...");
            try
            {
                int count = await CustomLocalChatService.Instance.ClearAsync();
                var rootFrame = Window.Current.Content as Frame;
                if (rootFrame?.Content is MainPage mainPage)
                    await mainPage.RefreshCustomLocalSessionsAsync();
                await ShowMessageAsync(UiText.T("第三方模型对话缓存已清除"), UiText.T("已清除 ") + count + UiText.T(" 个本地缓存文件。"));
            }
            finally { ClearCustomLocalChatCacheButton.IsEnabled = true; ClearCustomLocalChatCacheButton.Content = UiText.T("清除第三方模型对话缓存"); }
        }
        private void BackButton_Click(object sender, RoutedEventArgs e) { if (Frame.CanGoBack) Frame.GoBack(); }
        private static async System.Threading.Tasks.Task<ContentDialogResult> ConfirmAsync(string title, string content, string primary) => await new ContentDialog { Title = title, Content = content, PrimaryButtonText = primary, SecondaryButtonText = UiText.T("取消"), DefaultButton = ContentDialogButton.Secondary }.ShowAsync();
        private static async System.Threading.Tasks.Task ShowMessageAsync(string title, string content) => await new ContentDialog { Title = title, Content = content, CloseButtonText = UiText.T("确定") }.ShowAsync();
    }
}
