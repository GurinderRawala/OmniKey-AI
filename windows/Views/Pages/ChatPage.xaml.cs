using System;
using System.Linq;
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
        private Controls.ChatDiffPanel? _diffPanel;
        private bool _diffRefreshScheduled;
        private Guid? _diffMessageId;
        private string? _diffSessionId;
        private double? _diffWidth;

        /// <summary>Tracks the prior value of <see cref="ChatViewModel.IsLoadingHistory"/>
        /// so we can detect the true → false transition (history finished loading)
        /// and scroll the transcript to the bottom — same behaviour every other
        /// modern chat app has when you re-open an old conversation.</summary>
        private bool _wasLoadingHistory;
        private readonly ChatScrollFollow _scrollFollow = new();
        private bool _scrollScheduled;
        private bool _loadingOlder;
        private Guid? _olderAnchorId;
        private double _olderAnchorY;

        public ChatPage()
        {
            InitializeComponent();
            _vm = new ChatViewModel();
            DataContext = _vm;

            Loaded += OnPageLoaded;
            Unloaded += OnPageUnloaded;

            ComposerInput.PreviewKeyDown += OnComposerKeyDown;
            _vm.Messages.CollectionChanged += OnDiffMessagesChanged;
            ChatModel.Shared.StateChanged += OnDiffModelChanged;
            SizeChanged += (_, _) => UpdateDiffWidth();


            // Wire scroll-to-bottom behaviour: when the VM finishes loading
            // an old session's history, when a new message is appended
            // (e.g. the user just sent one), and on initial page load.
            _vm.PropertyChanged += OnVmPropertyChanged;
            _vm.Messages.CollectionChanged += OnMessagesCollectionChanged;
        }

        private void OnOpenChanges(object sender, RoutedEventArgs e)
        {
            if (!Diffs.DiffViewPreference.Enabled || sender is not FrameworkElement { DataContext: ChatBlockRow block }) return;
            var message = _vm.Messages.FirstOrDefault(row => row.Source.Blocks.Contains(block.Source));
            if (message is null) return;
            if (_diffPanel is null)
            {
                _diffPanel = new Controls.ChatDiffPanel();
                _diffPanel.CloseRequested += (_, _) => CloseDiffPanel();
                DiffHost.Content = _diffPanel;
            }
            _diffMessageId = message.Source.Id;
            _diffSessionId = ChatModel.Shared.ActiveSessionId;
            RefreshDiffPanel();
        }

        private void OnDiffModelChanged(object? sender, EventArgs e)
        {
            if (_diffMessageId is null) return;
            if (_diffSessionId != ChatModel.Shared.ActiveSessionId) { CloseDiffPanel(); return; }
            if (_diffRefreshScheduled) return;
            _diffRefreshScheduled = true;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
            {
                _diffRefreshScheduled = false;
                if (IsLoaded) RefreshDiffPanel();
            }));
        }

        private void OnDiffMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e) => OnDiffModelChanged(sender, EventArgs.Empty);

        private void RefreshDiffPanel()
        {
            if (!Diffs.DiffViewPreference.Enabled) { CloseDiffPanel(); return; }
            if (_diffMessageId is null) return;
            if (_diffPanel is null) return;
            if (_diffSessionId != ChatModel.Shared.ActiveSessionId) { CloseDiffPanel(); return; }
            var row = _vm.Messages.FirstOrDefault(item => item.Source.Id == _diffMessageId);
            if (row is null) { CloseDiffPanel(); return; }
            var selection = Diffs.DiffPanelSelection.Choose(_diffSessionId, row.Source.Blocks
                .Where(b => b.SessionDiff is not null || b.LiveDiff is not null).Select(b => (b.SessionDiff, b.LiveDiff)));
            if (selection is null) return;
            if (DiffHost.Visibility != Visibility.Visible)
            {
                DiffHost.Visibility = Visibility.Visible;
                DiffSplitter.Visibility = Visibility.Visible;
                UpdateDiffWidth();
            }
            _diffPanel.Show(selection with { SourceId = row.Source.Id.ToString() });
        }

        private void UpdateDiffWidth()
        {
            if (DiffHost.Visibility != Visibility.Visible) { DiffColumn.MinWidth = 0; DiffColumn.Width = new GridLength(0); return; }
            double available = Math.Max(0, ActualWidth - ChatColumn.ActualWidth - DiffColumn.ActualWidth);
            double maximum = Math.Max(240, ActualWidth - available - ChatColumn.MinWidth);
            double width = Math.Clamp(_diffWidth ?? ActualWidth * 0.42, 240, maximum);
            DiffColumn.MinWidth = 240;
            DiffColumn.MaxWidth = maximum;
            DiffColumn.Width = new GridLength(width);
            ChatColumn.Width = new GridLength(1, GridUnitType.Star);
        }

        private void OnDiffResizeKeyUp(object sender, KeyEventArgs e)
        {
            if (e.Key is Key.Left or Key.Right) _diffWidth = DiffColumn.ActualWidth;
        }

        private void OnDiffResized(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
        {
            _diffWidth = DiffColumn.ActualWidth;
            ChatColumn.Width = new GridLength(1, GridUnitType.Star);
        }

        private void CloseDiffPanel()
        {
            _diffMessageId = null; _diffSessionId = null;
            DiffHost.Visibility = Visibility.Collapsed;
            DiffSplitter.Visibility = Visibility.Collapsed;
            DiffHost.Content = null;
            _diffPanel?.Dispose();
            _diffPanel = null;
            UpdateDiffWidth();
        }

        private async System.Threading.Tasks.Task LoadDiffPreferenceAsync()
        {
            try { var settings = await new ApiClient().FetchAppSettingsAsync(); Diffs.DiffViewPreference.Apply(settings.DiffViewEnabled); }
            catch { /* Keep default/current preference when the backend is temporarily unavailable. */ }
            if (IsLoaded) RefreshDiffPanel();
        }

        private void OnPageLoaded(object? sender, RoutedEventArgs e)
        {
            _vm.LoadCommand.Execute(null);
            _ = LoadDiffPreferenceAsync();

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
            _vm.Messages.CollectionChanged -= OnDiffMessagesChanged;
            ChatModel.Shared.StateChanged -= OnDiffModelChanged;
            CloseDiffPanel();
            _vm.Dispose();
        }

        private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ChatViewModel.IsDiffViewEnabled)) { RefreshDiffPanel(); }
            if (e.PropertyName == nameof(ChatViewModel.GitHubInfo)) SessionPullRequestsButton.IsChecked = false;
            if (e.PropertyName == nameof(ChatViewModel.IsLoadingOlderHistory))
            {
                if (!_loadingOlder && _vm.IsLoadingOlderHistory)
                {
                    _loadingOlder = true;
                    _scrollFollow.Pause();
                    _olderAnchorId = null;
                    for (int i = 0; i < _vm.Messages.Count; i++)
                    {
                        if (TranscriptItems.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement container) continue;
                        double y = container.TranslatePoint(new Point(), TranscriptScroll).Y;
                        if (y + container.ActualHeight < 0) continue;
                        _olderAnchorId = _vm.Messages[i].Source.Id; _olderAnchorY = y; break;
                    }
                }
                else if (_loadingOlder && !_vm.IsLoadingOlderHistory)
                {
                    Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new System.Action(() =>
                    {
                        try
                        {
                            var anchor = _vm.Messages.FirstOrDefault(row => row.Source.Id == _olderAnchorId);
                            if (anchor is not null && TranscriptItems.ItemContainerGenerator.ContainerFromItem(anchor) is FrameworkElement container)
                                TranscriptScroll.ScrollToVerticalOffset(TranscriptScroll.VerticalOffset + container.TranslatePoint(new Point(), TranscriptScroll).Y - _olderAnchorY);
                        }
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
