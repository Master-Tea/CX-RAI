using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Navigation;
using CX_RAI.Services;

namespace CX_RAI.Views
{
    internal sealed class SettingsFrameCache
    {
        private const int PreloadSliceDelayMilliseconds = 180;
        private readonly int _capacity;
        // These are attempts, not residency claims: Enabled pages may be evicted by the native Frame.
        private readonly HashSet<Type> _preloadAttempts = new HashSet<Type>();
        private bool _preloadRunning;
        private bool _isActive;
        private int _preloadGeneration;
        private Type _hintedPage;

        internal async Task PreloadPageAsync(Type pageType)
        {
            VerifyThreadAccess();
            if (pageType == null || !SettingsPageNavigation.IsSettingsPage(pageType) ||
                _preloadAttempts.Contains(pageType) || _hintedPage == pageType) return;
            _hintedPage = pageType;
            int generation = _preloadGeneration;
            await Task.Delay(70);
            if (_hintedPage != pageType || generation != _preloadGeneration)
            {
                if (_hintedPage == pageType) _hintedPage = null;
                return;
            }
            await Frame.Dispatcher.RunIdleAsync(args =>
            {
                if (_hintedPage != pageType) return;
                _hintedPage = null;
                if (generation != _preloadGeneration || _preloadAttempts.Contains(pageType) || !(Frame.Content is SettingsPage)) return;
                // Returning to the hovered button raises PointerEntered again. Mark the attempt
                // before navigation so this cannot become a navigate/back feedback loop.
                _preloadAttempts.Add(pageType);
                // Warm the native Frame cache in one dispatcher turn. No hidden-page
                // layout, I/O, subscriptions or animation may run during this probe.
                var back = Frame.BackStack.ToArray();
                var forward = Frame.ForwardStack.ToArray();
                object root = Frame.Content;
                var focused = FocusManager.GetFocusedElement() as Control;
                FocusState focusState = focused?.FocusState ?? FocusState.Unfocused;
                bool wasPreloading = SettingsPageNavigation.IsPreloading;
                SettingsPageNavigation.IsPreloading = true;
                try
                {
                    if (Frame.Navigate(pageType, null, new SuppressNavigationTransitionInfo()))
                    {
                        Frame.GoBack(new SuppressNavigationTransitionInfo());
                    }
                }
                catch (Exception ex) { DiagnosticLog.Write("settings_preload", "interaction", 0, ex.HResult); }
                finally
                {
                    if (!(Frame.Content is SettingsPage))
                        Frame.Navigate(typeof(SettingsPage), null, new SuppressNavigationTransitionInfo());
                    Frame.BackStack.Clear();
                    foreach (var entry in back) Frame.BackStack.Add(entry);
                    Frame.ForwardStack.Clear();
                    foreach (var entry in forward) Frame.ForwardStack.Add(entry);
                    SettingsPageNavigation.IsPreloading = wasPreloading;
                    if (ReferenceEquals(Frame.Content, root) && focused != null && focusState != FocusState.Unfocused)
                        focused.Focus(focusState);
                }
            }).AsTask(CancellationToken.None);
        }

        internal void CancelPagePreload()
        {
            VerifyThreadAccess();
            _hintedPage = null;
            _preloadGeneration++;
        }

        public SettingsFrameCache(string scope)
        {
            Scope = scope;
            _capacity = DeviceCompatibilityService.IsWindowsMobile ? 3 : 8;
            Frame = new Frame
            {
                CacheSize = _capacity,
                ContentTransitions = new TransitionCollection { new NavigationThemeTransition() }
            };
            Frame.Navigated += (sender, args) =>
            {
                if (!SettingsPageNavigation.IsPreloading)
                    _preloadGeneration++;
                if (Frame.Content is Page page && SettingsPageNavigation.IsSettingsPage(page.GetType()))
                {
                    page.NavigationCacheMode = NavigationCacheMode.Enabled;
                    _preloadAttempts.Add(page.GetType());
                    if (!SettingsPageNavigation.IsPreloading)
                        _isActive = true;
                }
            };
            Frame.NavigationFailed += (sender, args) =>
            {
                if (!SettingsPageNavigation.IsPreloading)
                    return;
                args.Handled = true;
                DiagnosticLog.Write("settings_preload", args.SourcePageType?.Name ?? "unknown_page", 0, args.Exception?.HResult ?? 0);
            };
        }

        public string Scope { get; }
        public Frame Frame { get; }
        public bool IsActive
        {
            get => _isActive;
            set
            {
                VerifyThreadAccess();
                if (_isActive == value)
                    return;
                _isActive = value;
                _preloadGeneration++;
            }
        }

        public bool Navigate(Type pageType, object parameter = null)
        {
            VerifyThreadAccess();
            bool wasActive = IsActive;
            _preloadGeneration++;
            _isActive = true;
            try
            {
                bool navigated = Frame.Navigate(pageType, parameter);
                if (!navigated)
                    _isActive = wasActive;
                return navigated;
            }
            catch
            {
                _isActive = wasActive;
                throw;
            }
        }

