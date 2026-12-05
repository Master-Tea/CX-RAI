using System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;

namespace CX_RAI.Services
{
    // The photo brush must be attached to XAML to start URI decoding. The outer
    // fallback and initials stay visible until the current photo opens successfully.
    internal sealed class UserAvatarPresenter
    {
        private readonly Border surface;
        private readonly Border imageSurface;
        private readonly TextBlock initials;
        private readonly Brush fallback;
        private BitmapImage active;
        private RoutedEventHandler opened;
        private ExceptionRoutedEventHandler failed;
        private string activeContextKey;
        private Func<bool> currentContext;
        private bool imageOpened;
        private int requestVersion;

        internal UserAvatarPresenter(Border surface, Border imageSurface, TextBlock initials)
        {
            this.surface = surface;
            this.imageSurface = imageSurface;
            this.initials = initials;
            fallback = surface.Background;
        }

        internal static Uri ResolveUri(string serverUrl, string avatarUrl)
        {
            if (string.IsNullOrWhiteSpace(avatarUrl)) return null;
            string value = avatarUrl.Trim();
            if (value.StartsWith("//", StringComparison.Ordinal) || value.IndexOf('\\') >= 0) return null;
            Uri absolute;
            // Root-relative /avatars paths must never be interpreted as local file URIs.
            if (!value.StartsWith("/", StringComparison.Ordinal) && Uri.TryCreate(value, UriKind.Absolute, out absolute))
                return IsWebUri(absolute) ? absolute : null;
            Uri origin;
            if (!Uri.TryCreate(serverUrl, UriKind.Absolute, out origin) || !IsWebUri(origin)) return null;
            Uri resolved;
            var root = new UriBuilder(origin) { Path = "/", Query = "", Fragment = "" }.Uri;
            return Uri.TryCreate(root, value, out resolved) && IsWebUri(resolved) ? resolved : null;
        }

        private static bool IsWebUri(Uri uri)
        {
            return (uri.Scheme == "https" || uri.Scheme == "http") && string.IsNullOrEmpty(uri.UserInfo);
        }

        internal void Show(string serverUrl, string avatarUrl, string username, Func<bool> contextCurrent, string contextKey = null)
        {
            initials.Text = string.IsNullOrWhiteSpace(username) ? "U" : username.Substring(0, 1).ToUpperInvariant();
            Uri uri = ResolveUri(serverUrl, avatarUrl);
            // Returning from account settings must not blank and download an unchanged photo.
            if (active != null && uri != null && uri.Equals(active.UriSource) &&
                string.Equals(activeContextKey, contextKey, StringComparison.Ordinal) &&
                (contextCurrent == null || contextCurrent()))
            {
                currentContext = contextCurrent;
                return;
            }
            Cancel();
            if (uri == null) return;
            activeContextKey = contextKey;
            currentContext = contextCurrent;
            try
            {
                var bitmap = new BitmapImage { DecodePixelWidth = 128, CreateOptions = BitmapCreateOptions.IgnoreImageCache };
                active = bitmap;
                int version = ++requestVersion;
                opened = (sender, args) =>
                {
                    if (version != requestVersion || !IsCurrent(bitmap, currentContext)) return;
                    imageOpened = true;
                    initials.Visibility = Visibility.Collapsed;
                };
                failed = (sender, args) =>
                {
                    if (version != requestVersion || !IsCurrent(bitmap, currentContext)) return;
                    Cancel();
                    // ErrorMessage can contain the private avatar URL. Never log it.
                    DiagnosticLog.Write("avatar", "image_failed");
                };
                bitmap.ImageOpened += opened;
                bitmap.ImageFailed += failed;
                // Attaching after ImageOpened creates a circular wait: an unattached URI
                // bitmap can defer loading forever. Layer the photo over the real fallback.
                imageSurface.Background = new ImageBrush { ImageSource = bitmap, Stretch = Stretch.UniformToFill };
                bitmap.UriSource = uri;
            }
            catch (Exception ex)
            {
                Cancel();
                DiagnosticLog.Write("avatar", "load_failed", status: ex.HResult);
            }
        }

        private bool IsCurrent(BitmapImage bitmap, Func<bool> contextCurrent)
        {
            // An older request must not revoke a newer request or clear its displayed image.
            if (!ReferenceEquals(active, bitmap)) return false;
            if (contextCurrent != null && !contextCurrent())
            {
                Cancel();
                return false;
            }
            return true;
        }

        private void RestoreFallback()
        {
            imageSurface.Background = null;
            surface.Background = fallback;
            initials.Visibility = Visibility.Visible;
        }

        internal void Cancel()
        {
            requestVersion++;
            Detach();
            active = null;
            activeContextKey = null;
            currentContext = null;
            imageOpened = false;
            RestoreFallback();
        }

        internal void Suspend()
        {
            // A cached page can animate out with its decoded photo intact. Pending work is revoked.
            if (!imageOpened) Cancel();
            else { requestVersion++; Detach(); }
        }

        private void Detach()
        {
            if (active != null)
            {
                if (opened != null) active.ImageOpened -= opened;
                if (failed != null) active.ImageFailed -= failed;
            }
            opened = null;
            failed = null;
        }
    }
}
