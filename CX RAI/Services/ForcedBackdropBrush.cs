using System;
using Microsoft.Graphics.Canvas.Effects;
using Windows.Foundation.Metadata;
using Windows.UI;
using Windows.UI.Composition;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Media;

namespace CX_RAI.Services
{
    // Do not reference this optional base type from services loaded on build 14393.
    internal sealed class ForcedBackdropBrush : XamlCompositionBrushBase
    {
        private readonly Color _tint;
        private float _tintOpacity;
        private readonly bool _host;
        private readonly bool _wallpaper;
        private readonly bool _custom;
        private float _blurAmount;
        private float _dimming;
        private CompositionEffectBrush _effect;
        private CompositionBrush _backdrop;
        private readonly CompositionBrush _providedSource;
        private LiveDesktopBackdrop _liveDesktop;
        private string _sourceKind;
        private bool _connected;
        private bool _fallback;
        private bool _needsReconnect;
        private int _generation;

        // Stable values survive server-side label filtering and make a failed
        // source distinguishable from an ordinary XAML detach.
        private const int XamlDisconnected = 1;
        private const int EffectsUnsupported = 2;
        private const int WallpaperUnavailable = 3;
        private const int LiveDesktopUnavailable = 4;
        private const int HostBackdropUnavailable = 5;
        private const int HostEnableFailed = 6;
        private const int CompositionException = 7;

        internal ForcedBackdropBrush(Color tint, double tintOpacity, bool host, double blurAmount, double dimming, CompositionBrush source = null)
            : this(tint, tintOpacity, host, blurAmount, dimming, "native", source)
        {
        }

        internal ForcedBackdropBrush(Color tint, double tintOpacity, bool host, double blurAmount, double dimming, string kind, CompositionBrush source = null)
        {
            _tint = tint;
            _providedSource = source;
            _tintOpacity = (float)Math.Max(0, Math.Min(1, tintOpacity));
            _wallpaper = kind == "mica";
            _custom = kind == "gaussian";
            _host = host || _wallpaper || _custom;
            _blurAmount = (float)Math.Max(0, Math.Min(100, blurAmount));
            _dimming = (float)Math.Max(0, Math.Min(1, dimming));
            FallbackColor = tint;
        }

        protected override async void OnConnected()
        {
            if (_connected || MaterialEffectService.IsHighContrastActive()) return;
            _connected = true;
            _fallback = false;
            _needsReconnect = false;
            int generation = ++_generation;
            try
            {
                if (ApiInformation.IsTypePresent("Windows.UI.Composition.CompositionCapabilities") &&
                    !CompositionCapabilities.GetForCurrentView().AreEffectsSupported())
                {
                    Disconnect("effects-unsupported");
                    return;
                }
                var compositor = ElementCompositionPreview.GetElementVisual(Window.Current.Content).Compositor;
                // Material selection fixes the source. Radius changes only update the GPU graph.
                _backdrop = _providedSource ?? (_wallpaper ? WallpaperBackdropInterop.TryCreate(compositor) : null);
                if (_backdrop == null && _custom && LiveDesktopBackdrop.IsSupported)
                {
                    _liveDesktop = new LiveDesktopBackdrop(compositor, (FrameworkElement)Window.Current.Content);
                    _backdrop = _liveDesktop.Brush;
                }
                if (_backdrop == null)
                {
                    // Unavailable wallpaper/live sources retain their opaque fallback.
                    // Substituting HostBackdrop here would mislabel the user's material.
                    if (_wallpaper || _custom)
                    {
                        Disconnect(_wallpaper ? "wallpaper-unavailable" : "live-desktop-unavailable");
                        return;
                    }
                    if (_host)
                    {
                        if (!ApiInformation.IsMethodPresent("Windows.UI.Composition.Compositor", "CreateHostBackdropBrush"))
                        {
                            Disconnect("host-backdrop-unavailable");
                            return;
                        }
                        _backdrop = compositor.CreateHostBackdropBrush();
                    }
                    else _backdrop = compositor.CreateBackdropBrush();
                }
                _sourceKind = _providedSource != null ? "provided" : _wallpaper ? "wallpaper" :
                    _custom ? "live-desktop" : _host ? "host" : "app";
                var tint = new ColorSourceEffect { Color = _tint };
                var blur = new GaussianBlurEffect
                {
                    Name = "Blur",
                    BlurAmount = _blurAmount,
                    BorderMode = EffectBorderMode.Hard,
                    Optimization = EffectOptimization.Balanced,
                    Source = new CompositionEffectSourceParameter("Backdrop")
                };
                var blend = new ArithmeticCompositeEffect
                {
                    Name = "Tint",
                    Source1 = tint,
                    Source2 = blur,
                    Source1Amount = _tintOpacity,
                    Source2Amount = 1 - _tintOpacity,
                    MultiplyAmount = 0,
                    Offset = 0
                };
                var dimmed = new ArithmeticCompositeEffect
                {
                    Name = "Shade",
                    Source1 = new ColorSourceEffect { Color = Colors.Black }, Source2 = blend,
                    Source1Amount = _dimming, Source2Amount = 1 - _dimming,
                    MultiplyAmount = 0, Offset = 0
                };
                using (var factory = compositor.CreateEffectFactory(dimmed, new[] {
                    "Blur.BlurAmount", "Tint.Source1Amount", "Tint.Source2Amount",
                    "Shade.Source1Amount", "Shade.Source2Amount" }))
                    _effect = factory.CreateBrush();
                _effect.SetSourceParameter("Backdrop", _backdrop);
                CompositionBrush = _effect;
                DiagnosticLog.Write("material", _host ? (_custom ? "custom-connected" : _wallpaper ? "wallpaper-connected" : "native-connected") : "app-connected", (long)_blurAmount,
                    metrics: SourceMetrics());
                if (_host && !_custom && !_wallpaper)
                {
                    // XAML must attach HostBackdrop before the Helper enables the
                    // frame. Connecting the source can reset the window's policy.
                    await Window.Current.Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () => { });
                    if (!_connected || generation != _generation || MaterialEffectService.IsHighContrastActive()) return;
                    bool enabled = await NativeHostBackdrop.EnsureEnabledAsync(true);
                    if (!_connected || generation != _generation) return;
                    if (!enabled) Disconnect("host-enable-failed");
                }
            }
            catch (Exception error)
            {
                // Unsupported GPUs retain the opaque FallbackColor, never an invisible menu.
                Disconnect("composition-exception");
                System.Diagnostics.Debug.WriteLine("[Material] Composition unavailable: " + error.GetType().Name);
                DiagnosticLog.Write("material", "composition-fallback", 0, error.HResult, metrics: SourceMetrics());
            }
        }

