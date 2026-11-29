using System;
using System.ComponentModel;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OmniKey.Windows.ViewModels;
using Wpf.Ui.Controls;

namespace OmniKey.Windows.Views.Pages
{
    public partial class ChatPage : Page
    {
        private readonly ChatViewModel _vm;

        /// <summary>Tracks the prior value of <see cref="ChatViewModel.IsLoadingHistory"/>
        /// so we can detect the true → false transition (history finished loading)
        /// and scroll the transcript to the bottom — same behaviour every other
        /// modern chat app has when you re-open an old conversation.</summary>
        private bool _wasLoadingHistory;
        private readonly ChatScrollFollow _scrollFollow = new();
        private bool _scrollScheduled;
        private bool _loadingOlder;
        private double _olderExtent;

        public ChatPage()
        {
            InitializeComponent();
            _vm = new ChatViewModel();
            DataContext = _vm;

            Loaded += OnPageLoaded;
            Unloaded += OnPageUnloaded;

            ComposerInput.PreviewKeyDown += OnComposerKeyDown;


            // Wire scroll-to-bottom behaviour: when the VM finishes loading
            // an old session's history, when a new message is appended
            // (e.g. the user just sent one), and on initial page load.
            _vm.PropertyChanged += OnVmPropertyChanged;
            _vm.Messages.CollectionChanged += OnMessagesCollectionChanged;
        }

        private void OnPageLoaded(object? sender, RoutedEventArgs e)
        {
            _vm.LoadCommand.Execute(null);

            // Chat has its own sidebar — collapse the outer NavigationView
            // pane so we get the full chat surface. The user can re-open it
            // any time via the hamburger toggle in the nav header.
            var nav = FindAncestor<NavigationView>(this);
            if (nav is not null) nav.IsPaneOpen = false;

            // Initial render: if the active session was restored from
            // cached state (no history fetch needed), IsLoadingHistory
            // never flips, so anchor at the bottom here too.
            _wasLoadingHistory = _vm.IsLoadingHistory;
            ScheduleScrollToBottom();
        }

        private void OnPageUnloaded(object? sender, RoutedEventArgs e)
        {
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm.Messages.CollectionChanged -= OnMessagesCollectionChanged;
            _vm.Dispose();
        }

