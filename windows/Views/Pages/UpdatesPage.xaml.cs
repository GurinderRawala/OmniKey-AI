using System.Windows.Controls;
using OmniKey.Windows.ViewModels;

namespace OmniKey.Windows.Views.Pages
{
    public partial class UpdatesPage : Page
    {
        public UpdatesPage() : this(UpdatesViewModel.Shared, true) { }

        internal UpdatesPage(UpdatesViewModel vm, bool checkOnLoad)
        {
            InitializeComponent();
            DataContext = vm;
            if (checkOnLoad) Loaded += async (_, _) =>
            {
                await vm.CheckOnLoadAsync();
            };
        }
    }
}
