using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Windows.Foundation.Metadata;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media.Animation;
using CX_RAI.Services;

namespace CX_RAI.Views
{
    public sealed partial class MainPage
    {
        private sealed class Mdl2GroupTransition
        {
            internal Storyboard Animation;
            internal Action Commit;
            internal FrameworkElement Header;
            internal RoutedEventHandler Unloaded;
            internal readonly List<FrameworkElement> Targets = new List<FrameworkElement>();
        }

        private readonly Dictionary<Mdl2SidebarGroup, Mdl2GroupTransition> _mdl2GroupTransitions =
            new Dictionary<Mdl2SidebarGroup, Mdl2GroupTransition>();

        private static bool Mdl2GroupAnimationsEnabled()
        {
            try
            {
                return ApiInformation.IsPropertyPresent("Windows.UI.ViewManagement.UISettings", "AnimationsEnabled") &&
                    ReadMdl2SystemAnimationsEnabled();
            }
            catch { return false; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool ReadMdl2SystemAnimationsEnabled() => new UISettings().AnimationsEnabled;

        private void RunMdl2GroupTransition(Mdl2SidebarGroup group, FrameworkElement header, bool expanding, Action commitState)
        {
            if (commitState == null) return;
            CompleteMdl2GroupTransition(group);
            bool animate = UiStyleService.IsMdl2 && !_isNavigatedAway && Mdl2GroupAnimationsEnabled();
            Mdl2SessionList.ItemContainerTransitions = animate
                ? new TransitionCollection { new EntranceThemeTransition { IsStaggeringEnabled = false }, new RepositionThemeTransition() }
                : null;
            if (!animate || group == null)
            {
                CancelMdl2GroupTransitions();
                commitState();
                return;
            }

            // Collection edits retain the native source, selection and scroll; theme transitions own layout motion.
            if (expanding)
            {
                commitState();
                return;
            }

            var state = new Mdl2GroupTransition { Commit = commitState, Header = header };
            foreach (Mdl2SidebarGroup candidate in _mdl2SidebarGroups)
            {
                if (!ReferenceEquals(candidate, group) && !(group.Key == "folders" && candidate.Key == "folder"))
                    continue;
                foreach (Mdl2SidebarSession item in candidate.Items)
                {
                    var container = Mdl2SessionList.ContainerFromItem(item) as FrameworkElement;
                    if (container != null && !state.Targets.Contains(container)) state.Targets.Add(container);
                }
            }
            if (state.Targets.Count == 0)
            {
                commitState();
                return;
            }

            var animation = new Storyboard();
            foreach (FrameworkElement target in state.Targets)
            {
                var fade = new FadeOutThemeAnimation();
                Storyboard.SetTarget(fade, target);
                animation.Children.Add(fade);
            }
            state.Animation = animation;
            _mdl2GroupTransitions[group] = state;
            if (header != null)
            {
                state.Unloaded = (sender, args) => CompleteMdl2GroupTransition(group);
                header.Unloaded += state.Unloaded;
            }
            animation.Completed += (sender, args) =>
            {
                if (_mdl2GroupTransitions.TryGetValue(group, out Mdl2GroupTransition current) && ReferenceEquals(current, state))
                    CompleteMdl2GroupTransition(group);
            };
            try { animation.Begin(); }
            catch { CompleteMdl2GroupTransition(group); }
        }

        private void CompleteMdl2GroupTransition(Mdl2SidebarGroup group)
        {
            if (group == null || !_mdl2GroupTransitions.TryGetValue(group, out Mdl2GroupTransition state)) return;
            _mdl2GroupTransitions.Remove(group);
            if (state.Header != null) state.Header.Unloaded -= state.Unloaded;
            Action commit = state.Commit;
            state.Commit = null;
            try { state.Animation.Stop(); }
            catch { }
            commit?.Invoke();
        }

        private void CompleteMdl2GroupTransitionForContainer(FrameworkElement container)
        {
            if (container == null) return;
            foreach (var entry in new List<KeyValuePair<Mdl2SidebarGroup, Mdl2GroupTransition>>(_mdl2GroupTransitions))
                if (entry.Value.Targets.Contains(container)) CompleteMdl2GroupTransition(entry.Key);
        }

        private void CancelMdl2GroupTransitions()
        {
            foreach (Mdl2SidebarGroup group in new List<Mdl2SidebarGroup>(_mdl2GroupTransitions.Keys))
                CompleteMdl2GroupTransition(group);
        }
    }
}
