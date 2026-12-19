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
        /// <param name="firstParentType">首个所属实体类型；不能为 null。</param>
        /// <param name="otherParentTypes">其他所属实体类型；不能为 null 或包含 null。</param>
        /// <exception cref="ArgumentNullException">必需父类型或父类型数组为 null 时抛出。</exception>
        /// <exception cref="ArgumentException">父类型数组包含 null 元素时抛出。</exception>
        public ComponentOfAttribute(Type firstParentType, params Type[] otherParentTypes)
        {
            if (firstParentType is null)
            {
                throw new ArgumentNullException(nameof(firstParentType));
            }
            if (otherParentTypes is null)
            {
                throw new ArgumentNullException(nameof(otherParentTypes));
            }
            for (int i = 0; i < otherParentTypes.Length; i++)
            {
                if (otherParentTypes[i] is null)
                {
                    throw new ArgumentException("The parent type list cannot contain null types.", nameof(otherParentTypes));
                }
            }

            ParentTypes = new Type[otherParentTypes.Length + 1];
            ParentTypes[0] = firstParentType;
            Array.Copy(otherParentTypes, 0, ParentTypes, 1, otherParentTypes.Length);
        }
    }
}
