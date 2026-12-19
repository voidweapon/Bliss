using System;

namespace Bliss.Core
{
    /// <summary>声明组件允许的所属实体类型。</summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = true)]
    public class ComponentOfAttribute : Attribute
    {
        /// <summary>此声明实例包含的所属实体类型。</summary>
        public Type[] ParentTypes { get; }

        /// <summary>创建组件归属声明。</summary>
        /// <param name="firstParentType">首个所属实体类型。</param>
        /// <param name="otherParentTypes">其他所属实体类型。</param>
        public ComponentOfAttribute(Type firstParentType, params Type[] otherParentTypes)
        {
            ParentTypes = new Type[otherParentTypes.Length + 1];
            ParentTypes[0] = firstParentType;
            Array.Copy(otherParentTypes, 0, ParentTypes, 1, otherParentTypes.Length);
        }
    }
}
