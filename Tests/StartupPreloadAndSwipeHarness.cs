using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CX_RAI.Services;
using CX_RAI.Views;

namespace Windows.Foundation
{
    public struct Size { public Size(double width, double height) { } }
}
namespace Windows.System.Profile { }
namespace Windows.UI.Core
{
    public enum CoreDispatcherPriority { Low }
    public sealed class IdleDispatchedHandlerArgs { }
    public sealed class DispatcherOperation
    {
        private readonly Task _task;
        public DispatcherOperation(Task task) { _task = task; }
        public async Task AsTask(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!cancellationToken.CanBeCanceled) { await _task; return; }
            var canceled = new TaskCompletionSource<object>();
            using (cancellationToken.Register(() => canceled.TrySetCanceled()))
                await await Task.WhenAny(_task, canceled.Task);
        }
    }
    public sealed class CoreDispatcher
    {
        private readonly Queue<Action> _pending = new Queue<Action>();
        public Action BeforeSlice, AfterSlice;
        public bool HasThreadAccess = true, QueueSlices, IsDispatching;
        public int IdleSlices, NormalSlices, SliceNavigations, MaximumSliceNavigations;
        public int PendingCount { get { lock (_pending) return _pending.Count; } }
        public DispatcherOperation RunIdleAsync(Action<IdleDispatchedHandlerArgs> action)
        {
            IdleSlices++;
            return Schedule(() => action(new IdleDispatchedHandlerArgs()));
        }
        public DispatcherOperation RunAsync(CoreDispatcherPriority priority, Action action)
        {
            NormalSlices++;
            return Schedule(action);
        }
        private DispatcherOperation Schedule(Action action)
        {
            var completion = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            Action slice = () =>
            {
                try
                {
                    BeforeSlice?.Invoke();
                    SliceNavigations = 0;
                    IsDispatching = true;
                    try { action(); }
                    finally { IsDispatching = false; }
                    MaximumSliceNavigations = Math.Max(MaximumSliceNavigations, SliceNavigations);
                    AfterSlice?.Invoke();
                    completion.TrySetResult(null);
                }
                catch (Exception ex) { completion.TrySetException(ex); }
            };
            if (QueueSlices) { lock (_pending) _pending.Enqueue(slice); }
            else slice();
            return new DispatcherOperation(completion.Task);
        }
        public void RunNextSlice()
        {
            Action action;
            lock (_pending) action = _pending.Dequeue();
            action();
        }
    }
}
namespace Windows.UI.Xaml
{
    public enum FocusState { Unfocused, Pointer, Keyboard, Programmatic }
    public enum Visibility { Visible, Collapsed }
    public delegate void PropertyChangedCallback(DependencyObject sender, DependencyPropertyChangedEventArgs args);
    public sealed class DependencyPropertyChangedEventArgs : EventArgs
    {
        public object NewValue { get; private set; }
        public DependencyPropertyChangedEventArgs(object value) { NewValue = value; }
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
        private readonly Dictionary<DependencyProperty, object> _values = new Dictionary<DependencyProperty, object>();
        public object GetValue(DependencyProperty property)
        {
            object value;
            return _values.TryGetValue(property, out value) ? value : property.Metadata.DefaultValue;
        }
        public void SetValue(DependencyProperty property, object value)
        {
            object previous = GetValue(property);
            _values[property] = value;
            if (!Equals(previous, value) && property.Metadata.Changed != null)
                property.Metadata.Changed(this, new DependencyPropertyChangedEventArgs(value));
        }
    }
    public class FrameworkElement : DependencyObject
    {
        public Visibility Visibility = Visibility.Visible;
    }
    public sealed class Window
    {
        [ThreadStatic] private static Window _current;
        public static Window Current => _current ?? (_current = new Window());
        public object Content;
    }
}
namespace Windows.UI.Xaml.Input
{
    public static class FocusManager
    {
        public static object Focused;
        public static object GetFocusedElement() => Focused;
    }
}
namespace Windows.UI.Xaml.Media.Animation
{
    public class TransitionCollection : List<object> { }
    public class NavigationThemeTransition { }
    public class SuppressNavigationTransitionInfo { }
}
namespace Windows.UI.Xaml.Navigation
{
    public enum NavigationCacheMode { Disabled, Enabled, Required }
    public class NavigationEventArgs : EventArgs { }
    public sealed class NavigationFailedEventArgs : EventArgs
    {
        public bool Handled;
        public Type SourcePageType;
        public Exception Exception;
    }
}
namespace Windows.UI.Xaml.Controls
{
    using Windows.UI.Core;
    using Windows.UI.Xaml.Media.Animation;
    using Windows.UI.Xaml.Navigation;
    public class Control
    {
        public Windows.UI.Xaml.FocusState FocusState;
        public bool Focus(Windows.UI.Xaml.FocusState state)
        {
            FocusState = state;
            Windows.UI.Xaml.Input.FocusManager.Focused = this;
            return true;
        }
    }
    public class Page
    {
        public static int ForcedLayoutCalls;
        public NavigationCacheMode NavigationCacheMode;
        public virtual void Arrive() { }
        public virtual void Leave() { }
        public void ApplyTemplate() { ForcedLayoutCalls++; throw new InvalidOperationException("forced hidden-page template"); }
        public void Measure(Windows.Foundation.Size size) { ForcedLayoutCalls++; throw new InvalidOperationException("forced hidden-page measurement"); }
    }
    public sealed class Frame : Page
    {
        public static Type FailType;
        public readonly Dictionary<Type, Page> Cached = new Dictionary<Type, Page>();
        public readonly Dictionary<Type, int> Constructions = new Dictionary<Type, int>();
        public readonly Dictionary<Type, int> Requests = new Dictionary<Type, int>();
        public readonly List<Type> ConstructionOrder = new List<Type>();
        private readonly List<Type> _leastRecent = new List<Type>();
        public event EventHandler<NavigationEventArgs> Navigated;
        public event EventHandler<NavigationFailedEventArgs> NavigationFailed;
        public readonly List<object> BackStack = new List<object>(), ForwardStack = new List<object>();
        public readonly CoreDispatcher Dispatcher = new CoreDispatcher();
        private int _cacheSize;
        public int CacheSize { get => _cacheSize; set { _cacheSize = value; TrimCache(); } }
        public int Navigations, MaximumEnabledCached;
        public double ActualWidth = 600;
        public object Content;
        public TransitionCollection ContentTransitions;
        public bool Navigate(Type type, object parameter = null, object transition = null)
        {
            Windows.UI.Xaml.Input.FocusManager.Focused = null;
            Navigations++;
            Requests[type] = Requests.ContainsKey(type) ? Requests[type] + 1 : 1;
            if (Dispatcher.IsDispatching) Dispatcher.SliceNavigations++;
            if (type == FailType)
            {
                var args = new NavigationFailedEventArgs { SourcePageType = type, Exception = new InvalidOperationException("synthetic page construction error") };
                NavigationFailed?.Invoke(this, args);
                if (!args.Handled) throw args.Exception;
                return false;
            }
            (Content as Page)?.Leave();
            if (Content is Page previous && previous.NavigationCacheMode != NavigationCacheMode.Disabled)
            {
                Cached[previous.GetType()] = previous;
                _leastRecent.Remove(previous.GetType());
                _leastRecent.Add(previous.GetType());
            }
            Page page;
            if (Cached.TryGetValue(type, out page))
            {
                Cached.Remove(type);
                _leastRecent.Remove(type);
            }
            else
            {
                page = (Page)Activator.CreateInstance(type);
                Constructions[type] = Constructions.ContainsKey(type) ? Constructions[type] + 1 : 1;
                ConstructionOrder.Add(type);
            }
            TrimCache();
            Content = page;
            BackStack.Add(type);
            page.Arrive();
            Navigated?.Invoke(this, new NavigationEventArgs());
            return true;
        }
        public void GoBack(object transition)
        {
            if (BackStack.Count < 2) throw new InvalidOperationException("No back entry");
            Navigate((Type)BackStack[BackStack.Count - 2], null, transition);
        }
        private void TrimCache()
        {
            while (EnabledCachedCount() > CacheSize)
            {
                Type oldest = _leastRecent.Find(type => Cached[type].NavigationCacheMode == NavigationCacheMode.Enabled);
                Cached.Remove(oldest);
                _leastRecent.Remove(oldest);
            }
            MaximumEnabledCached = Math.Max(MaximumEnabledCached, EnabledCachedCount());
        }
        private int EnabledCachedCount()
        {
            int count = 0;
            foreach (Page page in Cached.Values)
                if (page.NavigationCacheMode == NavigationCacheMode.Enabled) count++;
            return count;
        }
    }
}
namespace CX_RAI.Services
{
    public static class DiagnosticLog
    {
        public static int Errors;
        public static void Write(string area, string operation, int duration, int result) { Errors++; }
    }
    public static class DeviceCompatibilityService
    {
        public static bool IsWindowsMobile;
        public static bool UseDesktopWinUi => !IsWindowsMobile;
    }
}
namespace CX_RAI.Views
{
    public class TestSettingsPage : Windows.UI.Xaml.Controls.Page
    {
        public static int Effects;
        public TestSettingsPage() { NavigationCacheMode = Windows.UI.Xaml.Navigation.NavigationCacheMode.Enabled; }
        public override void Arrive() { if (!SettingsPageNavigation.IsPreloading) Effects++; }
        public override void Leave() { if (!SettingsPageNavigation.IsPreloading) Effects++; }
    }
    public class SettingsPage : TestSettingsPage { }
    public class SettingsCachePlaceholderPage : Windows.UI.Xaml.Controls.Page { }
    public class SettingsDevicesPage : TestSettingsPage { }
    public class SettingsGeneralPage : TestSettingsPage { }
    public class SettingsCustomApiPage : TestSettingsPage { }
    public class SettingsAccountPage : TestSettingsPage { }
    public class SettingsPersonalizationPage : TestSettingsPage { }
    public class SettingsMemoryPage : TestSettingsPage { }
    public class SettingsSkillPage : TestSettingsPage { }
    public class SettingsNotificationsPage : TestSettingsPage { }
    public class SettingsDesktopPage : TestSettingsPage { }
    public class SettingsStoragePage : TestSettingsPage { }
    public class SettingsServerPage : TestSettingsPage { }
    public class SettingsAdminPage : TestSettingsPage { }
    public class SettingsAboutPage : TestSettingsPage { }
    public class MainPage : Windows.UI.Xaml.Controls.Page
    {
        public string Title;
        public void SetTopBarTitle(string title) { Title = title; }
    }
}
internal static class Program
{
    private static int _checks;
    private static void Check(bool condition, string message)
    {
        Interlocked.Increment(ref _checks);
        if (!condition) throw new Exception(message);
    }