        private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ChatViewModel.GitHubInfo)) SessionPullRequestsButton.IsChecked = false;
            if (e.PropertyName == nameof(ChatViewModel.IsLoadingOlderHistory))
            {
                if (!_loadingOlder && _vm.IsLoadingOlderHistory)
                {
                    _loadingOlder = true;
                    _scrollFollow.Pause();
                    _olderExtent = TranscriptScroll?.ExtentHeight ?? 0;
                }
                else if (_loadingOlder && !_vm.IsLoadingOlderHistory)
                {
                    Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new System.Action(() =>
                    {
                        try { TranscriptScroll?.ScrollToVerticalOffset(TranscriptScroll.VerticalOffset + Math.Max(0, TranscriptScroll.ExtentHeight - _olderExtent)); }
                        finally { _loadingOlder = false; }
                    }));
                }
                return;
            }
            if (e.PropertyName != nameof(ChatViewModel.IsLoadingHistory)) return;

            // We only care about the true → false edge — that's the moment
            // a freshly opened session's transcript has been populated.
            bool now = _vm.IsLoadingHistory;
            if (_wasLoadingHistory && !now)
            {
                _scrollFollow.JumpToLatest();
                ScheduleScrollToBottom();
            }
            _wasLoadingHistory = now;
        }

        private void OnMessagesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            // Progress/tool blocks replace the existing assistant row, rather
            // than adding a new message. Keep following only if the reader was
            // already at the bottom; never interrupt older-history pagination.
            if (_loadingOlder || _vm.IsLoadingOlderHistory) return;
            if (e.Action is NotifyCollectionChangedAction.Add or NotifyCollectionChangedAction.Replace)
            {
                if (_scrollFollow.FollowsLatest) ScheduleScrollToBottom();
                else JumpToLatestButton.Visibility = Visibility.Visible;
            }
        }

        /// <summary>Defer the scroll until after the FlowDocument has finished
        /// laying out the new content. Loaded priority means we run after
        /// WPF's measure/arrange pass so the ScrollViewer's ScrollableHeight
        /// reflects the final document height.</summary>
        private void ScheduleScrollToBottom()
        {
            if (_scrollScheduled) return;
            _scrollScheduled = true;
            Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Loaded,
                new Action(() =>
                {
                    _scrollScheduled = false;
                    if (IsLoaded && !_loadingOlder && !_vm.IsLoadingOlderHistory && _scrollFollow.FollowsLatest)
                        TranscriptScroll?.ScrollToBottom();
                }));
        }

        private void OnTranscriptScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            // Nested tool/Markdown viewers bubble ScrollChanged too.
            if (!ReferenceEquals(e.OriginalSource, TranscriptScroll) || _loadingOlder || _vm.IsLoadingOlderHistory) return;
            if (_scrollFollow.OnScroll(e.VerticalOffset, e.ExtentHeight, e.ViewportHeight,
                                      e.ExtentHeightChange, e.ViewportHeightChange))
                ScheduleScrollToBottom();
            JumpToLatestButton.Visibility = _scrollFollow.FollowsLatest ? Visibility.Collapsed : Visibility.Visible;
        }

        private void OnJumpToLatest(object sender, RoutedEventArgs e)
        {
            _scrollFollow.JumpToLatest();
            JumpToLatestButton.Visibility = Visibility.Collapsed;
            ScheduleScrollToBottom();
        }

        private void OnSessionActionsClick(object sender, RoutedEventArgs e)
        {
            if (sender is not System.Windows.Controls.Button button) return;
            DependencyObject? current = button;
            while (current is not null && current is not Border { ContextMenu: not null })
                current = VisualTreeHelper.GetParent(current);
            if (current is Border row && row.ContextMenu is { } menu)
            {
                menu.PlacementTarget = row;
                menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
                menu.IsOpen = true;
            }
            e.Handled = true;
        }

        private void OnComposerKeyDown(object sender, KeyEventArgs e)
        {
            // Enter sends; Shift+Enter inserts a newline (default TextBox behavior).
            if (e.Key == Key.Enter && !Keyboard.IsKeyDown(Key.LeftShift) && !Keyboard.IsKeyDown(Key.RightShift))
            {
                if (_vm.SendCommand.CanExecute(null))
                {
                    _vm.SendCommand.Execute(null);
                }
                e.Handled = true;
            }
        }

        /// <summary>
        /// FlowDocumentScrollViewer always handles MouseWheel internally,
        /// even with its own scrollbar disabled, which traps wheel events
        /// over the assistant's final-answer card and prevents the outer
        /// transcript from scrolling. Mark the event handled here and
        /// re-raise it on the parent so it bubbles up to the transcript
        /// ScrollViewer.
        /// </summary>
        private void OnInnerScrollableMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (sender is not UIElement source) return;
            if (sender is ScrollViewer inner &&
                ((e.Delta > 0 && inner.VerticalOffset > 0) ||
                 (e.Delta < 0 && inner.VerticalOffset < inner.ScrollableHeight)))
            {
                e.Handled = true;
                if (e.Delta > 0) inner.LineUp(); else inner.LineDown();
                return;
            }
            e.Handled = true;
            var bubbling = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
            {
                RoutedEvent = MouseWheelEvent,
                Source = sender,
            };
            (VisualTreeHelper.GetParent(source) as UIElement)?.RaiseEvent(bubbling);
        }

        private static T? FindAncestor<T>(DependencyObject start) where T : DependencyObject
        {
            var current = VisualTreeHelper.GetParent(start);
            while (current is not null)
            {
                if (current is T match) return match;
                current = VisualTreeHelper.GetParent(current);
            }
            return null;
        }
    }
}
