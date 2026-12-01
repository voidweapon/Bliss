using ET;

namespace Bliss;

public static  class MapTransferHelper
{
    private const int MAP_ROOT_PREFLIGHT_TIMEOUT_MS = 5000;

    /// <summary>Converts a Map Root preflight response into the Gate external error contract.</summary>
    /// <param name="preflightResponse">The target Root preflight response.</param>
    /// <param name="error">The success or business/RPC error returned to the client.</param>
    /// <returns>True only when the target Map Root explicitly confirms that it is Ready.</returns>
    public static bool TryGetSuccessfulPreflight(IResponse preflightResponse, out int error)
    {
        if (preflightResponse is not G2M_MapRootPreflightResponse mapPreflight)
        {
            error = ErrorCode.ERR_RPC_FAIL;
            return false;
        }
        if (mapPreflight.Error != ErrorCode.ERR_Success)
        {
            error = mapPreflight.Error;
            return false;
        }
        error = ErrorCode.ERR_Success;
        return true;
    }

    /// <summary>Checks that a destination Map Root is ready before transfer side effects begin.</summary>
    /// <param name="entity">The Gate entity whose transfer is being prepared.</param>
    /// <param name="targetSceneAddress">The target Map Root address.</param>
    /// <param name="mapId">The destination Map identifier.</param>
    /// <returns>The preflight response; RootNotReady indicates that the caller may retry.</returns>
    public static async ETTask<IResponse> PreflightMapRoot(Entity entity, ActorAddress targetSceneAddress, int mapId)
    {
        G2M_MapRootPreflightRequest request = G2M_MapRootPreflightRequest.Create();
        request.MapId = mapId;
        return await entity.RootScene().GetComponent<MessageSender>().Call(
            targetSceneAddress, request, MAP_ROOT_PREFLIGHT_TIMEOUT_MS, false);
    }
    
    public static async ETTask StartTransferUnit(Entity entity, ActorAddress targetSceneAddress, bool isLogin)
    {
        long entityId = entity.Id;
        var rootScene = entity.RootScene();
        var transferRequest = M2M_UnitTransferRequest.Create();
        transferRequest.FromAddress = entity.GetActorAddress();
        transferRequest.RawEntity = MongoHelper.Serialize(entity);
        transferRequest.IsLogin = isLogin;
        
        entity.Dispose();
        await rootScene.GetComponent<ActorNetworkLocationProxyComponent>().Lock((int)ENetworkLocationCategory.Unit, entityId, transferRequest.FromAddress);
        await rootScene.GetComponent<MessageSender>().Call(targetSceneAddress, transferRequest);
    }
    
    public static async ETTask FinishTransferUnit(Entity entity, ActorAddress fromAddress)
    {
        long entityId = entity.Id;
        var rootScene = entity.RootScene();
        
        await rootScene.GetComponent<ActorNetworkLocationProxyComponent>().UnLock((int)ENetworkLocationCategory.Unit, entityId, fromAddress, entity.GetActorAddress());
    }
}