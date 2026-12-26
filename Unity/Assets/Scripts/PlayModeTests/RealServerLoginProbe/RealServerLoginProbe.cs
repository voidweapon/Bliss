#if UNITY_EDITOR
using System.Threading;
using Bliss;
using Bliss.Core;
using ET;

/// <summary>Records production login-success events for real Server PlayMode tests.</summary>
public static class RealServerLoginProbe
{
    private static int loginSuccessCount;
    private static long clientSceneInstanceId;

    /// <summary>Gets the number of observed login-success events.</summary>
    public static int LoginSuccessCount
    {
        get { return Volatile.Read(ref loginSuccessCount); }
    }

    /// <summary>Gets the instance id of the Client scene that observed login success.</summary>
    public static long ClientSceneInstanceId
    {
        get { return Interlocked.Read(ref clientSceneInstanceId); }
    }

    /// <summary>Clears probe state between test runs.</summary>
    public static void Reset()
    {
        Volatile.Write(ref loginSuccessCount, 0);
        Interlocked.Exchange(ref clientSceneInstanceId, 0);
    }

    /// <summary>Records a login-success event for the specified Client scene.</summary>
    /// <param name="instanceId">Instance id of the Client scene.</param>
    public static void Record(long instanceId)
    {
        Interlocked.Exchange(ref clientSceneInstanceId, instanceId);
        Interlocked.Increment(ref loginSuccessCount);
    }

    /// <summary>Checks that exactly one login-success event came from the specified Client scene.</summary>
    /// <param name="instanceId">Expected Client scene instance id.</param>
    /// <returns>Whether the observation matches.</returns>
    public static bool Matches(long instanceId)
    {
        return LoginSuccessCount == 1 && ClientSceneInstanceId == instanceId;
    }

    /// <summary>Receives production login-success events on Client scenes.</summary>
    [Event(ELogicSceneType.Client)]
    public class EventHandler : AEvent<LogicScene, Event_LoginSuccess>
    {
        protected override async ETTask Run(LogicScene scene, Event_LoginSuccess eventInfo)
        {
            Record(scene.InstanceId);
            await ETTask.CompletedTask;
        }
    }
}
#endif
