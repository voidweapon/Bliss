using ET;

namespace Bliss;

/// <summary>
/// Confirms that a Map Root is ready without creating or changing gameplay entities.
/// </summary>
[MessageHandler(ELogicSceneType.Map)]
public class MessageHandler_G2M_MapRootPreflightRequest :
    MessageHandler<LogicScene, G2M_MapRootPreflightRequest, G2M_MapRootPreflightResponse>
{
    /// <summary>
    /// Returns success only while this Map Root is ready.
    /// </summary>
    /// <param name="mapScene">The target Map Root scene.</param>
    /// <param name="request">The map preflight request.</param>
    /// <param name="response">The preflight response.</param>
    protected override async ETTask Run(
        LogicScene mapScene,
        G2M_MapRootPreflightRequest request,
        G2M_MapRootPreflightResponse response)
    {
        if (request.MapId != mapScene.Id)
        {
            response.Error = ErrorCode.ERR_NOT_FOUND_MAP;
            return;
        }
        if (mapScene.Root().InitializationState != ERootInitializationState.Ready)
        {
            response.Error = ErrorCode.ERR_ROOT_NOT_READY;
            return;
        }
        response.Error = ErrorCode.ERR_Success;
        await ETTask.CompletedTask;
    }
}
