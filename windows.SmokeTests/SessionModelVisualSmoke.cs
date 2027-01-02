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
        var history = ChatMessage.Assistant();
        for (int i = 1; i <= 12; i++)
        {
            history.Blocks.Add(new(ChatBlockKind.AgentReasoning, $"Completed step {i}."));
            history.Blocks.Add(new(ChatBlockKind.ShellCommand, $"echo {i}"));
        }
        var row = ChatMessageRow.Create(history);
        if (row.ProgressRows.Count() != 5 || row.ProgressRows.First().ReasoningText != "Completed step 8." ||
            row.VisibleToolActivities.Count() != 5 || row.VisibleToolActivities.First().Text != "echo 8")
            throw new Exception("The two histories must show only their newest five rows.");
        row.ShowMoreProgressCommand.Execute(null);
        if (row.ProgressRows.Count() != 10 || row.VisibleToolActivities.Count() != 5) throw new Exception("Progress page leaked into tools.");
        row.ShowMoreToolsCommand.Execute(null);
        if (row.VisibleToolActivities.Count() != 10) throw new Exception("Wrong tool page size.");
        row.ShowMoreProgressCommand.Execute(null);
        row.ShowMoreToolsCommand.Execute(null);
        if (row.HasMoreProgress || row.HasMoreToolActivities || row.ProgressRows.Count() != 12 || row.VisibleToolActivities.Count() != 12)
            throw new Exception("Incomplete final timeline page.");
        row.ShowLessProgressCommand.Execute(null);
        row.ShowLessToolsCommand.Execute(null);
        if (row.ProgressRows.Count() != 5 || row.VisibleToolActivities.Count() != 5) throw new Exception("Failed to collapse histories.");
        Console.WriteLine("PASS: independent progress and script history pages (5, 10, 12, 5).");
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
        foreach (var copy in reload.Where(s=>s.Id=="pin")) { copy.IsPinned=false; copy.GroupName=null; }
        project.Invoke(vm,null);
        var unpinned = vm.SessionRows.OfType<AgentSessionInfo>().Single(s=>s.Id=="pin");
        if (unpinned.IsPinned || unpinned.GroupName is not null || vm.SessionRows.IndexOf(unpinned) == 0)
            throw new Exception("Unpin retained stale pinned/group state or pinned-section placement.");
        typeof(ChatModel).GetField("_activeSessionId", All)!.SetValue(model,"pin");
        model.SelectedGroup = new AgentGroupInfo { GroupName="Previously selected project" };
        unpinned.IsPinned=true;
        if (model.DisplayedProjectGroupName!="No project") throw new Exception("Pinned active session still shows removed project.");
        unpinned.PinnedProjectName="Saved project";
        if (model.DisplayedProjectGroupName!="Saved project") throw new Exception("Pinned project lost on reload.");
        unpinned.IsPinned=false;
        if (model.DisplayedProjectGroupName!="No project") throw new Exception("Unpinned session shows unrelated selected project.");
        unpinned.GroupName="Session project";
        if (model.DisplayedProjectGroupName!="Session project") throw new Exception("Session project was ignored.");
        unpinned.GroupName=null;
        typeof(ChatModel).GetField("_activeSessionId", All)!.SetValue(model,"pending-row");
        if (model.DisplayedProjectGroupName!="Previously selected project") throw new Exception("Pending session without a row lost its project fallback.");
        typeof(ChatModel).GetField("_activeSessionId", All)!.SetValue(model,null);

        var metadataSession = new AgentSessionInfo { Id="metadata", Title="Durable pin", GroupName="Original project", GroupDescription="Original description" };
        model.Sessions.Add(metadataSession);
        model.UpdateSessionMetadataAsync(metadataSession,null,true,(_,_,_)=>Task.FromResult<AgentSessionInfo?>(null)).GetAwaiter().GetResult();
        if(metadataSession.IsPinned || metadataSession.GroupName!="Original project" || metadataSession.GroupDescription!="Original description")throw new Exception("Failed pin did not restore group membership.");
        model.UpdateSessionMetadataAsync(metadataSession,null,true,(_,_,_) =>
        {
            int index = model.Sessions.IndexOf(metadataSession);
            metadataSession = new AgentSessionInfo { Id="metadata", Title="Durable pin", GroupName="Original project" };
            model.Sessions[index] = metadataSession;
            return Task.FromResult<AgentSessionInfo?>(new AgentSessionInfo {Id="metadata",Title="Durable pin",IsPinned=true});
        }).GetAwaiter().GetResult();
        if(metadataSession.PinnedProjectName!="Original project" || !metadataSession.IsPinned || metadataSession.GroupName is not null || metadataSession.GroupDescription is not null)throw new Exception("Successful pin retained membership.");
        var restoredResponse = AgentSessionService.ParseUpdatedSession("{\"id\":\"metadata\",\"title\":\"Durable pin\",\"isPinned\":false,\"groupName\":\"Original project\",\"groupDescription\":\"Original description\"}");
        model.UpdateSessionMetadataAsync(metadataSession,null,false,(_,_,_)=>Task.FromResult(restoredResponse)).GetAwaiter().GetResult();
        if(metadataSession.IsPinned || metadataSession.GroupName!="Original project" || metadataSession.GroupDescription!="Original description")throw new Exception("Unpin did not parse/adopt restored server membership.");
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
            var mark=Descendants(brand).OfType<Viewbox>().Single();
            if(mark.ActualWidth!=20 || mark.ActualHeight!=20)throw new Exception("Omni Agent mark must retain its earlier 20px size.");
            var padded=Descendants(mark).OfType<Grid>().Single();
            var artwork=Descendants(mark).OfType<Canvas>().Single();
            if(padded.ActualWidth!=48 || artwork.Margin!=new Thickness(4))throw new Exception("Brand clipping protection was lost.");
            Capture(host,"glass-chat-high-contrast");
            app.Theme.Apply(false);Pump();
            var jobs=new ScheduledJobsViewModel();jobs.SelectedJob=new ScheduledJobItem(new ScheduledJobDto {Id="saved-job",Label="Saved",Prompt="Saved prompt",CronExpression="0 9 * * 1-5",IsActive=true});
            jobs.EditorPrompt="Unsaved";
            if(!jobs.HasUnsavedChanges)throw new Exception("Dirty existing job not detected.");
            jobs.CancelEditCommand.Execute(null);
            if(jobs.HasUnsavedChanges || !jobs.IsEditing)throw new Exception("Cancel must release cached job blocker while keeping existing editor open.");
        }
        finally{host.Close();vm.Dispose();app.Theme.Apply(false);}
        Console.WriteLine("PASS: pin ordering/deduplication/reload/unpin; custom model saved/failed/pending selection; restored theme; responsive scaled layouts; canceled existing job.");
    }
}
