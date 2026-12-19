using System;

namespace Bliss.Core
{
    /// <summary>声明允许访问主体场景上下文的调用方；主体自身始终允许访问。仅声明元数据，不执行访问校验。</summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Interface, AllowMultiple = true, Inherited = true)]
    public class SceneContextAccessAttribute : Attribute
    {
        /// <summary>声明的独立读取或变更权限。</summary>
        public ETreeAccess Access { get; }
        /// <summary>声明调用方类型的构造时副本；此数组属性本身仍可修改。</summary>
        public Type[] Callers { get; }
        /// <summary>创建场景上下文访问约束。</summary>
        /// <param name="access">读取和变更权限；变更不包含读取。</param>
        /// <param name="callers">允许的调用方类型；数组不能为 null 或包含 null，构造时会复制数组。</param>
        /// <exception cref="ArgumentNullException">调用方数组为 null 时抛出。</exception>
        /// <exception cref="ArgumentException">调用方数组包含 null 元素时抛出。</exception>
        public SceneContextAccessAttribute(ETreeAccess access, params Type[] callers)
        {
            if (callers is null)
            {
                throw new ArgumentNullException(nameof(callers));
            }
            for (int i = 0; i < callers.Length; i++)
            {
                if (callers[i] is null)
                {
                    throw new ArgumentException("The caller list cannot contain null types.", nameof(callers));
                }
            }

            Access = access;
            Callers = (Type[])callers.Clone();
        }
    }
}
