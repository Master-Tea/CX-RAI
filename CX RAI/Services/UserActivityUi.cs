using System;
using System.Runtime.CompilerServices;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using CX_RAI.Views;

namespace CX_RAI.Services
{
    public static class UserActivityUi
    {
        private static readonly ConditionalWeakTable<DependencyObject, object> Attached = new ConditionalWeakTable<DependencyObject, object>();
        private static readonly ConditionalWeakTable<RoutedEventArgs, object> Observed = new ConditionalWeakTable<RoutedEventArgs, object>();
        public static void Attach(FrameworkElement root)
        {
            if (root == null || Attached.TryGetValue(root, out var marker)) return;
            Attached.Add(root, new object());
            root.Loaded += (sender, args) => { UserActivityLog.RefreshEnvironment(root); AttachTree(root); };
            root.AddHandler(UIElement.TappedEvent, new TappedEventHandler((sender, args) => {
                if (Observed.TryGetValue(args, out var seen)) return;
                Observed.Add(args, new object());
                TryRecordTarget(args.OriginalSource as DependencyObject, "tap");
            }), true);
            root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((sender, args) => {
                if ((args.Key == VirtualKey.Enter || args.Key == VirtualKey.Space) && !Observed.TryGetValue(args, out var seen)) {
                    Observed.Add(args, new object()); TryRecordTarget(args.OriginalSource as DependencyObject, "keyboard");
                }
            }), true);
            if (root is Frame frame) frame.Navigated += (sender, args) => {
                var page = args.Content as FrameworkElement;
                if (page == null) return;
                UserActivityLog.Record("navigation", "opened", (page as ChatPage)?.ActivitySessionId, page.GetType().Name);
                page.Loaded += PageLoaded;
            };
        }
        private static void PageLoaded(object sender, RoutedEventArgs args)
        {
            var page = sender as FrameworkElement;
            page.Loaded -= PageLoaded;
            UserActivityLog.RefreshEnvironment(page);
            AttachTree(page);
        }
        private static ChatPage ChatFor(DependencyObject element)
        {
            while (element != null) { if (element is ChatPage chat) return chat; if (element is MainPage main) return main.ActivityChatPage; element = VisualTreeHelper.GetParent(element); }
            return null;
        }
        private static void TryRecordTarget(DependencyObject element, string stage)
        {
            try { RecordTarget(element, stage); } catch { /* Observation never changes the input event. */ }
        }
        private static void RecordTarget(DependencyObject element, string stage)
        {
            while (element != null)
            {
                if (element is ButtonBase || element is SelectorItem || element is ToggleSwitch || element is ComboBox || element is Slider)
                {
                    var control = (FrameworkElement)element;
                    var chat = ChatFor(control);
                    var targetSession = (control as SelectorItem)?.DataContext as CX_RAI.Models.SessionInfo;
                    var context = chat?.ActivityContext ?? new Newtonsoft.Json.Linq.JObject();
                    if (control is ToggleSwitch toggle) context["features"] = new Newtonsoft.Json.Linq.JArray(toggle.IsOn ? "control_on" : "control_off");
                    if (control is ToggleButton button) context["features"] = new Newtonsoft.Json.Linq.JArray(button.IsChecked == true ? "control_on" : "control_off");
                    UserActivityLog.RefreshEnvironment(Window.Current.Content as FrameworkElement);
                    UserActivityLog.Record("ui", control.GetType().Name, targetSession != null ? targetSession.Id : chat?.ActivitySessionId, chat?.GetType().Name,
                        string.IsNullOrEmpty(control.Name) ? ControlPath(control) : control.Name, stage, context: context);
                    HookFlyouts(control, chat);
                    return;
                }
                element = VisualTreeHelper.GetParent(element);
            }
        }
        private static string ControlPath(DependencyObject element)
        {
            string path = element.GetType().Name;
            for (int depth = 0; depth < 6; depth++) {
                var parent = VisualTreeHelper.GetParent(element);
                if (parent == null) break;
                int index = 0;
                while (index < VisualTreeHelper.GetChildrenCount(parent) && VisualTreeHelper.GetChild(parent,index) != element) index++;
                path = parent.GetType().Name + "." + index + "/" + path;
                if (parent is Page) break;
                element = parent;
            }
            return path.Length <= 160 ? path : path.Substring(path.Length - 160);
        }
        private static void AttachTree(DependencyObject node)
        {
            if (node is Frame frame) Attach(frame);
            if (node is FrameworkElement element) HookFlyouts(element, ChatFor(element));
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) AttachTree(VisualTreeHelper.GetChild(node, i));
        }
        private static void HookFlyouts(FrameworkElement element, ChatPage chat)
        {
            HookFlyout((element as Button)?.Flyout, chat, element);
            if (Windows.Foundation.Metadata.ApiInformation.IsPropertyPresent("Windows.UI.Xaml.UIElement", "ContextFlyout"))
                HookFlyout(element.ContextFlyout, chat, element);
            HookFlyout(FlyoutBase.GetAttachedFlyout(element), chat, element);
        }
        private static void HookFlyout(FlyoutBase flyout, ChatPage chat, FrameworkElement owner)
        {
            if (flyout == null || Attached.TryGetValue(flyout, out var marker)) return;
            Attached.Add(flyout, new object());
            flyout.Opened += (sender, args) => {
                if (flyout is MenuFlyout menu) for (int i = 0; i < menu.Items.Count; i++) HookMenu(menu.Items[i], chat, owner.Name + "." + i);
                else if (flyout is Flyout content) Attach(content.Content as FrameworkElement);
            };
        }
        public static void TrackMenu(MenuFlyout menu, FrameworkElement owner, Func<string> session = null)
        {
            if (menu == null || Attached.TryGetValue(menu, out var marker)) return;
            Attached.Add(menu, new object());
            menu.Opened += (sender,args) => {
                for (int i = 0; i < menu.Items.Count; i++) HookMenu(menu.Items[i], ChatFor(owner), owner.GetType().Name + ".menu." + i, session);
            };
        }

        public static void TrackFlyout(Flyout flyout, FrameworkElement owner)
        {
            if (flyout == null || Attached.TryGetValue(flyout, out var marker)) return;
            Attached.Add(flyout, new object());
            flyout.Opened += (sender, args) => {
                AttachTree(flyout.Content as DependencyObject);
                UserActivityLog.Record("ui", "menu_opened", ChatFor(owner)?.ActivitySessionId, owner.GetType().Name, owner.Name, "open", context: ChatFor(owner)?.ActivityContext);
            };
        }
        private static void HookMenu(MenuFlyoutItemBase item, ChatPage chat, string ownerName, Func<string> session = null)
        {
            if (Attached.TryGetValue(item, out var marker)) return;
            Attached.Add(item, new object());
            if (item is MenuFlyoutSubItem sub) for (int i = 0; i < sub.Items.Count; i++) HookMenu(sub.Items[i], chat, ownerName + "." + i, session);
            if (item is MenuFlyoutItem command) command.Click += (sender, args) => UserActivityLog.Record("ui", "menu_click", session != null ? session() : chat?.ActivitySessionId,
                chat?.GetType().Name, string.IsNullOrEmpty(item.Name) ? ownerName + ".menu" : item.Name, "click", context: chat?.ActivityContext);
            if (item is ToggleMenuFlyoutItem toggle) toggle.Click += (sender, args) => UserActivityLog.Record("ui", "menu_toggle", session != null ? session() : chat?.ActivitySessionId,
                chat?.GetType().Name, string.IsNullOrEmpty(item.Name) ? ownerName + ".menu" : item.Name, "click", context: chat?.ActivityContext);
        }
    }
}
