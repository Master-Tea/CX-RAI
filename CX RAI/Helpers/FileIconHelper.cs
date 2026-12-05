using System;
using System.IO;

namespace CX_RAI.Helpers
{
    /// <summary>
    /// 文件类型使用 Windows 自带 Segoe MDL2 Assets，不复制或打包第三方文件图标。
    /// </summary>
    public static class FileIconHelper
    {
        public static string GetIconGlyph(string fileName)
        {
            string extension = GetExtension(fileName);
            switch (extension)
            {
                case ".docx":
                case ".doc":
                case ".dotx":
                case ".dot":
                case ".odt":
                case ".pdf":
                case ".md":
                case ".markdown":
                case ".rtf":
                case ".txt":
                case ".log":
                case ".ini":
                case ".conf":
                case ".yaml":
                case ".yml":
                case ".json":
                case ".xml":
                case ".html":
                case ".htm": return "\uE8A5"; // Document
                case ".xls":
                case ".xlsx":
                case ".xlsm":
                case ".xltx":
                case ".xlt":
                case ".ods":
                case ".csv":
                case ".tsv": return "\uE8A9"; // ViewAll: spreadsheet grid
                case ".ppt":
                case ".pptx":
                case ".potx":
                case ".pot":
                case ".odp": return "\uE786"; // Slideshow
                case ".exe":
                case ".msi":
                case ".bat":
                case ".cmd":
                case ".com":
                case ".appx":
                case ".appxbundle":
                case ".msix":
                case ".msixbundle": return "\uE71D"; // AllApps
                case ".mp3":
                case ".wav":
                case ".m4a":
                case ".ogg":
                case ".flac":
                case ".aac":
                case ".wma":
                case ".mid":
                case ".midi":
                case ".opus": return "\uE8D6"; // Audio
                case ".png":
                case ".jpg":
                case ".jpeg":
                case ".gif":
                case ".bmp":
                case ".webp":
                case ".ico":
                case ".tiff":
                case ".tif":
                case ".heic":
                case ".heif": return "\uE8B9"; // Picture
                case ".mp4":
                case ".mkv":
                case ".avi":
                case ".mov":
                case ".webm":
                case ".flv":
                case ".m4v":
                case ".ts":
                case ".mpg":
                case ".mpeg":
                case ".3gp":
                case ".wmv":
                case ".wm":
                case ".asf": return "\uE714"; // Video
                case ".rar":
                case ".zip":
                case ".7z":
                case ".tar":
                case ".gz":
                case ".bz2":
                case ".xz": return "\uE7B8"; // Package
                default: return "\uE7C3"; // Page
            }
        }

        public static bool IsImageFileName(string fileName)
        {
            string extension = GetExtension(fileName);
            switch (extension)
            {
                case ".png":
                case ".jpg":
                case ".jpeg":
                case ".gif":
                case ".bmp":
                case ".webp":
                case ".ico":
                case ".tiff":
                case ".tif":
                case ".heic":
                case ".heif":
                    return true;
                default:
                    return false;
            }
        }

        private static string GetExtension(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
                return string.Empty;
            return Path.GetExtension(fileName).ToLowerInvariant();
        }
    }
}