        public async Task<bool> PreloadAsync(Func<bool> canContinue, CancellationToken cancellationToken)
        {
            VerifyThreadAccess();
            if (canContinue == null)
                throw new ArgumentNullException(nameof(canContinue));
            if (_preloadRunning)
                return false;

            _preloadRunning = true;
            int generation = _preloadGeneration;
            try
            {
                foreach (Type pageType in GetPreloadPages())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!CanPreload(generation, canContinue, cancellationToken))
                        return false;
                    if (_preloadAttempts.Contains(pageType))
                        continue;

                    // Never force hidden-page layout. Let the native dispatcher finish each navigation first.
                    await Frame.Dispatcher.RunIdleAsync(args =>
                    {
                        if (!CanPreload(generation, canContinue, cancellationToken))
                            return;
                        // A broken optional page is attempted once, not retried on every startup loop.
                        _preloadAttempts.Add(pageType);
                        bool wasPreloading = SettingsPageNavigation.IsPreloading;
                        SettingsPageNavigation.IsPreloading = true;
                        try
                        {
                            Frame.Navigate(pageType, null, new SuppressNavigationTransitionInfo());
                            Frame.BackStack.Clear();
                            Frame.ForwardStack.Clear();
                        }
                        catch (Exception ex)
                        {
                            DiagnosticLog.Write("settings_preload", pageType.Name, 0, ex.HResult);
                        }
                        finally { SettingsPageNavigation.IsPreloading = wasPreloading; }
                    }).AsTask(cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!CanPreload(generation, canContinue, cancellationToken))
                        return false;
                    await Task.Delay(PreloadSliceDelayMilliseconds, cancellationToken);
                }

                cancellationToken.ThrowIfCancellationRequested();
                if (!CanPreload(generation, canContinue, cancellationToken))
                    return false;
                if (!(Frame.Content is SettingsCachePlaceholderPage))
                {
                    await Frame.Dispatcher.RunIdleAsync(args =>
                    {
                        if (!CanPreload(generation, canContinue, cancellationToken))
                            return;
                        NavigateToPlaceholder();
                    }).AsTask(cancellationToken);
                }
                cancellationToken.ThrowIfCancellationRequested();
                return CanPreload(generation, canContinue, cancellationToken);
            }
            finally { _preloadRunning = false; }
        }

        public void TrimInactiveMemory()
        {
            VerifyThreadAccess();
            _preloadGeneration++;
            _preloadAttempts.Clear();
            // CacheSize evicts only inactive Enabled entries; never navigate away from the user's page.
            Frame.CacheSize = 0;
            try
            {
                if (!IsActive)
                {
                    if (Frame.Content != null && !(Frame.Content is SettingsCachePlaceholderPage))
                        NavigateToPlaceholder();
                    Frame.BackStack.Clear();
                    Frame.ForwardStack.Clear();
                }
                else if (Frame.Content is Page page && SettingsPageNavigation.IsSettingsPage(page.GetType()))
                    _preloadAttempts.Add(page.GetType());
            }
            finally { Frame.CacheSize = _capacity; }
        }

        private bool CanPreload(int generation, Func<bool> canContinue, CancellationToken cancellationToken)
        {
            return generation == _preloadGeneration && !IsActive &&
                !cancellationToken.IsCancellationRequested && canContinue();
        }

        private List<Type> GetPreloadPages()
        {
            var pages = new List<Type>(_capacity) { typeof(SettingsPage) };
            foreach (string key in new[] { "general", "personalization", "account" })
            {
                SettingsCategoryDefinition category = SettingsPageNavigation.GetCategory(key);
                if (pages.Count < _capacity && category != null && SettingsPageNavigation.IsCategoryVisible(key))
                    pages.Add(category.PageType);
            }
            foreach (SettingsCategoryDefinition category in SettingsPageNavigation.Categories)
            {
                if (pages.Count >= _capacity)
                    break;
                if (!pages.Contains(category.PageType) && SettingsPageNavigation.IsCategoryVisible(category.Key))
                    pages.Add(category.PageType);
            }
            return pages;
        }

        private void NavigateToPlaceholder()
        {
            bool wasPreloading = SettingsPageNavigation.IsPreloading;
            SettingsPageNavigation.IsPreloading = true;
            try
            {
                Frame.Navigate(typeof(SettingsCachePlaceholderPage), null, new SuppressNavigationTransitionInfo());
                Frame.BackStack.Clear();
                Frame.ForwardStack.Clear();
            }
            catch (Exception ex) { DiagnosticLog.Write("settings_preload", "placeholder", 0, ex.HResult); }
            finally { SettingsPageNavigation.IsPreloading = wasPreloading; }
        }

        private void VerifyThreadAccess()
        {
            if (!Frame.Dispatcher.HasThreadAccess)
                throw new InvalidOperationException("Settings cache access requires the owning UI thread.");
        }
    }
}
