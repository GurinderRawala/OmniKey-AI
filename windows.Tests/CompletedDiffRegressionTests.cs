using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OmniKey.Windows.Diffs;
using Xunit;
namespace OmniKey.Windows.Tests;
public sealed class CompletedDiffRegressionTests
{
    [Fact]
    public async Task LargeBinaryReleaseDoesNotEraseTextChangesAtCompletion()
    {
        string root=Path.Combine(Path.GetTempPath(),"binary-diff-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try
        {
            void Git(params string[] args)
            {
                var start=new ProcessStartInfo("git"){WorkingDirectory=root,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
                foreach(var arg in args)start.ArgumentList.Add(arg);using var p=Process.Start(start)!;
                var stdout=p.StandardOutput.ReadToEndAsync();var stderr=p.StandardError.ReadToEndAsync();p.WaitForExit();Task.WhenAll(stdout,stderr).GetAwaiter().GetResult();Assert.Equal(0,p.ExitCode);
            }
            Git("init");Git("config","user.name","Tests");Git("config","user.email","test@example.invalid");
            byte[] binary=new byte[3*1024*1024];new Random(42).NextBytes(binary);binary[0]=0;
            File.WriteAllBytes(Path.Combine(root,"release.zip"),binary);File.WriteAllText(Path.Combine(root,"a.txt"),"before\n");Git("add",".");Git("commit","-m","base");
            var collector=new GitDiffCollector();var baseline=await collector.CollectAsync(new(){request_id="b",phase="baseline",filesystem=true,candidate_paths={root}},CancellationToken.None);
            new Random(43).NextBytes(binary);binary[0]=0;File.WriteAllBytes(Path.Combine(root,"release.zip"),binary);File.WriteAllText(Path.Combine(root,"a.txt"),"after\n");
            var final=await collector.CollectAsync(new(){request_id="f",phase="final",filesystem=true,candidate_paths={root},baselines=baseline.baselines},CancellationToken.None);
            Assert.Equal("ok",final.status);string patch=Assert.Single(final.repositories).patch;
            Assert.Contains("Binary files",patch);Assert.Contains("+after",patch);Assert.DoesNotContain("GIT binary patch",patch);
        }
        finally{foreach(var file in Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories))File.SetAttributes(file,FileAttributes.Normal);Directory.Delete(root,true);}
    }
}
