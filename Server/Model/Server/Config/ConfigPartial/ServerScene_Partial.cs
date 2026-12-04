using System;
using System.Net;

namespace Bliss
{
    public sealed partial class ServerScene
    {
        private IPEndPoint _innerIpOuterPort;
        /// <summary>
        /// 内网地址外网端口
        /// </summary>
        public IPEndPoint InnerIpOuterPort
        {
            get
            {
                if (_innerIpOuterPort == null)
                {
                    _innerIpOuterPort = NetworkHelper.ToIPEndPoint($"{this.ProcessCfg.InnerIp}:{this.OuterPort}");
                }
                return _innerIpOuterPort;
            }
        }
        

        private IPEndPoint _outerIpOuterPort;
        /// <summary>
        /// 外网地址外网端口
        /// </summary>
        public IPEndPoint OuterIpOuterPort
        {
            get
            {
                if (_outerIpOuterPort == null)
                {
                    _outerIpOuterPort = NetworkHelper.ToIPEndPoint($"{this.ProcessCfg.OuterIp}:{this.OuterPort}");
                }
                return _outerIpOuterPort;
            }
        }
        
        public ServerProcess ProcessCfg => ConfigManager.Instance.Tables.TbServerProcess.Get(this.Process);


        public ELogicSceneType LogicSceneType { get; private set; }
        
        public ActorAddress ActorAddress { get; private set; }

        /// <summary>Gets the RootManager scheduling mode represented by this ServerScene row.</summary>
        /// <exception cref="ArgumentOutOfRangeException">The configured scheduling mode is unsupported.</exception>
        public ERootSchedulingMode RootOwnerSchedulingMode => RootSchedulingMode switch
        {
            EServerRootSchedulingMode.MainThread => ERootSchedulingMode.MainThread,
            EServerRootSchedulingMode.DedicatedThread => ERootSchedulingMode.DedicatedThread,
            _ => throw new ArgumentOutOfRangeException(nameof(RootSchedulingMode), RootSchedulingMode,
                "The Server Root scheduling mode is not supported."),
        };

        /// <summary>Validates the configured Root scheduling mode and initializes derived scene data.</summary>
        /// <exception cref="ArgumentOutOfRangeException">The configured scheduling mode is unsupported.</exception>
        /// <exception cref="ArgumentException">The configured scene type is not defined.</exception>
        public void EndInit()
        {
            if (!Enum.IsDefined(typeof(EServerRootSchedulingMode), RootSchedulingMode))
            {
                throw new ArgumentOutOfRangeException(nameof(RootSchedulingMode), RootSchedulingMode,
                    "The Server Root scheduling mode is not supported.");
            }

            ActorAddress = new ActorAddress(this.Process, Id);
            LogicSceneType = Enum.Parse<ELogicSceneType>(SceneType);
        }
    }
}
