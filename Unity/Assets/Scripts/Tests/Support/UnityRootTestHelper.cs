using System;
using System.Reflection;

namespace Bliss.Tests
{
    /// <summary>Creates manual Roots for Unity EditMode fixtures.</summary>
    internal static class UnityRootTestHelper
    {
        private static readonly ConstructorInfo rootConstructor =
            typeof(Root).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null,
                new[] { typeof(int), typeof(int), typeof(ELogicSceneType), typeof(string) }, null)
            ?? throw new InvalidOperationException("Root constructor was not found.");

        private static readonly MethodInfo assignRootScheduling =
            typeof(Root).GetMethod("AssignScheduling", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Root.AssignScheduling was not found.");

        /// <summary>
        /// Creates an Unmanaged MainThread Root owned by the current thread, without registering a scheduler.
        /// The caller must update and dispose it on that same thread.
        /// </summary>
        internal static Root createManualRoot(int id, int zone, ELogicSceneType sceneType, string name)
        {
            ILogger previousLogger = Log.Logger;
            Log.Logger ??= new RootCreationLogger();
            try
            {
                Root root = (Root)rootConstructor.Invoke(new object[] { id, zone, sceneType, name });
                assignRootScheduling.Invoke(root,
                    new object[] { ERootSchedulingMode.MainThread, Environment.CurrentManagedThreadId });
                return root;
            }
            finally
            {
                Log.Logger = previousLogger;
            }
        }

        // AssignScheduling logs once; EditMode fixtures have no logger installed.
        private sealed class RootCreationLogger : ILogger
        {
            /// <inheritdoc />
            public void Trace(string message) { }
            /// <inheritdoc />
            public void Warning(string message) => UnityEngine.Debug.LogWarning(message);
            /// <inheritdoc />
            public void Info(string message) { }
            /// <inheritdoc />
            public void Debug(string message) { }
            /// <inheritdoc />
            public void Error(string message) => UnityEngine.Debug.LogError(message);
            /// <inheritdoc />
            public void Error(Exception exception) => UnityEngine.Debug.LogError(exception);
        }
    }
}
