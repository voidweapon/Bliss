using System;

namespace Bliss.Core
{
    /// <summary>声明允许访问主体场景上下文的调用方；主体自身始终允许访问。仅声明元数据，不执行访问校验。</summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Interface, AllowMultiple = true, Inherited = true)]
    public class SceneContextAccessAttribute : Attribute
    {
        /// <summary>声明的独立读取或变更权限。</summary>
        public ETreeAccess Access { get; }
        /// <summary>声明的调用方类型白名单；空白名单仅允许主体自身。</summary>
        public Type[] Callers { get; }
        /// <summary>创建场景上下文访问约束。</summary>
        /// <param name="access">读取和变更权限；变更不包含读取。</param>
        /// <param name="callers">允许的调用方类型。</param>
        public SceneContextAccessAttribute(ETreeAccess access, params Type[] callers)
        {
            Access = access;
            Callers = callers;
        }
    }
}
