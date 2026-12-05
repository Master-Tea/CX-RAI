using System;
using System.IO;
using Newtonsoft.Json.Linq;

namespace CX_RAI.Services
{
    internal static class SafeWorkspacePolicy
    {
        internal static bool CanExecute(string root, string tool, JObject args, string trustedContainer = null)
        {
            if (string.IsNullOrWhiteSpace(root) || args == null) return false;
            string[] paths;
            switch ((tool ?? string.Empty).ToLowerInvariant())
            {
                case "list_files": paths = new[] { "path" }; break;
                case "read_file": case "write_file": case "edit_file": case "transform_file":
                case "delete_file": case "update_sheet": paths = new[] { "file_id", "name" }; break;
                case "read_document": case "write_document": paths = new[] { "name" }; break;
                case "create_artifact": paths = new[] { "file_name" }; break;
                case "copy_file": case "move_file": paths = new[] { "from", "to" }; break;
                case "insert_image": paths = new[] { "file_id", "image_file" }; break;
                case "create_folder": case "delete_folder": paths = new[] { "path" }; break;
                default: return false;
            }
            try
            {
                if (args.Value<bool?>("elevated") == true) return false;
                string boundary = trustedContainer == null ? null : Path.GetFullPath(trustedContainer).TrimEnd(Path.DirectorySeparatorChar);
                string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
                if (boundary != null && !fullRoot.StartsWith(boundary + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
                // UWP may not inspect system-owned ancestors above LocalState.
                // Still reject links at every level from the workspace to LocalState.
                for (string ancestor = fullRoot; ancestor != null; ancestor = Path.GetDirectoryName(ancestor))
                {
                    if (IsLink(ancestor)) return false;
                    if (string.Equals(ancestor, boundary, StringComparison.OrdinalIgnoreCase)) break;
                }
                foreach (string key in paths)
                {
                    JToken value = args[key];
                    if (value == null || value.Type == JTokenType.Null) continue;
                    if (value.Type != JTokenType.String || !IsContainedPath(root, (string)value)) return false;
                }
                return true;
            }
            catch { return false; }
        }

        internal static string ResolveContainedPath(string root, string path)
        {
            // UWP cannot inspect every ancestor granted through FolderPicker; the copying Helper checks reparse points.
            if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(path) || !IsContainedPath(root, path, false))
                throw new ArgumentException("路径必须位于已授权工作目录内，且不能经过链接或使用绝对路径。");
            return Path.GetFullPath(Path.Combine(root, path));
        }

        internal static string ArtifactRelativePath(string root, string path)
        {
            if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(path)) return null;
            try
            {
                string prefix = Path.GetFullPath(root).TrimEnd('\\') + "\\";
                path = path.Replace('/', '\\');
                if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) path = path.Substring(prefix.Length);
                if (path.StartsWith(".\\", StringComparison.Ordinal)) path = path.Substring(2);
                return path.Length > 0 && path != "." && IsContainedPath(root, path, false) ? path : null;
            }
            catch { return null; }
        }

        private static bool IsContainedPath(string root, string path, bool inspectLinks = true)
        {
            if (string.IsNullOrEmpty(path)) return true;
            if (path == ".") return true;
            if (Path.IsPathRooted(path)) return false;
            string current = root;
            foreach (string segment in path.Replace('\\', '/').Split('/'))
            {
                if (string.IsNullOrEmpty(segment) || segment == "." || segment == ".." ||
                    segment.EndsWith(".", StringComparison.Ordinal) || segment.EndsWith(" ", StringComparison.Ordinal) ||
                    segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
                string device = segment.Split('.')[0].ToUpperInvariant();
                if (device == "CON" || device == "PRN" || device == "AUX" || device == "NUL" ||
                    (device.Length == 4 && (device.StartsWith("COM", StringComparison.Ordinal) || device.StartsWith("LPT", StringComparison.Ordinal)) &&
                    device[3] >= '1' && device[3] <= '9')) return false;
                current = Path.Combine(current, segment);
                if (inspectLinks && IsLink(current)) return false;
            }
            string prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return Path.GetFullPath(current).StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsLink(string path)
        {
            try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }
    }
}
