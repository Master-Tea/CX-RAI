using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CX_RAI.Services;
using Windows.Storage;

namespace CX_RAI
{
    internal static class QuickAskLocalProbe
    {
        private static void Require(bool value, string name) { if (!value) throw new InvalidOperationException(name); }

        internal static async Task Run(IReadOnlyList<IStorageItem> items, bool createHere)
        {
            var root = ApplicationData.Current.LocalFolder;
            if (items[0] is StorageFolder folder)
            {
                await ShareTargetService.Instance.StageFolderAsync(folder, createHere);
                var selected = await ShareTargetService.Instance.GetPendingFileAsync();
                Require(selected.SearchFolder.Name == folder.Name && selected.Files.Count == 0 && selected.CreateHere == createHere, "selected directory grant and action");
                await ShareTargetService.Instance.DeleteStagingFolderAsync(selected.StagingFolder);
                if (createHere) return;
                var renamed = await root.TryGetItemAsync("modified.txt") as StorageFile;
                Require(renamed != null, "renamed file missing across activations");
                await FileIO.WriteTextAsync(renamed, "two");
                var edited = await QuickAskRename.Undo(); Require(edited.Contains("文件已变化"), "edited file: " + edited);
                Require(await root.TryGetItemAsync("source.txt") == null && await FileIO.ReadTextAsync(renamed) == "two", "undo must not change an edited file");
                await FileIO.WriteTextAsync(renamed, "one");
                var conflict = await root.CreateFileAsync("source.txt");
                var conflicted = await QuickAskRename.Undo(); Require(conflicted.Contains("modified.txt"), "conflicting name: " + conflicted);
                Require(await root.TryGetItemAsync("modified.txt") != null, "undo must not overwrite a new file");
                await conflict.DeleteAsync();
                var restored = await QuickAskRename.Undo(); Require(restored == "已撤销", "persistent undo: " + restored);
                Require(await FileIO.ReadTextAsync(await root.GetFileAsync("source.txt")) == "one", "persistent undo must restore the original name");
                return;
            }
            var service = ShareTargetService.Instance;
            var files = items.OfType<StorageFile>().ToList();
            await service.StageAsync(files, "first"); await service.StageAsync(files, "second");
            var keys = new HashSet<string>();
            foreach (var expected in new[] { "first", "second" })
            {
                var draft = await service.GetPendingFileAsync();
                Require(draft.Text == expected && keys.Add(draft.StagingFolder.Name), "distinct ordered drafts");
                Require(draft.Files.Select(file => file.Name).SequenceEqual(files.Select(file => file.Name)), "file order");
                foreach (var staged in draft.Files) Require(await FileIO.ReadTextAsync(staged) == "isolated QA", "staged contents");
                await service.DeleteStagingFolderAsync(draft.StagingFolder);
            }
            Require(await service.GetPendingFileAsync() == null, "empty inbox");
            if (files.Count != 2) return;
            var input = new Windows.UI.Xaml.Controls.TextBox { Text = "before original after" }; input.Select(7, 8);
            Require(!Views.QuickAskDialog.ReplaceSelection(input, input.Text, 0, 6, "bad"), "reject stale selection");
            Require(Views.QuickAskDialog.ReplaceSelection(input, input.Text, 7, 8, "edited") && input.Text == "before edited after", "replace selected range only");
            var original = await root.CreateFileAsync("source.txt"); await FileIO.WriteTextAsync(original, "one");
            await QuickAskRename.Apply(original, "modified.txt");
            Require(await root.TryGetItemAsync("modified.txt") != null, "confirmed rename");
            var date = QuickAskFormats.CalendarDate("下周三下午三点前交稿", new DateTime(2026, 11, 21));
            Require(date == new DateTime(2026, 11, 25, 15, 0, 0), "relative date and hour");
            Require(!QuickAskFormats.CalendarDate("2026-02-31 12:01", DateTime.Today).HasValue, "invalid date");
            var receipt = QuickAskFormats.Receipt("2026-11-21\nMerchant: Tea\nTotal USD 2.50");
            Require(QuickAskFormats.SearchTerm("哪份说明书写过恢复出厂设置？") == "恢复出厂设置" && QuickAskFormats.SearchTerm("上次提到保修两年的报价在哪？") == "保修两年" && QuickAskFormats.SearchTerm("原文“Two years”") == "Two years", "offline natural-language folder search");
            Require(receipt.SequenceEqual(new[] { "2026-11-21", "Tea", "USD", "2.50" }), "receipt fields");
            var csv = QuickAskFormats.Expenses(string.Join("\t", receipt) + "\n2026-11-21\tTea\tusd\t2.5\n2026-11-21\t=vendor\tEUR\t0.01\n2026-11-21\tUnknown\t$\t7");
            Require(csv.Contains("合计,USD,2.50") && csv.Contains("合计,EUR,0.01") && csv.Contains("疑似重复") && csv.Contains("'=vendor") && !csv.Contains("合计,$"), "reviewed currency totals");
        }
    }
}
