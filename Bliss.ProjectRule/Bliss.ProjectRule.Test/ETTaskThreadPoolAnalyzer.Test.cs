using Verify = Microsoft.CodeAnalysis.CSharp.Testing.CSharpAnalyzerTest<Bliss.ProjectRule.Analyzer.ETTaskThreadPoolAnalyzer, Microsoft.CodeAnalysis.Testing.DefaultVerifier>;

namespace TestProject1;

public class ETTaskThreadPoolAnalyzerTests
{
    [Test]
    public async Task RejectsCompletingCapturedTaskInTaskRun()
    {
        const string source = @"
using System.Threading.Tasks;

namespace ET
{
    public class ETTask
    {
        public void SetResult() { }
    }
}

public class Example
{
    public void Complete(ET.ETTask task)
    {
        Task.Run(() => {|#0:task.SetResult|}());
    }
}";

        Verify test = new Verify { TestCode = source };
        test.ExpectedDiagnostics.Add(new Microsoft.CodeAnalysis.Testing.DiagnosticResult(
            Bliss.ProjectRule.Analyzer.DiagnosticIds.ETTASK_THREAD_POOL_RULE_ID,
            Microsoft.CodeAnalysis.DiagnosticSeverity.Error).WithLocation(0));
        await test.RunAsync();
    }

    [Test]
    public async Task AllowsTaskCreatedAndCompletedInsideTaskRun()
    {
        const string source = @"
using System.Threading.Tasks;

namespace ET
{
    public class ETTask
    {
        public void SetResult() { }
    }
}

public class Example
{
    public void Complete()
    {
        Task.Run(() =>
        {
            ET.ETTask task = new ET.ETTask();
            task.SetResult();
        });
    }
}";

        await new Verify { TestCode = source }.RunAsync();
    }

    [Test]
    public async Task RejectsCompletingCapturedGenericTaskInThreadPool()
    {
        const string source = @"
using System;
using System.Threading;

namespace ET
{
    public class ETTask<T>
    {
        public void SetException(Exception exception) { }
    }
}

public class Example
{
    public void Complete(ET.ETTask<int> task)
    {
        ThreadPool.QueueUserWorkItem(_ => {|#0:task.SetException|}(new Exception()));
    }
}";

        Verify test = new Verify { TestCode = source };
        test.ExpectedDiagnostics.Add(new Microsoft.CodeAnalysis.Testing.DiagnosticResult(
            Bliss.ProjectRule.Analyzer.DiagnosticIds.ETTASK_THREAD_POOL_RULE_ID,
            Microsoft.CodeAnalysis.DiagnosticSeverity.Error).WithLocation(0));
        await test.RunAsync();
    }
}
