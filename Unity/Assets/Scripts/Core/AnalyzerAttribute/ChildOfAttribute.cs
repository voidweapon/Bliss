using System;

namespace Bliss.Core
{
    /// <summary>声明子实体允许的父实体类型。</summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = true)]
    public class ChildOfAttribute : Attribute
    {
        /// <summary>此声明实例包含的父类型。</summary>
        public Type[] ParentTypes { get; }

        /// <summary>创建拥有关系声明。</summary>
        /// <param name="firstParentType">首个父类型。</param>
        /// <param name="otherParentTypes">其他父类型。</param>
        public ChildOfAttribute(Type firstParentType, params Type[] otherParentTypes)
        {
            ParentTypes = new Type[otherParentTypes.Length + 1];
            ParentTypes[0] = firstParentType;
            Array.Copy(otherParentTypes, 0, ParentTypes, 1, otherParentTypes.Length);
        }
    }
}
