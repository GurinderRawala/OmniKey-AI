using System;
using System.Windows;
using System.Windows.Controls;
using OmniKey.Windows.Diffs;

namespace OmniKey.Windows.Views
{
    public partial class SessionDiffWindow : Window
    {
        private readonly string _sessionId;
        private readonly string _diffId;
        private bool _loaded;
        private int _requestVersion;

        internal SessionDiffWindow(string sessionId, SavedSessionDiff diff)
        {
            InitializeComponent();
            _sessionId = sessionId;
            _diffId = diff.id;
            Title = $"OmniKey AI · {diff.Detail}";
            Closed += (_, _) => ++_requestVersion;
            Loaded += async (_, _) => { _loaded = true; await LoadDiffAsync(); };
        }

        private async void OnLayoutChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loaded) await LoadDiffAsync();
        }

        private async System.Threading.Tasks.Task LoadDiffAsync()
        {
            int version = ++_requestVersion;
            string layout = (LayoutPicker.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "unified";
            StatusText.Text = "Loading saved changes…";
            ErrorText.Text = "";
            Browser.Visibility = Visibility.Collapsed;
            try
            {
                string theme = SystemParameters.HighContrast ? "light" : "dark";
                SessionDiffDocument document = await new SessionDiffService().FetchAsync(_sessionId, _diffId, theme, layout);
                if (version != _requestVersion) return;
                Browser.NavigateToString(document.Html);
                Browser.Visibility = Visibility.Visible;
                StatusText.Text = $"+{document.Added}  −{document.Deleted}";
            }
            catch (Exception ex)
            {
                if (version != _requestVersion) return;
                StatusText.Text = "Changes unavailable";
                ErrorText.Text = ex is SessionDiffException ? ex.Message : "Saved changes could not be loaded. Try again.";
            }
        }
    }
}
