using System;
using System.Collections.Generic;
using System.Linq;
using CX_RAI.Models;
using CX_RAI.Services;
using Newtonsoft.Json;
using Windows.Storage;

namespace CX_RAI.Services
{
    public static class UiText { public static string T(string value) { return value; } }
}
namespace CX_RAI.Models
{
    public sealed class CustomApiConfig
    {
        public string Id, DisplayName, ModelName, ApiUrl, ApiKey;
        public static int ReplaceCalls;
        public static List<CustomApiConfig> GetAll() { return new List<CustomApiConfig>(); }
        public static void ReplaceAll(List<CustomApiConfig> configs) { ReplaceCalls++; }
        public static bool TryNormalizeApiUrl(string url, out string normalized)
        { normalized = url; Uri uri; return Uri.TryCreate(url, UriKind.Absolute, out uri); }
    }
}
internal static class MaterialBackupRunner
{
    private static int assertions;
    private static ApplicationData.ValueStore Values => ApplicationData.Current.LocalSettings.Values;
    private static void Assert(bool condition, string message)
    { assertions++; if (!condition) throw new InvalidOperationException(message); }
    private static LocalSettingBackup Entry(string key, string type, string value) => new LocalSettingBackup { Key = key, Type = type, Value = value };
    private static string Backup(params LocalSettingBackup[] values) => JsonConvert.SerializeObject(new SettingsBackup
    { FormatVersion = 1, CustomApis = new List<CustomApiBackup>(), LocalSettings = values.ToList() });
    public static int Main()
    {
        try { return Run(); }
        catch (Exception error) { Console.WriteLine("FAIL after " + assertions + " backup assertions: " + error); return 1; }
    }
    private static int Run()
    {
        Values.Clear();
        int index = 0;
        foreach (string kind in new[] { "acrylic", "mica", "native", "gaussian" })
        {
            ServerConfig.SetMaterialKind(kind);
            ServerConfig.SetMaterialAppearance(kind, 11.5 + index, .6 + index * .05, .1 + index * .05);
            index++;
        }
        ServerConfig.SetMaterialKind("off");
        ServerConfig.SetMaterialKind("gaussian", true);
        ServerConfig.SetMaterialAppearance("gaussian", 19.5, .72, .16, true);
        Values["RAI_MaterialBlurAmount"] = 100.0;
        Values["RAI_MaterialTransparency"] = .83;
        Values["RAI_MaterialDimming"] = .17;
        string exported = SettingsBackupService.ExportToText();
        Assert(exported.Contains("RAI_MaterialKind") && exported.Contains("RAI_Material_gaussian_Blur") &&
            exported.Contains("RAI_MaterialEffectMode") && exported.Contains("RAI_MaterialBlurAmount"), "Export dropped new or legacy material values");
        Values.Clear();
        SettingsBackupService.ImportFromText(exported);
        Assert(ServerConfig.GetMaterialKind() == "off" && ServerConfig.GetMaterialEffectMode() == "off", "Roundtrip enabled a disabled material");
        Assert(ServerConfig.GetMaterialKind(true) == "gaussian" && ServerConfig.GetMaterialBlurAmount("gaussian", true) == 19.5 &&
            ServerConfig.GetMaterialTransparency("gaussian", .32, true) == .72 && ServerConfig.GetMaterialDimming("gaussian", true) == .16,
            "Roundtrip lost the independent sidebar scope");
        index = 0;
        foreach (string kind in new[] { "acrylic", "mica", "native", "gaussian" })
        {
            Assert(ServerConfig.GetMaterialBlurAmount(kind) == 11.5 + index &&
                Math.Abs(ServerConfig.GetMaterialTransparency(kind) - (.6 + index * .05)) < .00001 &&
                Math.Abs(ServerConfig.GetMaterialDimming(kind) - (.1 + index * .05)) < .00001, "Roundtrip lost independent parameters: " + kind);
            index++;
        }
        Assert((double)Values["RAI_MaterialBlurAmount"] == 100 && (double)Values["RAI_MaterialTransparency"] == .83,
            "Roundtrip rewrote retained legacy values");
        foreach (LocalSettingBackup invalid in new[] {
            Entry("RAI_MaterialKind", "String", "future"),
            Entry("RAI_Material_future_Blur", "Double", "30"),
            Entry("RAI_Material_native_Blur", "Double", "NaN"),
            Entry("RAI_Material_native_Blur", "Double", "101"),
            Entry("RAI_Material_acrylic_Transparency", "Double", "-0.1"),
            Entry("RAI_Material_mica_Dimming", "String", "0.5"),
            Entry("RAI_SidebarMaterialKind", "String", "future"),
            Entry("RAI_SidebarMaterial_future_Blur", "Double", "30"),
            Entry("RAI_SidebarMaterial_gaussian_Blur", "Double", "NaN"),
            Entry("RAI_SidebarMaterial_native_Transparency", "Double", "1.1") })
        {
            int replaceBefore = CustomApiConfig.ReplaceCalls;
            bool rejected = false;
            try { SettingsBackupService.ImportFromText(Backup(Entry("RAI_Material_gaussian_Blur", "Double", "77"), invalid)); }
            catch (InvalidOperationException) { rejected = true; }
            Assert(rejected && ServerConfig.GetMaterialBlurAmount("gaussian") == 14.5 && CustomApiConfig.ReplaceCalls == replaceBefore,
                "Invalid material backup partially mutated settings: " + invalid.Key);
        }
        foreach (bool mdl2 in new[] { false, true })
        foreach (string mode in new[] { "on", "system", "off" })
        foreach (double radius in new[] { 0, 30, 100 })
        {
            Values.Clear();
            UiStyleService.IsMdl2 = mdl2;
            ServerConfig.GetMaterialDimming("native");
            Values["RAI_Material_native_Blur"] = 12.0;
            SettingsBackupService.ImportFromText(Backup(
                Entry("RAI_MaterialEffectMode", "String", mode),
                Entry("RAI_MaterialBlurAmount", "Double", radius.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                Entry("RAI_MaterialTransparency", "Double", "0.87"), Entry("RAI_MaterialDimming", "Double", "0.23")));
            string kind = radius >= 100 ? "mica" : radius >= 30 ? "native" : "gaussian";
            Assert(ServerConfig.GetMaterialKind() == (mode == "off" ? "off" : mdl2 ? "acrylic" : kind), "Legacy backup restored the wrong selection");
            Assert(ServerConfig.GetMaterialBlurAmount(kind) == (radius >= 100 ? 24 : radius) &&
                ServerConfig.GetMaterialTransparency(kind) == .87 && ServerConfig.GetMaterialDimming(kind) == .23,
                "Legacy backup migration was blocked by a previous migration marker or lost parameters");
            Assert((double)Values["RAI_MaterialBlurAmount"] == radius, "Legacy import discarded the original source value");
        }
        Values.Clear();
        DeviceCompatibilityService.IsWindowsMobile = true;
        SettingsBackupService.ImportFromText(Backup());
        Assert(ServerConfig.GetMaterialKind() == "off", "Empty backup enabled default material on WP");
        Console.WriteLine("PASS: full production backup JSON roundtrip, per-kind/legacy preservation, invalid atomic rejection and old backup migration; assertions=" + assertions);
        return 0;
    }
}
