using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using CX_RAI.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation.Metadata;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace CX_RAI.Views
{
    internal sealed class QuickAskLocal
    {
        private readonly SharedFileChatRequest draft;
        private readonly TextBox source, question;
        private readonly TextBlock status;
        private readonly Action refresh;
        private readonly StackPanel options = new StackPanel();
        private readonly TextBox preview = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 160 };
        private readonly HashSet<string> readable = new HashSet<string>(".txt .md .log .csv .tsv .srt .vtt .json .docx .xlsx .pptx .pdf".Split(' '), StringComparer.OrdinalIgnoreCase);

        internal QuickAskLocal(SharedFileChatRequest request, StackPanel panel, TextBox material, TextBox prompt, TextBlock error, Action changed)
        {
            draft = request; source = material; question = prompt; status = error; refresh = changed;
            var modes = new ComboBox { PlaceholderText = "本地操作", HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (string mode in new[] { "剪贴板与截图", "目录查找", "批量命名", "报销表", "图片打码", "日历草稿", "另存 Markdown", "系统设置", "会议决定" }) modes.Items.Add(mode);
            panel.Children.Add(modes); panel.Children.Add(options);
            modes.SelectionChanged += (sender, args) => Select(modes.SelectedItem as string);
            if (draft.SearchFolder != null) modes.SelectedIndex = draft.CreateHere ? 6 : 1;
        }

        private Button ActionButton(string label, Func<Task> work)
        {
            var button = new Button { Content = label, Margin = new Thickness(0, 3, 0, 3) };
            button.Click += async (sender, args) => { options.IsHitTestVisible = false; button.IsEnabled = false; try { status.Text = ""; await work(); } catch (Exception error) { status.Text = error.Message; } finally { button.IsEnabled = true; options.IsHitTestVisible = true; } };
            options.Children.Add(button); return button;
        }

        private void Material(string text) { source.Visibility = Visibility.Visible; source.Text = text; refresh(); }
        private static async Task<StorageFolder> PickFolder()
        { var picker = new FolderPicker(); picker.FileTypeFilter.Add("*"); return await picker.PickSingleFolderAsync(); }

        private async Task Save(string name, string text, StorageFolder target = null)
        {
            if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new InvalidDataException("请输入有效的文件名。");
            var folder = target ?? await PickFolder(); if (folder == null) return;
            var file = await folder.CreateFileAsync(name, CreationCollisionOption.GenerateUniqueName);
            await FileIO.WriteTextAsync(file, text); status.Text = file.Name;
        }

        private void Select(string kind)
        {
            options.Children.Clear(); preview.Text = ""; status.Text = "";
            if (kind == "剪贴板与截图")
            {
                if (DeviceCompatibilityService.IsWindows10OrLaterDesktop && DeviceCompatibilityService.WindowsBuildNumber >= 17763)
                    ActionButton("系统框选截图", async () => { if (!await Launcher.LaunchUriAsync(new Uri("ms-screenclip:"))) status.Text = "系统截屏不可用。"; });
                ActionButton("读取剪贴板", async () =>
                {
                    var data = Clipboard.GetContent();
                    if (data.Contains(StandardDataFormats.Bitmap))
                    {
                        if (draft.Files.Count >= 9) throw new InvalidDataException("最多 9 个附件。");
                        using (var input = await (await data.GetBitmapAsync()).OpenReadAsync())
                        {
                            if (input.Size > 20 * 1024 * 1024) throw new InvalidDataException("图片超过 20 MB。");
                            var file = await ApplicationData.Current.TemporaryFolder.CreateFileAsync("Screen.png", CreationCollisionOption.GenerateUniqueName);
                            using (var output = await file.OpenAsync(FileAccessMode.ReadWrite))
                            {
                                var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(input);
                                if ((long)decoder.PixelWidth * decoder.PixelHeight > 16000000) throw new InvalidDataException("图片超过 1600 万像素。");
                                using (var bitmap = await decoder.GetSoftwareBitmapAsync(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied))
                                {
                                    var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, output);
                                    encoder.SetSoftwareBitmap(bitmap); await encoder.FlushAsync();
                                }
                            }
                            draft.Files.Add(file); refresh();
                        }
                    }
                    else if (data.Contains(StandardDataFormats.Text)) Material(await data.GetTextAsync());
                    else status.Text = "剪贴板没有文字或图片。";
                });
                ActionButton("本地 OCR", async () => { var file = draft.Files.LastOrDefault(); if (file == null) return; Material(await ChatPage.RecognizeImageTextAsync(file)); });
                ActionButton("整理 PDF 断行", () => { Material(Regex.Replace(source.Text, @"(?<=\S)\r?\n(?=\S)", " ")); return Task.CompletedTask; });
                ActionButton("复制预览", () => { var data = new DataPackage(); data.SetText(source.Text); Clipboard.SetContent(data); return Task.CompletedTask; });
            }
            else if (kind == "目录查找")
            {
                var query = new TextBox { Header = draft.SearchFolder?.Name ?? "目录", PlaceholderText = "查找原文，例如：恢复出厂设置" }; options.Children.Add(query);
                ActionButton("选择目录", async () => { var folder = await PickFolder(); if (folder != null) { draft.SearchFolder = folder; query.Header = folder.Name; } });
                ActionButton("查找", async () =>
                {
                    var folder = draft.SearchFolder; if (folder == null || string.IsNullOrWhiteSpace(query.Text)) return;
                    string term = QuickAskFormats.SearchTerm(query.Text); if (term.Length == 0) return; var pending = new Queue<StorageFolder>(); pending.Enqueue(folder);
                    int checkedFiles = 0, scannedFolders = 0; var skipped = new List<string>(); var result = new StringBuilder();
                    while (pending.Count > 0 && scannedFolders++ < 60 && checkedFiles < 120 && result.Length < 24000)
                    {
                        var parent = pending.Dequeue(); IReadOnlyList<IStorageItem> items;
                        try { items = await parent.GetItemsAsync(0, 121); } catch { skipped.Add(parent.Name); continue; }
                        foreach (var item in items)
                        {
                            if (checkedFiles >= 120 || result.Length >= 24000) break;
                            if (((uint)item.Attributes & (0x400u | 0x1000u)) != 0) { skipped.Add(item.Name); continue; }
                            if (item is StorageFolder child) { if (pending.Count < 60) pending.Enqueue(child); else skipped.Add(child.Name); continue; }
                            var file = item as StorageFile; if (file == null) continue; checkedFiles++;
                            try
                            {
                                ShareTargetService.CheckAvailable(file);
                                if (!readable.Contains(file.FileType) || (await file.GetBasicPropertiesAsync()).Size > 2 * 1024 * 1024) { skipped.Add(file.Name); continue; }
                                string text = await Text(file); int hit = text.IndexOf(term, StringComparison.OrdinalIgnoreCase); if (hit < 0) continue;
                                int start = Math.Max(0, hit - 60); string prefix = folder.Path.TrimEnd('\\') + "\\";
                                string location = !string.IsNullOrEmpty(folder.Path) && file.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? file.Path.Substring(prefix.Length) : file.Name;
                                result.AppendLine(location + ": " + text.Substring(start, Math.Min(text.Length - start, term.Length + 140)));
                                ActionButton("打开 · " + file.Name, async () => { await Launcher.LaunchFileAsync(file); });
                            }
                            catch { skipped.Add(file.Name); }
                        }
                        if (items.Count == 121) skipped.Add(parent.Name + "（只检查前 121 项）");
                    }
                    Material(result.ToString()); status.Text = "已检查 " + checkedFiles + " 个文件。" + (pending.Count > 0 || checkedFiles >= 120 || result.Length >= 24000 ? "达到本次检索上限。" : "") + " 跳过：" + string.Join("、", skipped.Take(25));
                });
            }
            else if (kind == "批量命名")
            {
                var rows = new StackPanel(); var batch = new List<Tuple<StorageFile, CheckBox, TextBox, string>>();
                ActionButton("选择原文件并预览", async () =>
                {
                    var picker = new FileOpenPicker(); picker.FileTypeFilter.Add("*"); var selection = await picker.PickMultipleFilesAsync(); if (selection.Count == 0) return;
                    rows.Children.Clear(); batch.Clear();
                    foreach (var file in selection.Take(20))
                    {
                        string suggestion = file.DateCreated.ToString("yyyy-MM-dd_") + file.Name;
                        if ((readable.Contains(file.FileType) || file.ContentType.StartsWith("image/")) && (await file.GetBasicPropertiesAsync()).Size <= 2 * 1024 * 1024 && file.IsAvailable)
                        {
                            try { var fields = QuickAskFormats.Receipt(await Text(file)); if (fields[0].Length > 0 && fields[1].Length > 0 && fields[3].Length > 0) suggestion = string.Join("_", fields[0].Replace('/', '-'), string.Concat(fields[1].Split(Path.GetInvalidFileNameChars())), fields[3]) + file.FileType; } catch { }
                        }
                        var check = new CheckBox { Content = file.Name, IsChecked = true }; var name = new TextBox { Text = suggestion };
                        rows.Children.Add(check); rows.Children.Add(name); batch.Add(Tuple.Create(file, check, name, file.Name));
                    }
                    status.Text = selection.Count > 20 ? "仅列出前 20 项。" : "";
                });
                options.Children.Add(rows);
                ActionButton("确认改名", async () =>
                {
                    var notes = new List<string>(); var selected = batch.Where(row => row.Item2.IsChecked == true).ToList();
                    foreach (var row in selected)
                    {
                        string target = row.Item3.Text.Trim();
                        if (target.Length == 0 || target.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || target.EndsWith(".") || selected.Any(other => other != row && string.Equals(other.Item3.Text.Trim(), target, StringComparison.OrdinalIgnoreCase))) { status.Text = "名称无效或冲突：" + target; return; }
                        var parent = await row.Item1.GetParentAsync();
                        if (row.Item1.Name != row.Item4 || parent != null && row.Item4 != target && await parent.TryGetItemAsync(target) != null) { status.Text = "名称已变或目标已存在：" + target; return; }
                    }
                    foreach (var row in selected)
                    {
                        try { if (row.Item3.Text.Trim() == row.Item4) continue; await QuickAskRename.Apply(row.Item1, row.Item3.Text.Trim()); row.Item2.IsChecked = false; notes.Add(row.Item1.Name); }
                        catch (Exception error) { notes.Add(row.Item4 + ": " + error.Message); }
                    }
                    status.Text = string.Join("\n", notes);
                });
                ActionButton("撤销本批改名", async () => status.Text = await QuickAskRename.Undo());
                ActionButton("保留新名称，清除撤销记录", () => { QuickAskRename.Finish(); status.Text = "已保留当前文件名。"; return Task.CompletedTask; });
            }
            else if (kind == "报销表")
            {
                preview.Header = "日期、商户、币种、金额（制表符分列）"; options.Children.Add(preview);
                ActionButton("从票据生成核对表", async () =>
                {
                    var rows = new List<string>(); var notes = new List<string>(); foreach (var file in draft.Files) { try { var fields = QuickAskFormats.Receipt(await Text(file)); rows.Add(string.Join("\t", fields)); if (fields.Any(string.IsNullOrWhiteSpace)) notes.Add(file.Name); } catch { rows.Add("\t\t\t"); notes.Add(file.Name); } } preview.Text = string.Join("\n", rows); status.Text = notes.Count > 0 ? "待核对：" + string.Join("、", notes) : "";
                });
                ActionButton("确认并导出 CSV", async () => await Save("报销表.csv", QuickAskFormats.Expenses(preview.Text)));
            }
            else if (kind == "日历草稿")
            {
                var title = new TextBox { Header = "事项", Text = (source.Text ?? "").Split('\n')[0] }; var date = new DatePicker(); var time = new TimePicker(); var reminder = new CheckBox { Content = "提前 15 分钟提醒" };
                var parsed = QuickAskFormats.CalendarDate(source.Text, DateTime.Today);
                if (parsed.HasValue) { date.Date = new DateTimeOffset(parsed.Value.Date); time.Time = parsed.Value.TimeOfDay; }
                else status.Text = "未识别到确定的日期，请选择日期和时间。";
                foreach (var control in new FrameworkElement[] { title, date, time, reminder, new TextBlock { Text = TimeZoneInfo.Local.DisplayName } }) options.Children.Add(control);
                ActionButton("确认并导出 ICS", async () =>
                {
                    if (string.IsNullOrWhiteSpace(title.Text)) return;
                    DateTime local = DateTime.SpecifyKind(date.Date.Date + time.Time, DateTimeKind.Unspecified);
                    if (TimeZoneInfo.Local.IsInvalidTime(local) || TimeZoneInfo.Local.IsAmbiguousTime(local)) throw new InvalidDataException("夏令时切换导致此时间不存在或不唯一。");
                    const string stamp = "yyyyMMdd'T'HHmmss'Z'";
                    string summary = title.Text.Replace("\\", "\\\\").Replace("\r", "").Replace("\n", "\\n").Replace(",", "\\,").Replace(";", "\\;");
                    var utc = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local)).UtcDateTime;
                    await Save("日程.ics", "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//CX RAI//Quick Ask//CN\r\nBEGIN:VEVENT\r\nUID:" + Guid.NewGuid().ToString("N") + "@cxrai\r\nDTSTAMP:" + DateTime.UtcNow.ToString(stamp) + "\r\nDTSTART:" + utc.ToString(stamp) + "\r\nSUMMARY:" + summary + "\r\n" + (reminder.IsChecked == true ? "BEGIN:VALARM\r\nACTION:DISPLAY\r\nDESCRIPTION:Reminder\r\nTRIGGER:-PT15M\r\nEND:VALARM\r\n" : "") + "END:VEVENT\r\nEND:VCALENDAR\r\n");
                });
            }
            else if (kind == "图片打码") QuickAskRedaction.Add(options, draft, status);
            else if (kind == "另存 Markdown")
            {
                var folder = draft.SearchFolder;
                var name = new TextBox { Header = folder == null ? "文件名" : "保存到：" + folder.Path, Text = "交接说明.md" }; options.Children.Add(name);
                preview.Header = "文件内容"; preview.Text = source.Text; options.Children.Add(preview);
                ActionButton("确认另存副本", () => Save(name.Text.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? name.Text : name.Text + ".md", preview.Text, folder));
            }
            else if (kind == "系统设置") { foreach (var entry in new[] { Tuple.Create("麦克风隐私", "privacy-microphone"), Tuple.Create("声音", "sound"), Tuple.Create("显示", "display") }) ActionButton(entry.Item1, async () => { var uri = new Uri("ms-settings:" + entry.Item2); if (await Launcher.QueryUriSupportAsync(uri, LaunchQuerySupportType.Uri) != LaunchQuerySupportStatus.Available || !await Launcher.LaunchUriAsync(uri)) status.Text = "此系统不支持该设置页。"; }); }
            else if (kind == "会议决定") { question.Text = "根据所选字幕或转写，列出决定、责任人、截止日期和原文时间戳。不确定的留空；不编造发言人或时间。"; }
        }

        private static async Task<string> Text(StorageFile file)
        {
            if (file.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) return await ChatPage.RecognizeImageTextAsync(file);
            if (new[] { ".docx", ".xlsx", ".pptx", ".pdf" }.Contains(file.FileType.ToLowerInvariant())) return await DocumentTextExtractor.ExtractTextAsync(file);
            return await FileIO.ReadTextAsync(file);
        }

    }
}
