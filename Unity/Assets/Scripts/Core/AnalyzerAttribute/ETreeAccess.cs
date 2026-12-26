using System;

namespace Bliss.Core
{
    /// <summary>树关系的独立读取与变更访问。</summary>
    [Flags]
    public enum ETreeAccess
    {
        /// <summary>允许读取关系。</summary>
        Read = 1,
        /// <summary>允许变更关系，不包含读取。</summary>
        Mutate = 2,
    }
}
