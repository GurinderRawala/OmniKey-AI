using System;
using OmniKey.Windows.ViewModels;
using OmniKey.Windows.Views.Pages;
using Wpf.Ui.Controls;

namespace OmniKey.Windows.Views
{
    public partial class MainWindow : FluentWindow
    {
        public MainWindow() : this(null, true) { }

        internal MainWindow(UpdatesViewModel? updates, bool navigateOnLoad)
        {
            InitializeComponent();
            RootNavigation.Navigating += (_, _) => TrackVisibleUpdateEditors();
            RootNavigation.Navigated += (_, _) => Dispatcher.BeginInvoke(new Action(TrackVisibleUpdateEditors));
            DataContext = updates is null ? new MainWindowViewModel() : new { ApplicationTitle = "OmniKey", Updates = updates };
            if (navigateOnLoad) Loaded += (_, _) => RootNavigation.Navigate(typeof(ChatPage));
        }

        /// <summary>
        /// Programmatic navigation hook used by the tray-icon menu so the user
        /// lands directly on the page they clicked (e.g. "Subscription" →
        /// LicensePage). Falls back silently if the navigation frame isn't
        /// ready or the type is invalid.
        /// </summary>
        public void NavigateTo(Type pageType)
        {
            try
            {
                RootNavigation?.Navigate(pageType);
            }
            catch (Exception)
            {
                // Navigation can throw if the nav view is mid-teardown; we
                // tolerate that — the user can re-click the menu item.
            }
        }

        private readonly System.Collections.Generic.List<WeakReference<object>> _updateEditors = new();

        internal void TrackUpdateEditor(object model)
        {
            if (model is not (ScheduledJobsViewModel or TaskInstructionsViewModel or SkillsViewModel or MCPServersViewModel)) return;
            _updateEditors.RemoveAll(reference => !reference.TryGetTarget(out _));
            if (!_updateEditors.Exists(reference => reference.TryGetTarget(out var existing) && ReferenceEquals(existing, model)))
                _updateEditors.Add(new(model));
        }

        internal static bool IsUpdateEditorPage(Type? type) =>
            type == typeof(LicensePage) || type == typeof(SettingsPage) ||
            type == typeof(ScheduledJobsPage) || type == typeof(TaskInstructionsPage) ||
            type == typeof(SkillsPage) || type == typeof(MCPServersPage);

        // Conservatively protect visible editor surfaces and live cached editor state.
        // No draft text or credentials are persisted by this guard.
        private void TrackVisibleUpdateEditors() => TrackUpdateEditorsUnder(RootNavigation);

        private void TrackUpdateEditorsUnder(System.Windows.DependencyObject element)
        {
            if (element is System.Windows.FrameworkElement { DataContext: { } model }) TrackUpdateEditor(model);
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(element); i++)
                TrackUpdateEditorsUnder(System.Windows.Media.VisualTreeHelper.GetChild(element, i));
        }

        internal bool HasUpdateRestartSensitivePage
        {
            get
            {
                // Also scan synchronously: a timer tick may precede the queued navigation callback.
                TrackVisibleUpdateEditors();
                return IsUpdateEditorPage((RootNavigation.SelectedItem as NavigationViewItem)?.TargetPageType) ||
                    _updateEditors.Exists(reference => reference.TryGetTarget(out var model) && model switch
                    {
                        ScheduledJobsViewModel jobs => jobs.HasUnsavedChanges || jobs.IsLoading,
                        TaskInstructionsViewModel instructions => instructions.IsLoading ||
                            !string.IsNullOrWhiteSpace(instructions.Heading) || !string.IsNullOrWhiteSpace(instructions.Instructions),
                        SkillsViewModel skills => skills.IsEditorOpen || skills.IsSaving,
                        MCPServersViewModel servers => servers.HasSelection || servers.IsLoading,
                        _ => false
                    });
            }
        }
        private void OnPaneToggleClick(object sender, System.Windows.RoutedEventArgs e)
        {
            if (RootNavigation is null) return;
            RootNavigation.IsPaneOpen = !RootNavigation.IsPaneOpen;
        }
    }
}
