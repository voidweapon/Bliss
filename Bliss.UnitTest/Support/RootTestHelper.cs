using System.Reflection;
using System.Runtime.ExceptionServices;
using Bliss;
using NUnit.Framework;

namespace Bliss.Tests;

/// <summary>Creates manual Roots for unit and integration fixtures.</summary>
internal static class RootTestHelper
{
    private static readonly ConstructorInfo rootConstructor =
        typeof(Root).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null,
            new[] { typeof(int), typeof(int), typeof(ELogicSceneType), typeof(string) }, null)
        ?? throw new InvalidOperationException("Root constructor was not found.");
    private static readonly Action<Root, ERootSchedulingMode, int> assignRootScheduling =
        (typeof(Root).GetMethod("AssignScheduling", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Root.AssignScheduling was not found."))
        .CreateDelegate<Action<Root, ERootSchedulingMode, int>>();

    /// <summary>
    /// Creates an Unmanaged MainThread Root owned by the current thread, without a registered scheduler
    /// or initialization. The caller must update and dispose it on that same thread.
    /// </summary>
    internal static Root createManualRoot(int id, int zone, ELogicSceneType sceneType, string name)
    {
        Root? root = null;
        ILogger previousLogger = Log.Logger;
        System.Threading.SynchronizationContext? previousContext = System.Threading.SynchronizationContext.Current;
        try
        {
            Log.Logger ??= new RootCreationLogger();
            root = (Root)rootConstructor.Invoke(new object[] { id, zone, sceneType, name });
            assignRootScheduling(root, ERootSchedulingMode.MainThread, Environment.CurrentManagedThreadId);
            return root;
        }
        // exception-rule: R2 — This construction boundary owns rollback and preserves reflection failures.
        catch (Exception failure)
        {
            Exception original = failure is TargetInvocationException invocation
                ? invocation.InnerException ?? failure : failure;
            try
            {
                root?.Dispose();
            }
            // exception-rule: R2 — Preserve rollback failure together with the construction failure.
            catch (Exception cleanupFailure)
            {
                throw new AggregateException("Manual Root construction and cleanup both failed.", original, cleanupFailure);
            }

            ExceptionDispatchInfo.Capture(original).Throw();
            throw;
        }
        finally
        {
            System.Threading.SynchronizationContext.SetSynchronizationContext(previousContext);
            Log.Logger = previousLogger;
        }
    }

    // Manual construction needs a logger when the fixture has not installed one; errors remain visible.
    private sealed class RootCreationLogger : ILogger
    {
        /// <inheritdoc />
        public void Trace(string message) { }
        /// <inheritdoc />
        public void Warning(string message) => TestContext.Error.WriteLine(message);
        /// <inheritdoc />
        public void Info(string message) { }
        /// <inheritdoc />
        public void Debug(string message) { }
        /// <inheritdoc />
        public void Error(string message) => TestContext.Error.WriteLine(message);
        /// <inheritdoc />
        public void Error(Exception exception) => TestContext.Error.WriteLine(exception);
        /// <inheritdoc />
        public void Trace(ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler message) { }
        /// <inheritdoc />
        public void Warning(ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler message) =>
            this.Warning(message.ToStringAndClear());
        /// <inheritdoc />
        public void Info(ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler message) { }
        /// <inheritdoc />
        public void Debug(ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler message) { }
        /// <inheritdoc />
        public void Error(ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler message) =>
            this.Error(message.ToStringAndClear());
    }
}
