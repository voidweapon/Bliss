using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Bliss;
using Bliss.Core;

namespace BlissBenchMark;

/// <summary>Creates production Roots and pumps their lifecycle phases for benchmarks.</summary>
internal static class BenchmarkRootAccess
{
    private static readonly ConstructorInfo rootConstructor =
        typeof(Root).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null,
            new[] { typeof(int), typeof(int), typeof(ELogicSceneType), typeof(string) }, null)
        ?? throw new InvalidOperationException("Root constructor was not found.");

    private static readonly Action<Root> earlyUpdateAction =
        (typeof(Root).GetMethod("EarlyUpdate", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Root.EarlyUpdate was not found."))
        .CreateDelegate<Action<Root>>();

    private static readonly Action<Root> updateAction =
        (typeof(Root).GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Root.Update was not found."))
        .CreateDelegate<Action<Root>>();

    private static readonly Action<Root, ERootSchedulingMode, int> assignRootScheduling =
        (typeof(Root).GetMethod("AssignScheduling", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Root.AssignScheduling was not found."))
        .CreateDelegate<Action<Root, ERootSchedulingMode, int>>();

    private static readonly BenchmarkLogger logger = new();

    /// <summary>
    /// Creates an uninitialized Root through its production constructor and binds it to the calling thread,
    /// matching the unmanaged fixtures that own a Root without registering a scheduler.
    /// </summary>
    internal static Root createRoot(int id, int zone, ELogicSceneType sceneType, string name)
    {
        Log.Logger ??= logger;
        Root root = (Root)rootConstructor.Invoke(new object[] { id, zone, sceneType, name });
        assignRootScheduling(root, ERootSchedulingMode.MainThread, Environment.CurrentManagedThreadId);
        return root;
    }

    /// <summary>Runs the Root early-update phase.</summary>
    internal static void earlyUpdate(Root root) => earlyUpdateAction(root);

    /// <summary>Runs the Root update phase.</summary>
    internal static void update(Root root) => updateAction(root);

    /// <summary>Reserves free loopback UDP ports, releases them, and returns the reserved numbers.</summary>
    internal static int[] getAvailableUdpPorts(int count)
    {
        List<Socket> reservations = new(count);
        int[] ports = new int[count];
        try
        {
            for (int index = 0; index < count; index++)
            {
                Socket socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                reservations.Add(socket);
                socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                ports[index] = ((IPEndPoint)socket.LocalEndPoint!).Port;
            }

            return ports;
        }
        finally
        {
            foreach (Socket socket in reservations)
            {
                socket.Dispose();
            }
        }
    }

    /// <summary>Moves the working directory to the Server directory that owns ServerRes/Configs.</summary>
    internal static void changeToServerDirectory()
    {
        DirectoryInfo? directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !Directory.Exists(Path.Combine(directory.FullName, "ServerRes", "Configs")))
        {
            directory = directory.Parent;
        }

        if (directory == null)
        {
            throw new DirectoryNotFoundException("ServerRes/Configs was not found.");
        }

        Directory.SetCurrentDirectory(Path.Combine(directory.FullName, "Server"));
    }

    /// <summary>Keeps benchmark setup logs from failing when no logger is installed; only errors surface.</summary>
    private sealed class BenchmarkLogger : ILogger
    {
        /// <inheritdoc />
        public void Trace(string message) { }
        /// <inheritdoc />
        public void Warning(string message) { }
        /// <inheritdoc />
        public void Info(string message) { }
        /// <inheritdoc />
        public void Debug(string message) { }
        /// <inheritdoc />
        public void Error(string message) => Console.Error.WriteLine(message);
        /// <inheritdoc />
        public void Error(Exception exception) => Console.Error.WriteLine(exception);
        /// <inheritdoc />
        public void Trace(ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler message) { }
        /// <inheritdoc />
        public void Warning(ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler message) { }
        /// <inheritdoc />
        public void Info(ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler message) { }
        /// <inheritdoc />
        public void Debug(ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler message) { }
        /// <inheritdoc />
        public void Error(ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler message) =>
            Console.Error.WriteLine(message.ToStringAndClear());
    }
}
