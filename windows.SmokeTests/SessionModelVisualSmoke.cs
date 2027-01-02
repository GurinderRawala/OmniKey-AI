using System;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OmniKey.Windows;
using OmniKey.Windows.ViewModels;
using OmniKey.Windows.Views.Pages;

internal static partial class Program
{
    private static void ExercisePinnedAndModels(App app)
    {
        var model = (ChatModel)Activator.CreateInstance(typeof(ChatModel), nonPublic: true)!;
        var page = new ChatPage();
        var loaded = (RoutedEventHandler)Delegate.CreateDelegate(typeof(RoutedEventHandler), page, typeof(ChatPage).GetMethod("OnPageLoaded", All)!);
        page.Loaded -= loaded;
        var vm = new ChatViewModel(model);
        page.DataContext = vm;
        var pin = new AgentSessionInfo { Id="pin", Title="Pinned design notes", IsPinned=true, GroupName="Legacy group" };
        var grouped = new AgentSessionInfo { Id="grouped", Title="Review the release", GroupName="Project" };
        Set(model,"Sessions",new List<AgentSessionInfo> { grouped, pin, pin, new() { Id="other",Title="A fresh conversation" } });
        var project = typeof(ChatViewModel).GetMethod("ProjectFromModel",All)!;
        project.Invoke(vm,null);
        if (!ReferenceEquals(vm.SessionRows[0],pin) || vm.SessionRows.OfType<AgentSessionInfo>().Count(s=>s.Id==pin.Id)!=1)
            throw new Exception("Pinned session must appear once above collapsed groups, including legacy grouped pins.");
        foreach(var header in vm.SessionRows.OfType<SessionGroupHeaderRow>().ToArray())header.ToggleCommand.Execute(null);
        project.Invoke(vm,null);
        if(vm.SessionRows.OfType<AgentSessionInfo>().GroupBy(s=>s.Id).Any(g=>g.Count()!=1))throw new Exception("Duplicate sidebar sessions.");
        if(vm.SessionRows.OfType<SessionGroupHeaderRow>().Any(h=>h.GroupName=="Legacy group"))throw new Exception("Pinned session leaked into a group.");
        var reload=System.Text.Json.JsonSerializer.Deserialize<List<AgentSessionInfo>>(System.Text.Json.JsonSerializer.Serialize(model.Sessions))!;
        Set(model,"Sessions",reload);project.Invoke(vm,null);
        if(vm.SessionRows[0] is not AgentSessionInfo { Id:"pin", IsPinned:true })throw new Exception("Reload lost pin placement.");
        reload.First(s=>s.Id=="pin").IsPinned=false;reload.First(s=>s.Id=="pin").GroupName=null;
        project.Invoke(vm,null);
        if(vm.SessionRows.OfType<AgentSessionInfo>().Count(s=>s.Id=="pin")!=1)throw new Exception("Unpin introduced duplicate.");

        var metadataSession = new AgentSessionInfo { Id="metadata", Title="Durable pin", GroupName="Original project", GroupDescription="Original description" };
        model.Sessions.Add(metadataSession);
        model.UpdateSessionMetadataAsync(metadataSession,null,true,(_,_,_)=>Task.FromResult<AgentSessionInfo?>(null)).GetAwaiter().GetResult();
        if(metadataSession.IsPinned || metadataSession.GroupName!="Original project" || metadataSession.GroupDescription!="Original description")throw new Exception("Failed pin did not restore group membership.");
        model.UpdateSessionMetadataAsync(metadataSession,null,true,(_,_,_)=>Task.FromResult<AgentSessionInfo?>(new AgentSessionInfo {Id="metadata",Title="Durable pin",IsPinned=true})).GetAwaiter().GetResult();
        if(!metadataSession.IsPinned || metadataSession.GroupName is not null || metadataSession.GroupDescription is not null)throw new Exception("Successful pin retained membership.");
        model.Sessions.Remove(metadataSession);
        string original=model.ActiveAgentModel;
        var pending=new TaskCompletionSource<AIProviderMutationResponse>();
        var save=model.SetAgentModelAsync("custom-glass-model",(_,_)=>pending.Task);
        model.InputText="next turn";project.Invoke(vm,null);
        if(model.ActiveAgentModel!=original || vm.CanSend || vm.SendCommand.CanExecute(null) || !model.IsUpdatingAgentModel)throw new Exception("Model changed or send allowed before persistence.");
        pending.SetResult(new AIProviderMutationResponse());
        while (!save.IsCompleted) Pump();
        save.GetAwaiter().GetResult();project.Invoke(vm,null);Pump();
        if(!vm.SendCommand.CanExecute(null) || model.ActiveAgentModel!="custom-glass-model" || vm.SelectedAgentModelId!="custom-glass-model" || !vm.AvailableAgentModels.Any(o=>o.Id=="custom-glass-model"))
            throw new Exception("Saved custom model was not immediately selected and added to menu.");
        model.SetAgentModelAsync("failed-model",(_,_)=>Task.FromException<AIProviderMutationResponse>(new InvalidOperationException("Controlled save failure"))).GetAwaiter().GetResult();
        project.Invoke(vm,null);
        if(model.ActiveAgentModel!="custom-glass-model" || vm.SelectedAgentModelId!="custom-glass-model" || model.IsUpdatingAgentModel)throw new Exception("Failed save changed selection.");
        model.InputText="";
        var host=new Window { Width=1180,Height=820,Content=page };
        host.SetResourceReference(Window.BackgroundProperty,"Nord.WindowBackgroundBrush");
        host.Show();Pump();
        try
        {
            foreach(var size in new[]{(940d,720d),(1180d,820d),(1440d,900d)})
            {
                host.Width=size.Item1;host.Height=size.Item2;
                foreach(double scale in new[]{1d,1.25,1.5,2d})
                {
                    page.LayoutTransform=new ScaleTransform(scale,scale);Pump();
                    var composer=(FrameworkElement)page.FindName("ComposerCard");
                    if(composer.ActualHeight<=0 || !composer.IsVisible)throw new Exception("Composer vanished at layout scale "+scale);
                    Capture(host,$"glass-chat-{size.Item1}-{scale:0.##}");
                }
            }
            page.LayoutTransform=Transform.Identity;host.Width=1180;host.Height=820;
            app.Theme.Apply(true);Pump();
            var brand=Descendants(page).OfType<OmniKey.Windows.Controls.OmniAgentBrand>().First();
            if(!brand.IsVisible || ((SolidColorBrush)app.Resources["Nord.AccentBlueBrush"]).Color != SystemColors.HotTrackColor)throw new Exception("Brand lost contrast fallback.");
            Capture(host,"glass-chat-high-contrast");
            app.Theme.Apply(false,false);Pump();
            foreach(var key in new[]{"Nord.PanelBackgroundBrush","Nord.EditorBackgroundBrush","Nord.FinalAnswerSurfaceBrush"})
                if(((SolidColorBrush)app.Resources[key]).Color.A!=255)throw new Exception("Opaque fallback missing: "+key);
            Capture(host,"glass-chat-opaque");app.Theme.Apply(false);
            var jobs=new ScheduledJobsViewModel();jobs.SelectedJob=new ScheduledJobItem(new ScheduledJobDto {Id="saved-job",Label="Saved",Prompt="Saved prompt",CronExpression="0 9 * * 1-5",IsActive=true});
            jobs.EditorPrompt="Unsaved";
            if(!jobs.HasUnsavedChanges)throw new Exception("Dirty existing job not detected.");
            jobs.CancelEditCommand.Execute(null);
            if(jobs.HasUnsavedChanges || !jobs.IsEditing)throw new Exception("Cancel must release cached job blocker while keeping existing editor open.");
        }
        finally{host.Close();vm.Dispose();app.Theme.Apply(false);}
        Console.WriteLine("PASS: pin ordering/deduplication/reload/unpin; custom model saved/failed/pending selection; opaque glass fallback; responsive scaled layouts; canceled existing job.");
    }
}