    private static void Swipes()
    {
        var swipe = new SidebarSwipeGesture();
        Check(!swipe.Begin(25, 100, 280, false, 0), "closed swipe outside edge");
        Check(!swipe.Begin(100, 100, 280, true, 0), "open swipe must not hijack rows");
        Check(!swipe.Begin(0, 0, 0, false, 0), "invalid sidebar width");
        Check(swipe.Begin(8, 100, 280, false, 0), "touch at left edge");
        Check(swipe.Move(10, 106, 10) == SidebarSwipeState.Pending, "slight jitter captures touch");
        Check(swipe.Move(14, 120, 20) == SidebarSwipeState.Rejected, "vertical scroll not rejected");
        Check(swipe.Move(200, 120, 30) == SidebarSwipeState.Rejected, "vertical decision must be locked");
        Check(swipe.Begin(8, 100, 280, false, 0), "restart");
        Check(swipe.Move(-20, 100, 40) == SidebarSwipeState.Rejected, "wrong opening direction");
        Check(swipe.Begin(8, 100, 280, false, 0), "start diagonal");
        Check(swipe.Move(25, 114, 30) == SidebarSwipeState.Pending, "ambiguous diagonal must not steal scroll");
        Check(swipe.Move(25, 135, 50) == SidebarSwipeState.Rejected, "diagonal becomes vertical");
        Check(swipe.Begin(8, 100, 280, false, 0), "start horizontal");
        Check(swipe.Move(48, 103, 100) == SidebarSwipeState.Dragging, "horizontal rail not locked");
        Check(swipe.Translation == -240 && Math.Abs(swipe.OpenProgress - 40d / 280) < 0.0001, "finger following translation");
        Check(!swipe.ShouldOpen(250), "short drag must close");
        swipe.Move(170, 105, 600);
        Check(swipe.ShouldOpen(750), "past opening threshold must open");
        swipe.Move(800, 120, 1000);
        Check(swipe.Translation == 0 && swipe.OpenProgress == 1, "opening overshoot must clamp");
        swipe.Move(-800, 120, 2000);
        Check(swipe.Translation == -280 && swipe.OpenProgress == 0, "closing overshoot must clamp");
        Check(swipe.Begin(8, 100, 280, false, 0), "flick start");
        swipe.Move(58, 100, 40);
        Check(swipe.ShouldOpen(80), "short intentional opening flick");
        Check(!swipe.ShouldOpen(500), "stale flick cannot override fraction");
        Check(swipe.Begin(275, 100, 280, true, 0), "open edge start");
        swipe.Move(225, 102, 40);
        Check(!swipe.ShouldOpen(60), "closing flick");
        Check(swipe.ShouldOpen(500), "small slow closing drag should snap back open");
        Check(swipe.Begin(275, 100, 280, true, 0), "open vertical start");
        Check(swipe.Move(272, 140, 40) == SidebarSwipeState.Rejected, "open sidebar vertical scroll");
        Check(swipe.ShouldOpen(50), "cancelled open drag preserves initial state");
        for (int i = 0; i < 1000; i++)
        {
            swipe.Begin(10, 100, 280, false, 0);
            swipe.Move(10 + i, 100, 1000);
            Check(swipe.Translation >= -280 && swipe.Translation <= 0 && swipe.OpenProgress >= 0 && swipe.OpenProgress <= 1, "clamp stress");
        }
        Console.WriteLine("PASS: production sidebar gesture: edge gating, vertical/diagonal rejection, jitter, locks, finger translation, snap/flick and clamp stress");
    }

