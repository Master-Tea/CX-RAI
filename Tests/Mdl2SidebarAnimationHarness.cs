using System;
using System.Collections.Generic;
using CX_RAI.Views;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media.Animation;

namespace Windows.Foundation.Metadata
{
    public static class ApiInformation
    {
        public static bool Present = true, Fail;
        public static bool IsPropertyPresent(string type, string property)
        {
            if (Fail) throw new Exception("unavailable metadata");
            return Present;
        }
    }
}
namespace Windows.UI.ViewManagement
{
    public class UISettings
    {
        public static bool Enabled = true, Fail;
        public static int Reads;
        public bool AnimationsEnabled
        {
            get { Reads++; if (Fail) throw new Exception("unavailable settings"); return Enabled; }
        }
    }
}
namespace Windows.UI.Xaml
{
    public delegate void RoutedEventHandler(object sender, object args);
    public class FrameworkElement
    {
        public event RoutedEventHandler Unloaded;
        public int Subscribers { get { return Unloaded == null ? 0 : Unloaded.GetInvocationList().Length; } }
        public void Unload() { if (Unloaded != null) Unloaded(this, null); }
    }
}
namespace Windows.UI.Xaml.Media.Animation
{
    public class Timeline { public FrameworkElement Target; }
    public class FadeOutThemeAnimation : Timeline { }
    public class EntranceThemeTransition { public bool IsStaggeringEnabled; }
    public class RepositionThemeTransition { }
    public class TransitionCollection : List<object> { }
    public class Storyboard
    {
        public static readonly List<Storyboard> Started = new List<Storyboard>();
        public static bool FailBegin, FailStop;
        public readonly List<Timeline> Children = new List<Timeline>();
        public event EventHandler Completed;
        public int Stops;
        public static void SetTarget(Timeline animation, FrameworkElement target) { animation.Target = target; }
        public void Begin() { if (FailBegin) throw new Exception("native animation failed"); Started.Add(this); }
        public void Stop() { Stops++; if (FailStop) throw new Exception("native stop failed"); }
        public void Finish() { if (Completed != null) Completed(this, EventArgs.Empty); }
    }
}
namespace CX_RAI.Services
{
    public static class UiStyleService { public static bool IsMdl2 = true; }
}
namespace CX_RAI.Views
{
    public class Mdl2SidebarSession { }
    public class Mdl2SidebarGroup
    {
        public string Key;
        public readonly List<Mdl2SidebarSession> Items = new List<Mdl2SidebarSession>();
    }
    public class ListViewDouble
    {
        public object ItemsSource = new object(), SelectedItem = new object();
        public double ScrollOffset = 321;
        public TransitionCollection ItemContainerTransitions;
        public readonly Dictionary<Mdl2SidebarSession, FrameworkElement> Realized = new Dictionary<Mdl2SidebarSession, FrameworkElement>();
        public object ContainerFromItem(Mdl2SidebarSession item)
        {
            FrameworkElement element;
            return Realized.TryGetValue(item, out element) ? element : null;
        }
    }
    public sealed partial class MainPage
    {
        public bool _isNavigatedAway;
        public readonly List<Mdl2SidebarGroup> _mdl2SidebarGroups = new List<Mdl2SidebarGroup>();
        public readonly ListViewDouble Mdl2SessionList = new ListViewDouble();
        public int Pending { get { return _mdl2GroupTransitions.Count; } }
        public void Run(Mdl2SidebarGroup group, FrameworkElement header, bool expanding, Action commit) { RunMdl2GroupTransition(group, header, expanding, commit); }
        public void Complete(Mdl2SidebarGroup group) { CompleteMdl2GroupTransition(group); }
        public void Cancel() { CancelMdl2GroupTransitions(); }
        public void Recycle(FrameworkElement container) { CompleteMdl2GroupTransitionForContainer(container); }
        public Mdl2SidebarGroup Group(string key, int visible = 1, int total = 1)
        {
            var group = new Mdl2SidebarGroup { Key = key };
            for (int i = 0; i < total; i++)
            {
                var item = new Mdl2SidebarSession(); group.Items.Add(item);
                if (i < visible) Mdl2SessionList.Realized[item] = new FrameworkElement();
            }
            _mdl2SidebarGroups.Add(group);
            return group;
        }
    }
}
class Mdl2SidebarAnimationHarness
{
    static int checks;
    static void Check(bool value, string message) { checks++; if (!value) throw new Exception(message); }
    static Storyboard Latest { get { return Storyboard.Started[Storyboard.Started.Count - 1]; } }
    static void Reset()
    {
        Storyboard.Started.Clear(); Storyboard.FailBegin = Storyboard.FailStop = false;
        Windows.Foundation.Metadata.ApiInformation.Present = true;
        Windows.Foundation.Metadata.ApiInformation.Fail = false;
        Windows.UI.ViewManagement.UISettings.Enabled = true;
        Windows.UI.ViewManagement.UISettings.Fail = false;
        Windows.UI.ViewManagement.UISettings.Reads = 0;
        CX_RAI.Services.UiStyleService.IsMdl2 = true;
    }
    static void Stable(MainPage page, object source, object selection)
    {
        Check(ReferenceEquals(source, page.Mdl2SessionList.ItemsSource), "Animation replaced the native source.");
        Check(ReferenceEquals(selection, page.Mdl2SessionList.SelectedItem), "Animation replaced selection.");
        Check(page.Mdl2SessionList.ScrollOffset == 321, "Animation changed scroll position.");
    }
    static int Main()
    {
        try
        {
            Reset();
            foreach (string key in new[] { "pinned", "folder", "regular", "local" })
            {
                var page = new MainPage(); var group = page.Group(key, 2, 3); var header = new FrameworkElement();
                object source = page.Mdl2SessionList.ItemsSource, selection = page.Mdl2SessionList.SelectedItem;
                int commits = 0;
                page.Run(group, header, false, () => commits++);
                Check(commits == 0 && page.Pending == 1, key + " must fade before collapsing its realized rows.");
                Check(Latest.Children.Count == 2, "Only realized rows of the selected group may animate.");
                Check(Latest.Children[0] is FadeOutThemeAnimation, "Collapse must use the platform theme animation.");
                Check(header.Subscribers == 1, "Pending visual state needs unload cancellation.");
                Stable(page, source, selection);
                var completed = Latest; completed.Finish(); completed.Finish();
                Check(commits == 1 && page.Pending == 0 && completed.Stops == 1, "Completion must commit exactly once.");
                Check(header.Subscribers == 0, "Completion leaked header subscriptions.");
                page.Run(group, header, true, () => commits++);
                Check(commits == 2 && page.Pending == 0, "Expansion commits immediately so native collection transitions can realize rows.");
                Check(page.Mdl2SessionList.ItemContainerTransitions.Count == 2 &&
                    page.Mdl2SessionList.ItemContainerTransitions[0] is EntranceThemeTransition &&
                    page.Mdl2SessionList.ItemContainerTransitions[1] is RepositionThemeTransition, "Expansion must retain native entrance/reposition transitions.");
                Stable(page, source, selection);
            }
            {
                var page = new MainPage(); var folders = page.Group("folders", 0, 0);
                page.Group("folder", 1, 2); page.Group("folder", 2, 2); page.Group("regular", 1, 1);
                int commits = 0; page.Run(folders, new FrameworkElement(), false, () => commits++);
                Check(Latest.Children.Count == 3, "Folders section must fade realized child-folder rows, excluding regular conversations.");
                Latest.Finish(); Check(commits == 1, "Folders section must commit exactly once.");
            }
            {
                var page = new MainPage(); var group = page.Group("pinned"); var header = new FrameworkElement();
                bool expanded = true; int commits = 0;
                page.Run(group, header, false, () => { expanded = false; commits++; });
                var stale = Latest;
                page.Complete(group);
                Check(!expanded && commits == 1, "Rapid reversal must first apply the accepted previous intent.");
                page.Run(group, header, !expanded, () => { expanded = true; commits++; });
                page.Run(group, header, false, () => { expanded = false; commits++; });
                var current = Latest; stale.Finish();
                Check(page.Pending == 1 && commits == 2 && expanded, "An old completion must not finish a newer transition.");
                current.Finish(); Check(commits == 3 && !expanded, "Latest collapse wins after reversal.");
                page.Run(group, header, false, () => commits++); header.Unload();
                Check(commits == 4 && page.Pending == 0 && header.Subscribers == 0, "Header unload must finish accepted state and release visuals.");
                page.Run(group, header, false, () => commits++);
                page.Recycle(new FrameworkElement()); Check(page.Pending == 1, "Recycling an unrelated row must not affect the group.");
                page.Recycle(page.Mdl2SessionList.Realized[group.Items[0]]);
                Check(page.Pending == 0 && commits == 5, "Recycled containers must release theme animations before displaying new data.");
            }
            for (int mode = 0; mode < 5; mode++)
            {
                Reset(); var page = new MainPage(); var group = page.Group("regular"); int commits = 0;
                if (mode == 0) Windows.Foundation.Metadata.ApiInformation.Present = false;
                if (mode == 1) Windows.UI.ViewManagement.UISettings.Enabled = false;
                if (mode == 2) Windows.UI.ViewManagement.UISettings.Fail = true;
                if (mode == 3) Windows.Foundation.Metadata.ApiInformation.Fail = true;
                if (mode == 4) page._isNavigatedAway = true;
                page.Run(group, new FrameworkElement(), false, () => commits++);
                Check(commits == 1 && page.Pending == 0 && Storyboard.Started.Count == 0, "Reduced motion/old API/navigation-away must not wait for animation: " + mode);
                Check(page.Mdl2SessionList.ItemContainerTransitions == null, "Reduced motion must not leave native implicit transitions enabled.");
                if (mode == 0 || mode == 3 || mode == 4)
                {
                    var reader = typeof(MainPage).GetMethod("ReadMdl2SystemAnimationsEnabled", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
                    bool isolated = reader != null && (reader.GetMethodImplementationFlags() & System.Reflection.MethodImplAttributes.NoInlining) != 0;
                    Check(Windows.UI.ViewManagement.UISettings.Reads == 0 && isolated, "Guarded API reads must be skipped and isolated from JIT inlining.");
                }
            }
            Reset();
            {
                var page = new MainPage(); var group = page.Group("regular", 0, 100); int commits = 0;
                page.Run(group, null, false, () => commits++);
                Check(commits == 1 && page.Pending == 0 && Storyboard.Started.Count == 0, "Offscreen groups must not allocate or force layout for animations.");
                group = page.Group("pinned"); Storyboard.FailBegin = true;
                page.Run(group, new FrameworkElement(), false, () => commits++);
                Check(commits == 2 && page.Pending == 0, "Animation failures must preserve the accepted state.");
                Storyboard.FailBegin = false; page.Run(group, new FrameworkElement(), false, () => commits++);
                Storyboard.FailStop = true; page.Cancel();
                Check(commits == 3 && page.Pending == 0, "Native teardown errors must not lose accepted state.");
                Storyboard.FailStop = false;
                var other = page.Group("folder");
                page.Run(group, new FrameworkElement(), false, () => { commits++; page.Cancel(); });
                page.Run(other, new FrameworkElement(), false, () => commits++);
                page.Cancel(); Check(commits == 5 && page.Pending == 0, "Multiple pending groups and reentrant teardown must each commit once.");
                page.Cancel(); Check(commits == 5, "Repeated cancellation must be harmless.");
            }
            Console.WriteLine("PASS: " + checks + " exact production MDL2 group animation assertions; pinned/folders/conversations/local, native themes, reversal, recycle, reduced motion, cancellation and source/selection/scroll identity.");
            Console.WriteLine("LIMIT: deterministic native animation/list dependencies; compositor pixels and real input timing require installed-device acceptance.");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
