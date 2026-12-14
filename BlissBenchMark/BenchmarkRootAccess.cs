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

    /// <summary>Creates an uninitialized Root through its production constructor.</summary>
    internal static Root createRoot(int id, int zone, ELogicSceneType sceneType, string name) =>
        (Root)rootConstructor.Invoke(new object[] { id, zone, sceneType, name });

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
}
