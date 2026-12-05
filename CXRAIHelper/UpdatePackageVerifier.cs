using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using CXUpdate;
using Windows.ApplicationModel;

namespace CXRAIHelper
{
    internal static class UpdatePackageVerifier
    {
        internal static string GetPackagePath(string updateDirectory, UpdatePlan plan)
        {
            Guid id;
            if (plan == null || plan.Format != 1 || !Guid.TryParseExact(plan.Id, "N", out id) ||
                string.IsNullOrEmpty(plan.FileName) || Path.GetFileName(plan.FileName) != plan.FileName ||
                !plan.FileName.EndsWith(".appxbundle", StringComparison.OrdinalIgnoreCase) ||
                plan.Length <= 0 || plan.Length > UpdatePolicy.MaxPackageBytes ||
                plan.Sha256 == null || plan.Sha256.Length != 64 || !plan.Sha256.All(Uri.IsHexDigit))
                throw new InvalidDataException("Invalid staged update metadata");
            return Path.Combine(updateDirectory, plan.FileName);
        }

        internal static void Verify(string path, UpdatePlan plan, Version currentVersion)
        {
            Version target = UpdatePolicy.ParseVersion(plan.Version);
            if (target == null || currentVersion == null || target <= currentVersion)
                throw new InvalidDataException("An automatic update must be newer than the installed version");
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length != plan.Length) throw new InvalidDataException("Update size mismatch");
                using (var sha = SHA256.Create())
                    if (!string.Equals(BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", ""), plan.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Update hash mismatch");
                stream.Position = 0;
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Read, true))
                {
                    var entry = archive.GetEntry("AppxMetadata/AppxBundleManifest.xml");
                    if (entry == null || entry.Length > 1024 * 1024) throw new InvalidDataException("Bundle manifest missing");
                    XDocument document;
                    using (var xml = entry.Open()) document = XDocument.Load(xml);
                    var identity = document.Root.Elements().FirstOrDefault(item => item.Name.LocalName == "Identity");
                    if (identity == null || (string)identity.Attribute("Name") != UpdatePolicy.PackageName ||
                        (string)identity.Attribute("Publisher") != UpdatePolicy.Publisher ||
                        UpdatePolicy.ParseVersion((string)identity.Attribute("Version")) != target)
                        throw new InvalidDataException("Update identity, publisher or version mismatch");
                    var applications = document.Descendants().Where(item => item.Name.LocalName == "Package" && (string)item.Attribute("Type") == "application");
                    string architecture = Environment.Is64BitOperatingSystem ? "x64" : "x86";
                    if (!applications.Any(item => (string)item.Attribute("Architecture") == architecture))
                        throw new InvalidDataException("Update does not support this desktop architecture");
                }
                VerifySignature(path);
            }
        }

        private static void VerifySignature(string path)
        {
            string script = "$ErrorActionPreference='Stop'; $env:PSModulePath=$PSHOME+'\\Modules'; $s=Microsoft.PowerShell.Security\\Get-AuthenticodeSignature -LiteralPath '" + path.Replace("'", "''") +
                "'; if($s.Status -ne 'Valid' -or !$s.SignerCertificate -or $s.SignerCertificate.Thumbprint -ne '" +
                UpdatePolicy.SignerThumbprint + "'){exit 23}; exit 0";
            using (var process = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe"),
                Arguments = "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)),
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            }))
            {
                if (!process.WaitForExit(60000))
                {
                    process.Kill(); // Only the verifier process created above.
                    throw new TimeoutException("Signature verification timed out");
                }
                if (process.ExitCode != 0) throw new InvalidDataException("Update signature is not valid for the expected publisher");
            }
        }

        internal static string OpenManualSetup(string bridge, CommandRequest request)
        {
            var current = Package.Current.Id;
            var target = UpdatePolicy.ParseVersion(request.State);
            var installed = new Version(current.Version.Major, current.Version.Minor, current.Version.Build, current.Version.Revision);
            if (current.FamilyName != UpdatePolicy.PackageFamilyName || target == null || target <= installed ||
                !UpdatePolicy.IsOfficialSetup(request.Text, target) || !Guid.TryParseExact(request.Id, "N", out _)) throw new InvalidDataException();
            string cache = Windows.Storage.ApplicationData.Current.LocalCacheFolder.Path;
            if (!string.Equals(Path.Combine(cache, "CommandBridge"), bridge, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
            string mirror = request.Text.StartsWith(UpdatePolicy.ServerRoot, StringComparison.Ordinal) ? "Server" : "GitHub";
            string folder = Windows.Storage.ApplicationData.Current.TemporaryFolder.Path;
            foreach (string segment in new[] { UpdatePolicy.ManualDirectory, mirror, target.ToString() })
            {
                folder = Path.Combine(folder, segment);
                if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException();
            }
            string path = Path.Combine(folder, UpdatePolicy.SetupFile);
            if (!HasManualConsent(bridge, request.Id)) return "cancelled";
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                VerifySetup(path, locked, target);
                if (!HasManualConsent(bridge, request.Id)) return "cancelled";
                using (var installer = Process.Start(new ProcessStartInfo(path, "--update")
                {
                    UseShellExecute = true, Verb = "runas", WorkingDirectory = Environment.SystemDirectory
                }))
                {
                    if (installer == null) throw new InvalidOperationException();
                }
            }
            return "opened";
        }

        internal static void VerifySetup(string path, FileStream locked, Version target)
        {
            if (locked.Length <= 0 || locked.Length > UpdatePolicy.MaxPackageBytes || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Invalid setup file");
            var info = FileVersionInfo.GetVersionInfo(path);
            if (info.ProductName != "CXRAIInstaller" || info.OriginalFilename != "CXRAIInstaller.dll" ||
                new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart) != target)
                throw new InvalidDataException("Unexpected installer identity or version");
            VerifySignature(path);
        }

        private static bool HasManualConsent(string bridge, string id)
        {
            string lease = CommandEngine.ReadFileWithRetry(Path.Combine(bridge, "app-lifetime.json"), 2);
            DateTimeOffset published;
            return CommandEngine.ReadJsonField(lease, "manualUpdate") == id && !CommandEngine.ReadJsonBool(lease, "closed") &&
                !CommandEngine.ReadJsonBool(lease, "resident") && DateTimeOffset.TryParse(CommandEngine.ReadJsonField(lease, "time"),
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out published) && published <= DateTimeOffset.UtcNow.AddSeconds(5) &&
                published >= DateTimeOffset.UtcNow.AddSeconds(-20);
        }
    }
}