        protected override void OnDisconnected()
        {
            Disconnect("xaml-disconnected");
        }

        internal bool UpdateAppearance(double tintOpacity, double blurAmount, double dimming)
        {
            _tintOpacity = (float)Math.Max(0, Math.Min(1, tintOpacity));
            _blurAmount = (float)Math.Max(0, Math.Min(100, blurAmount));
            _dimming = (float)Math.Max(0, Math.Min(1, dimming));
            if (_effect != null)
            {
                _effect.Properties.InsertScalar("Blur.BlurAmount", _blurAmount);
                _effect.Properties.InsertScalar("Tint.Source1Amount", _tintOpacity);
                _effect.Properties.InsertScalar("Tint.Source2Amount", 1 - _tintOpacity);
                _effect.Properties.InsertScalar("Shade.Source1Amount", _dimming);
                _effect.Properties.InsertScalar("Shade.Source2Amount", 1 - _dimming);
            }
            return true;
        }

        internal bool NeedsReconnect => _needsReconnect;

        private System.Collections.Generic.Dictionary<string, long> SourceMetrics()
        {
            return new System.Collections.Generic.Dictionary<string, long> {
                ["materialChars"] = SourceCode(),
                ["fallback"] = _fallback ? 1 : 0
            };
        }

        private long SourceCode()
        {
            switch (_sourceKind)
            {
                case "provided": return 1;
                case "wallpaper": return 2;
                case "live-desktop": return 3;
                case "host": return 4;
                case "app": return 5;
                default: return 0;
            }
        }

        private void Disconnect(string reason)
        {
            bool wasConnected = _connected && CompositionBrush != null;
            _connected = false;
            _fallback = true;
            // XAML may detach and reattach the same brush while moving through a
            // visual tree. Only a real source failure requires a new graph.
            if (reason != "xaml-disconnected") _needsReconnect = true;
            ++_generation;
            CompositionBrush = null;
            _effect?.Dispose();
            _effect = null;
            if (_liveDesktop != null) _liveDesktop.Dispose();
            else if (_providedSource == null) _backdrop?.Dispose();
            _liveDesktop = null;
            _backdrop = null;
            if (wasConnected || reason != "xaml-disconnected")
            {
                long reasonCode;
                switch (reason)
                {
                    case "xaml-disconnected": reasonCode = XamlDisconnected; break;
                    case "effects-unsupported": reasonCode = EffectsUnsupported; break;
                    case "wallpaper-unavailable": reasonCode = WallpaperUnavailable; break;
                    case "live-desktop-unavailable": reasonCode = LiveDesktopUnavailable; break;
                    case "host-backdrop-unavailable": reasonCode = HostBackdropUnavailable; break;
                    case "host-enable-failed": reasonCode = HostEnableFailed; break;
                    default: reasonCode = CompositionException; break;
                }
                DiagnosticLog.Write("material", "disconnected", reasonCode, metrics: SourceMetrics());
            }
        }
    }
}
