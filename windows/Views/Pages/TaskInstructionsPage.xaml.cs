using System.Windows.Controls;
using OmniKey.Windows.ViewModels;

namespace OmniKey.Windows.Views.Pages
{
    public partial class TaskInstructionsPage : Page
    {
        internal event System.Action<TaskTemplateDto>? ValidDefaultSaved;

        public TaskInstructionsPage()
        {
            InitializeComponent();
            var vm = new TaskInstructionsViewModel();
            DataContext = vm;
            vm.ValidDefaultSaved += updated => ValidDefaultSaved?.Invoke(updated);
            Loaded += async (_, _) => await vm.LoadCommand.ExecuteAsync(null);
        }
    }
}
