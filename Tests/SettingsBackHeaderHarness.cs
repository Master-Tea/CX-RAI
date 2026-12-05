using System;
using System.Collections.Generic;
using CX_RAI.Services;
using CX_RAI.Views;
using Windows.UI.Xaml;

namespace Windows.Foundation.Metadata
{
    public static class ApiInformation
    {
        public static int ProbeCount;
        public static bool IsTypePresent(string name)
        {
            ProbeCount++;
            throw new InvalidOperationException("Back-header placement must not probe optional APIs.");
        }
    }
}

namespace Windows.System.Profile
{
    public sealed class VersionInfoData
    {
        public string DeviceFamily;
        public string DeviceFamilyVersion;
    }

    public static class AnalyticsInfo
    {
        public static VersionInfoData VersionInfo = new VersionInfoData();
    }
}

namespace Windows.UI.Xaml
{
    public enum Visibility { Visible, Collapsed }
    public delegate void PropertyChangedCallback(DependencyObject sender, DependencyPropertyChangedEventArgs args);

    public sealed class DependencyPropertyChangedEventArgs : EventArgs
    {
        public object NewValue { get; private set; }
        public DependencyPropertyChangedEventArgs(object newValue) { NewValue = newValue; }
    }

    public sealed class PropertyMetadata
    {
        public object DefaultValue;
        public PropertyChangedCallback Changed;
        public PropertyMetadata(object defaultValue, PropertyChangedCallback changed)
        {
            DefaultValue = defaultValue;
            Changed = changed;
        }
    }

    public sealed class DependencyProperty
    {
        public PropertyMetadata Metadata;
        public static DependencyProperty RegisterAttached(string name, Type propertyType, Type ownerType, PropertyMetadata metadata)
        {
            return new DependencyProperty { Metadata = metadata };
        }
    }

    public class DependencyObject
    {
        private readonly Dictionary<DependencyProperty, object> values = new Dictionary<DependencyProperty, object>();
        public object GetValue(DependencyProperty property)
        {
            object value;
            return values.TryGetValue(property, out value) ? value : property.Metadata.DefaultValue;
        }
        public void SetValue(DependencyProperty property, object value)
        {
            object previous = GetValue(property);
            values[property] = value;
            if (!Equals(previous, value) && property.Metadata.Changed != null)
                property.Metadata.Changed(this, new DependencyPropertyChangedEventArgs(value));
        }
    }

    public class FrameworkElement : DependencyObject
    {
        public Visibility Visibility = Visibility.Visible;
    }
}

public static class SettingsBackHeaderHarness
{
    private static int checks;

    private static void Check(bool value, string message)
    {
        checks++;
        if (!value) throw new InvalidOperationException(message);
    }

    private static void Verify(string family, int build, bool desktop)
    {
        Windows.System.Profile.AnalyticsInfo.VersionInfo.DeviceFamily = family;
        Windows.System.Profile.AnalyticsInfo.VersionInfo.DeviceFamilyVersion = (((ulong)10 << 48) | ((ulong)build << 16)).ToString();
        Windows.Foundation.Metadata.ApiInformation.ProbeCount = 0;
        Check(DeviceCompatibilityService.UseDesktopWinUi == desktop, "Production desktop gate differs: " + family + "/" + build);
        Check(DeviceCompatibilityService.IsWindowsMobile == (family == "Windows.Mobile"), "Production mobile gate differs: " + family);
        var header = new FrameworkElement();
        Check(!SettingsBackHeader.GetIsMobileOnly(header), "Attached property default changed.");
        SettingsBackHeader.SetIsMobileOnly(header, true);
        Check(header.Visibility == (desktop || family == "Windows.Mobile" ? Visibility.Collapsed : Visibility.Visible), "Wrong header placement: " + family + "/" + build);
        Check(SettingsBackHeader.GetIsMobileOnly(header), "Attached property is not stored on the actual header.");
        SettingsBackHeader.SetIsMobileOnly(header, false);
        Check(header.Visibility == Visibility.Visible, "Disabling the behavior must restore its header.");
        Check(Windows.Foundation.Metadata.ApiInformation.ProbeCount == 0, "Placement called an optional API.");
    }

    public static int Main()
    {
        try
        {
            Verify("Windows.Desktop", 0, false);
            Verify("Windows.Desktop", 10240, true);
            Verify("Windows.Desktop", 14393, true);
            Verify("Windows.Desktop", 19041, true);
            Verify("Windows.Desktop", 22631, true);
            Verify("Windows.Mobile", 14393, false);
            Verify("Windows.Mobile", 15254, false);
            Verify("", 0, false);
            Verify("Windows.IoT", 17763, false);
            SettingsBackHeader.SetIsMobileOnly(new DependencyObject(), true);
            Console.WriteLine("PASS: " + checks + " actual back-header and device-policy assertions; desktop/WP collapsed, unknown visible, no optional API calls.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }
}
