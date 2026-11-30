using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using OmniKey.Windows.Diffs;
using Xunit;
namespace OmniKey.Windows.Tests;
public sealed class ReleaseReviewTests
{
    [Fact]
    public async Task RepeatedBaselineIsStableAndMissingRootDoesNotEraseGoodCapture()
    {
        string dir=Path.Combine(Path.GetTempPath(),"release-review-"+Guid.NewGuid().ToString("N"));
        string root=Path.Combine(dir,"repo"),gone=Path.Combine(dir,"gone"); Directory.CreateDirectory(root);Directory.CreateDirectory(gone);
        try
        {
            void Git(params string[] args)
            {
                var start=new ProcessStartInfo("git"){WorkingDirectory=root,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
                foreach(var a in args)start.ArgumentList.Add(a);
                using var p=Process.Start(start)!; var stdout=p.StandardOutput.ReadToEndAsync();var stderr=p.StandardError.ReadToEndAsync();p.WaitForExit();Task.WhenAll(stdout,stderr).GetAwaiter().GetResult();Assert.Equal(0,p.ExitCode);
            }
            Git("init");Git("config","user.name","Tests");Git("config","user.email","test@example.invalid");File.WriteAllText(Path.Combine(root,"a.txt"),"before\n");Git("add",".");Git("commit","-m","before");
            var collector=new GitDiffCollector();
            var first=await collector.CollectAsync(new(){request_id="b",phase="baseline",filesystem=true,candidate_paths={root,gone}},CancellationToken.None);
            File.WriteAllText(Path.Combine(root,"a.txt"),"after\n");Git("add",".");Git("commit","-m","after");
            var again=await collector.CollectAsync(new(){request_id="b2",phase="baseline",filesystem=true,candidate_paths={root}},CancellationToken.None);
            Assert.Equal(first.baselines![0].head,again.baselines![0].head);Assert.Equal(first.baselines[0].captured_at,again.baselines[0].captured_at);
            var fresh=await new GitDiffCollector().CollectAsync(new(){request_id="new",phase="baseline",candidate_paths={root}},CancellationToken.None);
            Assert.NotEqual(first.baselines[0].head,fresh.baselines![0].head);
            Directory.Delete(gone);
            var final=await collector.CollectAsync(new(){request_id="f",phase="final",filesystem=true,candidate_paths={root,gone},baselines=first.baselines},CancellationToken.None);
            Assert.Contains("+after",Assert.Single(final.repositories).patch);Assert.Contains(final.coverage!,c=>c.status=="unavailable");
            var method=typeof(GitDiffCollector).GetMethod("UntrackedPatchAsync",BindingFlags.NonPublic|BindingFlags.Static)!;
            Assert.Equal("",await (Task<string>)method.Invoke(null,new object[]{root,CancellationToken.None,0})!);
        }
        finally{foreach(var f in Directory.EnumerateFiles(dir,"*",SearchOption.AllDirectories))File.SetAttributes(f,FileAttributes.Normal);Directory.Delete(dir,true);}
    }
    [Fact]
    public async Task OversizedNonGitPatchLeavesOtherRootsVisible()
    {
        string parent=Path.Combine(Path.GetTempPath(),"fs-budget-"+Guid.NewGuid().ToString("N"));string a=Path.Combine(parent,"a"),b=Path.Combine(parent,"b");Directory.CreateDirectory(a);Directory.CreateDirectory(b);
        try
        {
            File.WriteAllText(Path.Combine(a,"small.txt"),"before\n");for(int i=0;i<3;i++)File.WriteAllText(Path.Combine(b,$"{i}.txt"),new string('a',400*1024));
            var collector=new GitDiffCollector();var baseline=await collector.CollectAsync(new(){request_id="b",phase="baseline",filesystem=true,candidate_paths={a,b}},CancellationToken.None);
            File.WriteAllText(Path.Combine(a,"small.txt"),"after\n");for(int i=0;i<3;i++)File.WriteAllText(Path.Combine(b,$"{i}.txt"),new string('b',400*1024));
            var final=await collector.CollectAsync(new(){request_id="f",phase="final",filesystem=true,candidate_paths={a,b},baselines=baseline.baselines},CancellationToken.None);
            Assert.Contains("+after",Assert.Single(final.repositories).patch);Assert.Contains(final.coverage!,c=>c.root==b&&c.status=="unavailable");
        }
        finally{Directory.Delete(parent,true);}
    }
}
