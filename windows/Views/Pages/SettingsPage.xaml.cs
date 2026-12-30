using System;
using System.IO;
using Wpf.Ui.Appearance;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OmniKey.Windows.ViewModels;
using Wpf.Ui.Controls;

namespace OmniKey.Windows.Views.Pages
{
    public partial class SettingsPage : Page
    {
        private readonly SettingsViewModel _vm;
        private bool _syncingTheme = true;

        private readonly UpdatesViewModel? _updates;
        private readonly bool _loadOnShow;

        public SettingsPage() : this(null, true) { }

        internal SettingsPage(UpdatesViewModel? updates, bool loadOnShow)
        {
            _updates = updates;
            _loadOnShow = loadOnShow;
            InitializeComponent();
            _vm = new SettingsViewModel();
            DataContext = _vm;
            SyncThemeSelection();

            // The Updates and Manual sections are full pages hosted in the right
            // pane. Navigate each frame the first time its section is opened so
            // we don't kick off UpdatesPage's auto version-check until the user
            // actually asks for it.
            _vm.PropertyChanged += OnViewModelPropertyChanged;

            Loaded += async (_, _) =>
            {
                CollapseMainSidebar();
                if (_loadOnShow && _vm.LoadCommand.CanExecute(null))
                    await _vm.LoadCommand.ExecuteAsync(null);
            };
        }

        private void SyncThemeSelection()
        {
            _syncingTheme = true;
            AppThemeSelector.SelectedIndex = (Application.Current as App)?.Theme.Preference == ApplicationTheme.Light ? 0 : 1;
            _syncingTheme = false;
        }

        private void OnAppThemeChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncingTheme || AppThemeSelector.SelectedIndex < 0 || Application.Current is not App app) return;
            try
            {
                app.Theme.SetPreference(AppThemeSelector.SelectedIndex == 0 ? ApplicationTheme.Light : ApplicationTheme.Dark);
                AppThemeError.Text = "";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                SyncThemeSelection();
                AppThemeError.Text = "Couldn't save the theme preference. Check your profile folder permissions and try again.";
            }
        }

        /// <summary>
        /// Auto-collapses the app's main navigation pane when the Settings page
        /// opens so the settings sidebar + detail get the full window width. The
        /// user can reopen it with the title-bar pane toggle. Best-effort: walks
        /// up the visual tree to the hosting NavigationView.
        /// </summary>
        private void CollapseMainSidebar()
        {
            DependencyObject? current = this;
            while (current is not null)
            {
                if (current is NavigationView nav)
                {
                    nav.IsPaneOpen = false;
                    return;
                }
                current = VisualTreeHelper.GetParent(current);
            }
        }

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(SettingsViewModel.SelectedSection)) return;

            // Lazy-navigate on first open so we don't fire UpdatesPage's version
            // check or the Usage page's /api/usage fetch until they're asked for.
            if (_vm.SelectedSection == SettingsSection.Usage && UsageFrame.Content is null)
                UsageFrame.Navigate(new UsagePage());
            else if (_vm.SelectedSection == SettingsSection.Updates && UpdatesFrame.Content is null)
                UpdatesFrame.Navigate(_updates is null ? new UpdatesPage() : new UpdatesPage(_updates, false));
            else if (_vm.SelectedSection == SettingsSection.Manual && ManualFrame.Content is null)
                ManualFrame.Navigate(new ManualPage());
        }
    }
}