    private static async Task Caches()
    {
        Check(SettingsPageNavigation.GetCategory("admin") == null && SettingsPageNavigation.IsSettingsPage(typeof(SettingsAdminPage)), "administrator is nested under Developer options and retains shared settings navigation");
        DeviceCompatibilityService.IsWindowsMobile = false;
        var cache = new SettingsFrameCache("account-A");
        Check(cache.Frame.CacheSize == 8 && cache.Frame.ContentTransitions.Count == 1, "bounded desktop native cache and transitions");
        int sliceDelay = (int)typeof(SettingsFrameCache).GetField("PreloadSliceDelayMilliseconds", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).GetRawConstantValue();
        Check(sliceDelay >= 150 && sliceDelay <= 200, "idle slices must retain conservative pacing");
        Check(await cache.PreloadAsync(() => true, CancellationToken.None), "initial preload");
        Check(TestSettingsPage.Effects == 0, "preload fired account/network/timer effects");
        Check(Windows.UI.Xaml.Controls.Page.ForcedLayoutCalls == 0, "hidden preload forced native layout");
        Check(cache.Frame.Content is SettingsCachePlaceholderPage && cache.Frame.BackStack.Count == 0 && cache.Frame.ForwardStack.Count == 0, "preload last page/backstack leaked");
        Check(cache.Frame.Constructions.Count == 9 && cache.Frame.Cached.Count == 8 && cache.Frame.MaximumEnabledCached == 8, "warm-up must construct only its bounded hot set plus placeholder");
        Check(cache.Frame.ConstructionOrder[0] == typeof(SettingsPage) && cache.Frame.ConstructionOrder[1] == typeof(SettingsGeneralPage) && cache.Frame.ConstructionOrder[2] == typeof(SettingsPersonalizationPage) && cache.Frame.ConstructionOrder[3] == typeof(SettingsAccountPage), "common settings must be warmed first");
        Check(cache.Frame.Dispatcher.IdleSlices == 9 && cache.Frame.Dispatcher.NormalSlices == 0 && cache.Frame.Dispatcher.MaximumSliceNavigations == 1, "one navigation per native idle slice");
        Check(!cache.Frame.Constructions.ContainsKey(typeof(SettingsServerPage)), "hidden developer category was warmed");
        Check(cache.Frame.Constructions[typeof(SettingsAccountPage)] == 1, "account not cached");
        int count = cache.Frame.Navigations;
        await cache.PreloadAsync(() => true, CancellationToken.None);
        Check(cache.Frame.Navigations == count, "already attempted settings or placeholder navigated again");
        Check(cache.Navigate(typeof(SettingsPage)) && cache.Navigate(typeof(SettingsAccountPage)), "real navigation to warmed page");
        Check(cache.Frame.Constructions[typeof(SettingsAccountPage)] == 1 && TestSettingsPage.Effects == 3, "navigation failed to reuse cached instance or run effects");
        Check(!await cache.PreloadAsync(() => true, CancellationToken.None), "active settings can never be background-navigated");
        Check(!SettingsPageNavigation.IsPreloading, "preload guard leaked");
        var otherView = new SettingsFrameCache("account-A");
        Check(!ReferenceEquals(cache.Frame, otherView.Frame) && otherView.Frame.Constructions.Count == 0, "UI instances shared between windows");
        var otherAccount = new SettingsFrameCache("account-B");
        Check(otherAccount.Scope != cache.Scope && otherAccount.Frame.Constructions.Count == 0, "settings cache account isolation");

        foreach (var category in SettingsPageNavigation.Categories)
            cache.Navigate(category.PageType);
        cache.Navigate(typeof(SettingsDevicesPage));
        Check(cache.Frame.Cached.Count <= 8 && cache.Frame.MaximumEnabledCached <= 8, "foreground settings bypassed bounded Enabled cache");
        cache.Navigate(typeof(SettingsPage));
        Check(cache.Frame.Constructions[typeof(SettingsPage)] == 2, "native eviction must remain possible instead of Required retention");
        var activePage = cache.Frame.Content;
        count = cache.Frame.Navigations;
        int backCount = cache.Frame.BackStack.Count;
        cache.TrimInactiveMemory();
        Check(ReferenceEquals(activePage, cache.Frame.Content) && cache.Frame.Navigations == count && cache.Frame.BackStack.Count == backCount, "pressure trim replaced active settings or navigation history");
        Check(cache.Frame.Cached.Count == 0 && cache.Frame.CacheSize == 8 && cache.IsActive, "pressure trim did not release inactive native entries");

        DeviceCompatibilityService.IsWindowsMobile = true;
        var mobile = new SettingsFrameCache("mobile");
        Check(mobile.Frame.CacheSize == 3 && await mobile.PreloadAsync(() => true, CancellationToken.None), "bounded mobile preload");
        Check(mobile.Frame.Constructions.Count == 4 && mobile.Frame.Cached.Count == 3, "mobile constructed more pages than its cache can retain");
        Check(mobile.Frame.ConstructionOrder[2] == typeof(SettingsPersonalizationPage) && !mobile.Frame.Constructions.ContainsKey(typeof(SettingsAccountPage)) && !mobile.Frame.Constructions.ContainsKey(typeof(SettingsDesktopPage)), "mobile priority/desktop exclusion");
        count = mobile.Frame.Navigations;
        mobile.TrimInactiveMemory();
        Check(mobile.Frame.Cached.Count == 0 && mobile.Frame.Content is SettingsCachePlaceholderPage && mobile.Frame.Navigations == count && mobile.Frame.CacheSize == 3, "inactive pressure trim leaked pages or unnecessarily navigated placeholder");
        await mobile.PreloadAsync(() => true, CancellationToken.None);
        Check(mobile.Frame.Constructions[typeof(SettingsPage)] == 2 && mobile.Frame.Cached.Count == 3, "trimmed warm-up retained stale residency markers");

        var interrupted = new SettingsFrameCache("interrupt");
        interrupted.Frame.Dispatcher.AfterSlice = () => { interrupted.Frame.Dispatcher.AfterSlice = null; interrupted.Navigate(typeof(SettingsAccountPage)); };
        Check(!await interrupted.PreloadAsync(() => true, CancellationToken.None), "user navigation interruption");
        Check(interrupted.Frame.Content is SettingsAccountPage && interrupted.Frame.Navigations == 2, "preload overwrote user's page after yielding");
        Check(interrupted.Frame.Constructions[typeof(SettingsPage)] == 1, "preload first page duplicated");
        interrupted.IsActive = false;
        interrupted.Frame.Navigate(typeof(SettingsCachePlaceholderPage));
        Check(await interrupted.PreloadAsync(() => true, CancellationToken.None), "resume partial preload");
        Check(interrupted.Frame.Constructions[typeof(SettingsPage)] == 1 && interrupted.Frame.Constructions[typeof(SettingsAccountPage)] == 1, "resume ignored existing cache");

        var queued = new SettingsFrameCache("queued-user-navigation");
        queued.Frame.Dispatcher.QueueSlices = true;
        Task<bool> pending = queued.PreloadAsync(() => true, CancellationToken.None);
        Check(queued.Frame.Dispatcher.PendingCount == 1 && queued.Frame.Navigations == 0 && !SettingsPageNavigation.IsPreloading, "preload must yield before page construction without a leaked thread flag");
        Check(!await queued.PreloadAsync(() => true, CancellationToken.None) && queued.Frame.Dispatcher.PendingCount == 1, "concurrent preload scheduled another navigation");
        queued.Navigate(typeof(SettingsAccountPage));
        queued.IsActive = false;
        queued.Frame.Dispatcher.RunNextSlice();
        Check(!await pending && queued.Frame.Navigations == 1 && queued.Frame.Content is SettingsAccountPage, "stale idle generation overwrote a user page after close/reopen");

        var dispatchStop = new SettingsFrameCache("dispatch-predicate");
        bool canContinue = true;
        dispatchStop.Frame.Dispatcher.BeforeSlice = () => canContinue = false;
        Check(!await dispatchStop.PreloadAsync(() => canContinue, CancellationToken.None) && dispatchStop.Frame.Navigations == 0, "dispatch-time predicate must be rechecked before construction");
        dispatchStop.Frame.Dispatcher.BeforeSlice = null;
        Check(await dispatchStop.PreloadAsync(() => true, CancellationToken.None) && dispatchStop.Frame.Constructions[typeof(SettingsPage)] == 1, "unexecuted idle slice was marked attempted");

        var trimmed = new SettingsFrameCache("pending-pressure");
        trimmed.Frame.Dispatcher.QueueSlices = true;
        pending = trimmed.PreloadAsync(() => true, CancellationToken.None);
        trimmed.TrimInactiveMemory();
        trimmed.Frame.Dispatcher.RunNextSlice();
        Check(!await pending && trimmed.Frame.Navigations == 0, "pressure invalidation did not cancel a queued warm generation");
        trimmed.Frame.Dispatcher.QueueSlices = false;
        Check(await trimmed.PreloadAsync(() => true, CancellationToken.None), "pressure invalidation left single-flight stuck");

        var canceled = new SettingsFrameCache("cancel");
        var cts = new CancellationTokenSource();
        canceled.Frame.Dispatcher.AfterSlice = cts.Cancel;
        bool caught = false;
        try { await canceled.PreloadAsync(() => true, cts.Token); } catch (OperationCanceledException) { caught = true; }
        Check(caught && !SettingsPageNavigation.IsPreloading, "cancel cleanup/guard");
        count = canceled.Frame.Navigations;
        canceled.Frame.Dispatcher.AfterSlice = null;
        await canceled.PreloadAsync(() => true, CancellationToken.None);
        Check(canceled.Frame.Constructions[typeof(SettingsPage)] == 1 && canceled.Frame.Navigations > count, "cancel left stuck preload flag");

        var pendingCanceled = new SettingsFrameCache("pending-cancel");
        cts = new CancellationTokenSource();
        pendingCanceled.Frame.Dispatcher.QueueSlices = true;
        pending = pendingCanceled.PreloadAsync(() => true, cts.Token);
        cts.Cancel();
        caught = false;
        try { await pending; } catch (OperationCanceledException) { caught = true; }
        Check(caught && pendingCanceled.Frame.Navigations == 0 && !SettingsPageNavigation.IsPreloading, "pending native idle operation did not cancel promptly");
        pendingCanceled.Frame.Dispatcher.RunNextSlice();
        Check(pendingCanceled.Frame.Navigations == 0, "late canceled dispatcher callback still constructed a page");
        pendingCanceled.Frame.Dispatcher.QueueSlices = false;
        Check(await pendingCanceled.PreloadAsync(() => true, CancellationToken.None), "pending cancellation left preload permanently busy");

        var stopped = new SettingsFrameCache("scope");
        Check(!await stopped.PreloadAsync(() => false, CancellationToken.None) && stopped.Frame.Navigations == 0, "scope change must not navigate");
        Windows.UI.Xaml.Controls.Frame.FailType = typeof(SettingsGeneralPage);
        var failure = new SettingsFrameCache("failure");
        Check(await failure.PreloadAsync(() => true, CancellationToken.None), "optional page failure must finish best-effort warm-up instead of spinning");
        Check(!failure.Frame.Constructions.ContainsKey(typeof(SettingsGeneralPage)) && DiagnosticLog.Errors > 0 && !SettingsPageNavigation.IsPreloading, "failed cache construction guard");
        Windows.UI.Xaml.Controls.Frame.FailType = null;
        await failure.PreloadAsync(() => true, CancellationToken.None);
        Check(!failure.Frame.Constructions.ContainsKey(typeof(SettingsGeneralPage)) && failure.Frame.Requests[typeof(SettingsGeneralPage)] == 1, "failed optional page retried on the startup loop");
        Check(failure.Navigate(typeof(SettingsGeneralPage)) && failure.Frame.Constructions[typeof(SettingsGeneralPage)] == 1, "optional warm failure must not disable foreground navigation");

        var wrongThread = new SettingsFrameCache("thread-access");
        wrongThread.Frame.Dispatcher.HasThreadAccess = false;
        caught = false;
        try { wrongThread.TrimInactiveMemory(); } catch (InvalidOperationException) { caught = true; }
        Check(caught && wrongThread.Frame.Navigations == 0, "trim allowed non-UI native cache access");
        caught = false;
        try { wrongThread.Navigate(typeof(SettingsPage)); } catch (InvalidOperationException) { caught = true; }
        Check(caught && wrongThread.Frame.Navigations == 0, "foreground navigation allowed non-UI native cache access");
        caught = false;
        try { await wrongThread.PreloadAsync(() => true, CancellationToken.None); } catch (InvalidOperationException) { caught = true; }
        Check(caught && wrongThread.Frame.Navigations == 0, "preload allowed non-UI native cache access");

        var main = new MainPage();
        Windows.UI.Xaml.Window.Current.Content = new Windows.UI.Xaml.Controls.Frame { Content = main };
        SettingsPageNavigation.IsPreloading = true;
        SettingsPageNavigation.SetTitle("hidden");
        Check(main.Title == null, "hidden warm changes top bar title");
        var thread = new Thread(() => Check(!SettingsPageNavigation.IsPreloading, "preload guard shared across view threads"));
        thread.Start(); thread.Join();
        SettingsPageNavigation.IsPreloading = false;
        SettingsPageNavigation.SetTitle("visible");
        Check(main.Title == "visible", "actual navigation cannot update title");
        var intent = new SettingsFrameCache("pointer-intent");
        intent.Navigate(typeof(SettingsPage));
        object rootPage = intent.Frame.Content;
        int effects = TestSettingsPage.Effects;
        object forwardEntry = new object();
        intent.Frame.ForwardStack.Add(forwardEntry);
        object[] previousBack = intent.Frame.BackStack.ToArray();
        var focused = new Windows.UI.Xaml.Controls.Control();
        focused.Focus(Windows.UI.Xaml.FocusState.Keyboard);
        await intent.PreloadPageAsync(typeof(SettingsAboutPage));
        Check(ReferenceEquals(Windows.UI.Xaml.Input.FocusManager.GetFocusedElement(), focused) && focused.FocusState == Windows.UI.Xaml.FocusState.Keyboard, "intent preload stole the user's keyboard focus");
        Check(ReferenceEquals(rootPage, intent.Frame.Content) && TestSettingsPage.Effects == effects, "intent preload replaced the visible root or ran side effects");
        Check(intent.Frame.BackStack.SequenceEqual(previousBack) && intent.Frame.ForwardStack.Count == 1 && ReferenceEquals(intent.Frame.ForwardStack[0], forwardEntry), "intent preload lost navigation history");
        count = intent.Frame.Navigations;
        for (int hover = 0; hover < 20; hover++) await intent.PreloadPageAsync(typeof(SettingsAboutPage));
        Check(intent.Frame.Navigations == count, "pointer re-entry repeatedly detached the hovered button and swallowed clicks");
        intent.Navigate(typeof(SettingsAboutPage));
        Check(intent.Frame.Constructions[typeof(SettingsAboutPage)] == 1, "hover did not prepare the target native page");
        intent.Navigate(typeof(SettingsPage));
        Task staleHint = intent.PreloadPageAsync(typeof(SettingsAccountPage));
        intent.Navigate(typeof(SettingsGeneralPage));
        await staleHint;
        Check(intent.Frame.Content is SettingsGeneralPage && !intent.Frame.Constructions.ContainsKey(typeof(SettingsAccountPage)), "stale hover overwrote a foreground click");
        intent.Navigate(typeof(SettingsPage));
        await intent.PreloadPageAsync(typeof(SettingsAccountPage));
        Check(intent.Frame.Cached.ContainsKey(typeof(SettingsAccountPage)), "a canceled hint permanently suppressed later prefetch");
        Task pressedHint = intent.PreloadPageAsync(typeof(SettingsStoragePage));
        intent.CancelPagePreload();
        await pressedHint;
        Check(!intent.Frame.Constructions.ContainsKey(typeof(SettingsStoragePage)), "press/exit must cancel delayed hover before detaching the pressed button");
        intent.Frame.Dispatcher.QueueSlices = true;
        Task queuedHint = intent.PreloadPageAsync(typeof(SettingsStoragePage));
        await Task.Delay(100);
        Check(intent.Frame.Dispatcher.PendingCount == 1, "hover must yield to native input before warming");
        intent.CancelPagePreload();
        intent.Frame.Dispatcher.RunNextSlice();
        await queuedHint;
        Check(!intent.Frame.Constructions.ContainsKey(typeof(SettingsStoragePage)), "a canceled queued hover still detached the pressed button");
        intent.Frame.Dispatcher.QueueSlices = false;
        Check(intent.Navigate(typeof(SettingsStoragePage)) && intent.Frame.Content is SettingsStoragePage, "click after a canceled hover stopped navigating");
        Console.WriteLine("PASS: production settings cache: mobile3/desktop8 hot-set bounds, Enabled eviction/reuse, native-idle single-flight pacing, foreground/generation/predicate cancellation, pressure trimming, failure attempt-once and no forced layout or hidden effects");
    }

    private static int Main()
    {
        try
        {
            Swipes();
            Caches().GetAwaiter().GetResult();
            Console.WriteLine("PASS: " + _checks + " assertions; native UWP Frame/pointer dependencies are doubled, not device timing evidence");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
