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

    /// <summary>Directly observes login-success events on Client scenes.</summary>
    /// <summary>Receives production login-success events on Client scenes.</summary>
    [Event(ELogicSceneType.Client)]
    public class EventHandler : AEvent<LogicScene, Event_LoginSuccess>
    {
        protected override async ETTask Run(LogicScene scene, Event_LoginSuccess eventInfo)
        {
            Interlocked.Exchange(ref clientSceneInstanceId, scene.InstanceId);
            Interlocked.Increment(ref loginSuccessCount);
            await ETTask.CompletedTask;
        }
    }
}
#endif
