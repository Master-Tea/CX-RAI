using System;
using System.Collections.Generic;
using CX_RAI.Models;
using CX_RAI.Services;

namespace Windows.Storage
{
    public static class ApplicationData
    {
        public static readonly State Current = new State();
        public sealed class State { public readonly Settings LocalSettings = new Settings(); }
        public sealed class Settings { public readonly ValueStore Values = new ValueStore(); }
        public sealed class ValueStore : Dictionary<string, object>
        {
            public new object this[string key]
            {
                get { object value; return TryGetValue(key, out value) ? value : null; }
                set { base[key] = value; }
            }
        }
    }
}
namespace CX_RAI.Services
{
    public static class DeviceCompatibilityService { public static bool IsWindowsMobile; public static bool IsWindows11 = true; }
    public static class UiStyleService
    {
        public static bool IsMdl2;
        public static void SetPreference(string preference) { Windows.Storage.ApplicationData.Current.LocalSettings.Values["RAI_UiStylePreference"] = preference; }
    }
}
internal static class MaterialPreferenceRunner
{
    private static int assertions;
    private static Windows.Storage.ApplicationData.ValueStore Values => Windows.Storage.ApplicationData.Current.LocalSettings.Values;
    private static void Assert(bool condition, string message)
    { assertions++; if (!condition) throw new InvalidOperationException(message); }
    private static void Fresh(bool mdl2 = false, bool mobile = false)
    { Values.Clear(); UiStyleService.IsMdl2 = mdl2; DeviceCompatibilityService.IsWindowsMobile = mobile; }
    private static double Read(string kind, string parameter) => (double)Values["RAI_Material_" + kind + "_" + parameter];
    public static int Main()
    {
        try { return Run(); }
        catch (Exception error) { Console.WriteLine("FAIL after " + assertions + " preference assertions: " + error); return 1; }
    }
    private static int Run()
    {
        Fresh();
        Assert(ServerConfig.GetMaterialKind() == "native" && !ServerConfig.HasExplicitMaterialKind(), "Current default was changed or persisted as an explicit choice");
        Assert(ServerConfig.GetMaterialBlurAmount("native") == 30 && ServerConfig.GetMaterialTransparency("native") == .32 && ServerConfig.GetMaterialDimming("native") == 0, "Current defaults drifted");
        UiStyleService.IsMdl2 = true;
        Assert(ServerConfig.GetMaterialKind() == "acrylic", "Default Current getter contaminated the MDL2 default");
        UiStyleService.IsMdl2 = false;
        Assert(ServerConfig.GetMaterialKind() == "native", "MDL2 default persisted over Current preference");
        ServerConfig.SetLegacyMicaForTest(false);
        Values["RAI_MaterialBlurAmount"] = 64.0;
        Values["RAI_MaterialTransparency"] = .84;
        Values["RAI_MaterialDimming"] = .18;
        Assert(ServerConfig.GetMaterialKind() == "off" && !ServerConfig.HasExplicitMaterialKind(),
            "Current legacy Mica off became an active default material");
        UiStyleService.IsMdl2 = true;
        Assert(ServerConfig.GetMaterialKind() == "acrylic", "Current legacy Mica off disabled the MDL2 native default");
        UiStyleService.IsMdl2 = false;
        Values.Remove("RAI_MaterialAppearanceMigrationV1");
        ServerConfig.SetMaterialKind("native");
        Assert(ServerConfig.GetMaterialKind() == "native" && ServerConfig.GetMaterialBlurAmount("native") == 64 &&
            ServerConfig.GetMaterialTransparency("native") == .84 && ServerConfig.GetMaterialDimming("native") == .18,
            "Reselecting after legacy Current off lost parameters or remained disabled");
        ServerConfig.ResetMaterialAppearance("native");
        Assert(ServerConfig.GetMaterialKind() == "native", "Reset let the hidden legacy Mica switch override an explicit kind");
        foreach (bool mdl2 in new[] { false, true })
        {
            Fresh(mdl2, true);
            Assert(ServerConfig.GetMaterialEffectMode() == "on" && ServerConfig.GetMaterialKind() == "off", "WP used the old implicit getter default as opt-in");
            Values["RAI_MaterialEffectMode"] = "invalid";
            Assert(ServerConfig.GetMaterialKind() == "off", "WP treated an invalid stored mode as opt-in");
            foreach (string mode in new[] { "on", "system" })
            {
                Values["RAI_MaterialEffectMode"] = mode;
                Assert(ServerConfig.GetMaterialKind() != "off", "WP discarded an explicit legacy opt-in");
            }
            Values["RAI_MaterialEffectMode"] = "off";
            Assert(ServerConfig.GetMaterialKind() == "off", "WP discarded explicit legacy off");
            ServerConfig.ResetMaterialAppearance();
            Assert(ServerConfig.GetMaterialKind() == "off" && ServerConfig.GetMaterialEffectMode() == "off", "Reset enabled a disabled WP material");
        }
        foreach (string mode in new[] { "on", "system", "off" })
        foreach (double oldBlur in new[] { 0, 29, 30, 99, 100 })
        {
            Fresh(true);
            Values["RAI_MaterialEffectMode"] = mode;
            Values["RAI_MaterialBlurAmount"] = oldBlur;
            Values["RAI_MaterialTransparency"] = .91;
            Values["RAI_MaterialDimming"] = .26;
            string legacyKind = oldBlur >= 100 ? "mica" : oldBlur >= 30 ? "native" : "gaussian";
            Assert(ServerConfig.GetMaterialKind() == (mode == "off" ? "off" : "acrylic"), "MDL2 ignored its native default or legacy off");
            Assert(!ServerConfig.HasCustomMaterialAppearance("acrylic"), "MDL2 inherited legacy Current appearance");
            Assert(ServerConfig.GetMaterialBlurAmount(legacyKind) == (oldBlur >= 100 ? 24 : oldBlur), "Legacy source/radius migration changed appearance");
            Assert(ServerConfig.GetMaterialTransparency(legacyKind) == .91 && ServerConfig.GetMaterialDimming(legacyKind) == .26, "Migration dropped legacy transparency/dimming");
            Assert((double)Values["RAI_MaterialBlurAmount"] == oldBlur && (string)Values["RAI_MaterialEffectMode"] == mode, "Migration overwrote legacy values");
            UiStyleService.IsMdl2 = false;
            Assert(ServerConfig.GetMaterialKind() == (mode == "off" ? "off" : legacyKind), "Opening MDL2 first lost Current source preference");
            ServerConfig.SetMaterialKind("native");
            Assert(ServerConfig.GetMaterialKind() == "native" && ServerConfig.GetMaterialEffectMode() == "on", "Explicit new kind did not override legacy mode");
            UiStyleService.IsMdl2 = true;
            Assert(ServerConfig.GetMaterialKind() == "native", "Explicit kind was tied to UI style");
        }
        Fresh();
        int index = 0;
        foreach (string kind in new[] { "acrylic", "mica", "native", "gaussian" })
        {
            ServerConfig.SetMaterialKind(kind);
            ServerConfig.SetMaterialAppearance(kind, 11.25 + index, .51 + index * .1, .11 + index * .1);
            index++;
        }
        index = 0;
        foreach (string kind in new[] { "acrylic", "mica", "native", "gaussian" })
        {
            Assert(ServerConfig.GetMaterialBlurAmount(kind) == 11.25 + index &&
                Math.Abs(ServerConfig.GetMaterialTransparency(kind) - (.51 + index * .1)) < .00001 &&
                Math.Abs(ServerConfig.GetMaterialDimming(kind) - (.11 + index * .1)) < .00001, "Changing type overwrote another type's saved parameters");
            index++;
        }
        ServerConfig.SetMaterialKind("off");
        ServerConfig.ResetMaterialAppearance("native");
        Assert(ServerConfig.GetMaterialKind() == "off" && ServerConfig.GetMaterialEffectMode() == "off", "Reset changed selected off to on");
        Assert(ServerConfig.GetMaterialBlurAmount("native") == 30 && !ServerConfig.HasCustomMaterialAppearance("native"), "Reset did not clear only selected parameters");
        Assert(ServerConfig.HasCustomMaterialAppearance("mica") && Read("mica", "Blur") == 12.25, "Reset cleared another type's stored parameters");
        ServerConfig.SetMaterialKind("mica");
        ServerConfig.ResetMaterialAppearance();
        Assert(ServerConfig.GetMaterialKind() == "mica" && ServerConfig.GetMaterialBlurAmount() == 24, "No-argument reset lost current type or fixed its radius at legacy 100");
        ServerConfig.SetMaterialAppearance("gaussian", double.NaN, double.PositiveInfinity, double.NaN);
        Assert(ServerConfig.GetMaterialBlurAmount("gaussian") == 24 && ServerConfig.GetMaterialTransparency("gaussian") == .32 && ServerConfig.GetMaterialDimming("gaussian") == 0, "Invalid numbers entered persisted material settings");
        ServerConfig.SetMaterialAppearance("gaussian", 150, -1, 9);
        Assert(ServerConfig.GetMaterialBlurAmount("gaussian") == 100 && ServerConfig.GetMaterialTransparency("gaussian") == 0 && ServerConfig.GetMaterialDimming("gaussian") == 1, "Material numbers were not bounded independently");
        bool rejected = false;
        try { ServerConfig.SetMaterialKind("auto"); } catch (ArgumentException) { rejected = true; }
        Assert(rejected && ServerConfig.GetMaterialKind() == "mica", "Unknown kind corrupted selection");
        Fresh();
        Values["RAI_MaterialBlurAmount"] = 100.0;
        Values["RAI_Material_mica_Blur"] = 7.5;
        Assert(ServerConfig.GetMaterialBlurAmount("mica") == 7.5, "Legacy migration overwrote an existing per-kind value");
        Fresh(true, true);
        ServerConfig.SetMaterialKind("acrylic");
        Assert(ServerConfig.GetMaterialKind() == "acrylic", "WP default overrode an explicit new kind");
        Console.WriteLine("PASS: production material defaults, WP explicit opt-in/off, style-independent legacy migration, independent parameters and reset; assertions=" + assertions);
        return 0;
    }
}
