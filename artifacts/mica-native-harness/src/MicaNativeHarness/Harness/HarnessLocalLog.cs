using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Windows.Storage;

namespace MicaNativeHarness.Harness
{
    // All harness output stays inside this QA package's own LocalFolder.
    internal static class HarnessLocalLog
    {
        private static readonly object StageLock = new object();
        // Synchronous small append: the last reached stage survives a stalled dispatcher.
        public static void Stage(string stage)
        {
            lock (StageLock)
            {
                try
                {
                    string folder = System.IO.Path.Combine(ApplicationData.Current.LocalFolder.Path, "mica-native-harness");
                    System.IO.Directory.CreateDirectory(folder);
                    System.IO.File.AppendAllText(System.IO.Path.Combine(folder, "stages.log"),
                        DateTimeOffset.UtcNow.ToString("o") + " package=" + Windows.ApplicationModel.Package.Current.Id.Name +
                        " thread=" + Environment.CurrentManagedThreadId + " " + stage + Environment.NewLine);
                }
                catch (Exception error) { System.Diagnostics.Debug.WriteLine("QA stage write failed: " + error); }
            }
        }

        private static readonly List<string> Lines = new List<string>();

        public static void Line(string line)
        {
            lock (Lines)
            {
                Lines.Add(line);
            }
        }

        public static async Task<string> FlushAsync(string stamp)
        {
            string payload;
            lock (Lines)
            {
                payload = string.Join(Environment.NewLine, Lines.ToArray());
            }

            StorageFolder folder = await ApplicationData.Current.LocalFolder.CreateFolderAsync(
                "mica-native-harness", CreationCollisionOption.OpenIfExists);
            string fileName = "mica-stress-" + stamp + ".log";
            StorageFile file = await folder.CreateFileAsync(fileName, CreationCollisionOption.ReplaceExisting);
            await FileIO.WriteTextAsync(file, payload, Windows.Storage.Streams.UnicodeEncoding.Utf8);
            return file.Path;
        }
    }
}