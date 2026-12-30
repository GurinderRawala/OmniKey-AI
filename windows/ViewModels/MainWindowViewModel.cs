using CommunityToolkit.Mvvm.ComponentModel;

namespace OmniKey.Windows.ViewModels
{
    public partial class MainWindowViewModel : ObservableObject
    {
        public object Updates => UpdatesViewModel.Shared;

        [ObservableProperty]
        private string applicationTitle = "OmniKey";
    }
}
